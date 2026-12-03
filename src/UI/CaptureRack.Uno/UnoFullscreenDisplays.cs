using CaptureRack.Monitoring.Session;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace CaptureRack.Uno;

internal sealed class UnoFullscreenDisplays(AppWindow window)
{
    private RectInt32? originalBounds;
    private bool moved;
    private bool IsFull => window.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    internal bool CanSwitch => DesktopScreenBounds.Read().Count > 1;

    internal void Toggle()
    {
        if (!IsFull)
        {
            var pos = window.Position;
            var size = window.Size;
            originalBounds = new(pos.X, pos.Y, size.Width, size.Height);
            moved = false;
            window.SetPresenter(AppWindowPresenterKind.FullScreen);
            return;
        }
        window.SetPresenter(AppWindowPresenterKind.Default);
        if (moved && originalBounds is { } bounds)
        {
            var screens = DesktopScreenBounds.Read();
            if (screens.Count > 0 && !screens.Any(screen => Contains(screen, new PointInt32(bounds.X, bounds.Y))))
                (bounds.X, bounds.Y) = (screens[0].X, screens[0].Y);
            window.Move(new(bounds.X, bounds.Y));
            window.Resize(new(bounds.Width, bounds.Height));
        }
        originalBounds = null;
        moved = false;
    }

    internal void Switch()
    {
        if (!IsFull) return;
        var displays = DesktopScreenBounds.Read();
        if (displays.Count < 2) return;
        var position = window.Position;
        var size = window.Size;
        var center = new PointInt32(position.X + size.Width / 2, position.Y + size.Height / 2);
        var index = FullscreenDisplayOrder.NextIndex(displays, display => Contains(display, center));
        var next = displays[index];
        window.SetPresenter(AppWindowPresenterKind.Default);
        try
        {
            window.Move(new PointInt32(next.X, next.Y));
            moved = true;
        }
        finally { window.SetPresenter(AppWindowPresenterKind.FullScreen); }
    }

    private static bool Contains(RectInt32 rect, PointInt32 point) =>
        point.X >= rect.X && point.Y >= rect.Y && point.X < (long)rect.X + rect.Width && point.Y < (long)rect.Y + rect.Height;
}
