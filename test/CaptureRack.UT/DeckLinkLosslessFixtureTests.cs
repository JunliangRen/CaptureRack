using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.UT;

public sealed class DeckLinkLosslessFixtureTests
{
    [Theory]
    [InlineData(TestSignalScenario.Normal, "normal", 1, 80)]
    [InlineData(TestSignalScenario.TimingFaults, "timing-faults", 1, 80)]
    [InlineData(TestSignalScenario.TimingFaults, "after-reset", 75, 85)]
    [InlineData(TestSignalScenario.MultiChannel, "multichannel", 1, 80)]
    [InlineData(TestSignalScenario.MultiChannel, "multichannel-active", 151, 158)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task RecordsMatchedRawAndFfv1Pcm(TestSignalScenario scenario, string name, int first, int last)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1",
            "Set CAPTURERACK_TEST_SIGNAL_QC=1 to run the FFmpeg fixture.");
        var temporary = Directory.CreateTempSubdirectory("capturerack-lossless-");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            foreach (var output in new[] { RecordingOutput.Native, RecordingOutput.Ffv1 })
            {
                bool encode = output == RecordingOutput.Ffv1;
                var folder = Directory.CreateDirectory(Path.Combine(temporary.FullName, encode ? "ffv1" : "raw"));
                var path = Path.Combine(folder.FullName, name + (encode ? ".mkv" : ".mov"));
                using var feed = new PreviewFeed();
                var recorder = new PreviewRecorder();
                using var session = new TestSignal.Session(scenario, feed, recorder);
                session.Emit(first - 1);
                var started = recorder.Start(path, encoding: new(output, AudioCodec: RecordingAudioCodec.Pcm));
                for (int index = first; index <= last; index++)
                {
                    // Synthetic time is independent of disk and encoder throughput. Leave room for the next pair.
                    while (recorder.PendingPackets > 4)
                        await Task.Delay(5, deadline.Token);
                    session.Emit(index);
                }
                var stats = recorder.Finish();
                var log = CaptureQcLog.Create(stats, started, DateTimeOffset.UtcNow, "CaptureRack test signal",
                    "Built-in", scenario.ToString(), scenario == TestSignalScenario.MultiChannel ? "8-channel test tone" : "Stereo test tone");
                var qc = await QcReports.RunAsync(stats.Recording!.Path, log, cancellation: deadline.Token);
                Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
                Assert.Equal(last - first + 1 - (name == "timing-faults" ? 1 : 0), qc.DecodedVideoFrames);
                Assert.Equal((last + 1) * 48000L * 1001 / 30000 - first * 48000L * 1001 / 30000, qc.DecodedAudioSampleFrames);
                if (Environment.GetEnvironmentVariable("CAPTURERACK_VALIDATION_OUTPUT") is { Length: > 0 } root)
                {
                    var evidence = Directory.CreateDirectory(Path.Combine(root, folder.Name));
                    foreach (var file in folder.GetFiles())
                        file.CopyTo(Path.Combine(evidence.FullName, file.Name), overwrite: true);
                }
            }
        }
        finally { temporary.Delete(recursive: true); }
    }
}
