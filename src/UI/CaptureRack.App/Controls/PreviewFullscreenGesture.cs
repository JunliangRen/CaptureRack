using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI.Core;

namespace CaptureRack.App.Controls;

internal static class PreviewFullscreenGesture
{
    // WinUI can raise DoubleTapped on the second mouse down. Keep its release in the
    // original window before opening or closing the separate fullscreen window.
    internal static void Complete(UIElement surface, DoubleTappedRoutedEventArgs gesture, Action transition)
    {
        gesture.Handled = true;
        if (gesture.PointerDeviceType != PointerDeviceType.Mouse ||
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftButton) & CoreVirtualKeyStates.Down) == 0)
        {
            QueueTransition();
            return;
        }

        PointerEventHandler releaseHandler = null!;
        releaseHandler = Released;
        surface.AddHandler(UIElement.PointerReleasedEvent, releaseHandler, true);
        surface.PointerCanceled += Cancelled;
        surface.PointerExited += Cancelled;

        void Released(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
                e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
                return;

            Detach();
            QueueTransition();
        }

        void Cancelled(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
                Detach();
        }

        void Detach()
        {
            surface.RemoveHandler(UIElement.PointerReleasedEvent, releaseHandler);
            surface.PointerCanceled -= Cancelled;
            surface.PointerExited -= Cancelled;
        }

        void QueueTransition() => surface.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () => transition());
    }
}
