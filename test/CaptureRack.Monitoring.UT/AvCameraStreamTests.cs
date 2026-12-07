using CaptureRack.Camera;
using CaptureRack.Camera.MacOS;
using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class AvCameraStreamTests
{
    private static CameraInspectorMode Mode(uint code = 0x32767579, uint width = 2, uint height = 2) =>
        new(0, 1, code, "", new CameraSize(width, height), new FrameInterval(1, 25));

    [Fact]
    public void OpaqueInspectionDeliversOnlyMetadataAndNeverOpensLiveCapture()
    {
        var mode = Mode(0x5a5a5a5a);
        int deliveries = 0;
        var receiver = new AvCameraStream.Receiver(mode, f => Assert.True(f.UnknownLayout), (packet, scan, corrupt, size) =>
        {
            Assert.True(packet.Bytes.IsEmpty);
            Assert.Equal(13, size);
            Assert.Equal(CameraScan.TopFirst, scan);
            Assert.Equal(TimeSpan.FromTicks(4), packet.EndTime);
            Assert.False(corrupt);
            ++deliveries;
        }, () => { }, inspectPackets: true);
        Assert.Throws<InvalidDataException>(() => receiver.Deliver([], CameraScan.TopFirst, 1, 4));
        Assert.Throws<InvalidDataException>(() => receiver.Deliver([1], CameraScan.TopFirst, 1, 4, 13));
        receiver.Deliver([], CameraScan.TopFirst, 1, 4, 13);
        Assert.Equal(1, deliveries);
        Assert.Throws<NotSupportedException>(() => new AvCameraStream.Receiver(mode, _ => { }, (_, _, _, _) => { }, () => { }));
    }

    [Theory]
    [InlineData(0x4c303038u, "gray", 4, true)]
    [InlineData(0x4c303136u, "gray16le", 8, true)]
    [InlineData(0x62313667u, "gray16be", 8, true)]
    [InlineData(0x76323130u, "v210", 256, true)]
    [InlineData(0x32767579u, "UYVY", 8, true)]
    [InlineData(0x79757673u, "YUY2", 8, true)]
    [InlineData(0x34323076u, "NV12", 6, true)]
    [InlineData(0x34323066u, "420f", 6, true)]
    [InlineData(0x79343230u, "I420", 6, true)]
    [InlineData(0x66343230u, "f420", 6, true)]
    [InlineData(0x6a706567u, "MJPG", 17, true)]
    [InlineData(0x646d6231u, "MJPG", 17, true)]
    [InlineData(0x61766331u, "H264", 7, false)]
    [InlineData(0x68766331u, "HEVC", 13, false)]
    [InlineData(0x6d703276u, "MPEG2", 23, true)]
    public void NegotiatesOnceBeforeDeliveryAndPreservesEveryByte(uint code, string tag, int count, bool recordable)
    {
        byte[] bytes = [.. Enumerable.Range(0, count).Select(i => (byte)i)];
        var events = new List<string>();
        var receiver = new AvCameraStream.Receiver(Mode(code), format =>
        {
            Assert.Equal(tag, format.Encoding);
            Assert.Equal(recordable, format.CanRecord);
            Assert.False((format with { Interval = null }).CanRecord);
            Assert.Equal(CameraScan.BottomFirst, format.Scan);
            events.Add("format");
        }, (sample, scan, corrupt, _) =>
        {
            Assert.Equal(bytes, sample.Bytes.ToArray());
            Assert.Equal(CameraScan.BottomFirst, scan);
            Assert.False(corrupt);
            events.Add("frame");
        }, () => throw new InvalidOperationException(), inspectPackets: !recordable);
        receiver.Deliver(bytes, CameraScan.BottomFirst, 1000, 400000);
        receiver.Deliver(bytes, CameraScan.BottomFirst, 401000, 400000);
        Assert.Equal(["format", "frame", "frame"], events);
    }

    [Fact]
    public void CountsEveryDropEvenAtStopAndMarksOnlyTheNextDeliveredSample()
    {
        var packets = new List<(long?, long?, bool)>();
        int drops = 0;
        var receiver = new AvCameraStream.Receiver(Mode(), _ => { }, (sample, _, _, _) =>
            packets.Add((sample.StartTime?.Ticks, sample.EndTime?.Ticks, sample.Discontinuity)), () => drops++);
        void Send(long pts, long duration) => receiver.Deliver(new byte[8], CameraScan.Unknown, pts, duration);
        Send(long.MinValue, 0);
        receiver.Drop();
        receiver.Drop();
        Send(5000, 100);
        Send(5200, long.MinValue);
        Send(5100, 100);
        Send(5300, 100);
        receiver.Drop();
        Assert.Equal(3, drops);
        Assert.Equal([(null, null, false), (0L, 100L, true), (200L, null, false),
            (100L, 200L, true), (300L, 400L, false)], packets);
    }

    [Theory]
    [InlineData(0x6d703276u, false)]
    [InlineData(0x61766331u, false)]
    [InlineData(0x68766331u, false)]
    [InlineData(0x6a706567u, true)]
    [InlineData(0x32767579u, true)]
    public void PresentationReorderingAndDriverDropAreIndependent(uint code, bool unexpectedRegression)
    {
        var packets = new List<(long?, bool)>();
        var receiver = new AvCameraStream.Receiver(Mode(code), _ => { }, (sample, _, _, _) =>
            packets.Add((sample.StartTime?.Ticks, sample.Discontinuity)), () => { }, inspectPackets: true);
        void Send(long pts) => receiver.Deliver(new byte[8], CameraScan.Progressive, pts, 400000);
        Send(0);
        Send(1200000);
        Send(400000);
        receiver.Drop();
        Send(800000);
        Send(1600000);
        Assert.Equal([(0L, false), (1200000L, false), (400000L, unexpectedRegression),
            (800000L, true), (1600000L, false)], packets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AudioAndVideoKeepTheirRelativeTimestampRegardlessOfDeliveryOrder(bool audioFirst)
    {
        long? startVideo = null, startAudio = null, endAudio = null;
        var receiver = new AvCameraStream.Receiver(Mode(), _ => { }, (s, _, _, _) => startVideo = s.StartTime?.Ticks,
            () => { }, s => (startAudio, endAudio) = (s.StartTime?.Ticks, s.EndTime?.Ticks));
        const long pts = 83_000_000_000;
        if (audioFirst) receiver.DeliverPcm([1, 2], pts + 100000, 400000);
        receiver.Deliver(new byte[8], CameraScan.Progressive, pts, 400000);
        if (!audioFirst) receiver.DeliverPcm([1, 2], pts + 100000, 400000);
        Assert.Equal(100000L, startAudio - startVideo);
        Assert.Equal(400000L, endAudio - startAudio);
        Assert.Equal(0L, audioFirst ? startAudio : startVideo);
    }

    [Fact]
    public void RejectsTruncatedPicturesAndChangesInFieldOrderBeforeDelivery()
    {
        int negotiations = 0, deliveries = 0;
        var receiver = new AvCameraStream.Receiver(Mode(), _ => negotiations++, (_, _, _, _) => deliveries++, () => { });
        Assert.Throws<InvalidDataException>(() => receiver.Deliver(new byte[7], CameraScan.TopFirst, 0, 1));
        Assert.Equal(0, negotiations);
        receiver.Deliver(new byte[8], CameraScan.TopFirst, 0, 1);
        Assert.Throws<InvalidDataException>(() => receiver.Deliver(new byte[8], CameraScan.BottomFirst, 1, 1));
        Assert.Equal(1, deliveries);
    }

    [Theory]
    [InlineData(0u, 2u, 2u)]
    [InlineData(0x34323066u, 3u, 2u)]
    [InlineData(0x34323076u, 2u, 3u)]
    [InlineData(0x76323130u, 3u, 2u)]
    [InlineData(0x32767579u, 0u, 2u)]
    [InlineData(0x32767579u, 8193u, 2u)]
    [InlineData(0x61766331u, 2u, 2u)]
    [InlineData(0x68766331u, 2u, 2u)]
    public void RejectsInvalidLayoutBeforeOpeningCamera(uint code, uint width, uint height) =>
        Assert.Throws<NotSupportedException>(() => new AvCameraStream.Receiver(
            Mode(code, width, height), _ => { }, (_, _, _, _) => { }, () => { }));

    [Theory]
    [InlineData("420f", 16, 235)]
    [InlineData("NV12", 0, 255)]
    public void UsesNegotiatedLumaRangeAndIgnoresPlanePadding(string encoding, int black, int white)
    {
        byte[] planes = [0, 16, 99, 99, 235, 255, 99, 99, 128, 128, 99, 99];
        var pixels = new byte[16];
        Assert.True(CameraPreviewPixels.TryConvert(2, 2, null, false, false, encoding, planes, pixels, 2, 2, 4));
        Assert.Equal(new byte[] { 0, 0, 0, 255, (byte)black, (byte)black, (byte)black, 255,
            (byte)white, (byte)white, (byte)white, 255, 255, 255, 255, 255 }, pixels);
    }
}
