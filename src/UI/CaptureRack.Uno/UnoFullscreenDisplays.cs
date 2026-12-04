using CaptureRack.App.Views;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace CaptureRack.Uno;

internal sealed class UnoFullscreenDisplays(AppWindow studio, Action<FullscreenPreviewWindow?> present,
    Action<StudioShortcut> command)
{
    private FullscreenPreviewWindow? preview;
    private RectInt32 target;
    private PointInt32 studioCenter;
    internal bool IsExternal => preview != null;
    private bool StudioFull => studio.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    internal bool CanSwitch => DesktopScreenBounds.Read().Count > 1;

    internal void Toggle()
    {
        if (preview != null) CloseExternal();
        else if (StudioFull) studio.SetPresenter(AppWindowPresenterKind.Default);
        else
        {
            studioCenter = GetStudioCenter();
            studio.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
    }

    internal void CloseExternal()
    {
        if (preview is not { } window) return;
        preview = null;
        present(null);
        window.CloseCleanly();
    }

    internal void Switch()
    {
        if (!StudioFull && preview == null) return;
        var displays = DesktopScreenBounds.Read();
        var center = preview == null ? studioCenter : GetStudioCenter();
        var next = FullscreenDisplayOrder.NextPreviewDisplay(displays, display => Contains(display, center),
            preview == null ? null : display => display.Equals(target));
        if (next.OnStudio)
        {
            studioCenter = center;
            CloseExternal();
            studio.SetPresenter(AppWindowPresenterKind.FullScreen);
            return;
        }
        ShowExternal(displays[next.Index]);
    }

    internal void ShowExternal(RectInt32 bounds)
    {
        target = bounds;
        if (preview != null)
        {
            preview.MoveToDisplay(target);
            return;
        }
        var window = new FullscreenPreviewWindow();
        window.ExitRequested += (_, _) => CloseExternal();
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(preview, window)) return;
            preview = null;
            present(null);
        };
        window.SwitchDisplayRequested += (_, _) => Switch();
        window.TogglePreviewRequested += (_, _) => command(StudioShortcut.Preview);
        window.ToggleRecordRequested += (_, _) => command(StudioShortcut.Record);
        window.ToggleAudioMonitorRequested += (_, _) => command(StudioShortcut.Mute);
        window.StepFieldRequested += (_, forward) => command(forward ? StudioShortcut.NextField : StudioShortcut.PreviousField);
        window.Transport.CanSwitchDisplay = () => true;
        preview = window;
        try
        {
            studio.SetPresenter(AppWindowPresenterKind.Default);
            present(window);
            window.ShowWithFade();
            window.MoveToDisplay(target);
        }
        catch
        {
            CloseExternal();
            studio.SetPresenter(AppWindowPresenterKind.FullScreen);
            throw;
        }
    }

    private PointInt32 GetStudioCenter() =>
        new(studio.Position.X + studio.Size.Width / 2, studio.Position.Y + studio.Size.Height / 2);

    private static bool Contains(RectInt32 rect, PointInt32 point) =>
        point.X >= rect.X && point.Y >= rect.Y && point.X < (long)rect.X + rect.Width && point.Y < (long)rect.Y + rect.Height;
}
