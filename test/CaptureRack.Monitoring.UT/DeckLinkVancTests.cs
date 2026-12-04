using CaptureRack.DeckLink;
using CaptureRack.DeckLink.Capture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkVancTests
{
    private static readonly VideoMode Hd = new(2, "HD", 1920, 1080, 1, 25, 0);
    private static readonly VideoMode Ntsc = new(0x6e747363, "NTSC", 720, 486, 1001, 30000, 0);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DetectsLockedModeAndDistinguishesEmptyFromUnreadable(bool readable, bool packets)
    {
        var frame = new Frame(Hd) { Readable = readable, Packets = packets };
        var input = new Input(frame);
        var result = Scan(input, null);
        Assert.Equal(Hd, result.Mode);
        Assert.Equal(readable, result.Readable);
        Assert.Equal(VancScanMethod.Direct, result.Method);
        Assert.Equal<int>(packets ? [12, 21] : [], result.Lines.Select(l => l.Line));
        Assert.All(result.Lines, l => Assert.Equal(VancLineKind.AncPacket, l.Kind));
        Assert.Equal(12, frame.PacketReads);
        Assert.Equal(0, frame.RawReads);
        Assert.Equal(["callback", "enable", "start", "stop", "disable", "clear"], input.Calls);
    }

    [Fact]
    public void AnalogWithoutStatusFallsBackToNtscAndSkipsPacketIterator()
    {
        var frame = new Frame(Ntsc) { Readable = true };
        var result = Scan(new Input(frame), null, video: 8, hasStatus: false);
        Assert.Equal(Ntsc, result.Mode);
        Assert.True(result.Readable);
        Assert.Empty(result.Lines);
        Assert.Equal(12, frame.RawReads);
        Assert.Equal(0, frame.PacketReads);
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(99, 1)]
    public void RejectsUnsupportedSelectionsBeforeOpeningSdkStream(uint mode, uint video)
    {
        var input = new Input(new Frame(Hd));
        Assert.Throws<InvalidOperationException>(() => Scan(input, mode, video));
        Assert.Empty(input.Calls);
    }

    [Fact]
    public void CollectorSettlesOnlyOnLockedMatchingFramesAndIgnoresLateCallbacks()
    {
        var good = new Frame(Hd);
        var counter = 0;
        var collector = new VancFrameCollector(Hd, frame => { Assert.Same(good, frame); counter++; }, 2);
        for (var i = 0; i < 4; i++)
        {
            collector.Observe(new Frame(Hd) { Flags = 1u << 31 });
            collector.Observe(new Frame(Ntsc));
            collector.Observe(new Frame(Hd) { Format = CapturePixelFormat.Uyvy });
        }
        collector.Observe(good);
        collector.Observe(good);
        Assert.Equal(0, counter);
        collector.Observe(good);
        Assert.False(collector.Completed.IsCompleted);
        collector.Observe(good);
        collector.Observe(good);
        Assert.True(collector.Completed.IsCompletedSuccessfully);
        Assert.Equal(2, counter);
    }

    [Fact]
    public void FailedReadDetachesCallbackAndReleasesInput()
    {
        var frame = new Frame(Hd) { Error = new IOException("SDK read failed") };
        var input = new Input(frame);
        Assert.Same(frame.Error, Assert.Throws<IOException>(() => Scan(input, Hd.Id)));
        Assert.Equal(["callback", "enable", "start", "stop", "disable", "clear"], input.Calls);
    }

    [Fact]
    public void CancelDuringCaptureReleasesInput()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var input = new Input(new Frame(Hd)) { OnStart = stop.Cancel };
        Assert.ThrowsAny<OperationCanceledException>(() => Scan(input, Hd.Id, stop: stop.Token));
        Assert.Equal(["callback", "enable", "start", "stop", "disable", "clear"], input.Calls);
    }

    [Fact]
    public void MissingFramesTimeOutAndDetach()
    {
        var input = new Input(new Frame(Hd) { Flags = 1u << 31 });
        var error = Assert.Throws<InvalidOperationException>(() => Scan(input, Hd.Id));
        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.Equal(["callback", "enable", "start", "stop", "disable", "clear"], input.Calls);
    }

    private static VancScanResult Scan(Input input, uint? mode, uint video = 1, bool hasStatus = true, CancellationToken? stop = null) =>
        DeckLinkCapture.ScanVancInput(input, input, video, [Hd, Ntsc], mode, hasStatus, new Progress<VancScanProgress>(),
            stop ?? TestContext.Current.CancellationToken);

    private sealed class Input(Frame frame) : IVancScanInput, IInputConfiguration
    {
        private VancFrameCollector? collector;
        public List<string> Calls { get; } = [];
        public Action? OnStart { get; init; }
        public uint DetectedMode => Hd.Id;
        public bool? SignalLocked => true;
        public int SetScanCallback(VancFrameCollector? next)
        {
            Calls.Add(next == null ? "clear" : "callback");
            collector = next;
            return 0;
        }
        public int EnableVideoInput(uint mode, uint format, uint flags)
        {
            Assert.Equal((uint)CapturePixelFormat.V210, format);
            Calls.Add("enable");
            return 0;
        }
        public int StartStreams()
        {
            Calls.Add("start");
            if (OnStart != null) OnStart();
            else for (int i = 0; i < 16; i++) collector!.Observe(frame);
            return 0;
        }
        public int StopStreams() { Calls.Add("stop"); return 0; }
        public int DisableVideoInput() { Calls.Add("disable"); return 0; }
        public int GetInt(uint id, out long value) { value = 0; return -1; }
        public int SetInt(uint id, long value) => throw new NotSupportedException();
        public int GetFloat(uint id, out double value) => throw new NotSupportedException();
        public int SetFloat(uint id, double value) => throw new NotSupportedException();
        public int GetFlag(uint id, out int value) => throw new NotSupportedException();
        public int SetFlag(uint id, int value) => throw new NotSupportedException();
        public int EnableAudioInput(uint rate, uint depth, uint channels) => throw new NotSupportedException();
        public int DisableAudioInput() => throw new NotSupportedException();
        public int SetCallback(CaptureCallback? callback) => throw new NotSupportedException();
    }

    private sealed class Frame(VideoMode mode) : IVancScanFrame
    {
        public bool Readable { get; init; }
        public bool Packets { get; init; }
        public IOException? Error { get; init; }
        public uint Flags { get; init; }
        public CapturePixelFormat Format { get; init; } = CapturePixelFormat.V210;
        public int PacketReads { get; private set; }
        public int RawReads { get; private set; }
        public bool ReadPacketLines(Action<uint> add)
        {
            PacketReads++;
            if (Error != null) throw Error;
            if (Packets) { add(21); add(12); add(21); }
            return Readable;
        }
        public bool ReadRawRows(VancRow inspect) { RawReads++; return Readable; }
        public uint GetFlags() => Flags;
        public uint GetPixelFormat() => (uint)Format;
        public int GetWidth() => mode.Width;
        public int GetHeight() => mode.Height;
        public int GetRowBytes() => throw new NotSupportedException();
        public int GetStreamTime(out long time, out long duration, long scale) => throw new NotSupportedException();
        public void BeginRead() => throw new NotSupportedException();
        public (IntPtr Bytes, ulong Length) GetBuffer() => throw new NotSupportedException();
        public void EndRead() => throw new NotSupportedException();
    }
}
