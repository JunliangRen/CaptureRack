using CaptureRack.App;
using CaptureRack.App.Controls;
using CaptureRack.Camera;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CaptureRack.Studio;

public sealed partial class StudioCameraControls : UserControl
{
    private Func<string, string> localize = key => key;
    private bool cameraControlsExpanded;
    private bool canAccess;
    internal Func<CameraPropertyChange?, Task>? Access { get; set; }
    internal bool HasOpenDropdown => CameraControlPicker.IsDropDownOpen || CameraControlChoices.IsDropDownOpen;
    internal string? SelectedId => CameraControl?.Id;

    public StudioCameraControls() => InitializeComponent();

    internal void SetAvailability(bool available, bool editable)
    {
        Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        canAccess = editable;
        UpdateCameraControlState();
    }

    private Task AccessCameraControlsAsync(CameraPropertyChange? change = null) =>
        canAccess && Access != null ? Access(change) : Task.CompletedTask;

    private bool cameraControlsLoaded;
    private bool updatingCameraControls;

    private CameraProperty? CameraControl => (CameraControlPicker.SelectedItem as CameraControlOption)?.Control;

    internal void ApplyLanguage(Func<string, string> label)
    {
        localize = label;
        CameraControlsHeading.Text = localize("DsCameraControls").ToUpperInvariant();
        CameraControlPickerLabel.Text = localize("DsCameraProperty");
        AutomationProperties.SetName(CameraControlPicker, localize("DsCameraProperty"));
        CameraControlChoicesLabel.Text = localize("DsCameraChoice");
        AutomationProperties.SetName(CameraControlChoices, localize("DsCameraChoice"));
        CameraControlAuto.Content = localize("DsCameraAutomatic");
        ApplyCameraControlButton.Content = localize("DsCameraApply");
        ResetCameraControlButton.Content = localize("DsCameraResetDefault");
        CameraPendingBadgeText.Text = localize("DsCameraPendingChanges");
        ToolTipService.SetToolTip(RefreshCameraControlsButton, localize("DsRefresh"));
        AutomationProperties.SetName(RefreshCameraControlsButton, localize("DsRefresh"));
        CameraControlsStatus.Text = localize("DsCameraNoControls");
        if (CameraControlPicker.ItemsSource is CameraControlOption[] options)
            SetControls(options.Select(option => option.Control), CameraControl?.Id);
        else
            UpdateCameraValueLabel();
    }

    internal void ResetControls()
    {
        cameraControlsLoaded = false;
        cameraControlsExpanded = false;
        CameraControlsBody.Visibility = Visibility.Collapsed;
        StudioFeedback.AnimateChevron(CameraControlsChevron, expanded: false);
        CameraControlPicker.ItemsSource = null;
        CameraPendingBadge.Visibility = Visibility.Collapsed;
    }

    internal void SetControls(IEnumerable<CameraProperty> controls, string? selected)
    {
        cameraControlsLoaded = true;
        var options = controls.Select(control => new CameraControlOption(control, localize($"DsCamera{control.Id}"))).ToArray();
        updatingCameraControls = true;
        CameraControlPicker.ItemsSource = options;
        CameraControlPicker.SelectedItem = options.FirstOrDefault(option => option.Control.Id == selected) ?? options.FirstOrDefault();
        updatingCameraControls = false;
        LoadCameraControl();
    }

    private void LoadCameraControl()
    {
        if (CameraControl is { } control)
        {
            updatingCameraControls = true;
            CameraControlAuto.IsChecked = control.IsAutomatic;
            var choices = control.Choices?.Select(choice => choice.Localize
                ? choice with { Label = localize(choice.Label) } : choice).ToArray();
            if (choices is null && control.IsToggle)
                choices = [new(0, localize("DsCameraOff")), new(1, localize("DsCameraOn"))];
            CameraControlChoices.ItemsSource = choices;
            CameraControlChoices.SelectedItem = choices?.FirstOrDefault(option => option.Value == control.Value);
            if (choices is null)
            {
                CameraControlValue.Minimum = Math.Min(CameraControlValue.Minimum, control.Minimum);
                CameraControlValue.Maximum = control.Maximum;
                CameraControlValue.Minimum = control.Minimum;
                CameraControlValue.StepFrequency = Math.Max(1, control.Step);
                CameraControlValue.Value = Math.Clamp(control.Value, control.Minimum, control.Maximum);
            }
            updatingCameraControls = false;
            UpdateCameraValueLabel();
        }
        UpdateCameraControlState();
    }

    private int ReadEditedCameraValue(CameraProperty control) =>
        CameraControlChoicesGroup.Visibility == Visibility.Visible
            ? (CameraControlChoices.SelectedItem as CameraPropertyChoice)?.Value ?? control.Value
            : (int)Math.Round(CameraControlValue.Value);

