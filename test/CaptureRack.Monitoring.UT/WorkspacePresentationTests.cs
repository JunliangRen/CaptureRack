using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class WorkspacePresentationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DecodedTracksDetermineIndependentPictureAndAudioControls(bool picture, bool audio)
    {
        var source = WorkspaceCapabilities.DecodedMedia with { SupportsTransportControl = true };
        var caps = source.WithDecodedTracks(picture, audio);
        Assert.Equal(picture, caps.SupportsVideoPreview);
        Assert.Equal(picture, caps.SupportsVideoScopes);
        Assert.Equal(picture, caps.SupportsPreviewDisplayOptions);
        Assert.Equal(audio, caps.SupportsAudioMeters);
        Assert.Equal(audio, caps.SupportsAudioSpectrum);
        Assert.Equal(audio, caps.SupportsLocalAudioMonitor);
        Assert.True(caps.SupportsTransportControl);
        var stage = new WorkspacePresentation(caps, IsRf: false, HasLiveCapture: true);
        Assert.Equal(picture || audio, stage.ShowsLayoutSelector);
        Assert.Equal(picture, stage.OffersLayout(WorkspaceLayoutMode.Split));
        Assert.Equal(audio, stage.OffersLayout(WorkspaceLayoutMode.Spectrum));
        Assert.Equal(picture ? WorkspaceLayoutMode.Scopes : WorkspaceLayoutMode.Focus, stage.ResolveLayout(WorkspaceLayoutMode.Scopes));
        Assert.Equal(audio ? SplitSecondaryInstrument.Spectrum : SplitSecondaryInstrument.Vector,
            stage.Arrange(WorkspaceLayoutMode.Split, SplitSecondaryInstrument.Spectrum).SelectedInstrument);
        Assert.Equal(WorkspaceLayoutMode.Focus, stage.ResolveLayout(WorkspaceLayoutMode.Events));
        Assert.False(stage.ShowsAudioMeter(679.99, rfAudioAvailable: true));
        Assert.Equal(audio, stage.ShowsAudioMeter(680, rfAudioAvailable: false));
    }

    [Theory]
    [InlineData(RfPreviewType.RfOnly, false, false)]
    [InlineData(RfPreviewType.VideoOnly, true, false)]
    [InlineData(RfPreviewType.Vhs, true, false)]
    [InlineData(RfPreviewType.SVhs, true, false)]
    [InlineData(RfPreviewType.SecamVhs, true, false)]
    [InlineData(RfPreviewType.MesecamVhs, true, false)]
    [InlineData(RfPreviewType.Betamax, true, false)]
    [InlineData(RfPreviewType.BetamaxHifi, true, true)]
    [InlineData(RfPreviewType.VhsHifi, false, true)]
    [InlineData(RfPreviewType.LaserDisc, true, true)]
    public void RfTracksRetainAdcScopesAndReserveRfLayouts(RfPreviewType mode, bool picture, bool audio)
    {
        foreach (int track in Enumerable.Range(0, 5))
        {
            bool audioTrack = audio && (mode != RfPreviewType.LaserDisc || track != 4);
            var caps = WorkspaceCapabilities.Rf.WithRfMode(mode, track);
            Assert.Equal(picture, caps.SupportsVideoPreview);
            Assert.True(caps.SupportsVideoScopes);
            Assert.Equal(mode != RfPreviewType.VhsHifi, caps.SupportsPreviewDisplayOptions);
            Assert.Equal(audioTrack, caps.SupportsLocalAudioMonitor);
            Assert.False(caps.SupportsAudioMeters);
            Assert.True(caps.SupportsAudioSpectrum);
            Assert.False(caps.SupportsEvents);
            var stage = new WorkspacePresentation(caps, IsRf: true, HasLiveCapture: false);
            Assert.True(stage.ShowsLayoutSelector);
            Assert.All([WorkspaceLayoutMode.Focus, WorkspaceLayoutMode.Split, WorkspaceLayoutMode.Scopes, WorkspaceLayoutMode.Spectrum],
                offered => Assert.True(stage.OffersLayout(offered)));
            Assert.False(stage.OffersLayout(WorkspaceLayoutMode.Events));
            var split = stage.Arrange(WorkspaceLayoutMode.Events, SplitSecondaryInstrument.Events);
            Assert.Equal(WorkspaceLayoutMode.Split, split.Mode);
            Assert.Equal(SplitSecondaryInstrument.Vector, split.SelectedInstrument);
            Assert.Equal(picture ? SplitSecondaryInstrument.Vector : SplitSecondaryInstrument.Spectrum, split.PanelInstrument);
            Assert.Equal(picture, split.ShowsPreview);
            Assert.Equal(picture, split.ShowsLuma);
            Assert.Equal(picture, split.ShowsInstrumentSwitcher);
            Assert.True(split.ShowsRfOscilloscope);
            Assert.True(stage.Arrange(WorkspaceLayoutMode.Focus, SplitSecondaryInstrument.Vector).ShowsPreview);
            Assert.True(stage.ShowsAudioMeter(100, rfAudioAvailable: true));
            Assert.False(stage.ShowsAudioMeter(1000, rfAudioAvailable: false));
        }
    }

    [Theory]
    [InlineData(WorkspaceLayoutMode.Focus, SplitSecondaryInstrument.Events, true, false, false)]
    [InlineData(WorkspaceLayoutMode.Split, SplitSecondaryInstrument.Events, true, true, true)]
    [InlineData(WorkspaceLayoutMode.Scopes, SplitSecondaryInstrument.Vector, false, true, false)]
    [InlineData(WorkspaceLayoutMode.Spectrum, SplitSecondaryInstrument.Spectrum, false, false, false)]
    [InlineData(WorkspaceLayoutMode.Events, SplitSecondaryInstrument.Events, false, false, false)]
    public void DeckLinkLayoutsSelectInstrumentsAndPreserveSplitPreference(WorkspaceLayoutMode mode,
        SplitSecondaryInstrument panel, bool preview, bool luma, bool switcher)
    {
        var stage = new WorkspacePresentation(WorkspaceCapabilities.DeckLink, IsRf: false, HasLiveCapture: true);
        Assert.True(stage.OffersLayout(mode));
        var layout = stage.Arrange(mode, SplitSecondaryInstrument.Events);
        Assert.Equal(mode, layout.Mode);
        Assert.Equal(panel, layout.PanelInstrument);
        Assert.Equal(preview, layout.ShowsPreview);
        Assert.Equal(luma, layout.ShowsLuma);
        Assert.Equal(switcher, layout.ShowsInstrumentSwitcher);
        Assert.False(layout.ShowsRfOscilloscope);
        Assert.Equal(mode != WorkspaceLayoutMode.Focus, layout.ShowsInstruments);
        Assert.Equal(mode == WorkspaceLayoutMode.Split, layout.ShowsSplitDivider);
    }

    [Fact]
    public void PlannedAudioCapabilitiesDoNotActivateTheLiveStage()
    {
        var stage = new WorkspacePresentation(WorkspaceCapabilities.PlannedAudio, IsRf: false, HasLiveCapture: false);
        Assert.True(stage.Capabilities.SupportsAudioMeters);
        Assert.False(stage.ShowsAudioMeter(1920, rfAudioAvailable: true));
        Assert.False(stage.ShowsLayoutSelector);
        Assert.All(Enum.GetValues<WorkspaceLayoutMode>(), mode => Assert.False(stage.OffersLayout(mode)));
        Assert.Equal(WorkspaceLayoutMode.Events, stage.ResolveLayout(WorkspaceLayoutMode.Events));
    }
}
