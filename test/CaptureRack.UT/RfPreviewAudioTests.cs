using CaptureRack.App;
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

    [Fact]
    public async Task NonBlockingDisplayReadProducesSpectrumAndDropsStaleTrack()
    {
        var sink = new RfPreviewAudio();
        var track = sink.SelectTrack("PCM", 1, 48000);
        short[] tone = [.. Enumerable.Range(0, 2048)
            .Select(i => (short)(16000 * Math.Sin(2 * Math.PI * i / 16)))];
        sink.SubmitPcm(track, tone);

        // Kick off background spectrum analysis while immediately returning peak levels.
        var initial = sink.ReadForDisplay(spectrum: true);
        Assert.True(initial.Locked);
        Assert.NotNull(initial.Levels);

        float[]? bins = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && bins is null)
        {
            sink.SubmitPcm(track, tone);
            bins = sink.ReadForDisplay(spectrum: true).Levels?.Spectrum?.ToArray();
            if (bins is null)
                await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(bins);
        Assert.Equal(32, Array.IndexOf(bins, bins.Max()));

        sink.LoseLock(track);
        Assert.Null(sink.ReadForDisplay(spectrum: true).Levels);
    }
}
