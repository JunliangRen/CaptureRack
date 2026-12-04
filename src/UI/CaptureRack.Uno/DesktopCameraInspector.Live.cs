using System.Buffers;
using System.Threading.Channels;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Studio;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector : IStudioCameraInput
{
    private readonly object writerGate = new();
    private CameraPacketRecording? writer;
    private Task? finalization;
    private CaptureOperation? capture;
    private volatile CameraStreamFormat? actual;
    private long received, decoded, unreadable, skipped;
    private long? rejected;
    private Func<string> directory = () => "";
    private Func<string> label = () => "";
    private Func<RecordingEncoding> encoding = () => new();

    public event EventHandler? StateChanged;
    public bool IsCapturing => capture != null;
    public bool IsStopping => capture?.IsStopping == true;
    public bool CanStart => !disposed && operation == null && capture == null && HasPreview;
    public bool HasInput => IsCapturing && ReceivedUnits > 0;
    public bool HasPreview => OperatingSystem.IsLinux() && Tag(actual?.FourCc ?? selected?.PixelCode) != null;
    public bool CanRecord => HasInput && !IsStopping && SupportsRecording && !IsFinalizing;
    public bool SupportsRecording => actual is { Interval: not null, Planes.Count: 1 } fmt &&
        (Tag(fmt.FourCc) == "MJPG" || (Tag(fmt.FourCc) is "YUY2" or "UYVY" && fmt.Planes[0].BytesPerLine == ((fmt.Size.Width + 1) / 2) * 4));
    public bool IsRecording => writer != null;
    public bool IsFinalizing => finalization != null && !IsRecording;
    public long ReceivedUnits => Interlocked.Read(ref received);
    public long DecodedFrames => Interlocked.Read(ref decoded);
    public bool HasDeinterlace => actual?.Field is 8 or 9;
    public bool HasAudio => false;
    public CaptureAudioInfo? AudioInfo => null;
    public int RecordingAudioRate => 0;
    public int RecordingAudioChannels => 0;
    public string? PreviewHint => null;
    public string? PreviewFailure { get; private set; }
    public string? SavedPath { get; private set; }
    public string? RecordingReportPath { get; private set; }
    public string? RecordingDetail { get; private set; }
    public void SetAudioMonitor(bool enabled, double volume) { }
    public void SetAudioMonitorRoute(AudioMonitorRoute route) { }
    public StereoLevels? ReadAudioLevels() => null;
    public void Bind(Func<string, string> translate) => Localize();
    public void NotifyOutputFolderChanged() { }
    public double? EstimateSoftwareRate(RecordingEncoding profile)
    {
        var format = actual;
        var size = format?.Size ?? selected?.Size;
        return RecordingEncodingRules.EstimateSoftwareBytesPerSecond(profile.Output, profile.VideoKbps, 0, 0,
            profile.AudioCodec, (int?)size?.Width, (int?)size?.Height,
            (format?.Interval ?? selected?.Interval)?.FramesPerSecond);
    }
    public void SetRecordingTarget(Func<string> directory, Func<string> label, Func<RecordingEncoding> encoding,
        Func<RecordingEncoding> output) => (this.directory, this.label, this.encoding) = (directory, label, encoding);
    private static string? Tag(uint? code) => code switch
    {
        0x56595559 => "YUY2", 0x59565955 => "UYVY", 0x47504a4d => "MJPG", _ => null
    };

    public IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(long previewSkippedFrames, Func<string, string> localize, IFormatProvider formatProvider) =>
        CameraTelemetry.BuildLiveTelemetry(ReceivedUnits, DecodedFrames, Interlocked.Read(ref unreadable),
            previewSkippedFrames + Interlocked.Read(ref skipped), localize, formatProvider, writer?.RejectedPackets ?? rejected);

    public async Task StartAsync(PreviewFeed feed)
    {
        if (!OperatingSystem.IsLinux() || !CanStart || selected is not { } mode || Card.DevicePicker.SelectedItem is not CameraInspectorDevice node) return;
        using var run = capture = new CaptureOperation();
        Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = false;
        Card.EnableFormats(false);
        received = decoded = unreadable = skipped = 0;
        PreviewFailure = RecordingDetail = SavedPath = RecordingReportPath = null;
        rejected = null;
        var channel = Channel.CreateBounded<Packet>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true
        }, dropped => { ArrayPool<byte>.Shared.Return(dropped.Bytes); Interlocked.Increment(ref skipped); });
        var decoder = Task.Run(async () =>
        {
            await foreach (var packet in channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (!run.Token.IsCancellationRequested)
                    {
                        Decode(feed, packet);
                        Interlocked.Increment(ref decoded);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException)
                { Interlocked.Increment(ref unreadable); }
                catch
                {
                    run.RequestStop();
                    throw;
                }
                finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
            }
        });
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
                V4l2Stream.Run(node.Id, mode.ToV4l2Mode(), fmt =>
                {
                    if (Tag(fmt.FourCc) == null || fmt.Planes.Count != 1 || fmt.Size.Width > 8192 || fmt.Size.Height > 8192 ||
                        fmt.Field is 2 or 3 or 5 or 6 or 7)
                        throw new NotSupportedException("Unsupported negotiated V4L2 picture layout.");
                    actual = fmt;
                    Card.DispatcherQueue.TryEnqueue(() => { if (capture == run) StateChanged?.Invoke(this, EventArgs.Empty); });
                }, (sample, lengths, sequence, flags, field) =>
                {
                    var fmt = actual!;
                    Interlocked.Increment(ref received);
                    bool corrupt = (flags & 0x40) != 0 || sample.Bytes.IsEmpty;
                    lock (writerGate)
                    {
                        if (writer is { } target)
                        {
                            if (corrupt || (Tag(fmt.FourCc) != "MJPG" && sample.Bytes.Length != (long)fmt.Planes[0].BytesPerLine * fmt.Size.Height))
                                target.Complete(new InvalidDataException("Incomplete camera frame during recording."));
                            else target.Accept(true, sample);
                        }
                    }
                    if (corrupt) { Interlocked.Increment(ref unreadable); return; }
                    var bytes = ArrayPool<byte>.Shared.Rent(sample.Bytes.Length);
                    sample.Bytes.CopyTo(bytes);
                    if (!channel.Writer.TryWrite(new(bytes, sample.Bytes.Length, fmt, field))) ArrayPool<byte>.Shared.Return(bytes);
                }, run.Token);
            });
        }
        catch (OperationCanceledException) when (run.IsStopping) { }
        catch (Exception ex) { PreviewFailure = ex.Message; }
        finally
        {
            Detach(PreviewFailure == null ? null : new IOException(PreviewFailure));
            channel.Writer.TryComplete();
            try { await decoder; }
            catch (Exception ex) { PreviewFailure ??= ex.Message; }
            finally
            {
                while (channel.Reader.TryRead(out var pending)) ArrayPool<byte>.Shared.Return(pending.Bytes);
                if (finalization != null) await finalization;
                capture = null;
                actual = null;
                Card.RefreshButton.IsEnabled = Card.DevicePicker.IsEnabled = true;
                Card.EnableFormats(true);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private sealed record Packet(byte[] Bytes, int Length, CameraStreamFormat Format, uint Field);
    private static void Decode(PreviewFeed feed, Packet packet)
    {
        var fmt = packet.Format;
        int width = checked((int)fmt.Size.Width), height = checked((int)fmt.Size.Height);
        var (w, h) = CameraPreviewPixels.DisplaySize(width, height);
        var tag = Tag(fmt.FourCc)!;
        bool? top = packet.Field switch { 8 => true, 9 => false, _ => null };
        if (top.HasValue && h > 1) h &= ~1;
        if (tag == "MJPG")
        {
            var jpeg = CameraJpegDecoder.Decode(packet.Bytes, packet.Length, w, h);
            feed.SubmitDecodedFrame(jpeg, w, h, top, fmt.Interval?.FramesPerSecond ?? 0, width, height, 0, tag, Scan(packet.Field));
            return;
        }
        var pixels = ArrayPool<byte>.Shared.Rent(w * h * 4);
        try
        {
            if (!CameraPreviewPixels.TryConvert(width, height, null, false, top.HasValue, tag,
                packet.Bytes.AsSpan(0, packet.Length), pixels, w, h, checked((int)fmt.Planes[0].BytesPerLine)))
                throw new InvalidDataException("Incomplete V4L2 preview frame.");
            feed.SubmitDecodedFrame(pixels, w, h, top, fmt.Interval?.FramesPerSecond ?? 0, width, height, 0, tag, Scan(packet.Field));
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    private static PreviewScanMode Scan(uint field) => field switch
    {
        1 => PreviewScanMode.Progressive, 8 => PreviewScanMode.TopFirst, 9 => PreviewScanMode.BottomFirst, _ => PreviewScanMode.Unknown
    };

    public Task ToggleRecordingAsync()
    {
        if (writer != null) { Detach(null); return finalization ?? Task.CompletedTask; }
        if (!CanRecord || actual is not { Interval: { } rate } fmt || Card.DevicePicker.SelectedItem is not CameraInspectorDevice node)
            return Task.CompletedTask;
        try
        {
            string folder = directory();
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, RecordingPaths.BuildPrefix(label(), DateTime.Now) + "_V4L2_" + Tag(fmt.FourCc) + ".mkv");
            var profile = encoding();
            var target = CameraPacketRecording.StartPackedVideo(path, "V4L2", node.Name, Tag(fmt.FourCc)!,
                checked((int)fmt.Size.Width), checked((int)fmt.Size.Height),
                (long)Math.Round(TimeSpan.TicksPerSecond * ((double)rate.Numerator / rate.Denominator)),
                fmt.Field switch { 1 => 0u, 8 => 1u, 9 => 6u, _ => null }, profile, QcReports.FindTools());
            lock (writerGate) writer = target;
            SavedPath = RecordingReportPath = RecordingDetail = null;
            rejected = null;
            finalization = ObserveWriterAsync(target, profile);
        }
        catch (Exception ex) { RecordingDetail = ex.Message; }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private async Task ObserveWriterAsync(CameraPacketRecording target, RecordingEncoding profile)
    {
        await Task.Yield();
        try
        {
            SavedPath = await target.Completion;
            var report = profile.IsSoftware ? SavedPath + ".encoding.json" : NativeCaptureReport.PathFor(SavedPath);
            RecordingReportPath = File.Exists(report) ? report : null;
            RecordingDetail = target.ReportError ?? SavedPath;
        }
        catch (Exception ex) { RecordingDetail = ex.Message; }
        finally
        {
            lock (writerGate) writer = null;
            rejected = target.RejectedPackets;
            finalization = null;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Detach(Exception? failure)
    {
        lock (writerGate)
        {
            writer?.Complete(failure);
            writer = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopPreview() => capture?.RequestStop();
    public Task StopForCloseAsync() => capture?.StopAsync() ?? finalization ?? Task.CompletedTask;
}
