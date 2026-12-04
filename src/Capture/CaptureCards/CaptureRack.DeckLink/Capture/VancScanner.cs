using System.Runtime.InteropServices;
using CaptureRack.DeckLink.Capture;

namespace CaptureRack.DeckLink;

internal delegate void VancRow(int index, ReadOnlySpan<byte> luma);
internal interface IVancScanFrame : IInputVideoFrame
{
    bool ReadPacketLines(Action<uint> add);
    bool ReadRawRows(VancRow inspect);
}

internal interface IVancScanInput : IDeckLinkStreamInput
{
    int SetScanCallback(VancFrameCollector? collector);
}

internal sealed class VancFrameCollector(VideoMode mode, Action<IVancScanFrame> inspect, int frames)
{
    private readonly Lock gate = new();
    private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int validFrames;
    public Task Completed => done.Task;
    public void Fail(Exception error) => done.TrySetException(error);
    public void Observe(IVancScanFrame frame)
    {
        lock (gate)
        {
            if (done.Task.IsCompleted) return;
            try
            {
                if ((frame.GetFlags() & (1u << 31)) != 0 || frame.GetWidth() != mode.Width ||
                    frame.GetHeight() != mode.Height || frame.GetPixelFormat() != (uint)CapturePixelFormat.V210) return;
                // The first two valid frames may predate the latest routing or mapping change.
                if (++validFrames > 2) inspect(frame);
                if (validFrames >= frames + 2) done.TrySetResult();
            }
            catch (Exception ex) { Fail(ex); }
        }
    }
}

public static partial class DeckLinkCapture
{
    private const int LastNtscScanLine = 30;
    private static readonly TimeSpan ScanFrameTimeout = TimeSpan.FromSeconds(2);

    internal static VancScanResult ScanVancInput(IVancScanInput input, IInputConfiguration configuration, uint video,
        IReadOnlyList<VideoMode> modes, uint? requestedMode, bool hasStatus, IProgress<VancScanProgress> progress, CancellationToken stop)
    {
        var mode = ResolveVancScanMode(modes, input, hasStatus, requestedMode, stop);
        bool analog = video is 8 or 16 or 32;
        bool ntsc = mode.Id == Ntsc && mode.Width == 720 && mode.Height == 486;
        if (analog && !ntsc)
            throw new InvalidOperationException("Analog VBI scanning currently requires 525i59.94 NTSC.");
        var direct = new DirectVancScan(ntsc, readPackets: !analog);
        progress.Report(new(0, 0));
        CaptureScanFrames(input, mode, direct.Observe, frames: 12, stop);
        var found = direct.GetLines();
        return found.Length != 0 || !ntsc || !CanReadVancMappings(configuration)
            ? new(mode, VancScanMethod.Direct, found, direct.Readable)
            : ScanMappedVbi(input, configuration, mode, progress, stop);
    }

