using CaptureRack.Audio;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

internal static class StudioMonitorPickers
{
    public static void ApplyDisplay(MonitorOptionsState state, ComboBox filter, ComboBoxItem defaultFilter,
        ComboBox aspect, ComboBoxItem defaultAspect, ComboBox matrix, ComboBoxItem defaultMatrix, bool refresh)
    {
        filter.IsEnabled = !state.DeinterlaceLocked;
        if (state.DeinterlaceLocked) filter.IsDropDownOpen = false;
        SelectTag(filter, state.EffectiveDeinterlace, defaultFilter, refresh);
        SelectTag(aspect, state.Aspect, defaultAspect, refresh);
        SelectTag(matrix, state.Matrix, defaultMatrix, refresh);
    }

    public static void SelectTag(ComboBox picker, string tag, ComboBoxItem fallback, bool refresh = true)
    {
        var target = picker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            ?? fallback;
        if (!refresh && ReferenceEquals(picker.SelectedItem, target)) return;
        picker.SelectedIndex = -1;
        picker.SelectedItem = target;
    }

    public static void ShowOutputs(ComboBox picker, ref bool updating, IReadOnlyList<PlaybackDevice> devices,
        string selectedId, string storedName, Func<string, string> localize)
    {
        var (choices, selected) = PlaybackDeviceChoices.Create(devices, selectedId, storedName,
            localize("AudioOutputDefault"), localize("AudioOutputUnavailable"));
        if (picker.ItemsSource is List<PlaybackDevice> old && old.SequenceEqual(choices) &&
            Equals(picker.SelectedItem, selected)) return;

        var previous = updating;
        updating = true;
        try
        {
            picker.ItemsSource = choices;
            picker.SelectedItem = selected;
        }
        finally { updating = previous; }
    }
}
