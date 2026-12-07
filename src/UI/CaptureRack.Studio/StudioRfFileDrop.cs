using CaptureRack.App;
using CaptureRack.Monitoring.Rf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Foundation;

namespace CaptureRack.Studio;

internal sealed class StudioRfFileDrop(Func<bool> canAccept, Func<string, Task> open, Action<Exception> failed)
{
    private readonly RfFileDropRequest request = new(canAccept, open, failed);

    internal void Attach(FrameworkElement root, StudioMonitorPicture picture, StudioRfPlaybackBar timeline,
        StudioRfSourceCard card, FrameworkElement inspector, bool acceptOutsideTargets = false)
    {
        FrameworkElement? highlighted = null;
        FrameworkElement? Surface(DragEventArgs e) =>
            SurfaceAt(root, e.GetPosition(root), picture.Housing, timeline, card.PlaybackFilePanel, inspector);

        void Paint(FrameworkElement? target, bool active)
        {
            if (target == picture.Housing) picture.ShowFileDrag(active);
            else if (target == card.PlaybackFilePanel) card.ShowFileDrag(active);
            else if (target == timeline)
            {
                if (active)
                {
                    timeline.Frame.BorderBrush = StudioBrushes.Resolve(timeline, "StudioAccentBrush");
                    timeline.Frame.Background = StudioBrushes.Resolve(timeline, "StudioAccentSoftBrush");
                }
                else
                {
                    timeline.Frame.ClearValue(Border.BorderBrushProperty);
                    timeline.Frame.ClearValue(Border.BackgroundProperty);
                }
            }
        }

        void Highlight(FrameworkElement? target)
        {
            if (target == highlighted) return;
            Paint(highlighted, false);
            highlighted = target;
            Paint(target, true);
        }

        bool Accepts(DragEventArgs e) => request.CanAccept && e.DataView.Contains(StandardDataFormats.StorageItems);
        root.AllowDrop = true;
        root.DragOver += (_, e) =>
        {
            bool eligible = Accepts(e);
            var target = eligible ? Surface(e) : null;
            Highlight(target);
            if (eligible && (target != null || acceptOutsideTargets)) e.AcceptedOperation = DataPackageOperation.Copy;
        };
        root.DragLeave += (_, _) => Highlight(null);
        root.Unloaded += (_, _) => Highlight(null);
        root.Drop += async (_, e) =>
        {
            Highlight(null);
            if (!Accepts(e) || !acceptOutsideTargets && Surface(e) == null) return;
            e.Handled = true;
            var data = e.DataView;
            await request.ReadAsync(async () => (await data.GetStorageItemsAsync()).OfType<StorageFile>().Select(item => item.Path));
        };
    }

    internal static FrameworkElement? SurfaceAt(FrameworkElement root, Point point, Border housing,
        StudioRfPlaybackBar timeline, Border picker, FrameworkElement inspector)
    {
        if (Contains(picker)) return picker;
        if (Contains(inspector)) return null;
        if (Contains(timeline)) return timeline;
        return Contains(housing) ? housing : null;

        bool Contains(FrameworkElement target)
        {
            for (DependencyObject? node = target; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node == root) return true;
                if (node is not FrameworkElement element) continue;
                if (!element.IsLoaded || element.Visibility != Visibility.Visible || !element.IsHitTestVisible) return false;
                if (node != target && node is not (ScrollViewer or ScrollView)) continue;
                var bounds = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (bounds.IsEmpty || !bounds.Contains(point)) return false;
            }
            return false;
        }
    }
}