    private static VideoMode ResolveVancScanMode(IReadOnlyList<VideoMode> modes, IVancScanInput input, bool hasStatus,
        uint? requestedMode, CancellationToken stop)
    {
        if (requestedMode is { } id)
            return modes.FirstOrDefault(candidate => candidate.Id == id)
                ?? throw new InvalidOperationException("The selected mode does not support 10-bit YUV scanning.");

        if (hasStatus)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (input.SignalLocked == true)
                {
                    var detected = input.DetectedMode;
                    if (modes.FirstOrDefault(candidate => candidate.Id == detected) is { } mode)
                        return mode;
                }
                if (stop.WaitHandle.WaitOne(100))
                    stop.ThrowIfCancellationRequested();
            }
        }

        return modes.FirstOrDefault(candidate => candidate.Id == Ntsc)
            ?? throw new InvalidOperationException("No scan mode was detected. Select a fixed video mode before scanning.");
    }

    private static VancScanResult ScanMappedVbi(IVancScanInput input, IInputConfiguration configuration,
        VideoMode mode, IProgress<VancScanProgress> progress, CancellationToken stop)
    {
        using var mapping = new VancMappingScope(configuration);
        progress.Report(new(0, LastNtscScanLine));
        mapping.Apply([0, 0, 0]);
        var originalRows = new List<byte[]>[] { [], [], [] };
        CaptureScanFrames(input, mode, frame =>
        {
            ReadMappedRows(frame, (row, luma) => originalRows[row].Add(luma.ToArray()));
        }, frames: 6, stop);

        var found = new List<VancScanLine>();
        for (var first = 1; first <= LastNtscScanLine; first += VancMappingCount)
        {
            stop.ThrowIfCancellationRequested();
            mapping.Apply([first, first + 1, first + 2]);
            var evidence = new VbiLineEvidence[] { new(), new(), new() };
            CaptureScanFrames(input, mode, frame =>
            {
                ReadMappedRows(frame, (row, luma) => evidence[row].Observe(first + row, luma, originalRows[row]));
            }, frames: 6, stop);
            for (var row = 0; row < VancMappingCount; row++)
            {
                if (evidence[row].Kind is { } kind)
                    found.Add(new(first + row, kind));
            }

            progress.Report(new(first + VancMappingCount - 1, LastNtscScanLine));
        }

        return new(mode, VancScanMethod.Mapping, found, Readable: true);
    }

    private static unsafe void ReadMappedRows(IVancScanFrame frame, VancRow inspect)
    {
        frame.BeginRead();
        try
        {
            var (pixels, length) = frame.GetBuffer();
            var stride = frame.GetRowBytes();
            const int width = 720;
            var rowLength = (width + 5) / 6 * 16;
            if (pixels == 0 || stride < rowLength || length < (ulong)stride * VancMappingCount)
                throw new InvalidOperationException("The mapped video frame buffer is incomplete.");

            Span<byte> luma = stackalloc byte[width];
            for (var row = 0; row < VancMappingCount; row++)
            {
                var bytes = new ReadOnlySpan<byte>((byte*)pixels + row * stride, rowLength);
                ReadVbiLuma(bytes, CapturePixelFormat.V210, luma);
                inspect(row, luma);
            }
        }
        finally
        {
            frame.EndRead();
        }
    }

    private static void ReadVbiLuma(ReadOnlySpan<byte> bytes, CapturePixelFormat format, Span<byte> luma)
    {
        var words = MemoryMarshal.Cast<byte, uint>(bytes);
        for (var x = 0; x < luma.Length; x++)
        {
            PreviewFeed.ReadYuv(bytes, words, x, format, out var y, out _, out _);
            luma[x] = (byte)(y >> 2);
        }
    }

    private static void CaptureScanFrames(IVancScanInput input, VideoMode mode, Action<IVancScanFrame> inspect,
        int frames, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var collector = new VancFrameCollector(mode, inspect, frames);
        Check(input.SetScanCallback(collector), "Set VANC scan callback");
        try
        {
            Check(input.EnableVideoInput(mode.Id, (uint)CapturePixelFormat.V210, 0), "Enable 10-bit VANC scan input");
            try
            {
                Check(input.StartStreams(), "Start VANC scan");
                try
                {
                    collector.Completed.WaitAsync(ScanFrameTimeout, stop).GetAwaiter().GetResult();
                }
                catch (TimeoutException ex)
                {
                    throw new InvalidOperationException("No usable frames arrived during the scan. Check input lock and video mode.", ex);
                }
                finally
                {
                    Check(input.StopStreams(), "Stop VANC scan stream");
                }
            }
            finally
            {
                Check(input.DisableVideoInput(), "Disable VANC scan input");
            }
        }
        finally
        {
            Check(input.SetScanCallback(null), "Clear VANC scan callback");
        }
    }

    private sealed class DirectVancScan(bool ntsc, bool readPackets)
    {
        private readonly SortedSet<int> packetLines = [];
        private readonly SortedDictionary<int, VbiLineEvidence> rawLines = [];
        public bool Readable { get; private set; }

        public void Observe(IVancScanFrame frame)
        {
            if (readPackets)
                Readable |= frame.ReadPacketLines(line => packetLines.Add((int)line));
            if (ntsc)
                Readable |= frame.ReadRawRows((line, luma) =>
                {
                    if (!rawLines.TryGetValue(line, out var evidence)) rawLines.Add(line, evidence = new());
                    evidence.Observe(line, luma);
                });
        }

        public VancScanLine[] GetLines()
        {
            var results = new SortedDictionary<int, VancLineKind>();
            foreach (var (line, evidence) in rawLines)
            {
                if (evidence.Kind is { } kind)
                    results[line] = kind;
            }
            foreach (var line in packetLines)
                results[line] = VancLineKind.AncPacket;
            return [.. results.Select(pair => new VancScanLine(pair.Key, pair.Value))];
        }
    }

    internal static unsafe bool ReadNtscRows(CapturePixelFormat format, Func<uint, IntPtr> getLine, VancRow inspect)
    {
        if (format is not (CapturePixelFormat.V210 or CapturePixelFormat.Uyvy)) return false;
        const int width = 720;
        int length = format == CapturePixelFormat.V210 ? (width + 5) / 6 * 16 : width * 2;
        Span<byte> luma = stackalloc byte[width];
        bool readable = false;
        for (int line = 1; line <= LastNtscScanLine; line++)
        {
            var pixels = getLine((uint)line);
            if (pixels == IntPtr.Zero) continue;
            readable = true;
            ReadVbiLuma(new ReadOnlySpan<byte>((void*)pixels, length), format, luma);
            inspect(line, luma);
        }
        return readable;
    }
}
