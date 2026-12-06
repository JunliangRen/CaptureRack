using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioCameraSourceCard : UserControl
{
    private Func<string, string> localize = key => key;
    private CameraRecordingFeedback recordingFeedback;
    internal Func<string, Task<bool>>? OpenRecordingReport { get; set; }
    internal event Action<string>? RecordingReportOpenFailed;
    internal event SelectionChangedEventHandler? FormatChanged;

    public StudioCameraSourceCard()
    {
        InitializeComponent();
        OpenRecordingReportButton.Click += async (_, _) =>
        {
            var current = recordingFeedback;
            if (current.ReportPath is not { } path || OpenRecordingReport == null) return;
            if (!await current.OpenReportAsync(OpenRecordingReport) && recordingFeedback.ReportPath == path)
                RecordingReportOpenFailed?.Invoke(path);
        };
        foreach (var picker in new[] { ResolutionPicker, FrameRatePicker, ColorSpacePicker })
            picker.SelectionChanged += (sender, args) => FormatChanged?.Invoke(sender, args);
    }

    internal void ApplyLanguage(Func<string, string> label, string heading)
    {
        localize = label;
        DeviceSectionHeading.Text = label(heading);
        DeviceLabel.Text = label("Device");
        VideoSourceLabel.Text = label("VideoSource");
        AutomationProperties.SetName(VideoSourcePicker, VideoSourceLabel.Text);
        AudioSourceLabel.Text = label("AudioSource");
        AutomationProperties.SetName(AudioSourcePicker, AudioSourceLabel.Text);
        DevicePicker.PlaceholderText = label("DsSelectDevice");
        RefreshLabel.Text = label("DsRefresh");
        ResolutionLabel.Text = label("DsResolution");
        FrameRateLabel.Text = label("DsFrameRate");
        ColorSpaceLabel.Text = label("DsColorSpace");
        AutomationProperties.SetName(DevicePicker, DeviceLabel.Text);
        AutomationProperties.SetName(RefreshButton, RefreshLabel.Text);
        AutomationProperties.SetName(ResolutionPicker, ResolutionLabel.Text);
        AutomationProperties.SetName(FrameRatePicker, FrameRateLabel.Text);
        AutomationProperties.SetName(ColorSpacePicker, ColorSpaceLabel.Text);
    }

    internal void ShowRecordingFeedback(CameraRecordingFeedback value)
    {
        recordingFeedback = value;
        OpenRecordingReportButton.Content = localize("DsOpenRecordingReport");
        OpenRecordingReportButton.Visibility = value.ReportPath == null ? Visibility.Collapsed : Visibility.Visible;
        RecordingHint.Text = value.HintKey == null ? "" : localize(value.HintKey);
        RecordingHintBanner.Visibility = value.HintKey == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetVideoInputs(CaptureRack.Camera.CameraInput[] inputs, CaptureRack.Camera.CameraInput? current)
    {
        VideoSourcePicker.ItemsSource = inputs;
        VideoSourcePicker.SelectedItem = current;
        VideoSourcePanel.Visibility = inputs.Length > 1 || inputs.Length == 1 && current == null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool HasOpenFormatDropdown => VideoSourcePicker.IsDropDownOpen || ResolutionPicker.IsDropDownOpen || FrameRatePicker.IsDropDownOpen || ColorSpacePicker.IsDropDownOpen;

    internal void ClearFormats()
    {
        ResolutionPicker.ItemsSource = null;
        FrameRatePicker.ItemsSource = null;
        ColorSpacePicker.ItemsSource = null;
    }

    internal void ApplyAvailability(CameraInspectorActivity activity, bool hasSelectedDevice, CameraFormatAvailability format)
    {
        bool edit = activity.CanChangeSource;
        bool editFormat = edit && format.Selected;
        var hint = format.PreviewHintKey;
        PreviewUnavailable.Text = hint == null ? "" : localize(hint);
        PreviewUnavailableBanner.Visibility = hint == null ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.IsEnabled = edit;
        DevicePicker.IsEnabled = edit && DevicePicker.Items.Count > 0;
        VideoSourcePicker.IsEnabled = AudioSourcePicker.IsEnabled = MicrophoneAccess.IsEnabled = edit;
        ResolutionPicker.IsEnabled = FrameRatePicker.IsEnabled = ColorSpacePicker.IsEnabled = editFormat;
        FormatDetails.VideoStreamPicker.IsEnabled = edit && FormatDetails.VideoStreamPicker.Items.Count > 0;
        FormatDetails.VideoFormatPicker.IsEnabled = FormatDetails.AudioPicker.IsEnabled = editFormat;
        FormatDetails.SetAvailability(hasSelectedDevice, format.Selected, editFormat && format.CanInspect, activity.CanReadDiagnostics);
        BusyBar.Visibility = activity.Querying ? Visibility.Visible : Visibility.Collapsed;
    }

    internal T[] SelectFormats<T>(T[] formats, T? previous, ComboBox? changed, Func<T, CameraModeKey> key) where T : class
    {
        var preferred = (previous ?? formats.FirstOrDefault()) is { } mode ? key(mode) : default;
        bool keepColor = changed == ColorSpacePicker;
        bool keepRate = keepColor || changed == FrameRatePicker;
        bool keepSize = keepRate || changed == ResolutionPicker;
        if (keepSize && ResolutionPicker.SelectedItem is Option<(int? Width, int? Height)> size)
            preferred = preferred with { Width = size.Value.Width, Height = size.Value.Height };
        if (keepRate && FrameRatePicker.SelectedItem is Option<double?> rate)
            preferred = preferred with { FrameRate = rate.Value };
        if (keepColor && ColorSpacePicker.SelectedItem is Option<string?> color)
            preferred = preferred with { Encoding = color.Value };

        var choices = CameraFormatChoices<T>.Resolve(formats, key, preferred);
        if (!keepSize) Fill(ResolutionPicker, choices.Sizes, choices.Selected.Size,
            s => s is (int w, int h) ? $"{w} × {h}" : localize("DsUnspecified"));
        if (!keepRate) Fill(FrameRatePicker, choices.Rates, choices.Selected.FrameRate,
            fps => fps is { } value ? $"{value:0.###} fps" : localize("DsUnspecified"));
        if (!keepColor) Fill(ColorSpacePicker, choices.Encodings, choices.Selected.Encoding,
            encoding => encoding ?? localize("DsUnspecified"));
        return choices.Formats;
    }

    private static void Fill<TKey>(ComboBox picker, TKey[] keys, TKey selected, Func<TKey, string> label)
    {
        var items = keys.Select(key => new Option<TKey>(key, label(key))).ToArray();
        picker.ItemsSource = items;
        picker.SelectedItem = items.FirstOrDefault(item => EqualityComparer<TKey>.Default.Equals(item.Value, selected));
    }

    public sealed record Option<TKey>(TKey Value, string Label);
}
