using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalLosslessFixtureTests
{
    [Theory]
    [InlineData(TestSignalScenario.Normal, "normal", 1, 80)]
    [InlineData(TestSignalScenario.TimingFaults, "timing-faults", 1, 80)]
    [InlineData(TestSignalScenario.TimingFaults, "after-reset", 75, 85)]
    [InlineData(TestSignalScenario.MultiChannel, "multichannel", 1, 80)]
    [InlineData(TestSignalScenario.MultiChannel, "multichannel-active", 151, 158)]
    public async Task WritesFfv1AndOriginalPcmForMatchedSourceIndices(TestSignalScenario scenario,
        string name, int first, int last)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1",
            "Set CAPTURERACK_TEST_SIGNAL_QC=1 to run the FFmpeg fixture.");
        var temporary = Directory.CreateTempSubdirectory("capturerack-ffv1-");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            // The existing raw fixture covers indices 1..80. Record both paths for starts after a reset
            // and for the later interval with six distinct active channels.
            if (first != 1) await Record(false);
            await Record(true);
            if (name == "multichannel-active") await Record(true, flac: true);
        }
        finally { temporary.Delete(recursive: true); }

        async Task Record(bool encode, bool flac = false)
        {
            var folder = Directory.CreateDirectory(Path.Combine(temporary.FullName, flac ? "test-signal-flac" : encode ? "test-signal-ffv1" : "test-signal-recording"));
            var path = Path.Combine(folder.FullName, name + (encode ? ".mkv" : ".mov"));
            var source = new TestSignalGenerator(scenario);
            source.Render(first - 1);
            var destination = encode ? TestSignalRecording.OpenEncoded(path, scenario,
                encoding: flac ? new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Flac8) : null) : TestSignalRecording.Open(path);
            var recording = new TestSignalRecording(destination, scenario, source.Elapsed, source.NoInput, 80);
            for (int index = first; index <= last; index++)
            {
                source.Render(index);
                recording.Offer(source);
            }
            var clip = await recording.Complete().WaitAsync(timeout.Token);
            Assert.Null(clip.Capture.CaptureError);
            var qc = await clip.RunQcAsync(timeout.Token);
            Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
            bool fault = name == "timing-faults";
            Assert.Equal(last - first + 1 - (fault ? 1 : 0), qc.DecodedVideoFrames);
            Assert.Equal((last + 1) * 48000L * 1001 / 30000 - first * 48000L * 1001 / 30000, qc.DecodedAudioSampleFrames);
            Assert.Equal(fault ? 1 : 0, clip.Capture.MissingVideoFrames);
            Assert.Equal(fault ? 12 : 0, clip.Capture.NoInputFrames);
            Assert.Equal(fault ? 1 : 0, clip.Capture.TimestampRegressions);
            if (Environment.GetEnvironmentVariable("CAPTURERACK_VALIDATION_OUTPUT") is { Length: > 0 } root)
            {
                var evidence = Directory.CreateDirectory(Path.Combine(root, folder.Name));
                foreach (var file in folder.GetFiles())
                    file.CopyTo(Path.Combine(evidence.FullName, file.Name), overwrite: true);
            }
        }
    }
}
