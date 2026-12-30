using CaptureRack.Core;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraStreamRecordingTests
{
    private static readonly System.Text.Json.JsonSerializerOptions ReportOptions = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData("AVFoundation", true)]
    [InlineData("V4L2", false)]
    public async Task Mpeg2ClipWaitsForSequenceHeaderBeforeWritingVideoOrPcm(string backend, bool withHeader)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "clip.mkv");
            var writer = CameraPacketRecording.StartPackedVideo(path, backend, "fixture", "MPEG2", 720, 480,
                400000, 0, new(), default, new("PCM", 16, 48000, 2, null));
            byte[] pcm = [1, 2, 3, 4];
            writer.Accept(true, new([0, 0, 1, 0, 0, 8], false, TimeSpan.Zero));
            writer.Accept(false, new(pcm, false, TimeSpan.Zero));
            if (withHeader)
            {
                writer.Accept(true, new([0, 0, 1, 0xb3, 1, 2], false, TimeSpan.FromMilliseconds(40)));
                writer.Accept(false, new(pcm, false, TimeSpan.FromMilliseconds(40)));
            }
            writer.Complete();
            string media;
            if (withHeader) media = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), token);
            else
            {
                await Assert.ThrowsAsync<IOException>(() => writer.Completion);
                Assert.False(File.Exists(path));
                media = writer.PartialPath;
            }
            var json = await File.ReadAllTextAsync(NativeCaptureReport.PathFor(media), token);
            var report = System.Text.Json.JsonSerializer.Deserialize<NativeCaptureReport>(json, ReportOptions)!;
            Assert.Equal(backend, report.CaptureBackend);
            Assert.Equal("MPEG2", report.Video.Encoding);
            Assert.Equal(withHeader ? 2 : 1, report.VideoCounts.ReceivedPackets);
            Assert.Equal(withHeader ? 1 : 0, report.VideoCounts.WrittenPackets);
            Assert.Equal(withHeader ? 1 : 0, report.AudioCounts!.WrittenPackets);
            Assert.Equal(0, report.WriterRejectedPackets);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("YUY2")]
    [InlineData("UYVY")]
    public void ExplicitPitchPreservesBothRowsWithoutRequiringPaddingAfterLastPixel(string tag)
    {
        byte[] tight = tag == "YUY2" ? [16, 128, 16, 128, 235, 128, 235, 128] :
            [128, 16, 128, 16, 128, 235, 128, 235];
        byte[] padded = [.. tight[..4], 31, 32, 33, 34, .. tight[4..]];
        var output = new byte[16];
        Assert.True(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, padded, output, 2, 2, 8));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255 }, output);
        var native = new byte[16];
        Assert.True(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, tight, native, 2, 2));
        Assert.Equal(output, native);
        Assert.False(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, padded.AsSpan(0, 11), output, 2, 2, 8));
        Assert.False(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, padded, output, 2, 2, 3));
        Assert.False(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, padded, output, 2, 2, int.MaxValue));
    }

    [Theory]
    [InlineData("YUY2", 0u)]
    [InlineData("UYVY", 1u)]
    [InlineData("MJPG", 6u)]
    public async Task EachClipReportsOnlyItsOwnPacketsAndChosenTrack(string encoding, uint order)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            for (int clip = 1; clip <= 2; clip++)
            {
                var attempts = new List<NativeContainerAttempt>();
                var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, clip + ".mkv"),
                    "V4L2", "fixture", encoding, 2, 2, 400000, order, new RecordingEncoding(), default, null, null, attempts.Add);
                byte[] bytes = [16, 128, 16, 128, 16, 128, 16, 128];
                for (int i = 0; i < 2 * clip; i++)
                    writer.Accept(true, new CaptureSample(bytes, i == 1, TimeSpan.FromMilliseconds(2000 + i * 40))
                    { FrameSequence = (uint)(clip * 100 + i + (clip == 1 && i > 0 ? 3 : 0)) });
                writer.Complete();
                var path = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                var json = await File.ReadAllTextAsync(NativeCaptureReport.PathFor(path), TestContext.Current.CancellationToken);
                var report = System.Text.Json.JsonSerializer.Deserialize<NativeCaptureReport>(json, ReportOptions);
                Assert.NotNull(report);
                Assert.Equal(report.ContainerAttempts, attempts);
                Assert.Equal([NativeContainerStatus.ToolsUnavailable, NativeContainerStatus.Selected], attempts.Select(a => a.Status));
                Assert.All(attempts, a => Assert.Equal("MKV", a.Container));
                Assert.Equal(new VideoSequenceStats(2 * clip, 2 * clip - 1, clip == 1 ? 3 : 0, 0, 0), report.InputVideoSequence);
                Assert.Null(report.DriverDroppedVideoFrames);
                Assert.Equal(encoding, report.Video.Encoding);
                Assert.Null(report.Audio);
                Assert.Equal(2 * clip, report.VideoCounts.WrittenPackets);
                Assert.Equal(16 * clip, report.VideoCounts.WrittenBytes);
                Assert.Equal(1, report.VideoCounts.Discontinuities);
                Assert.Equal(0, report.WriterRejectedPackets);
                Assert.Equal(400000, report.Video.FrameInterval100ns);
                Assert.Equal(order switch { 0 => "progressive", 1 => "top-first", _ => "bottom-first" }, report.Video.FieldOrder);
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task LastIncompleteFrameRetainsItsInputGapWithoutIncreasingWrittenOrQueueRejectedCounts()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, "short.mkv"), "V4L2",
                "fixture", "YUY2", 2, 2, 400000, 0, new RecordingEncoding(), default);
            writer.Accept(true, new CaptureSample(new byte[8], false) { FrameSequence = 125 });
            writer.RejectIncompleteVideo(128);
            writer.RejectIncompleteVideo(150);
            await Assert.ThrowsAsync<InvalidDataException>(() => writer.Completion);
            var json = await File.ReadAllTextAsync(NativeCaptureReport.PathFor(writer.PartialPath), TestContext.Current.CancellationToken);
            var report = System.Text.Json.JsonSerializer.Deserialize<NativeCaptureReport>(json, ReportOptions)!;
            Assert.Equal(new VideoSequenceStats(2, 1, 2, 0, 0), report.InputVideoSequence);
            Assert.Equal(1, report.VideoCounts.WrittenPackets);
            Assert.Equal(0, report.WriterRejectedPackets);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("AAC", 16, 48000, 2)]
    [InlineData("PCM", null, 48000, 2)]
    [InlineData("PCM", 16, 0, 2)]
    [InlineData("PCM", 16, 48000, null)]
    [InlineData("PCM", 20, 48000, 2)]
    public void UnsupportedAudioFailsBeforeCreatingMedia(string codec, int? bits, int rate, int? channels)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var audio = new CaptureAudioInfo(codec, bits, rate, channels, null);
            Assert.Throws<NotSupportedException>(() => CameraPacketRecording.StartPackedVideo(
                Path.Combine(folder.FullName, "clip.mkv"), "camera", "fixture", "UYVY", 2, 2, 400000, 0,
                new(), default, audio));
            Assert.Empty(folder.EnumerateFileSystemInfos());
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedAudioFailureRetainsTheClipPrefixAndReportsItsCause(bool partialSample)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "clip.mkv");
            var writer = CameraPacketRecording.StartPackedVideo(path, "camera", "fixture", "UYVY", 2, 2,
                400000, 0, new(), default, new("PCM", 16, 48000, 2, null));
            writer.Accept(true, new CaptureSample(new byte[8], false, TimeSpan.Zero));
            if (partialSample)
                writer.Accept(false, new CaptureSample(new byte[3], false, TimeSpan.Zero));
            writer.Complete();
            var error = await Assert.ThrowsAsync<IOException>(() => writer.Completion);
            Assert.Contains(partialSample ? "incomplete PCM sample" : "audio stream delivered no samples", error.Message);
            Assert.False(File.Exists(path));
            Assert.True(new FileInfo(writer.PartialPath).Length > 0);
            var json = await File.ReadAllTextAsync(NativeCaptureReport.PathFor(writer.PartialPath), TestContext.Current.CancellationToken);
            var report = System.Text.Json.JsonSerializer.Deserialize<NativeCaptureReport>(json, ReportOptions)!;
            Assert.Null(report.InputVideoSequence);
            Assert.Equal(error.Message, report.Error);
            Assert.Equal(partialSample ? 1 : 0, report.WriterRejectedPackets);
            Assert.Equal(1, report.VideoCounts.WrittenPackets);
            Assert.Equal(0, report.AudioCounts!.WrittenPackets);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CollisionBeforePublicationKeepsEncodedCameraFailureAndRecoveryPrefix()
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var target = Path.Combine(folder.FullName, "clip.mkv");
            var writer = CameraPacketRecording.StartPackedVideo(target, "camera", "fixture", "UYVY", 160, 120,
                400000, 0, new(RecordingOutput.Ffv1), tools);
            try
            {
                foreach (var ext in new[] { ".mov", ".mp4", ".mkv" })
                    await File.WriteAllTextAsync(Path.ChangeExtension(target, ext) + ".encoding.json", "prior", token);
                writer.Accept(true, new(new byte[160 * 120 * 2], false, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)));
            }
            finally { writer.Complete(); }
            var failure = await Assert.ThrowsAsync<IOException>(() => writer.Completion);
            Assert.Contains(writer.PartialPath, failure.Message);
            Assert.Null(writer.ReportError);
            Assert.False(File.Exists(target));
            Assert.True(new FileInfo(writer.PartialPath).Length > 0);
            Assert.True(File.Exists(writer.PartialPath + ".checkpoint.json"));
            Assert.Equal("prior", await File.ReadAllTextAsync(target + ".encoding.json", token));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public Task FinalPublicationKeepsTheWinningFileAndEveryOtherSource() =>
        CheckExclusivePublicationAsync(RecordingFile.Publish);

    public static bool Linux => OperatingSystem.IsLinux();
    [Trait("Category", "PlatformIntegration")]
    [Fact(Skip = "Uses Linux hard-link publication.", SkipUnless = nameof(Linux))]
    public Task HardLinkPublicationClaimsOneDestinationWithoutOverwritingEitherLoser() =>
        CheckExclusivePublicationAsync(RecordingFile.PublishWithLink);

    private static async Task CheckExclusivePublicationAsync(Action<string, string> publish)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var dest = Path.Combine(folder.FullName, "final");
            var tasks = Enumerable.Range(1, 4).Select(i => Task.Run(() =>
            {
                string source = Path.Combine(folder.FullName, i.ToString());
                File.WriteAllText(source, i.ToString());
                try { publish(source, dest); return (i, true); }
                catch (IOException) { return (i, false); }
            }, TestContext.Current.CancellationToken)).ToArray();
            var results = await Task.WhenAll(tasks);
            var winner = Assert.Single(results, r => r.Item2).i;
            Assert.Equal(winner.ToString(), File.ReadAllText(dest));
            foreach (var (i, won) in results)
                Assert.Equal(!won, File.Exists(Path.Combine(folder.FullName, i.ToString())));
        }
        finally { folder.Delete(true); }
    }
}
