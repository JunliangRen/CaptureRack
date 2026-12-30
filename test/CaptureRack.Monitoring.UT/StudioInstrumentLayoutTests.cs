using CaptureRack.Monitoring.Session;
using Xunit;
using static CaptureRack.Monitoring.Session.WorkspaceLayoutMode;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioInstrumentLayoutTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RfSpectrumRequiresAnActiveRfSourceAndAnAudioTrackToSwitch(bool active, bool audio)
    {
        var selection = new RfSpectrumSelection();
        selection.Configure(active, audio);
        Assert.Equal(active, selection.ShowRfPlot);
        Assert.False(selection.PcmSelected);
        Assert.False(selection.Select(false));
        Assert.Equal(active && audio, selection.CanChoosePcm);
        Assert.Equal(active && audio, selection.Select(true));
        Assert.Equal(active && audio, selection.PcmSelected);
        Assert.Equal(active && !audio, selection.ShowRfPlot);
        Assert.False(selection.Select(true));
        Assert.Equal(active && audio, selection.Select(false));
        Assert.Equal(active, selection.ShowRfPlot);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void SpectrumKeepsPcmOnRedrawAndReturnsToRfAfterLosingTheTrack(bool active, bool audio)
    {
        var selection = new RfSpectrumSelection();
        selection.Configure(true, true);
        Assert.True(selection.Select(true));
        selection.Configure(true, true);
        Assert.True(selection.PcmSelected);
        Assert.False(selection.Select(true));
        selection.Configure(active, audio);
        Assert.False(selection.PcmSelected);
        Assert.Equal(active, selection.ShowRfPlot);
        selection.Configure(true, true);
        Assert.True(selection.ShowRfPlot);
        Assert.False(selection.PcmSelected);
    }

    [Theory]
    [InlineData(Focus, false, false, 0, 0, 0, 0)]
    [InlineData(Split, false, false, 0, 2, 56, 44)]
    [InlineData(Scopes, false, false, 0, 2, 56, 44)]
    [InlineData(Events, false, false, 0, 2, 0, 1)]
    [InlineData(Spectrum, false, false, 0, 2, 0, 1)]
    [InlineData(Split, true, false, 1, 2, 56, 44)]
    [InlineData(Scopes, true, false, 1, 2, 56, 44)]
    [InlineData(Spectrum, true, false, 1, 2, 0, 1)]
    [InlineData(Split, true, true, 1, 1.2, 0, 1)]
    [InlineData(Scopes, true, true, 1, 1.2, 0, 1)]
    [InlineData(Spectrum, true, true, 1, 1.2, 0, 1)]
    public void NativeInstrumentDimensions(WorkspaceLayoutMode mode, bool rf, bool audioOnly,
        double input, double panels, double primary, double secondary)
    {
        var grid = StudioInstrumentLayout.For(new(mode, SplitSecondaryInstrument.Vector, rf, audioOnly));
        Assert.Equal(new(input, panels, primary, secondary), grid);
        Assert.Equal(input > 0 && panels > 0 ? 8 : 0, grid.RowSpacing);
        Assert.Equal(primary > 0 ? 8 : 0, grid.ColumnSpacing);
    }

    [Theory]
    [InlineData(RfScopeSignal.Input, false, true, true, true)]
    [InlineData(RfScopeSignal.HeadSwitch, true, false, false, true)]
    [InlineData(RfScopeSignal.Luma, true, false, true, false)]
    [InlineData(RfScopeSignal.ChromaU, true, false, true, false)]
    [InlineData(RfScopeSignal.ChromaV, true, false, true, false)]
    [InlineData(RfScopeSignal.Spectrum, false, true, true, true)]
    public void ScopeSelectionSeparatesPictureOwnershipFromHeadSwitchAvailability(
        RfScopeSignal signal, bool usesPicture, bool raw, bool video, bool switchOnly)
    {
        Assert.Equal(usesPicture, RfScopePresentation.UsesPicture(signal));
        Assert.Equal(raw, RfScopePresentation.CanSelect(signal, video: false, headSwitch: false));
        Assert.Equal(video, RfScopePresentation.CanSelect(signal, video: true, headSwitch: false));
        Assert.Equal(switchOnly, RfScopePresentation.CanSelect(signal, video: false, headSwitch: true));
        Assert.True(RfScopePresentation.CanSelect(signal, video: true, headSwitch: true));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void MissingOrObsoleteScopeIsNeverAValidSelection(int index)
    {
        Assert.False(RfScopePresentation.CanSelect((RfScopeSignal)index, video: true, headSwitch: true));
        Assert.False(RfScopePresentation.UsesPicture((RfScopeSignal)index));
    }

    [Theory]
    [InlineData(RfScopeSignal.Input, "FS")]
    [InlineData(RfScopeSignal.HeadSwitch, "FS")]
    [InlineData(RfScopeSignal.Luma, "120")]
    [InlineData(RfScopeSignal.ChromaU, "1")]
    [InlineData(RfScopeSignal.ChromaV, "1")]
    public void SignedTraceLimits(RfScopeSignal signal, string magnitude) =>
        Assert.Equal(magnitude, RfScopePresentation.AxisLimit(signal));

    [Theory]
    [InlineData(false, false, null, null)]
    [InlineData(false, true, null, null)]
    [InlineData(true, false, null, null)]
    [InlineData(true, true, "NoInputSignal", "RecordingNoInput")]
    public void LossOverridesTheCompactRecordingStatus(bool recording, bool loss, string? title, string? hint)
    {
        var signal = StudioFooterPresentation.Signal(recording, loss);
        Assert.Equal(title != null, signal.WarnRecordingLoss);
        Assert.Equal(title, signal.TitleKey);
        Assert.Equal(hint, signal.HintKey);
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    public void CompletedResultVisibility(bool active, bool result, bool transition, bool visible) =>
        Assert.Equal(visible, StudioFooterPresentation.ShowResult(active, result, transition));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ARecordingNeverExposesTheResultButton(bool qcActive, bool hasResult)
    {
        foreach (bool changing in new[] { false, true })
        {
            Assert.False(StudioFooterPresentation.ShowResult(qcActive, hasResult, recording: true, changing));
            Assert.Equal(StudioFooterPresentation.ShowResult(qcActive, hasResult, changing),
                StudioFooterPresentation.ShowResult(qcActive, hasResult, recording: false, changing));
        }
    }
}
