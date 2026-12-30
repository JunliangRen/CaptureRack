using CaptureRack.Studio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkInspectorEditTests
{
    private readonly List<string> operations = [];
    private readonly DeckLinkInspectorEdits edits;

    public DeckLinkInspectorEditTests()
    {
        edits = new(() => operations.Add("clear"), () => operations.Add("restart"), () => operations.Add("selection"),
            () => operations.Add("format"), () => operations.Add("settings"));
    }

    [Fact]
    public void InputSelectionClearsPreviousScanBeforeReopeningAndSavingSelection()
    {
        edits.SelectInput();
        Assert.Equal(["clear", "restart", "selection"], operations);
    }

    [Fact]
    public void VideoDepthClearsPreviousScanAndRefreshesRecordingFormat()
    {
        edits.ChangeVideoFormat();
        Assert.Equal(["clear", "restart", "format"], operations);
    }

    [Fact]
    public void PcmDepthAndChannelCountPreserveTheScanAndPreview()
    {
        edits.ChangeAudioFormat();
        edits.ChangeAudioFormat();
        Assert.Equal(["format", "format"], operations);
    }

    [Fact]
    public void AnalogAndAncillaryEditsPreserveTheScanWhileReopening()
    {
        edits.ChangeInputSettings();
        edits.ChangeInputSettings();
        Assert.Equal(["restart", "settings", "restart", "settings"], operations);
    }
}
