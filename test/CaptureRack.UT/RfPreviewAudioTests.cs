using CaptureRack.App;
using CaptureRack.Audio;
using Xunit;

namespace CaptureRack.UT;

public class RfPreviewAudioTests
{
    [Theory]
    [InlineData(null, false, "等待音频")]
    [InlineData("", false, "等待音频")]
    [InlineData("Hi-Fi", false, "Hi-Fi · 等待音频")]
    [InlineData("Digital PCM", true, "Digital PCM")]
    public void MeterUsesSelectedTrackAndLocalizedLockStatus(string? track, bool locked, string expected)
    {
        var reading = new RfAudioReading(7, track, locked, null);
        Assert.Equal(expected, reading.MeterStatus("等待音频"));
    }

    [Fact]
    public void SelectedPcmSpectrumTracksToneAndClearsOnLoss()
    {
        var sink = new RfPreviewAudio();
        var track = sink.SelectTrack("PCM", 1, 48000);
        short[] tone = [.. Enumerable.Range(0, 2048)
            .Select(i => (short)(16000 * Math.Sin(2 * Math.PI * i / 16)))];
        sink.SubmitPcm(track, tone);
        var bins = sink.Read(spectrum: true).Levels!.Spectrum!.ToArray();
        Assert.Equal(32, Array.IndexOf(bins, bins.Max()));
        sink.LoseLock(track);
        Assert.Null(sink.Read(spectrum: true).Levels);
    }

    [Fact]
    public void TrackGenerationSeparatesSilenceLossAndReplacementPcm()
    {
        var sink = new RfPreviewAudio();
        var first = sink.SelectTrack("Stereo", 2, 48000);
        Assert.False(sink.Read().Locked);
        sink.SubmitPcm(first, [32767, 0, 0, -16384]);
        var playing = sink.Read();
        Assert.Equal(1, playing.Levels!.LeftClips);
        Assert.Equal(0.5, playing.Levels.RightPeak);
        sink.SubmitPcm(first, [0, 0]);
        var silent = sink.Read();
        Assert.True(silent.Locked);
        Assert.Equal(0, silent.Levels!.LeftPeak);
        Assert.True(sink.Read().Locked);
        sink.LoseLock(first);
        sink.SubmitPcm(first, [32767, 32767]);
        Assert.False(sink.Read().Locked);
        var next = sink.SelectTrack("Mono", 1, 44100);
        sink.SubmitPcm(next, [8192]);
        sink.LoseLock(first);
        var mono = sink.Read();
        Assert.True(mono.Locked);
        Assert.Equal("Mono", mono.Track);
        Assert.Equal(1, mono.Levels!.ChannelCount);
        Assert.Equal(0.25, mono.Levels.LeftPeak);
        Assert.Equal(0, mono.Levels.TotalClips);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastPcmBlockCanFinishItsSpectrumWithoutRepeatingMeterPeaks(bool initiallyVisible)
    {
        var sink = new RfPreviewAudio();
        long token = sink.SelectTrack("Hi-Fi", 1, 48000);
        short[] pcm = [.. Enumerable.Range(0, 2048).Select(i => (short)(16000 * Math.Sin(2 * Math.PI * i / 16)))];
        sink.SubmitPcm(token, pcm);
        var first = sink.ReadForDisplay(initiallyVisible);
        Assert.True(first.Locked);
        Assert.True(first.Levels!.LeftPeak > 0);
        var spectrum = await WaitForSpectrum(sink);
        float[] bins = [.. spectrum.Spectrum!];
        Assert.Equal(32, Array.IndexOf(bins, bins.Max()));
        Assert.Null(sink.ReadForDisplay(false).SpectrumWindow);
        var restored = sink.ReadForDisplay(true);
        Assert.Same(spectrum, restored.SpectrumWindow);
        Assert.Null(restored.Levels);
        Assert.True(restored.Locked);

        sink.LoseLock(token);
        Assert.Null(sink.ReadForDisplay(false).SpectrumWindow);
        Assert.Null(sink.ReadForDisplay(true).SpectrumWindow);
        long replacement = sink.SelectTrack("Hi-Fi", 2, 44100);
        sink.SubmitPcm(token, pcm);
        Assert.False(sink.ReadForDisplay(true).Locked);
        sink.SubmitPcm(replacement, new short[4096]);
        var silence = await WaitForSpectrum(sink);
        Assert.Equal(44100u, silence.SampleRate);
        Assert.Equal(2, silence.ChannelCount);
        Assert.All(silence.Spectrum!, db => Assert.Equal((float)silence.SpectrumFloorDbfs, db));
    }

    [Fact]
    public async Task ReplacingTrackAfterRequestingItsFftOnlyPublishesTheSelectedTrack()
    {
        var sink = new RfPreviewAudio();
        long token = sink.SelectTrack("Beta Hi-Fi", 2, 48000);
        sink.SubmitPcm(token, new short[4096]);
        sink.ReadForDisplay(true);
        long next = sink.SelectTrack("Digital PCM", 1, 44100);
        sink.LoseLock(token);
        var waiting = sink.ReadForDisplay(true);
        Assert.False(waiting.Locked);
        Assert.Null(waiting.SpectrumWindow);
        Assert.Equal("Digital PCM", waiting.Track);
        sink.SubmitPcm(next, [16000]);
        var spectrum = await WaitForSpectrum(sink);
        Assert.Equal(44100u, spectrum.SampleRate);
        Assert.Equal(1, spectrum.ChannelCount);
        Assert.Equal(16000d / 32768, spectrum.LeftPeak);
    }

    private static async Task<StereoLevels> WaitForSpectrum(RfPreviewAudio sink)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (true)
        {
            var reading = sink.ReadForDisplay(true);
            if (reading.SpectrumWindow is { } completed) return completed;
            await Task.Delay(5, timeout.Token);
        }
    }
}
