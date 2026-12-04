using CaptureRack.DirectShow.Windows.Capture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace CaptureRack.App.Views;

public sealed partial class DirectShowCapabilitiesView
{
    internal object CheckFormats(Func<string, string> localize, Action mount)
    {
        populated = true;
        Bind(localize);
        mount();
        var device = new DirectShowDevice(0, "fixture-camera", "Fixture camera");
        static DirectShowFormat Video(int index, int width, string encoding, long interval, uint? scan = null) =>
            new(index, "capture", "Capture", "video", Guid.Empty, Guid.Empty, Guid.Empty)
            {
                FourCc = encoding, Width = width, Height = width == 720 ? 480 : 720,
                FrameInterval100ns = interval, InterlaceFlags = scan
            };
        DirectShowFormat[] modes =
        [
            Video(1, 720, "YUY2", 333667), Video(2, 720, "YUY2", 333667, 5),
            Video(3, 720, "NV12", 333667), Video(4, 1280, "NV12", 333667),
            Video(5, 1280, "NV12", 166833), Video(6, 1280, "MJPG", 166833)
        ];
        updatingPickers = true;
        DevicePicker.ItemsSource = new[] { device };
        DevicePicker.SelectedIndex = 0;
        updatingPickers = false;
        capabilities = new(device, false, modes);
        PopulateFormats(null, null);
        RenderEvidence();
        UpdateLayout();
        ComboBox Picker(string name) => (ComboBox)(StudioWindowContract.FindVisible(this, name) ?? throw new InvalidOperationException(name));
        var resolutionPicker = Picker("ResolutionPicker");
        var frameRatePicker = Picker("FrameRatePicker");
        var colorSpacePicker = Picker("ColorSpacePicker");
        var result = new List<object>();
        void Snapshot(int expected)
        {
            UpdateLayout();
            if (VideoFormat?.Index != expected || FormatPanel.Visibility != Visibility.Visible ||
                AudioGroup.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Unexpected camera mode " + expected);
            object State(ComboBox picker)
            {
                var origin = picker.TransformToVisual(this).TransformPoint(new Point());
                return new { picker.SelectedIndex, labels = picker.Items.Select(i => i.GetType().GetProperty("Label")!.GetValue(i)).ToArray(),
                    origin.X, origin.Y, picker.ActualWidth, picker.ActualHeight, picker.IsEnabled };
            }
            result.Add(new { expected, resolution = State(resolutionPicker), rate = State(frameRatePicker), encoding = State(colorSpacePicker) });
        }
        Snapshot(2);
        colorSpacePicker.SelectedIndex = 1;
        Snapshot(3);
        resolutionPicker.SelectedIndex = 1;
        Snapshot(4);
        frameRatePicker.SelectedIndex = 1;
        Snapshot(5);
        colorSpacePicker.SelectedIndex = 1;
        Snapshot(6);
        resolutionPicker.SelectedIndex = 0;
        Snapshot(2);
        return result;
    }
}
