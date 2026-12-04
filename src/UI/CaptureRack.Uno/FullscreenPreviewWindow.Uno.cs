using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace CaptureRack.App.Views;

internal sealed partial class FullscreenPreviewWindow
{
    public FullscreenPreviewWindow()
    {
        InitializeControls();
        MiniBar.Attach(RootCanvas);
        RootCanvas.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Place);
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange) EnterWhenPlaced();
        };
    }

    private RectInt32 targetBounds;
    private bool awaitingPlacement;

    internal void MoveToDisplay(RectInt32 target)
    {
        awaitingPlacement = false;
        targetBounds = target;
        if (RootCanvas.IsLoaded) DispatcherQueue.TryEnqueue(Place);
    }

    private void Place()
    {
        if (closingProgrammatically || targetBounds.Width <= 0) return;
        if (AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        AppWindow.Resize(new(targetBounds.Width, targetBounds.Height));
        awaitingPlacement = true;
        AppWindow.Move(new(targetBounds.X, targetBounds.Y));
        EnterWhenPlaced();
    }

    // X11 and AppKit can finish mapping or moving the new window on a later UI turn.
    // The window manager chooses the fullscreen monitor from the mapped window's position.
    private void EnterWhenPlaced()
    {
        if (!awaitingPlacement || closingProgrammatically) return;
        var pos = AppWindow.Position;
        long x = (long)pos.X + AppWindow.Size.Width / 2, y = (long)pos.Y + AppWindow.Size.Height / 2;
        if (x < targetBounds.X || x >= (long)targetBounds.X + targetBounds.Width ||
            y < targetBounds.Y || y >= (long)targetBounds.Y + targetBounds.Height) return;
        awaitingPlacement = false;
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private void RootCanvas_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        DispatcherQueue.TryEnqueue(() => ExitRequested?.Invoke(this, EventArgs.Empty));
    }
}