    private void UpdateCameraControlState()
    {
        var control = CameraControl;
        var supported = control is not null;
        var auto = control?.SupportsAuto == true;
        var manual = control?.SupportsManual == true;
        var discrete = control?.IsDiscrete == true;

        CameraControlsStatus.Visibility = cameraControlsLoaded && !supported ? Visibility.Visible : Visibility.Collapsed;
        CameraControlPickerGroup.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        CameraControlAuto.Visibility = auto && manual ? Visibility.Visible : Visibility.Collapsed;
        CameraControlChoicesGroup.Visibility = manual && discrete ? Visibility.Visible : Visibility.Collapsed;
        CameraControlValueGroup.Visibility = manual && !discrete ? Visibility.Visible : Visibility.Collapsed;
        ApplyCameraControlButton.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;

        var editedIsAuto = CameraControlAuto.IsChecked == true;
        var editedValue = control is not null ? ReadEditedCameraValue(control) : 0;
        var hasPending = control is not null && CameraControlEditHelper.HasPendingChanges(
            control.IsAutomatic, control.Value, editedIsAuto, editedValue, auto && manual);
        var canReset = control is { HasSelectableDefault: true } && CameraControlEditHelper.CanResetToDefault(
            control.DefaultValue, editedValue, editedIsAuto, manual);

        CameraPendingBadge.Visibility = hasPending ? Visibility.Visible : Visibility.Collapsed;
        ResetCameraControlButton.Visibility = control?.HasSelectableDefault == true
            ? Visibility.Visible : Visibility.Collapsed;
        ResetCameraControlButton.IsEnabled = canAccess && canReset;

        CameraControlPicker.IsEnabled = canAccess;
        CameraControlAuto.IsEnabled = canAccess;
        CameraControlChoices.IsEnabled = canAccess && !editedIsAuto;
        CameraControlValue.IsEnabled = canAccess && !editedIsAuto && control?.Minimum != control?.Maximum;
        ApplyCameraControlButton.IsEnabled = canAccess;
        RefreshCameraControlsButton.IsEnabled = canAccess;

        ApplyCameraControlButton.Background = StudioBrushes.Resolve(this, hasPending ? "StudioAccentSoftBrush" : "StudioCardBrush");
        ApplyCameraControlButton.BorderBrush = StudioBrushes.Resolve(this, hasPending ? "StudioAccentBrush" : "StudioHairlineBrush");
        ApplyCameraControlButton.Foreground = StudioBrushes.Resolve(this, hasPending ? "StudioAccentBrush" : "StudioTextPrimaryBrush");
    }

    private void UpdateCameraValueLabel()
    {
        if (CameraControl is not { } control)
            return;

        CameraControlValueLabel.Text = control.DefaultValue is { } defaultValue
            ? string.Format(localize("DsCameraValue"), CameraControlValue.Value, defaultValue)
            : string.Format(localize("DsCameraValueNoDefault"), CameraControlValue.Value);
        AutomationProperties.SetName(CameraControlValue, $"{localize($"DsCamera{control.Id}")} · {CameraControlValueLabel.Text}");
    }

    private async void CameraControlsToggle_Click(object sender, RoutedEventArgs e)
    {
        cameraControlsExpanded = !cameraControlsExpanded;
        CameraControlsBody.Visibility = cameraControlsExpanded ? Visibility.Visible : Visibility.Collapsed;
        StudioFeedback.AnimateChevron(CameraControlsChevron, cameraControlsExpanded);
        if (cameraControlsExpanded && !cameraControlsLoaded)
            await AccessCameraControlsAsync();
    }

    private async void RefreshCameraControlsClicked(object sender, RoutedEventArgs e) => await AccessCameraControlsAsync();

    private async void ApplyCameraControlClicked(object sender, RoutedEventArgs e)
    {
        if (CameraControl is { } control)
        {
            var value = ReadEditedCameraValue(control);
            await AccessCameraControlsAsync(new(control.Id, value,
                CameraControlAuto.IsChecked == true));
        }
    }

    private async void ResetCameraControlClicked(object sender, RoutedEventArgs e)
    {
        if (CameraControl is not { DefaultValue: int defaultValue } control)
            return;

        CameraPropertyChoice? matchedChoice = null;
        int targetValue;
        if (CameraControlChoicesGroup.Visibility == Visibility.Visible &&
            CameraControlChoices.ItemsSource is CameraPropertyChoice[] choices)
        {
            matchedChoice = choices.FirstOrDefault(option => option.Value == defaultValue);
            if (matchedChoice is null)
                return;
            targetValue = matchedChoice.Value;
        }
        else
        {
            targetValue = Math.Clamp(defaultValue, control.Minimum, control.Maximum);
        }

        updatingCameraControls = true;
        CameraControlAuto.IsChecked = false;
        if (matchedChoice is not null)
            CameraControlChoices.SelectedItem = matchedChoice;
        else
            CameraControlValue.Value = targetValue;
        updatingCameraControls = false;
        UpdateCameraValueLabel();
        UpdateCameraControlState();
        await AccessCameraControlsAsync(new(control.Id, targetValue, false));
    }

    private void CameraControlChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingCameraControls)
            LoadCameraControl();
    }

    private void CameraControlAutoChanged(object sender, RoutedEventArgs e)
    {
        if (!updatingCameraControls)
            UpdateCameraControlState();
    }

    private void CameraControlChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingCameraControls)
            UpdateCameraControlState();
    }

    private void CameraControlValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!updatingCameraControls)
        {
            UpdateCameraValueLabel();
            UpdateCameraControlState();
        }
    }

    public sealed record CameraControlOption(CameraProperty Control, string Label);
}
