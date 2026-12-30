namespace CaptureRack.Studio;

/// <summary>Applies a user edit in the same order on all desktops. The host owns preview and persistence.</summary>
internal sealed class DeckLinkInspectorEdits(Action clearScan, Action restartPreview, Action selectionChanged,
    Action formatChanged, Action settingsChanged)
{
    internal void SelectInput()
    {
        clearScan();
        restartPreview();
        selectionChanged();
    }

    internal void ChangeVideoFormat()
    {
        clearScan();
        restartPreview();
        formatChanged();
    }

    internal void ChangeAudioFormat() => formatChanged();

    internal void ChangeInputSettings()
    {
        restartPreview();
        settingsChanged();
    }
}
