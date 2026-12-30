using System.Text.Json;
using System.Text.Json.Nodes;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class CameraRecordingReportTests
{
    [Theory]
    [InlineData("DirectShow")]
    [InlineData("V4L2")]
    [InlineData("AVFoundation")]
    public async Task NativeClipKeepsProducerAcrossBackgroundAndManualQc(string backend)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = await WriteClip(directory, backend);
            var report = NativeCaptureReport.PathFor(path);
            var bytes = await File.ReadAllBytesAsync(report, token);
            using var sidecar = JsonDocument.Parse(bytes);
            Assert.Equal(backend, sidecar.RootElement.GetProperty("captureBackend").GetString());
            Assert.Equal("fixture", sidecar.RootElement.GetProperty("device").GetString());

            RequireTools();
            foreach (var background in new[] { true, false })
            {
                var result = background ? await QcReports.RunRecordedMediaAsync(path, token)
                    : await QcReports.RunAsync(path, cancellation: token);
                Assert.True(result.Status == QcStatus.Passed, result.Summary);
                Assert.Equal(3, result.DecodedVideoFrames);
                using var log = JsonDocument.Parse(await File.ReadAllBytesAsync(result.CaptureLog, token));
                Assert.Equal($"{backend} recording report and full decode", log.RootElement.GetProperty("verificationBasis").GetString());
                Assert.True(JsonElement.DeepEquals(sidecar.RootElement, log.RootElement.GetProperty("nativeRecording")));
                Assert.Contains("The camera recording report does not include signal lock events.", result.Warnings);
                Assert.DoesNotContain(result.Warnings, message => message.Contains("Original capture settings", StringComparison.Ordinal));
            }
            Assert.Equal(bytes, await File.ReadAllBytesAsync(report, token));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("future camera")]
    [InlineData("invalid object")]
    public async Task UnidentifiedReportsStillCheckFrameCountsWithoutGuessingFromFilename(string? backend)
    {
        RequireTools();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = await WriteClip(directory, "V4L2");
            var sidecar = NativeCaptureReport.PathFor(path);
            var data = JsonNode.Parse(await File.ReadAllBytesAsync(sidecar, token))!.AsObject();
            if (backend == null) data.Remove("captureBackend");
            else if (backend == "invalid object") data["captureBackend"] = new JsonObject { ["name"] = "V4L2" };
            else data["captureBackend"] = backend;
            data["expectedVideoFrames"] = 4;
            await File.WriteAllTextAsync(sidecar, data.ToJsonString(), token);
            var result = await QcReports.RunAsync(path, cancellation: token);
            Assert.Equal(QcStatus.Failed, result.Status);
            Assert.Equal(3, result.DecodedVideoFrames);
            Assert.Contains("Decoded video frames", result.Summary);
            using var log = JsonDocument.Parse(await File.ReadAllBytesAsync(result.CaptureLog, token));
            Assert.Equal("Camera recording report and full decode", log.RootElement.GetProperty("verificationBasis").GetString());
            var recording = log.RootElement.GetProperty("nativeRecording");
            Assert.False(recording.TryGetProperty("captureBackend", out _));
            Assert.Equal(4, recording.GetProperty("expectedVideoFrames").GetInt32());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task MalformedReportDoesNotAttributeTheRecordingToAnyBackend()
    {
        RequireTools();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = await WriteClip(directory, "AVFoundation");
            await File.WriteAllTextAsync(NativeCaptureReport.PathFor(path), "{", token);
            var result = await QcReports.RunAsync(path, cancellation: token);
            Assert.Equal(QcStatus.Passed, result.Status);
            Assert.Equal(3, result.DecodedVideoFrames);
            Assert.Contains(result.Warnings, message => message.StartsWith("Could not read the camera recording report", StringComparison.Ordinal));
            using var log = JsonDocument.Parse(await File.ReadAllBytesAsync(result.CaptureLog, token));
            Assert.Equal(JsonValueKind.Null, log.RootElement.GetProperty("nativeRecording").ValueKind);
            Assert.StartsWith("Media stream metadata", log.RootElement.GetProperty("verificationBasis").GetString());
        }
        finally { directory.Delete(true); }
    }

    private static void RequireTools() =>
        Assert.SkipWhen(QcReports.FindTools() is not (not null, not null), "Requires FFmpeg and FFprobe.");

    private static async Task<string> WriteClip(DirectoryInfo directory, string backend)
    {
        var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(directory.FullName, "DirectShow.mkv"),
            backend, "fixture", "UYVY", 160, 120, 400000, 0, new(), default);
        for (int i = 0; i < 3; i++)
            writer.Accept(true, new(new byte[160 * 120 * 2], false, TimeSpan.FromMilliseconds(40 * i), TimeSpan.FromMilliseconds(40 * (i + 1))));
        writer.Complete();
        return await writer.Completion.WaitAsync(TestContext.Current.CancellationToken);
    }
}
