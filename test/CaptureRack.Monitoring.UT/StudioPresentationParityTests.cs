using System.Globalization;
using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using CaptureRack.DeckLink;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class StudioPresentationParityTests
{
    [Theory]
    [InlineData(0, 0, -1)]
    [InlineData(1, 1, -1)]
    [InlineData(3, 0, 1)]
    [InlineData(3, 2, 0)]
    [InlineData(3, 7, 0)]
    public void CyclingDisplaysHandlesWrapAndDisconnect(int count, int current, int expected) =>
        Assert.Equal(expected, FullscreenDisplayOrder.NextIndex(Enumerable.Range(0, count).ToArray(), display => display == current));

    [Theory]
    [InlineData(0, 0, null, -1, true)]
    [InlineData(1, 0, 1, -1, true)]
    [InlineData(2, 0, null, 1, false)]
    [InlineData(2, 1, null, 0, false)]
    [InlineData(3, 0, 1, 2, false)]
    [InlineData(3, 0, 2, 0, true)]
    [InlineData(3, 1, 9, 1, true)]
    [InlineData(2, 9, null, 0, false)]
    public void PreviewCyclesIndependentlyOfStudio(int count, int studio, int? external, int expected, bool onStudio)
    {
        var screens = Enumerable.Range(0, count).ToArray();
        Assert.Equal((expected, onStudio), FullscreenDisplayOrder.NextPreviewDisplay(screens, n => n == studio,
            external.HasValue ? n => n == external.Value : null));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void FullscreenControlsHonorPointerAndKeyboard(bool hover, bool focus, bool remainsVisible)
    {
        var bar = new FullscreenBarState();
        bar.SetActive(true);
        bar.Hover(hover);
        bar.Focus(focus);
        bar.Expire();
        Assert.Equal(remainsVisible, bar.Visible);
        bar.Focus(false);
        bar.Hover(false);
        bar.Expire();
        Assert.False(bar.Visible);
        bar.Wake();
        Assert.True(bar.CanExpire);
        bar.SetActive(false);
        bar.Wake();
        Assert.False(bar.Visible);
    }

    [Fact]
    public void TouchTogglesAndNewFullscreenDoesNotInheritFocus()
    {
        var bar = new FullscreenBarState();
        bar.Touch();
        Assert.False(bar.Visible);
        bar.SetActive(true);
        bar.Focus(true);
        bar.Touch();
        Assert.False(bar.KeyboardFocused);
        Assert.False(bar.Visible);
        bar.Touch();
        Assert.True(bar.CanExpire);
        bar.Hover(true);
        bar.SetActive(false);
        bar.SetActive(true);
        Assert.True(bar.CanExpire);
    }

    [Fact]
    public void SourceOrderAndAvailabilityUseTheNativeRack()
    {
        var rack = StudioSourceCatalog.All;
        Assert.Equal(new[] { "blackmagic.decklink", "builtin.test-signal", "windows.directshow", "windows.firewire", "windows.signalcapture", "windows.audio" },
            rack.Select(s => s.Id));
        Assert.Equal(new[] { "builtin.test-signal", "windows.signalcapture" }, rack.Where(s => s.Support == StudioSourceSupport.Shared).Select(s => s.Id));
        Assert.Equal("windows.audio", Assert.Single(rack, s => s.Support == StudioSourceSupport.Planned).Id);
        Assert.Equal(rack.Count, rack.Select(s => s.Icon).Distinct().Count());
    }

    [Theory]
    [InlineData(null, null, null, null, false, "Audio | AAC | —bit | —kHz | —ch | —kb/s")]
    [InlineData(16, 44100, 2, 1411200L, true, "Audio | AAC | 16bit | 44.1kHz | 2ch | ≈1,411kb/s")]
    [InlineData(32, 48000, 8, 12288000L, false, "Audio | AAC | 32bit | 48kHz | 8ch | 12,288kb/s")]
    public void AudioCaptionPreservesNativeOrderUnitsAndPrecision(int? bits, int? rate, int? channels, long? bitrate, bool estimated, string expected)
    {
        static string Label(string key) => key switch
        {
            "PreviewAudioHeading" => "Audio",
            "PreviewAudioBitDepth" => "{0}bit",
            "PreviewAudioSampleRate" => "{0}kHz",
            "PreviewAudioChannels" => "{0}ch",
            "PreviewAudioBitRate" => "{0}kb/s",
            "PreviewAudioDetail" => "{0} | {1} | {2} | {3} | {4} | {5}",
            _ => throw new ArgumentException(key)
        };
        Assert.Equal(expected, StudioAudioCaption.Format(new("AAC", bits, rate, channels, bitrate, estimated), Label, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(TestSignalScenario.Normal, 2)]
    [InlineData(TestSignalScenario.MultiChannel, 8)]
    public async Task MonitorPublishesDeliveredPcmFormat(TestSignalScenario scenario, int channels)
    {
        var session = TestSignalMonitorSession.Start(scenario);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            while (session.AudioInfo == null) await Task.Delay(10, timeout.Token);
            Assert.Equal(new CaptureAudioInfo("PCM", 32, 48000, channels, 48000L * 32 * channels), session.AudioInfo);
        }
        finally { await session.DisposeAsync(); }
    }
}
