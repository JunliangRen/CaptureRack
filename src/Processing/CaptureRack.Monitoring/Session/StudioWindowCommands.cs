namespace CaptureRack.Monitoring.Session;

/// <summary>Routes the studio header, inspector and shortcuts against the current page.</summary>
public sealed class StudioWindowCommands(StudioPageNavigation navigation)
{
    public required StudioWorkspaceShortcuts Workspace { get; init; }
    public required Action ShowCapture { get; init; }
    public required Action BackFromSettings { get; init; }
    public required Func<bool> PopupOpen { get; init; }
    public required Func<bool> InspectorOpen { get; init; }
    public required Action<InspectorAction> ChangeInspector { get; init; }
    public required Func<bool> CanEnterFullscreen { get; init; }
    public required Action ToggleFullscreen { get; init; }

    public void ToggleInspector()
    {
        if (navigation.Current != ActiveAppPage.Capture) ShowCapture();
        ChangeInspector(InspectorAction.Toggle);
    }

    public void OpenInspector()
    {
        // Returning to the workbench can change whether the inspector is docked.
        if (navigation.Current != ActiveAppPage.Capture) ShowCapture();
        if (!InspectorOpen()) ChangeInspector(InspectorAction.Toggle);
    }

    public bool TryInvoke(StudioShortcut command, bool fullscreen, bool overlay, bool monitorAvailable = true)
    {
        bool capture = navigation.Current == ActiveAppPage.Capture;
        switch (command)
        {
            case StudioShortcut.Fullscreen:
                if (!fullscreen && (!capture || !monitorAvailable || !CanEnterFullscreen())) return false;
                ToggleFullscreen();
                return true;
            case StudioShortcut.Escape:
                if (fullscreen) ToggleFullscreen();
                else if (PopupOpen()) return false;
                else if (navigation.Current == ActiveAppPage.Settings) BackFromSettings();
                else if (capture && overlay) ChangeInspector(InspectorAction.Dismiss);
                else return false;
                return true;
            case StudioShortcut.Inspector:
                if (fullscreen) return false;
                ToggleInspector();
                return true;
            default:
                return Workspace.TryInvoke(command, capture && monitorAvailable, fullscreen);
        }
    }
}
