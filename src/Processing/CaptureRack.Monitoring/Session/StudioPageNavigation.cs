namespace CaptureRack.Monitoring.Session;

public enum ActiveAppPage { Capture, QcCenter, Settings }

public sealed class StudioPageNavigation
{
    public ActiveAppPage Current { get; private set; } = ActiveAppPage.Capture;
    public ActiveAppPage Workspace { get; private set; } = ActiveAppPage.Capture;

    public bool ShowsCaptureFooter(bool sessionActive) => Current != ActiveAppPage.Settings || sessionActive;

    public void Select(ActiveAppPage page)
    {
        Current = page;
        if (page != ActiveAppPage.Settings) Workspace = page;
    }
}
