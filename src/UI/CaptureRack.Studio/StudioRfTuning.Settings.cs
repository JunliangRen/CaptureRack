using CaptureRack.App;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTuning
{
    private static readonly int[] OutputRates = [40, 20, 10, 5];

    private sealed record SwitchChoice(string Label, string? Pattern);
    private sealed record RateChoice(string Label, int Hardware, int Output);

    private uint SelectedFrequency => Hertz(FrequencyPreset, Frequency);
    private int SelectedRate => (int)Hertz(RatePreset, CustomRate);

    private static uint Hertz(ComboBox menu, NumberBox custom) =>
        RtlTuning.Hertz(menu.SelectedItem as RtlPreset, custom.Value);

    internal RfTuningSelection Selection
    {
        get
        {
            var rate = DddRate.SelectedItem as RateChoice;
            return new(Format.SelectedIndex, SelectedFrequency, SelectedRate, RtlMode.SelectedIndex == 0,
                rate?.Hardware ?? 40, rate?.Output ?? 40, TestRamp.IsChecked == true, (Sw401.SelectedItem as SwitchChoice)?.Pattern);
        }
    }

    internal void RestoreSettings(RfSettings savedSettings)
    {
        Format.SelectedIndex = Math.Clamp(savedSettings.FormatIndex, 0, 2);
        TestRamp.IsChecked = savedSettings.TestRamp;
        RtlMode.SelectedIndex = Math.Clamp(savedSettings.RtlModeIndex, 0, 1);
        Frequency.Value = Math.Clamp(savedSettings.RtlFrequencyHz, 1u, uint.MaxValue);
        CustomRate.Value = Math.Clamp(savedSettings.RtlSampleRateHz, 1, 3_200_000);
        var vga = Math.Clamp(savedSettings.RtlVgaIndex, 0, 8);
        VgaControl.Slider.Value = vga;
        ApplyRestoredSelections(savedSettings);
    }

    internal RfSettings WriteSettings(RfSettings savedSettings, int vgaIndex)
    {
        var freqCustom = FrequencyPreset.SelectedItem is RtlPreset { Hertz: 0 };
        var rateCustom = RatePreset.SelectedItem is RtlPreset { Hertz: 0 };
        return savedSettings with
        {
            FormatIndex = Format.SelectedIndex >= 0 ? Format.SelectedIndex : savedSettings.FormatIndex,
            DddRateMsps = (DddRate.SelectedItem as RateChoice)?.Output ?? savedSettings.DddRateMsps,
            Sw401 = (Sw401.SelectedItem as SwitchChoice)?.Pattern,
            TestRamp = TestRamp.IsChecked == true,
            RtlModeIndex = RtlMode.SelectedIndex >= 0 ? RtlMode.SelectedIndex : savedSettings.RtlModeIndex,
            RtlFrequencyHz = SelectedFrequency > 0 ? SelectedFrequency : savedSettings.RtlFrequencyHz,
            RtlCustomFrequency = freqCustom,
            RtlSampleRateHz = SelectedRate > 0 ? SelectedRate : savedSettings.RtlSampleRateHz,
            RtlCustomRate = rateCustom,
            RtlVgaIndex = vgaIndex
        };
    }

    internal void BindChoices(bool protocolV1, RfSettings savedSettings, Func<string, string> labels)
    {
        var currentPattern = (Sw401.SelectedItem as SwitchChoice)?.Pattern ?? savedSettings.Sw401;
        var swItems = SwitchChoices(labels("RfSwitchUnknown")).ToArray();
        Sw401.ItemsSource = swItems;
        Sw401.SelectedItem = swItems.FirstOrDefault(s => s.Pattern == currentPattern) ?? swItems[0];

        BindRates(protocolV1, savedSettings, labels);

        var freqPresets = RtlTuning.Frequencies(labels("RtlCustom"));
        var ratePresets = RtlTuning.Rates(labels("RtlDefaultRateFormat"), labels("RtlCustom"));

        var prevFreqPreset = FrequencyPreset.SelectedItem as RtlPreset;
        var prevRatePreset = RatePreset.SelectedItem as RtlPreset;
        FrequencyPreset.ItemsSource = freqPresets;
        RatePreset.ItemsSource = ratePresets;

        if (prevFreqPreset is not null)
            FrequencyPreset.SelectedItem = freqPresets.FirstOrDefault(p => p.Hertz == prevFreqPreset.Hertz) ?? freqPresets[0];
        else
            SelectFrequencyFromSaved(freqPresets, savedSettings);

        if (prevRatePreset is not null)
            RatePreset.SelectedItem = ratePresets.FirstOrDefault(p => p.Hertz == prevRatePreset.Hertz) ?? ratePresets[1];
        else
            SelectRateFromSaved(ratePresets, savedSettings);
    }

    private void ApplyRestoredSelections(RfSettings savedSettings)
    {
        if (Sw401.ItemsSource is SwitchChoice[] swItems)
            Sw401.SelectedItem = swItems.FirstOrDefault(s => s.Pattern == savedSettings.Sw401) ?? swItems[0];
        if (DddRate.ItemsSource is RateChoice[] rateItems)
            DddRate.SelectedItem = rateItems.FirstOrDefault(r => r.Output == savedSettings.DddRateMsps) ?? rateItems[0];
        if (FrequencyPreset.ItemsSource is RtlPreset[] freqPresets)
            SelectFrequencyFromSaved(freqPresets, savedSettings);
        if (RatePreset.ItemsSource is RtlPreset[] ratePresets)
            SelectRateFromSaved(ratePresets, savedSettings);
    }

    private void SelectFrequencyFromSaved(RtlPreset[] presets, RfSettings savedSettings)
    {
        var selected = RtlTuning.RestorePreset(presets, savedSettings.RtlFrequencyHz, savedSettings.RtlCustomFrequency, presets[0].Hertz);
        FrequencyPreset.SelectedItem = selected;
        if (selected.Hertz == 0)
            Frequency.Value = Math.Clamp(savedSettings.RtlFrequencyHz, 1u, uint.MaxValue);
    }

    private void SelectRateFromSaved(RtlPreset[] presets, RfSettings savedSettings)
    {
        var selected = RtlTuning.RestorePreset(presets, savedSettings.RtlSampleRateHz, savedSettings.RtlCustomRate, RfRecording.DefaultRtlSampleRate);
        RatePreset.SelectedItem = selected;
        if (selected.Hertz == 0)
            CustomRate.Value = Math.Clamp(savedSettings.RtlSampleRateHz, 1, 3_200_000);
    }

    internal void BindRates(bool protocolV1, RfSettings savedSettings, Func<string, string> localize)
    {
        int selected = (DddRate.SelectedItem as RateChoice)?.Output ?? savedSettings.DddRateMsps;
        if (selected is not (40 or 20 or 10 or 5))
            selected = 40;
        var rates = OutputRates.Select(output =>
        {
            int hardware = DomesdayOptions.HardwareRateMsps(protocolV1, output);
            string mode = localize(hardware == output ? "RfHardwareRate" : "RfSoftwareRate");
            return new RateChoice($"{output} MSPS · {mode}", hardware, output);
        }).ToArray();
        DddRate.ItemsSource = rates;
        DddRate.SelectedItem = rates.Single(rate => rate.Output == selected);
    }

    private static IEnumerable<SwitchChoice> SwitchChoices(string unknown)
    {
        yield return new(unknown, null);
        foreach (var (pattern, gain) in DomesdayOptions.Switches())
            yield return new($"{pattern} · ×{gain:F2}", pattern);
    }
}
