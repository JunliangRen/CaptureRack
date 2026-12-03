using CaptureRack.Monitoring.Session;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CaptureRack.Studio;

internal sealed class StudioFullscreenBehavior
{
    private readonly FullscreenBarState state = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    private readonly Action<bool> present;
    private Point? last;

    internal StudioFullscreenBehavior(FrameworkElement root, Border bar, Action<bool> present)
    {
        this.present = present;
        timer = root.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => { state.Expire(); Refresh(); };
        bar.PointerEntered += (_, _) => { state.Hover(true); Refresh(); };
        bar.PointerExited += (_, _) => { state.Hover(false); Refresh(); };
        bar.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is Control { FocusState: FocusState.Keyboard }) { state.Focus(true); Refresh(); }
        };
        bar.LostFocus += (_, _) =>
        {
            var focused = root.XamlRoot is { } xaml && FocusManager.GetFocusedElement(xaml) is Control { FocusState: FocusState.Keyboard } c ? c : null;
            DependencyObject? current = focused;
            while (current != null && current != bar) current = VisualTreeHelper.GetParent(current);
            state.Focus(current != null);
            Refresh();
        };
        bar.Tapped += (_, e) => e.Handled = true;
        bar.DoubleTapped += (_, e) => e.Handled = true;
        root.Unloaded += (_, _) =>
        {
            if (state.Active) SetActive(false);
        };
        root.PointerEntered += (_, e) => Pointer(e, true);
        root.PointerMoved += (_, e) => Pointer(e, false);
        root.PointerPressed += (_, _) =>
        {
            if (!state.Active || state.Hovered) return;
            state.Focus(false);
            Refresh();
        };
        root.Tapped += (_, e) =>
        {
            if (!state.Active || e.PointerDeviceType == PointerDeviceType.Mouse) return;
            state.Touch();
            timer.Stop();
            present(state.Visible);
        };

        void Pointer(PointerRoutedEventArgs e, bool entered)
        {
            if (!state.Active || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            var position = e.GetCurrentPoint(root).Position;
            if (!entered && last is { } previous && Math.Abs(position.X - previous.X) < 3 && Math.Abs(position.Y - previous.Y) < 3) return;
            last = position;
            state.Wake();
            Refresh();
        }
    }

    internal void SetActive(bool active)
    {
        last = null;
        state.SetActive(active);
        Refresh();
    }

    private void Refresh()
    {
        timer.Stop();
        present(state.Visible);
        if (state.CanExpire) timer.Start();
    }
}
