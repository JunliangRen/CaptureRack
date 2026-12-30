using System;
using CaptureRack.Monitoring.Session;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

// Both acceptance hosts inspect the rendered control tree through this same fixture.
internal static class StudioWindowContract
{
    internal static void CheckTestSignalRack(FrameworkElement header, Func<string, string> label, bool writing)
    {
        // Uno may not register the flyout children in the header namescope until the first open.
        // Inspect the original controls without opening the menu, which would refresh the badges.
        if (header.FindName("QuickSourceButton") is not Button { Flyout: Flyout { Content: Panel menu } } trigger)
            throw new InvalidDataException("The source picker or its menu is missing.");
        T MenuPart<T>(string name) where T : FrameworkElement =>
            menu.Children.OfType<T>().Single(child => child.Name == name);
        var title = label("BackendTestSignalName");
        var list = MenuPart<ItemsControl>("SourceRackList");
        if (header.FindName("ConfigurationSummary") is not TextBlock summary || summary.Text != title ||
            header.FindName("QuickSourceIcon") is not FontIcon icon || icon.Glyph != StudioSourceCatalog.TestSignal.Icon ||
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(trigger) != $"{label("Capture")} \u00B7 {title}" ||
            MenuPart<TextBlock>("SourceRackHeading").Text != label("SourceRackHeading") ||
            list.IsEnabled || MenuPart<TextBlock>("SourceRackLockNotice").Visibility != Visibility.Visible)
            throw new InvalidDataException("The test-signal header, accessible name or preview lock changed.");
        var rows = ((System.Collections.IEnumerable)list.ItemsSource).Cast<object>().ToArray();
        if (rows.Length != 6) throw new InvalidDataException("The source menu lost a workspace.");
        string Read(object row, string key) => row.GetType().GetProperty(key)!.GetValue(row)!.ToString()!;
        foreach (var source in StudioSourceCatalog.All.Where(s => s.Support != StudioSourceSupport.Native))
        {
            var row = rows.Single(r => Read(r, "BackendId") == source.Id);
            var badge = source == StudioSourceCatalog.Audio ? label("SourceStatusPlanned") :
                source == StudioSourceCatalog.TestSignal && writing ? label("RecordingClock") : "";
            if (Read(row, "Name") != label(source.Name) || Read(row, "Subtitle") != label(source.Description) ||
                Read(row, "BadgeText") != badge || Read(row, "BadgeVisibility") != (badge == "" ? "Collapsed" : "Visible"))
                throw new InvalidDataException($"Incorrect source row for {source.Id} while writing={writing}.");
        }
    }

    internal static void CheckRootShortcuts(UIElement root, bool hasSettingsBack)
    {
        if (root.KeyboardAcceleratorPlacementMode != KeyboardAcceleratorPlacementMode.Hidden ||
            ToolTipService.GetToolTip(root) != null)
            throw new InvalidDataException("A window shortcut can obscure the hovered control's own tooltip.");
        var keys = root.KeyboardAccelerators.Select(binding => (binding.Key, binding.Modifiers)).ToArray();
        if (keys.Length != (hasSettingsBack ? 16 : 15) || keys.Distinct().Count() != keys.Length ||
            root.KeyboardAccelerators.Any(binding => !binding.IsEnabled) ||
            keys.Contains((Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Menu)) != hasSettingsBack)
            throw new InvalidDataException("Window shortcuts changed while hiding their automatic tooltips.");
    }

    internal static async Task CheckInspectorKeysAsync(FrameworkElement root, Func<StudioShortcut, bool> invoke,
        Func<Func<bool>, string, Task> until)
    {
        root.UpdateLayout();
        bool Open() => FindVisible(root, "InspectorPanel") != null;
        bool initial = Open();
        if (!invoke(StudioShortcut.Inspector)) throw new InvalidDataException("Inspector shortcut rejected.");
        await until(() => Open() != initial, "Ctrl+I changed the inspector");
        root.UpdateLayout();
        bool overlay = FindVisible(root, "InspectorScrim") != null;
        bool escaped = invoke(StudioShortcut.Escape);
        if (escaped != overlay)
        {
            var popups = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot);
            throw new InvalidDataException($"Escape handled={escaped} at {root.ActualWidth}, initial={initial}, overlay={overlay}, " +
                $"open popups: {string.Join(", ", popups.Select(p => p.Child?.GetType().Name))}.");
        }
        if (!overlay && !invoke(StudioShortcut.Inspector))
            throw new InvalidDataException("Ctrl+I did not restore the inspector.");
        await until(() => Open() == initial, "restored inspector");
    }

    internal static bool ShowsArrangedScopeRasters(Image waveform, Image vector)
    {
        if (waveform.ActualWidth <= 0 || waveform.ActualHeight <= 0 || vector.ActualWidth <= 0 || vector.ActualHeight <= 0)
            return false;
        var expected = CaptureRack.DeckLink.VideoScopeRaster.FromDisplay(waveform.ActualWidth, waveform.ActualHeight,
            Math.Min(vector.ActualWidth, vector.ActualHeight), waveform.XamlRoot.RasterizationScale);
        return waveform.Source is WriteableBitmap wave && wave.PixelWidth == expected.WaveWidth && wave.PixelHeight == expected.WaveHeight &&
            vector.Source is WriteableBitmap chroma && chroma.PixelWidth == expected.VectorSize && chroma.PixelHeight == expected.VectorSize;
    }

    internal static void CheckDestination(FrameworkElement card, bool editable, Func<string, string> localize)
    {
        var path = (TextBox)card.FindName("OutputPath");
        var reel = (TextBox)card.FindName("RecordingLabelBox");
        var browse = (Button)card.FindName("BrowseButton");
        if (path.Header != null)
            throw new InvalidDataException($"Duplicate heading on the destination path: {path.Header}.");
        if (path.IsEnabled != editable || reel.IsEnabled != editable || browse.IsEnabled != editable)
            throw new InvalidDataException($"Expected destination controls editable={editable}.");
        void Check(string actual, string key)
        {
            if (string.IsNullOrWhiteSpace(actual) || actual != localize(key))
                throw new InvalidDataException($"Unexpected destination label for {key}: '{actual}'.");
        }
        Check(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(path), "Folder");
        Check(path.PlaceholderText, "ChooseFolder");
        Check(reel.PlaceholderText, "RecordingLabelPlaceholder");
        Check(((TextBlock)card.FindName("RecordingLabelHeading")).Text, "RecordingLabelHeading");
        Check(((TextBlock)card.FindName("BrowseLabel")).Text, "Browse");
        Check(((TextBlock)card.FindName("OutputHeading")).Text, "Output");
        Check(((TextBlock)card.FindName("OutputHelpText")).Text, "OutputHelp");
    }

    internal static void CheckHiFiLayout(Grid picture, bool focus)
    {
        var expected = focus ? Visibility.Visible : Visibility.Collapsed;
        if (picture.Visibility != expected)
            throw new InvalidOperationException($"Hi-Fi picture slot: expected {expected}, got {picture.Visibility}");
    }

    internal static void CheckEncodingRestart(FrameworkElement card, bool save, bool legacy = false)
    {
        var format = (ComboBox)card.FindName("RecordingOutputPicker");
        var video = (ComboBox)card.FindName("VideoCodecPicker");
        var audio = (ComboBox)card.FindName("AudioCodecPicker");
        var bitrate = (TextBox)card.FindName("RecordingBitrateBox");
        var level = (TextBox)card.FindName("RecordingLevelBox");
        var deinterlace = (CheckBox)card.FindName("RecordingDeinterlaceBox");
        if (format.SelectedIndex != 0) throw new InvalidDataException("Expected device-native recording on launch.");
        format.SelectedIndex = 1;
        if (save)
        {
            video.SelectedItem = video.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "H264"));
            audio.SelectedIndex = 2;
            bitrate.Text = "23750";
            level.Text = "4.1";
            deinterlace.IsChecked = true;
            format.SelectedIndex = 0;
            return;
        }

        var output = ((ComboBoxItem)video.SelectedItem).Tag;
        bool expectedDeinterlace = !legacy;
        if (!Equals(output, legacy ? "Ffv1" : "H264") || audio.SelectedIndex != 2 ||
            bitrate.Text != (legacy ? "" : "23750") || level.Text != (legacy ? "" : "4.1") ||
            deinterlace.IsChecked != expectedDeinterlace)
            throw new InvalidDataException($"Restored {output}, audio {audio.SelectedIndex}, {bitrate.Text}, {level.Text}, {deinterlace.IsChecked}");
    }

    internal static async Task CheckEncodingPresetsAsync(FrameworkElement card, Action<Button> press,
        Func<Func<bool>, string, Task> until)
    {
        var format = (ComboBox)card.FindName("RecordingOutputPicker");
        var video = (ComboBox)card.FindName("VideoCodecPicker");
        var bitrate = (TextBox)card.FindName("RecordingBitrateBox");
        var level = (TextBox)card.FindName("RecordingLevelBox");
        var error = (Border)card.FindName("RecordingBitrateErrorBanner");
        var buttons = new[] { "BitratePresetAutoBtn", "BitratePreset15Btn", "BitratePreset25Btn", "BitratePreset50Btn" }
            .Select(name => (Button)card.FindName(name)).ToArray();
        int initialFormat = format.SelectedIndex, initialVideo = video.SelectedIndex;
        string initialRate = bitrate.Text, initialLevel = level.Text;
        void Select(string tag) => video.SelectedItem = video.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, tag));
        bool Highlight(int index) => buttons.Select(b => b.FontWeight.Weight).SequenceEqual(
            buttons.Select((_, i) => i == index ? Microsoft.UI.Text.FontWeights.SemiBold.Weight : Microsoft.UI.Text.FontWeights.Normal.Weight));
        try
        {
            format.SelectedIndex = 1;
            Select("Mpeg2");
            await until(() => bitrate.PlaceholderText == "12000" && buttons[0].Content?.ToString()?.Contains("12") == true, "MPEG-2 default rate");
            level.Text = "4.1";
            Select("H264");
            await until(() => level.Text == "" && bitrate.PlaceholderText == "8000" && buttons[0].Content?.ToString()?.Contains('8') == true, "H.264 default and codec level");
            string[] values = ["", "15000", "25000", "50000"];
            for (int i = 1; i <= values.Length; i++)
            {
                int index = i % values.Length;
                press(buttons[index]);
                await until(() => bitrate.Text == values[index] && Highlight(index), "bitrate preset " + index);
            }
            bitrate.Text = "23000";
            await until(() => Highlight(-1) && error.Visibility == Visibility.Collapsed, "custom bitrate");
            bitrate.Text = "bad";
            await until(() => error.Visibility == Visibility.Visible, "invalid bitrate");
            press(buttons[0]);
            await until(() => error.Visibility == Visibility.Collapsed && Highlight(0), "restored default bitrate");
        }
        finally
        {
            video.SelectedIndex = initialVideo;
            bitrate.Text = initialRate;
            level.Text = initialLevel;
            format.SelectedIndex = initialFormat;
        }
    }

    internal static void CheckRfDeviceScan(FrameworkElement card, bool scanning, string caption, string device, string copy)
    {
        var button = (Button)card.FindName("CopyDiagnosticsButton");
        var ring = (ProgressRing)card.FindName("RefreshRing");
        var icon = (FontIcon)card.FindName("RefreshIcon");
        if (((TextBlock)card.FindName("RefreshLabel")).Text != caption || ring.IsActive != scanning ||
            (ring.Visibility == Visibility.Visible) != scanning || (icon.Visibility == Visibility.Visible) == scanning ||
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName((ComboBox)card.FindName("DeviceBox")) != device ||
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) != copy ||
            !Equals(ToolTipService.GetToolTip(button), copy))
            throw new InvalidDataException($"Unexpected RF source controls for {caption}.");
    }

    internal static async Task CheckQcStagesAsync(TextBlock caption, string[] expected, Func<Task> check)
    {
        var seen = new System.Collections.Generic.List<string>();
        long token = caption.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            if (expected.Contains(caption.Text)) seen.Add(caption.Text);
        });
        try { await check(); }
        finally { caption.UnregisterPropertyChangedCallback(TextBlock.TextProperty, token); }
        if (!seen.Distinct().SequenceEqual(expected))
            throw new InvalidDataException($"QC stages: {string.Join(" | ", seen)}; expected {string.Join(" | ", expected)}.");
    }

    internal static async Task CheckRfFieldHoldAsync(ComboBox picker, Button previous, Button next, Button reset, Func<long> position,
        Func<int> renderedMode, Action<Button> press, Func<Func<bool>, string, Task> until)
    {
        async Task Select(int mode)
        {
            picker.SelectedIndex = mode;
            await until(() => renderedMode() == mode && reset.Visibility == Visibility.Collapsed && next.IsEnabled,
                "manually selected RF field view " + mode);
        }
        foreach (int mode in new[] { 0, 1 })
        {
            await Select(mode);
            press(next);
            await until(() => picker.SelectedIndex is 2 or 3 && picker.SelectedIndex == renderedMode() &&
                reset.Visibility == Visibility.Visible && reset.IsEnabled, "stepping updates the selector and held frame");
            if (mode == 0)
            {
                int firstMode = renderedMode();
                long firstSample = position();
                await until(() => next.IsEnabled, "ready to search the adjacent pair");
                press(next);
                await until(() => position() > firstSample && renderedMode() == 5 - firstMode &&
                    picker.SelectedIndex == renderedMode() && previous.IsEnabled, "field step across a pair boundary");
                press(previous);
                await until(() => position() == firstSample && renderedMode() == firstMode &&
                    picker.SelectedIndex == firstMode && reset.IsEnabled, "return to the original field sample");
            }
            press(reset);
            await until(() => picker.SelectedIndex == mode && renderedMode() == mode &&
                reset.Visibility == Visibility.Collapsed, "restoring RF field view " + mode);
        }
        await Select(0);
        press(next);
        await until(() => reset.Visibility == Visibility.Visible && next.IsEnabled, "temporary RF field hold");
        await Select(1); // An explicit choice cancels the pending restoration.
        foreach (int mode in new[] { 2, 3 })
        {
            await Select(mode);
            press(next);
            await until(() => renderedMode() == 5 - mode && picker.SelectedIndex == renderedMode() &&
                reset.Visibility == Visibility.Collapsed && next.IsEnabled, "step from an explicitly selected RF field");
        }
        await Select(0);
    }

    internal static void CheckMonitorBindings(FrameworkElement options, FrameworkElement settings, Func<double> gain,
        Func<StudioShortcut, bool> shortcut)
    {
        FrameworkElement Part(string name)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            return (FrameworkElement)(options.GetType().GetField(name, flags)?.GetValue(options)
                ?? options.GetType().GetProperty(name, flags)?.GetValue(options)
                ?? options.FindName(name) ?? throw new InvalidDataException(name));
        }

        static string Tag(ComboBox picker) => (picker.SelectedItem as ComboBoxItem)?.Tag as string
            ?? throw new InvalidDataException($"No selection in {picker.Name}");
        foreach (var name in new[] { "Aspect", "Matrix", "Deinterlace" })
        {
            var toolbar = (ComboBox)Part($"Preview{name}Picker");
            var page = (ComboBox)settings.FindName($"Settings{name}Picker");
            static (object Tag, object Content)[] Choices(ComboBox picker) =>
                picker.Items.OfType<ComboBoxItem>().Select(item => (item.Tag, item.Content)).ToArray();
            if (!Choices(toolbar).SequenceEqual(Choices(page)))
                throw new InvalidDataException($"Inconsistent {name} choices");
            if (toolbar.IsEnabled != page.IsEnabled)
                throw new InvalidDataException($"Inconsistent {name} availability");
            if (!toolbar.IsEnabled) continue;
            var original = toolbar.SelectedIndex;
            var alternate = original == 0 ? 1 : 0;
            var tag = Tag(toolbar);
            try
            {
                toolbar.SelectedIndex = alternate;
                if (Tag(page) != Tag(toolbar) || Tag(page) == tag)
                    throw new InvalidDataException($"Toolbar {name} did not reach Settings");
                page.SelectedItem = page.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, tag));
                if (Tag(toolbar) != tag || Tag(page) != tag)
                    throw new InvalidDataException($"Settings {name} did not reach the toolbar");
            }
            finally { toolbar.SelectedIndex = original; }
        }

        var slider = (Slider)Part("AudioMonitorVolumeSlider");
        var text = (TextBlock)Part("AudioMonitorVolumeText");
        var previous = slider.Value;
        try
        {
            foreach (var percent in new[] { 0, 37, 100 })
            {
                slider.Value = percent;
                if (slider.Value != percent || text.Text != $"{percent}%" || gain() != percent / 100d)
                    throw new InvalidDataException($"Unexpected monitor volume {slider.Value}, {text.Text}, gain {gain()}");
            }
            var mute = (Button)Part("AudioMonitorMuteButton");
            if (!mute.Focus(FocusState.Keyboard)) throw new InvalidDataException("Cannot focus monitor mute");
            string Name() => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(mute);
            var initial = Name();
            if (!shortcut(StudioShortcut.Mute) || Name() == initial ||
                !shortcut(StudioShortcut.Mute) || Name() != initial || gain() != 1)
                throw new InvalidDataException("Mute did not toggle and restore monitoring at the same gain");
        }
        finally { slider.Value = previous; }
    }

    internal static void CheckDeinterlace(ComboBox preview, ComboBox settings, bool locked, string preference)
    {
        foreach (var picker in new[] { preview, settings })
        {
            string? tag = (picker.SelectedItem as ComboBoxItem)?.Tag as string;
            if (picker.IsEnabled == locked || tag != (locked ? "Off" : preference) || locked && picker.IsDropDownOpen)
                throw new InvalidDataException($"{picker.Name}: enabled={picker.IsEnabled}, selected={tag}, locked={locked}, preference={preference}.");
        }
    }

    internal static void CheckPlaceholder(FrameworkElement view, bool visible, bool waiting,
        string? title = null, string? hint = null, string? action = null, bool openFile = false)
    {
        var ring = (ProgressRing)view.FindName("PreviewPlaceholderSpinner");
        var icon = (FontIcon)view.FindName("PreviewPlaceholderIcon");
        if ((view.Visibility == Visibility.Visible) != visible || ring.IsActive != waiting ||
            (ring.Visibility == Visibility.Visible) != waiting || (icon.Visibility == Visibility.Visible) == waiting)
            throw new InvalidDataException($"Placeholder visibility {view.Visibility}, spinner {ring.Visibility}/{ring.IsActive}, icon {icon.Visibility}.");
        if (!visible) return;
        var button = (Button)view.FindName("PlaceholderStartButton");
        string Text(string name) => ((TextBlock)view.FindName(name)).Text;
        if (Text("PreviewPlaceholderText") != title || Text("PreviewPlaceholderHint") != hint ||
            (button.Visibility == Visibility.Visible) != (action != null) ||
            action != null && (!button.IsEnabled || Text("PlaceholderStartLabel") != action ||
                ((FontIcon)view.FindName("PlaceholderStartIcon")).Glyph != (openFile ? "\uE8E5" : "\uE768")))
            throw new InvalidDataException($"Unexpected placeholder '{Text("PreviewPlaceholderText")}' / '{Text("PreviewPlaceholderHint")}' / '{Text("PlaceholderStartLabel")}' ({button.Visibility}, {button.IsEnabled}).");
    }

    internal static string[] RfChipValues(FrameworkElement root) =>
        FindVisible(root, "Chips") is ItemsControl chips
            ? chips.Items.Cast<object>().Select(item => (string)item.GetType().GetProperty("Value")!.GetValue(item)!).ToArray()
            : [];

    internal static async Task CheckRfInputRateAsync(FrameworkElement root, string rate, Func<Func<bool>, string, Task> until)
    {
        var view = (UserControl)FindVisible(root, "RfMeasurements")!;
        var button = (Button)view.Content;
        var flyout = (Flyout)button.Flyout;
        flyout.ShowAt(button);
        try
        {
            await until(() => ((TextBlock)view.FindName("RfReading")).Text.EndsWith($"Input {rate} MSPS"),
                "input sample rate in open RF measurement details: " + rate);
        }
        finally { flyout.Hide(); }
    }

    private static async Task CheckSampleTipAsync(FrameworkElement root, string expected, Func<Func<bool>, string, Task> until)
    {
        if (Environment.GetEnvironmentVariable("CAPTURERACK_RF_CLOCK_BASELINE") == "1") return;
        if (FindVisible(root, "RfPlaybackTime") is not TextBlock clock || ToolTipService.GetToolTip(clock) is not ToolTip tip)
            throw new InvalidDataException("RF sample tooltip missing from the playback clock.");
        try
        {
            tip.IsOpen = true;
            await until(() => tip.IsOpen && Equals(tip.Content, expected), "RF clock tooltip: " + expected);
        }
        finally { tip.IsOpen = false; }
    }

    internal static async Task CheckRfMeterFilesAsync(FrameworkElement root, FrameworkElement scope, string folder, Func<string, Task> open,
        Action<Button> press, Func<Func<bool>, string, Task> until)
    {
        var iqPath = Path.Combine(folder, "rails_1.024msps.cu8");
        var adcPath = Path.Combine(folder, "rails_20msps.s16");
        using (var iq = new BinaryWriter(File.Create(iqPath)))
        using (var adc = new BinaryWriter(File.Create(adcPath)))
        {
            for (int i = 0; i < 2048; i++)
            {
                iq.Write((byte)255); iq.Write((byte)144);
                iq.Write((byte)96); iq.Write((byte)0);
                adc.Write((short)8192); adc.Write((short)-16384);
            }
        }
        bool Matches(string name, string channel, double high, double low, bool highClip, bool lowClip)
        {
            if (FindVisible(root, name) is not UserControl meter ||
                ((TextBlock)meter.FindName("Channel")).Text != channel) return false;
            var canvas = (Canvas)((Viewbox)meter.FindName("MeterViewbox")).Child;
            double FillAt(double y) => canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
                .Single(bar => Canvas.GetTop(bar) == y && bar.Clip != null).Clip.Rect.Height;
            var heldHigh = (FrameworkElement)meter.FindName("HoldHigh");
            var heldLow = (FrameworkElement)meter.FindName("HoldLow");
            bool Badge(string part, bool clipped, string idle)
            {
                var label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName((Button)meter.FindName(part));
                return clipped ? string.Concat(label.Where(char.IsDigit)) == "2048" : label == idle;
            }
            return Math.Abs(FillAt(0) - high) < .02 && Math.Abs(FillAt(100) - low) < .02 &&
                Math.Abs(Canvas.GetTop(heldHigh) - (100 - high)) < .02 &&
                Math.Abs(Canvas.GetTop(heldLow) + heldLow.Height - (100 + low)) < .02 &&
                Badge("High", highClip, "Positive CLIP") && Badge("Low", lowClip, "Negative CLIP");
        }
        bool Summary(string span, string rate, string clips) =>
            FindVisible(root, "RfPeakSpan") is TextBlock text && text.Text == span &&
            RfChipValues(root).Take(2).SequenceEqual(new[] { rate + " MSPS", clips });

        var selector = (ComboBox)scope.FindName("RfScopeSource");
        var legend = (FrameworkElement)scope.FindName("RfLegendPanel");
        var firstLabel = (TextBlock)scope.FindName("RfLegendALabel");
        var secondChannel = (FrameworkElement)scope.FindName("RfLegendBPanel");
        void CheckLegend(bool iq)
        {
            var second = iq ? Visibility.Visible : Visibility.Collapsed;
            var panel = iq && selector.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (legend.Visibility != panel || secondChannel.Visibility != second || firstLabel.Text != (iq ? "I" : "ADC"))
                throw new InvalidDataException("Incorrect scope legend for the selected signal and input channels.");
        }
        async Task CheckIqAsync()
        {
            await open(iqPath);
            await CheckSampleTipAsync(root, "0 / 4,096 I/Q pairs", until);
            await until(() => Summary("159 / 144", "1.024", "4,096"), "I/Q footer span, rate and combined rail count");
            await until(() => Matches("RfMeterA", "I", 100, 25, true, false) &&
                Matches("RfMeterB", "Q", 1600d / 127, 100, false, true), "independent I/Q fills, peak holds and clip badges");
        }
        await CheckIqAsync();
        CheckLegend(true);
        selector.SelectedIndex = 5;
        CheckLegend(true);
        selector.SelectedIndex = 0;
        CheckLegend(true);
        var iMeter = (UserControl)FindVisible(root, "RfMeterA")!;
        press((Button)iMeter.FindName("High"));
        await until(() => Matches("RfMeterA", "I", 100, 25, false, false) &&
            Matches("RfMeterB", "Q", 1600d / 127, 100, false, true), "clearing the I clip preserves the Q clip and levels");
        await open(adcPath);
        await CheckSampleTipAsync(root, "0 / 4,096 samples", until);
        await until(() => Summary("384", "20", "0"), "ADC footer span, rate and reset rail count");
        CheckLegend(false);
        await CheckRfInputRateAsync(root, "20", until);
        await until(() => FindVisible(root, "RfMeterB") == null &&
            Matches("RfMeterA", "ADC", 12800d / 511, 50, false, false), "mono rail after resetting I/Q peaks and clips");
        await CheckIqAsync();
    }

    internal static async Task SwitchDecoderDuringDropoutAsync(FrameworkElement scope, NumberBox threads, Func<long> position,
        Func<object?> bitmap, Func<bool> hasTrace, Func<Func<bool>, string, Task> until)
    {
        // The fixture contains 1.92 seconds of valid PAL before three seconds of silence.
        await until(() => position() >= 40_000_000 && bitmap() != null && hasTrace(), "PAL picture at start of gap");
        var retained = bitmap();
        var range = (TextBlock)scope.FindName("RfScopeValue");
        if (string.IsNullOrEmpty(range.Text)) throw new InvalidDataException("Missing range before decoder replacement.");
        var previous = CurrentDecoder(scope) ?? throw new InvalidDataException("Missing decoder before the PAL switch.");
        int finalThreads = threads.Value == 2 ? 3 : 2;
        threads.Value = 1;
        threads.Value = finalThreads;
        if (CurrentDecoder(scope) != previous)
            throw new InvalidDataException("An intermediate selection replaced the decoder before the selector could close.");
        await until(() => CurrentDecoder(scope) is { } next && next != previous && UsesThreads(next, finalThreads),
            "only the last decoder selection runs after the UI turn");
        await Task.Delay(75);
        if (!ReferenceEquals(bitmap(), retained) || !hasTrace() || string.IsNullOrEmpty(range.Text))
            throw new InvalidDataException("Switching video decoder blanked the last picture or its waveform before lock timed out.");
    }

    private const System.Reflection.BindingFlags DecoderMembers =
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    private static object? CurrentDecoder(FrameworkElement scope)
    {
        var session = scope.GetType().GetField("decoderSession", DecoderMembers)!.GetValue(scope);
        return session?.GetType().GetProperty("Current", DecoderMembers)!.GetValue(session);
    }

    private static bool UsesThreads(object decoder, int count) =>
        decoder.GetType().GetProperty("Options", DecoderMembers)!.GetValue(decoder) is VHSDecode.Preview.RealtimePreviewOptions options
        && options.DecodeThreads == count;

    internal static async Task SeekPlayingVideoAsync(FrameworkElement scope, NumberBox threads,
        Action<long> seek, Func<long> position, Func<bool> playing,
        Func<object?> bitmap, Func<bool> hasTrace, Func<Func<bool>, string, Task> until)
    {
        // Switch and jump twice on the same dispatcher turn, ending inside the three-second PAL gap.
        var original = CurrentDecoder(scope) ?? throw new InvalidDataException("Missing decoder before the PAL seek.");
        int requested = threads.Value == 2 ? 3 : 2;
        threads.Value = requested;
        seek(120_000_000);
        seek(44_000_000);
        await until(() => playing() && position() is > 44_000_000 and < 60_000_000, "playing from last seek inside PAL gap");
        var destination = CurrentDecoder(scope);
        if (destination == null || destination == original || !UsesThreads(destination, requested))
            throw new InvalidDataException("The destination decoder did not use the requested thread count.");
        if (bitmap() == null)
            throw new InvalidDataException("A playing seek blanked the picture before the replacement decoder timed out.");
        if (hasTrace())
            throw new InvalidDataException("The RF scope still shows a signal line from the previous file position.");
        var range = (TextBlock)scope.FindName("RfScopeValue");
        var selector = (ComboBox)scope.FindName("RfScopeSource");
        bool staleRange = !string.IsNullOrEmpty(range.Text);
        if (Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK") is { Length: > 0 } directory)
            File.WriteAllText(Path.Combine(directory, "rf-seek-scope.json"), JsonSerializer.Serialize(new { staleRange }));
        foreach (var signal in new[] { RfScopeSignal.ChromaU, RfScopeSignal.ChromaV, RfScopeSignal.Luma })
        {
            selector.SelectedIndex = (int)signal;
            if (bitmap() == null || hasTrace() || !string.IsNullOrEmpty(range.Text))
                throw new InvalidDataException($"Switching to {signal} reused the old position or cleared the held picture.");
        }
        await until(() => playing() && bitmap() == null && !hasTrace(), "held seek picture expires during sustained loss");
        if (CurrentDecoder(scope) != destination)
            throw new InvalidDataException("A queued switch replaced the destination decoder.");
        seek(108_000_000);
        await until(() => playing() && position() >= 108_000_000 && bitmap() != null && hasTrace(),
            "picture and waveform reacquired at new file position");
        if (string.IsNullOrEmpty(range.Text)) throw new InvalidDataException("Missing range after reacquisition.");
    }

    internal static async Task SeekPlayingVideoToEndAsync(long end, Action<long> seek, Func<Task> play, Func<long> position,
        Func<bool> stopped, Func<bool> hasPicture, Func<bool> hasTrace, Func<Func<bool>, string, Task> until)
    {
        seek(end);
        await until(() => stopped() && position() == end, "stopped at explicit end seek");
        if (hasPicture() || hasTrace())
            throw new InvalidDataException("An explicit end seek presented a field from before the requested position.");
        await play();
        await until(() => !stopped() && position() > 0 && position() < end / 2 && hasPicture() && hasTrace(),
            "play after explicit end seek restarts and decodes from the beginning");
    }

    internal static void CheckPcmReselection(Button pcm, Microsoft.UI.Xaml.Shapes.Polyline trace,
        Microsoft.UI.Xaml.Shapes.Polyline hold, Action<Button> press)
    {
        var plotted = trace.Points.ToArray();
        var peaks = hold.Points.ToArray();
        if (plotted.Length == 0 || peaks.Length == 0 || pcm.FontWeight.Weight != Microsoft.UI.Text.FontWeights.SemiBold.Weight)
            throw new InvalidDataException("Expected a selected PCM spectrum with a trace and peak hold.");
        press(pcm);
        if (!trace.Points.SequenceEqual(plotted) || !hold.Points.SequenceEqual(peaks))
            throw new InvalidDataException("Reselecting PCM changed the trace or its peak hold.");
    }

    internal static async Task SeekPlayingHiFiAsync(Action<long> seek, Func<long> position, Func<bool> playing,
        Func<bool> hasStereo, Func<bool> silent, Func<Func<bool>, string, Task> until)
    {
        await until(() => playing() && hasStereo(), "both Hi-Fi channels and their PCM spectrum before seek");
        seek(16_000_000);
        await until(() => playing() && position() is >= 16_000_000 and < 28_800_000 && silent(),
            "seeking into carrier loss clears both audio levels and the PCM trace");
        seek(30_400_000);
        await until(() => playing() && position() >= 30_400_000 && hasStereo(),
            "both audio levels and the PCM trace reacquired on the same reader");
    }

    internal static async Task CheckRfNonVideoSwitchesAsync(ComboBox family, Func<ComboBox> vhsProfile,
        Func<bool> hasAudio, Func<bool> hasPicture, Func<bool> decodedScopesCleared, Func<bool> stillPlaying,
        Func<Func<bool>, string, Task> until)
    {
        foreach (bool audioOnly in new[] { true, false })
        {
            family.SelectedIndex = audioOnly ? 4 : 0;
            if (audioOnly) vhsProfile().SelectedIndex = 2;
            // Both desktops apply a new decoder on the next UI turn so the selector can close.
            await Task.Delay(75);
            if (hasAudio() != audioOnly || hasPicture() || !decodedScopesCleared() || !stillPlaying())
                throw new InvalidDataException($"Stale decoded output or stopped playback after selecting {(audioOnly ? "VHS Hi-Fi" : "RF only")}.");
            if (!audioOnly)
            {
                // Select two audio decoders and retire both before the dispatcher next paints.
                family.SelectedIndex = 3;
                family.SelectedIndex = 4;
                vhsProfile().SelectedIndex = 2;
            }
            family.SelectedIndex = 1;
            await until(() => !hasAudio() && hasPicture() && stillPlaying(), "CVBS relock on the same reader after track changes");
        }
    }

    internal static string WritePalWithDropout(string folder)
    {
        string path = Path.Combine(folder, "pal_gap_20msps.s16");
        using var stream = File.Create(path);
        var block = MemoryMarshal.AsBytes(CompositeFixture.Generate(true).AsSpan());
        for (int i = 0; i < 12; i++) stream.Write(block);
        stream.Seek(3L * 20_000_000 * sizeof(short), SeekOrigin.Current);
        for (int i = 0; i < 32; i++) stream.Write(block);
        return path;
    }

    internal static async Task CheckRfFilePickerAsync(FrameworkElement picker, string directory,
        Func<string, Task> open, string idle, string busy)
    {
        var button = (Button)picker.FindName("RfOpenFile");
        var icon = (FontIcon)picker.FindName("RfOpenFileIcon");
        var ring = (ProgressRing)picker.FindName("RfOpenFileSpinner");
        var label = (TextBlock)picker.FindName("RfOpenFileLabel");
        var path = (TextBlock)picker.FindName("PlaybackFilePath");
        void CheckIdle(string? expected)
        {
            if (ring.IsActive || ring.Visibility != Visibility.Collapsed || icon.Visibility != Visibility.Visible ||
                label.Text != idle || !button.IsEnabled || (expected == null ? path.Visibility != Visibility.Collapsed :
                    path.Visibility != Visibility.Visible || path.Text != expected || !path.IsTextSelectionEnabled))
                throw new InvalidOperationException("RF file picker idle state: " + label.Text + " / " + path.Text);
        }

        CheckIdle(null);
        var clip = Path.Combine(directory, "picker_20msps.s16");
        File.WriteAllBytes(clip, new byte[8192]);
        // Observe the actual ring transitions even when the file probe finishes synchronously.
        var starts = new List<(string Label, Visibility Icon, Visibility Spinner)>();
        var token = ring.RegisterPropertyChangedCallback(ProgressRing.IsActiveProperty, (_, _) =>
        {
            if (ring.IsActive) starts.Add((label.Text, icon.Visibility, ring.Visibility));
        });
        try
        {
            await open(clip);
            CheckIdle(clip);
            await open(Path.Combine(directory, "missing-" + Guid.NewGuid() + ".s16"));
            CheckIdle(clip);
            var damaged = Path.Combine(directory, "damaged.ldf");
            File.WriteAllBytes(damaged, [0, 1, 2, 3]);
            await open(damaged);
            CheckIdle(clip);
            var next = Path.Combine(directory, "retry_20msps.raw");
            File.WriteAllBytes(next, new byte[8192]);
            await open(next);
            CheckIdle(next);
            if (starts.Count != 4 || starts.Any(s => s != (busy, Visibility.Collapsed, Visibility.Visible)))
                throw new InvalidOperationException("RF file picker busy transitions: " + string.Join(", ", starts));
        }
        finally { ring.UnregisterPropertyChangedCallback(ProgressRing.IsActiveProperty, token); }
    }

    internal static async Task CheckFullscreenListeningAsync(FrameworkElement commands, Button options,
        Action<Button> press, Func<Func<bool>, string, Task> until)
    {
        var mute = (Button)commands.FindName("AudioMuteButton");
        var icon = (FontIcon)commands.FindName("AudioMuteIcon");
        var badge = (FrameworkElement)commands.FindName("AudioRouteText");
        bool Matches(string glyph) => mute.Visibility == Visibility.Visible && mute.IsEnabled && icon.Glyph == glyph &&
            badge.Visibility == Visibility.Collapsed && ToolTipService.GetToolTip(options) is string label && label.Length > 0 &&
            Equals(ToolTipService.GetToolTip(mute), label) && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(mute) == label;
        await until(() => Matches("\uE767"), "fullscreen listening on the selected stereo track");
        var onLabel = ToolTipService.GetToolTip(mute);
        press(mute);
        await until(() => Matches("\uE74F") && !Equals(ToolTipService.GetToolTip(mute), onLabel), "mute from fullscreen");
        press(mute);
        await until(() => Matches("\uE767") && Equals(ToolTipService.GetToolTip(mute), onLabel), "restore fullscreen listening");
    }

    internal static async Task CheckRfFullscreenStepsAsync(FrameworkElement commands, long anchor, Func<long> position,
        Func<int> renderedMode, Action<Button> press, Action<bool> sendArrow, Func<Func<bool>, string, Task> until)
    {
        var next = (Button)commands.FindName("StepForwardButton");
        var previous = (Button)commands.FindName("StepBackButton");
        async Task<(long Sample, int Mode)> RoundTrip(Action<bool> move, string gesture)
        {
            await until(() => next.IsEnabled && previous.IsEnabled, "fullscreen field commands ready");
            move(true);
            await until(() => position() > anchor && renderedMode() is 2 or 3 && previous.IsEnabled,
                $"advance a field from fullscreen ({gesture})");
            var second = (Sample: position(), Mode: renderedMode());
            move(false);
            await until(() => position() == anchor && renderedMode() == 5 - second.Mode && next.IsEnabled,
                $"return to the original field sample from fullscreen ({gesture})");
            return second;
        }
        var click = await RoundTrip(forward => press(forward ? next : previous), "buttons");
        var arrow = await RoundTrip(sendArrow, "arrows");
        if (click != arrow)
            throw new InvalidDataException($"Fullscreen step destination differs: buttons {click}, arrows {arrow}.");
    }

    internal static void CheckCommandHint(FrameworkElement panel, string name, string? expected)
    {
        var button = (Button)panel.FindName(name);
        var host = (FrameworkElement)panel.FindName(name + "Host");
        var hint = ToolTipService.GetToolTip(host);
        if (button.IsEnabled != (expected == null) || !Equals(hint, expected))
            throw new InvalidDataException($"{name} enabled={button.IsEnabled}, hint '{hint}', expected '{expected}'.");
    }

    internal static void CheckRfFullscreenButtons(FrameworkElement bar, FrameworkElement commands, string expected)
    {
        CheckCommandHint(bar, "RfPlayPauseButton", null);
        CheckCommandHint(commands, "PlaybackButton", null);
        var main = (Button)bar.FindName("RfPlayPauseButton");
        var full = (Button)commands.FindName("PlaybackButton");
        static string Name(Button b) => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b);
        if (full.Visibility != Visibility.Visible || !full.IsEnabled || main.IsEnabled != full.IsEnabled ||
            Name(main) != expected || Name(full) != expected || ((TextBlock)bar.FindName("RfPlayPauseLabel")).Text != expected ||
            ((TextBlock)commands.FindName("PlaybackLabel")).Text != expected ||
            ((FontIcon)bar.FindName("RfPlayPauseIcon")).Glyph != ((FontIcon)commands.FindName("PlaybackIcon")).Glyph)
            throw new InvalidDataException($"RF transport expected {expected}, timeline '{Name(main)}', fullscreen '{Name(full)}'.");
        foreach (var (sourceName, fullscreenName) in new[] { ("RfStepBack", "StepBackButton"), ("RfStepForward", "StepForwardButton") })
        {
            var source = (Button)bar.FindName(sourceName);
            var step = (Button)commands.FindName(fullscreenName);
            if (step.Visibility != Visibility.Visible || source.IsEnabled != step.IsEnabled || Name(source) != Name(step))
                throw new InvalidDataException($"RF field button {fullscreenName} differs from the timeline.");
        }
    }

    internal static void CheckRfTimeline(FrameworkElement bar, string expectedName, string expectedClock, bool loaded)
    {
        var timeline = (FrameworkElement)bar.FindName("Timeline");
        var name = (TextBlock)timeline.FindName("RfPlaybackName");
        var seek = (Slider)timeline.FindName("RfSeek");
        var clock = (TextBlock)bar.FindName("RfPlaybackTime");
        var seekName = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(seek);
        if (!loaded && ToolTipService.GetToolTip(clock) != null)
            throw new InvalidDataException("Unexpected sample tooltip without a file.");
        if (name.Text != expectedName || clock.Text != expectedClock || seekName != "File playback" || seek.IsEnabled != loaded)
            throw new InvalidDataException($"RF timeline: '{name.Text}', '{clock.Text}', seek '{seekName}', enabled {seek.IsEnabled}.");
    }

    internal static async Task CheckRfSliderAsync(FrameworkElement bar, Slider slider, Func<long> position,
        Func<CaptureRack.Monitoring.Rf.RfFileMonitorSession?> current,
        Func<Func<bool>, string, Task> until, string evidence)
    {
        const int rate = 20_000_000;
        const int samples = 131072;
        File.WriteAllText(Path.Combine(evidence, "rf-slider.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            slider.Minimum, slider.Maximum, slider.StepFrequency, slider.SmallChange, slider.LargeChange
        }));
        if (slider.Minimum != 0 || slider.Maximum != samples / (double)rate || Math.Abs(slider.StepFrequency - .01) > 1e-8 ||
            slider.SmallChange != 1 || slider.LargeChange != 10)
            throw new InvalidDataException($"Unexpected RF slider range or increments. See {evidence}/rf-slider.json.");
        // Run the same mounted timeline and file reader in the native baseline, candidate and Uno.
        var timeline = (FrameworkElement)bar.FindName("Timeline");
        var pointer = timeline.GetType().GetMethod("SetPointerDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var reader = current() ?? throw new InvalidDataException("No paused reader for slider drag.");
        var initial = reader.Snapshot;
        pointer.Invoke(timeline, [true]);
        slider.Value = 1234d / rate;
        slider.Value = 56789d / rate;
        if (reader.Snapshot.Epoch != initial.Epoch)
            throw new InvalidDataException("Dragging moved the reader before the release or timer.");
        pointer.Invoke(timeline, [false]);
        pointer.Invoke(timeline, [false]);
        await until(() => reader.Snapshot is { Position: 56789, Measurement: not null } && position() == 56789,
            "RF drag delivered the last sample to the same reader");
        await Task.Delay(125);
        if (current() != reader || reader.Snapshot.Epoch != initial.Epoch + 1)
            throw new InvalidDataException("A single drag reopened the file or read more than one sample window.");
        foreach (int sample in new[] { 1, samples - 1, samples, 0 })
        {
            slider.Value = sample / (double)rate;
            await until(() => position() == sample, $"RF slider reached sample {sample}");
            await CheckSampleTipAsync(bar, FormattableString.Invariant($"{sample:N0} / 131,072 samples"), until);
        }
    }

    // The native comparison also runs this fixture against revisions with a private reader field.
    internal static CaptureRack.Monitoring.Rf.RfFileMonitorSession? ReadFileReader(object host)
    {
        const System.Reflection.BindingFlags members = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = host.GetType();
        if (type.GetProperty("FileReader", members) is { } current)
            return (CaptureRack.Monitoring.Rf.RfFileMonitorSession?)current.GetValue(host);
        var legacy = type.GetField("rfFileMonitor", members) ?? type.GetField("session", members)
            ?? throw new MissingMemberException(type.FullName, "FileReader");
        return (CaptureRack.Monitoring.Rf.RfFileMonitorSession?)legacy.GetValue(host);
    }

    internal static async Task CheckRfPagePlaybackAsync(FrameworkElement root, string folder,
        Func<string, Task> open, Func<CaptureRack.Monitoring.Rf.RfFileMonitorSession?> current, Button play, Slider seek,
        Action<Button> press, Func<Func<bool>, string, Task> until, string playing, string end)
    {
        void Navigate(string name) => press((Button)(FindVisible(root, name) ?? throw new InvalidDataException(name)));
        string? Title() => (FindVisible(root, "StatusTitleText") as TextBlock)?.Text;
        // The last tone is only reached while hidden. A stale trace cannot pass on return.
        bool ShowsTone(double fraction) => FindVisible(root, "InstrumentFft") is Canvas plot &&
            ShowsRfCarrier(plot, fraction, scale: "100 kHz");
        var path = Path.Combine(folder, "background_0.200msps.s16");
        using (var output = new BinaryWriter(File.Create(path)))
        {
            for (int i = 0; i < 600_000; i++)
                output.Write((short)Math.Round(16_384 * Math.Sin(Math.Tau * i / (i < 400_000 ? 4 : 8))));
        }
        await open(path);
        var reader = current() ?? throw new InvalidDataException("No RF file reader.");
        foreach (bool settings in new[] { false, true })
        {
            await until(() => play.IsEnabled && reader.RenderSpectrum, "RF spectrum visible before background playback");
            press(play);
            await until(() => reader.Snapshot is { IsPlaying: true, Position: > 0 } && Title() == playing && ShowsTone(.5),
                "RF file advancing in Capture");
            Navigate(settings ? "OpenSettingsButton" : "QcModeButton");
            await until(() => !reader.RenderSpectrum && Title() == playing, "hidden RF spectrum with visible playback footer");
            var first = reader.Snapshot.Position;
            await until(() => reader.Snapshot is { IsPlaying: false } last && last.Position == reader.File.Samples,
                "RF file reached EOF behind " + (settings ? "Settings" : "QC"));
            if (reader.RenderSpectrum || first >= reader.File.Samples || current() != reader)
                throw new InvalidDataException("Navigation interrupted RF playback or re-enabled hidden FFT.");
            // Settings hides the idle footer. QC keeps it visible after the session ends.
            if (settings) Navigate("QcModeButton");
            await until(() => Title() == end, "RF footer shows EOF in QC");
            Navigate("CaptureModeButton");
            await until(() => reader.RenderSpectrum && ShowsTone(.25) && play.IsEnabled &&
                seek.Value == seek.Maximum && Title() == end &&
                FindVisible(root, "RfPlaybackTime") is TextBlock { Text: "00:00:03.0 / 00:00:03.0" },
                "RF spectrum, clock and EOF after returning to Capture");
            await CheckSampleTipAsync(root, "600,000 / 600,000 samples", until);
            if (current() != reader || reader.Snapshot.IsPlaying)
                throw new InvalidDataException("Returning from QC replaced or restarted the RF reader.");
        }
    }

    internal static async Task ReplacePlayingFileBeforeCloseAsync(string folder, Func<string, Task> open, Action play,
        Func<CaptureRack.Monitoring.Rf.RfFileMonitorSession?> current, Func<Func<bool>, string, Task> until)
    {
        CaptureRack.Monitoring.Rf.RfFileMonitorSession? previous = null;
        foreach (string name in new[] { "first_0.048msps.s16", "second_0.048msps.s16" })
        {
            string path = Path.Combine(folder, name);
            using (var output = File.Create(path)) output.SetLength(48000 * 2 * 15);
            await open(path);
            if (previous != null)
            {
                if (previous.Snapshot.IsPlaying || previous.Snapshot.Measurement != null)
                    throw new InvalidDataException("Replacing the file kept the old reader active.");
                using var exclusive = File.Open(previous.File.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            play();
            await until(() => current() is { Snapshot.IsPlaying: true, Snapshot.Position: > 0 } reader &&
                reader.File.Path == path, "advancing selected raw file: " + name);
            previous = current();
        }
        // The caller now closes the real window while its second reader is running.
    }

    internal static async Task CheckPausedRfRateAsync(NumberBox editor, Slider slider, Func<CaptureRack.Monitoring.Rf.RfFileMonitorSession?> reader,
        Func<Func<bool>, string, Task> until)
    {
        const long target = 98_305;
        slider.Value = target / 20_000_000d;
        bool AtTarget(int rate) => reader() is { File.Rate: var actual, Snapshot: { IsPlaying: false, Position: target, Measurement: not null } } &&
            actual == rate && editor.IsEnabled && slider.Value == target / (double)rate;
        await until(() => AtTarget(20_000_000), "paused on the second RF carrier");
        var initial = reader()!;
        var trace = initial.Snapshot.Measurement!.A.Trace.ToArray();
        foreach (double input in new[] { double.NaN, 20.0000004 })
        {
            editor.Value = input;
            if (editor.Value != 20 || !ReferenceEquals(initial, reader()) || !AtTarget(20_000_000))
                throw new InvalidDataException("An ineffective sample-rate edit moved the cursor or replaced its reader.");
        }
        editor.Value = .1250009;
        await until(() => AtTarget(125_001), "rounded rate applied at the original RF sample");
        if (ReferenceEquals(initial, reader()) || initial.Snapshot.Measurement != null || initial.Spectrum != null)
            throw new InvalidDataException("The replaced RF reader retained its measurements after the rate edit.");
        if (editor.Value != .125001 || slider.Maximum != 131072d / 125_001 ||
            !trace.SequenceEqual(reader()!.Snapshot.Measurement!.A.Trace))
            throw new InvalidDataException("The edited rate, file duration or paused sample window differs.");
        editor.Value = 20;
        await until(() => AtTarget(20_000_000), "original rate restored at the same sample");
        slider.Value = 0;
        await until(() => reader()?.Snapshot is { Position: 0, Measurement: not null } && editor.IsEnabled, "first carrier after rate edit");
    }

    internal static async Task CheckPausedPictureRateAsync(NumberBox editor, Slider slider, long target,
        Func<bool> ready, Func<long?> displayedField, Func<Point[]> trace, Func<Func<bool>, string, Task> until,
        string evidence)
    {
        var first = displayedField() ?? throw new InvalidDataException("No held picture before rate edit.");
        await until(() => trace().Length > 100, "paused field waveform before rate edit");
        var originalTrace = trace();
        editor.Value = 20.0000004;
        if (editor.Value != 20 || displayedField() != first)
            throw new InvalidDataException("A rounded no-op rate edit discarded the picture.");
        async Task SetRate(int rate)
        {
            editor.Value = rate;
            await until(() => ready() && editor.IsEnabled && (long)Math.Round(slider.Value * rate * 1e6) == target,
                $"held sample position at {rate} MSPS");
        }
        await SetRate(40);
        await SetRate(20);
        File.WriteAllText(Path.Combine(evidence, "rf-rate-picture.json"), JsonSerializer.Serialize(new
        {
            first, restored = displayedField(), points = trace().Length
        }));
        // An explicit seek must reconstruct the original field even if the host cleared it on edit.
        slider.Value = (target - 1000) / 20_000_000d;
        slider.Value = target / 20_000_000d;
        await until(() => ready() && displayedField() == first && originalTrace.SequenceEqual(trace()), "same paused field and trace after rate change");
    }

    internal static void CheckRfComponents(ComboBox selector, bool video)
    {
        if (selector.Items.Count != 6 ||
            !((ComboBoxItem)selector.Items[(int)RfScopeSignal.Input]).IsEnabled ||
            !((ComboBoxItem)selector.Items[(int)RfScopeSignal.Spectrum]).IsEnabled)
            throw new InvalidDataException("ADC and FFT must remain selectable independently of the decoder.");
        foreach (var signal in new[] { RfScopeSignal.Luma, RfScopeSignal.ChromaU, RfScopeSignal.ChromaV })
            if (((ComboBoxItem)selector.Items[(int)signal]).IsEnabled != video)
                throw new InvalidDataException($"Unexpected {signal} availability with video={video}.");
        if (video) selector.SelectedIndex = (int)RfScopeSignal.ChromaU;
        else if (selector.SelectedIndex != (int)RfScopeSignal.Input)
            throw new InvalidDataException("An unavailable component did not revert to the input trace.");
    }

    internal static string WriteRfSpectrumFixture(string directory)
    {
        var path = Path.Combine(directory, "tone_20.000msps.s16");
        using var stream = new BinaryWriter(File.Create(path));
        for (int i = 0; i < 131072; i++)
        {
            int period = i < 65536 ? 4 : 8;
            stream.Write((short)Math.Round(16384 * Math.Sin(Math.Tau * i / period)));
        }
        return path;
    }

    internal static void CheckPictureGuides(Image image, double width, double height,
        CaptureRack.Monitoring.Video.PreviewRaster raster, bool safeArea, bool crop)
    {
        var layers = (FrameworkElement)image.Parent;
        var safe = (Grid)layers.FindName("SafeAreaOverlay");
        var bands = (Grid)layers.FindName("Ntsc480GuideOverlay");
        bool showBands = crop && raster.Crop.HasValue;
        if ((safe.Visibility == Visibility.Visible) != safeArea || (bands.Visibility == Visibility.Visible) != showBands)
            throw new InvalidDataException($"Guide visibility {safe.Visibility}/{bands.Visibility} at {raster.Width}x{raster.Height}.");
        static void Check(double actual, double expected, string name, double tolerance = .001)
        {
            if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
                throw new InvalidDataException($"{name} expected {expected} DIPs, got {actual}.");
        }
        double left = width * raster.Left / raster.Width, right = width * raster.Right / raster.Width;
        double top = height * raster.Top / raster.Height, bottom = height * raster.Bottom / raster.Height;
        Check(safe.Margin.Left, left, "left inset");
        Check(safe.Margin.Top, top, "top inset");
        Check(safe.Margin.Right, right, "right inset");
        Check(safe.Margin.Bottom, bottom, "bottom inset");
        if (safeArea)
        {
            var strokes = safe.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().ToArray();
            if (strokes.Length != 2) throw new InvalidDataException("Missing safe-area center cross.");
            foreach (var cross in strokes)
            {
                var center = cross.TransformToVisual(layers).TransformPoint(new Point(cross.ActualWidth / 2, cross.ActualHeight / 2));
                Check(center.X, (layers.ActualWidth + left - right) / 2, "cross center X", 1.5);
                Check(center.Y, (layers.ActualHeight + top - bottom) / 2, "cross center Y", 1.5);
            }
        }
        if (showBands && raster.Crop is { } lines)
        {
            bool reference = raster == CaptureRack.Monitoring.Video.PreviewRaster.Ntsc486Reference;
            Check(((Border)layers.FindName("Ntsc480TopShade")).Height,
                Math.Max(reference ? 2 : 0, height * lines.Top / raster.Height), "top crop");
            Check(((Border)layers.FindName("Ntsc480BottomShade")).Height,
                Math.Max(reference ? 1 : 0, height * lines.Bottom / raster.Height), "bottom crop");
        }
    }

    internal static bool ShowsRfCarrier(Canvas panel, double fraction, bool iq = false, string scale = "10 MHz")
    {
        var grid = panel.Children.OfType<Canvas>().Single();
        var labels = grid.Children.OfType<TextBlock>();
        if (iq ? !labels.Any(label => label.Text.StartsWith('-') && label.Text.EndsWith("kHz", StringComparison.Ordinal))
               : !labels.Any(label => label.Text == scale)) return false;
        var rules = grid.Children.OfType<Microsoft.UI.Xaml.Shapes.Line>().Where(line => line.X1 < line.X2).ToArray();
        var trace = panel.Children.OfType<Microsoft.UI.Xaml.Shapes.Polyline>()
            .OrderBy(Canvas.GetZIndex).Last();
        if (rules.Length < 2 || trace.Points.Count < 2) return false;
        var peak = trace.Points.MinBy(point => point.Y);
        var axis = rules[0];
        double top = rules.Min(line => line.Y1), bottom = rules.Max(line => line.Y1);
        return Math.Abs((peak.X - axis.X1) / (axis.X2 - axis.X1) - fraction) <= Math.Max(.001, 1 / (axis.X2 - axis.X1)) &&
            Math.Abs(-120 * (peak.Y - top) / (bottom - top) + 6.02) < .15;
    }

    internal static async Task CheckRfSpectrumPanelsAsync(Canvas scope, Canvas instrument, Action focus,
        Action spectrum, Action<long> seek, Func<Func<bool>, string, Task> until)
    {
        spectrum();
        await until(() => ShowsRfCarrier(scope, .5) && ShowsRfCarrier(instrument, .5), "5 MHz at half scale in both FFT panels");
        focus();
        seek(65536);
        spectrum();
        await until(() => ShowsRfCarrier(scope, .25) && ShowsRfCarrier(instrument, .25), "2.5 MHz after hidden paused seek");
        seek(0);
        await until(() => ShowsRfCarrier(scope, .5) && ShowsRfCarrier(instrument, .5), "5 MHz after seeking back");
    }

    internal static void CheckIntermittentPcm(FrameworkElement body, Action<CaptureRack.Audio.StereoLevels?> present, Action reset)
    {
        var trace = (Microsoft.UI.Xaml.Shapes.Polyline)body.FindName("SpectrumTrace");
        var hold = (Microsoft.UI.Xaml.Shapes.Polyline)body.FindName("SpectrumPeakHold");
        var fill = (Microsoft.UI.Xaml.Shapes.Polygon)body.FindName("SpectrumFill");
        var frequency = (TextBlock)body.FindName("SpectrumMaxFrequency");
        foreach (bool silent in new[] { false, true })
        {
            reset();
            if (trace.Points.Count != 0 || hold.Points.Count != 0 || fill.Points.Count != 0 || frequency.Text != "—")
                throw new InvalidDataException("PCM history survived the source reset.");
            var bins = new float[] { -96, silent ? -96 : -6, -96 };
            var reading = new CaptureRack.Audio.StereoLevels(0, 0, 0, 0, null, bins)
                { SampleRate = 48000, SampleBits = 16, SpectrumFloorDbfs = -96, ChannelCount = 8 };
            present(reading);
            var points = trace.Points.ToArray();
            var peaks = hold.Points.ToArray();
            var area = fill.Points.ToArray();
            if (points.Length != 3 || peaks.Length != 3 || area.Length != 5 || frequency.Text != "24 kHz" ||
                (silent ? points[1].Y != points[0].Y : points[1].Y >= points[0].Y))
                throw new InvalidDataException($"Incorrect PCM plot, silent={silent}, points={points.Length}, axis={frequency.Text}.");
            present(null);
            present(reading with { Spectrum = null });
            present(null);
            if (!trace.Points.SequenceEqual(points) || !hold.Points.SequenceEqual(peaks) || !fill.Points.SequenceEqual(area) ||
                frequency.Text != "24 kHz") throw new InvalidDataException("An empty PCM poll changed the plotted window.");
        }
        reset();
    }

    internal static object ReadInspectorWarning(FrameworkElement root, string expected) =>
        TryReadInspectorWarning(root, expected) ??
        throw new InvalidDataException("The capture inspector did not display the expected settings warning: " + expected);

    internal static object? TryReadInspectorWarning(FrameworkElement root, string expected)
    {
        if (FindVisible(root, "InspectorNotice") is not Border border ||
            FindVisible(border, "InspectorNoticeText") is not TextBlock text || text.Text != expected ||
            FindVisible(border, "InspectorNoticeIcon") is not FontIcon icon || icon.Glyph != "\uE7BA")
            return null;
        static string Color(Microsoft.UI.Xaml.Media.Brush brush) =>
            ((Microsoft.UI.Xaml.Media.SolidColorBrush)brush).Color.ToString();
        return new { glyph = icon.Glyph, fill = Color(border.Background), stroke = Color(border.BorderBrush),
            icon = Color(icon.Foreground), width = Math.Round(border.ActualWidth, 1),
            leftPadding = border.Padding.Left, topPadding = border.Padding.Top, text.FontSize };
    }

    internal static FrameworkElement? FindVisible(DependencyObject node, string name)
    {
        if (node is FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible) return null;
            if (element.Name == name && element.ActualWidth > 0 && element.ActualHeight > 0) return element;
        }
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindVisible(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i), name) is { } child) return child;
        return null;
    }

    internal static async Task CheckSplitPanelAsync(FrameworkElement root, Action<Button> press,
        Func<Func<bool>, string, Task> until, bool leaveSpectrum = false)
    {
        FrameworkElement? Visible(string id) => FindVisible(root, id);
        async Task Choose(string name, string panel)
        {
            await until(() => Visible(name) is Button { IsEnabled: true }, name);
            press((Button)Visible(name)!);
            await until(() => Visible(panel) != null, name + " shows " + panel);
        }

        await Choose("LayoutSplitBtn", "SplitRightSwitcher");
        await Choose("SplitEventsBtn", "EventsBody");
        await Choose("LayoutScopesBtn", "VectorBody");
        await Choose("LayoutSplitBtn", "EventsBody");
        if (Visible("EventsToolbar") != null || Visible("SplitRightSwitcher") == null)
            throw new InvalidDataException("The split Events panel used the standalone toolbar.");
        await Choose("SplitSpectrumBtn", "SpectrumBody");
        if (!leaveSpectrum) await Choose("SplitVectorBtn", "VectorBody");
    }

    internal static object MeasureChrome(FrameworkElement root, Grid header, string? workspace = null)
    {
        var summary = (TextBlock)header.FindName("ConfigurationSummary");
        var source = (Button)header.FindName("QuickSourceButton");
        var actions = (StackPanel)header.FindName("TitleBarActions");
        double Left(FrameworkElement item) => item.TransformToVisual(root).TransformPoint(new Point()).X;
        var original = summary.Text;
        try
        {
            summary.Text = new string('W', 160);
            root.UpdateLayout();
            var measured = new
            {
                width = root.ActualWidth,
                brand = FindVisible(header, "TitleBarBrand") != null,
                caption = summary.Visibility == Visibility.Visible,
                limit = summary.MaxWidth,
                sourceLeft = Left(source),
                sourceWidth = source.ActualWidth,
                gap = Left(actions) - Left(source) - source.ActualWidth,
                right = root.ActualWidth - Left(actions) - actions.ActualWidth - actions.Margin.Right,
                inset = header.ColumnDefinitions[3].Width.Value,
                storage = FindVisible(root, "FooterStorageButton") != null,
                row = Grid.GetRow(FindVisible(root, "FooterTelemetry") ?? throw new InvalidDataException("Missing footer telemetry."))
            };
            if (workspace != null &&
                (measured.brand != (measured.width >= 620) || measured.caption != (measured.width >= 820) ||
                 measured.gap < (measured.caption ? 36 : -1) || measured.right < measured.inset - 1 ||
                 measured.storage != (measured.width >= 760 && workspace != "rf-file") ||
                 measured.row != (measured.width < (workspace == "test-signal" ? 1040 : 1280) ? 1 : 0)))
                throw new InvalidDataException($"Unexpected {workspace} chrome: {JsonSerializer.Serialize(measured)}");
            return measured;
        }
        finally
        {
            summary.Text = original;
            root.UpdateLayout();
        }
    }

    internal static async Task CaptureWorkspaceAsync(Window window, FrameworkElement root, string directory, string source, Action<Button> press)
    {
        int width = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_WIDTH") ?? "1280");
        // AppKit bounds the height by the hosted display's usable work area.
        int height = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_HEIGHT") ?? "800");
        root.RequestedTheme = ElementTheme.Dark;
        var original = window.AppWindow.Size;
        double scale = root.XamlRoot!.RasterizationScale;
        double initialWidth = root.ActualWidth;
        if (OperatingSystem.IsLinux() && source == "test-signal")
        {
            foreach (var target in new[] { 1040, 1036, 820, 816, 760, 756, 620, 616, 580, 820 })
            {
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                    original.Width + (int)Math.Round((target - initialWidth) * scale), original.Height));
                var resize = System.Diagnostics.Stopwatch.StartNew();
                while (Math.Abs(root.ActualWidth - target) > 1)
                {
                    if (resize.Elapsed.TotalSeconds > 5) throw new InvalidDataException($"Resize to {target} stopped at {root.ActualWidth}.");
                    await Task.Delay(30);
                }
                root.UpdateLayout();
                var titleBar = FindVisible(root, "StudioHeader") as Grid ?? throw new InvalidDataException("Missing Uno header.");
                MeasureChrome(root, titleBar, source);
            }
        }
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
            original.Width + (int)Math.Round((width - initialWidth) * scale),
            original.Height + (int)Math.Round((height - root.ActualHeight) * scale)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (Math.Abs(root.ActualWidth - width) > 2 || Math.Abs(root.ActualHeight - height) > 2)
        {
            if (clock.Elapsed.TotalSeconds > 10) throw new InvalidDataException($"Workspace viewport {root.ActualWidth} x {root.ActualHeight}");
            await Task.Delay(30);
        }
        await Task.Delay(300);
        root.UpdateLayout();
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var header = FindVisible(root, "StudioHeader") as Grid ?? throw new InvalidDataException("Missing Uno header.");
            var measured = MeasureChrome(root, header, source);
            File.WriteAllText(Path.Combine(directory, source + "-chrome.json"), JsonSerializer.Serialize(measured));
        }
        bool overlay = width < 1180;
        if (overlay)
        {
            async Task SetDrawerAsync(bool open)
            {
                if ((FindVisible(root, "InspectorPanel") != null) == open) return;
                var toggle = (Button?)FindVisible(root, "ToggleInspectorButton") ?? throw new InvalidDataException("Inspector toggle missing.");
                press(toggle);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while ((FindVisible(root, "InspectorPanel") != null) != open)
                {
                    if (elapsed.Elapsed.TotalSeconds > 5) throw new InvalidDataException($"Inspector did not change to open={open}.");
                    await Task.Delay(30);
                    root.UpdateLayout();
                }
            }
            await SetDrawerAsync(false);
            if (source == "test-signal") await CheckPreviewMenuAsync(root, directory);
            await WriteCaptureBitmapAsync(root, width, height, Path.Combine(directory, source + "-stage.bmp"));
            await SetDrawerAsync(true);
            await Task.Delay(300);
            root.UpdateLayout();
        }
        if (!overlay && source == "test-signal") await CheckPreviewMenuAsync(root, directory);
        var names = new[] { "CaptureModeButton", "QcModeButton", "QuickSourceButton", "LayoutScopesBtn",
            "InspectorPanel", "InputHeading", "InspectorScroller", "PinInspectorButton", "CloseInspectorButton" };
        var controls = names.Where(name => !overlay || name != "PinInspectorButton").ToDictionary(name => name, name =>
        {
            var item = FindVisible(root, name) ?? throw new InvalidDataException($"Missing {source} control {name}");
            var xy = item.TransformToVisual(root).TransformPoint(new Point());
            return new[] { xy.X, xy.Y, item.ActualWidth, item.ActualHeight };
        });
        if (source == "test-signal")
        {
            // Read the actual rail brush after the theme change. The control builds the
            // rails in code, so their brushes must be refreshed after attachment.
            if (FindVisible(root, "MeterRailsHost") is not Grid rails ||
                (rails.Children[0] as Grid)?.Children[0] is not Border { Background: Microsoft.UI.Xaml.Media.SolidColorBrush rail })
                throw new InvalidDataException("Missing idle PCM meter rail.");
            var color = rail.Color;
            if (color.A == 0 || Math.Max(color.R, Math.Max(color.G, color.B)) >= 100)
                throw new InvalidDataException($"Idle PCM meter retained a light track on the dark capture page: {color}");
        }
        File.WriteAllText(Path.Combine(directory, source + ".json"), JsonSerializer.Serialize(controls));
        await WriteCaptureBitmapAsync(root, width, height, Path.Combine(directory, source + ".bmp"));
        if (source == "test-signal" && Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LANGUAGE") == "zh-Hans")
        {
            var output = (TextBox?)FindVisible(root, "OutputPath") ?? throw new InvalidDataException("Missing output path");
            output.Text = directory;
            if (overlay)
            {
                var close = (Button)FindVisible(root, "CloseInspectorButton")!;
                press(close);
                await Task.Delay(250);
            }
            await CheckChineseCaptureAsync(root, directory, width, height, press);
        }
    }

    private static async Task CheckChineseCaptureAsync(FrameworkElement root, string directory, int width, int height, Action<Button> press)
    {
        Button ActionButton(string name) => FindVisible(root, name) as Button ?? throw new InvalidDataException(name);
        string? Signal() => (FindVisible(root, "StageSignalText") as TextBlock)?.Text;
        bool SourceMatchesSignal()
        {
            Windows.UI.Color Color(string name) =>
                ((Microsoft.UI.Xaml.Media.SolidColorBrush)((Microsoft.UI.Xaml.Shapes.Rectangle)FindVisible(root, name)!).Fill).Color;
            return Color("QuickSourceDot") == Color("StageSignalDot");
        }
        async Task WaitAsync(Func<bool> ready, string state)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.Elapsed.TotalSeconds > 35) throw new InvalidDataException($"{state}, current signal {Signal()}");
                await Task.Delay(25);
            }
        }
        Task Picture(string state) => WriteCaptureBitmapAsync(root, width, height, Path.Combine(directory, state + ".bmp"));
        var start = ActionButton("StartButton");
        var record = ActionButton("RecordButton");
        if (Signal() != "待机") throw new InvalidDataException("Idle signal " + Signal());
        press(start);
        await WaitAsync(() => Signal() == "视频已锁定" && record.IsEnabled, "preview");
        string? FooterStatus() => (FindVisible(root, "StatusTitleText") as TextBlock)?.Text;
        await WaitAsync(() => FooterStatus() == "有输入信号", "preview footer");
        await WaitAsync(SourceMatchesSignal, "source picker signal lock");
        if (FindVisible(root, "PreviewRecTally") != null) throw new InvalidDataException("Recording tally during preview");
        await WaitAsync(() => FindVisible(root, "PreviewAudioDetail") is TextBlock audio &&
            audio.Text.Contains("PCM") && audio.Text.Contains("48") && audio.Text.Contains("32"), "negotiated PCM format");
        await Picture("preview");
        press(ActionButton("LayoutSplitBtn"));
        await WaitAsync(() => FindVisible(root, "SplitResizeHandle") != null, "split grip");
        root.UpdateLayout();
        if (FindVisible(root, "PictureSlot") is FrameworkElement picture &&
            FindVisible(root, "InstrumentSlot") is FrameworkElement instruments)
        {
            var pictureTop = picture.TransformToVisual(root).TransformPoint(new Point()).Y;
            var scopesTop = instruments.TransformToVisual(root).TransformPoint(new Point()).Y;
            double fraction = picture.ActualHeight / (picture.ActualHeight + instruments.ActualHeight);
            if (scopesTop < pictureTop + picture.ActualHeight || Math.Abs(fraction - .63) > .02)
                throw new InvalidDataException($"Split geometry: picture {pictureTop}, instruments {scopesTop}, ratio {fraction}");
        }
        foreach (var (button, body) in new[] { ("SplitSpectrumBtn", "SpectrumPlot"), ("SplitEventsBtn", "EventsBody"), ("SplitVectorBtn", "VectorPlot") })
        {
            await WaitAsync(() => FindVisible(root, button) != null, button);
            press(ActionButton(button));
            bool BodyVisible() => body == "EventsBody" ? FindVisible(root, "EventsEmptyState") != null ||
                FindVisible(root, "EventList") != null : FindVisible(root, body) != null;
            await WaitAsync(BodyVisible, body);
            if (!record.IsEnabled || Signal() != "视频已锁定") throw new InvalidDataException("Split switch interrupted capture");
        }
        press(ActionButton("LayoutFocusBtn"));
        press(record);
        await WaitAsync(() => FindVisible(root, "RecordingElapsed") != null && FindVisible(root, "PreviewRecTally") != null && record.IsEnabled, "recording");
        CheckCaptureActions(root, true);
        await Picture("recording");
        await CheckRecordingMotionAsync(root, directory);
        // Tally visibility precedes packet delivery. Give the generator a full
        // second of clip time before exercising stop and the published QC report.
        await WaitAsync(() => FindVisible(root, "RecordingElapsed") is TextBlock clock &&
            TimeSpan.TryParse(clock.Text, out var elapsed) && elapsed >= TimeSpan.FromSeconds(1), "recording clock");
        press(record);
        await WaitAsync(() => FindVisible(root, "RecordingElapsed") == null && FindVisible(root, "PreviewRecTally") == null && record.IsEnabled &&
            Directory.EnumerateFiles(directory, "*.capture.json").Any() && FindVisible(root, "QcNavBadgeDot") != null &&
            FindVisible(root, "FooterQcActivePill") == null && FindVisible(root, "QcResultsButton") != null, "clip QC");
        CheckCaptureActions(root, false);
        await Picture("after-qc");
        press(start);
        await WaitAsync(() => Signal() == "待机" && start.IsEnabled, "stopped");
        bool drawer = FindVisible(root, "InspectorPanel") == null;
        if (drawer) { press(ActionButton("ToggleInspectorButton")); await Task.Delay(250); }
        var scenario = (ComboBox?)FindVisible(root, "ScenarioPicker") ?? throw new InvalidDataException("Missing generator");
        scenario.SelectedIndex = 1;
        if (drawer) { press(ActionButton("CloseInspectorButton")); await Task.Delay(250); }
        press(start);
        await WaitAsync(() => Signal() == "视频未锁定", "loss");
        await WaitAsync(() => FooterStatus() == "无输入信号", "loss footer");
        await WaitAsync(SourceMatchesSignal, "source picker signal loss");
        await Picture("loss");
        await WaitAsync(() => Signal() == "视频已锁定", "relock");
        await WaitAsync(SourceMatchesSignal, "source picker signal relock");
        press(start);
        await WaitAsync(() => Signal() == "待机" && start.IsEnabled, "stop after relock");
    }

    private static async Task CheckRecordingMotionAsync(FrameworkElement root, string directory)
    {
        var tally = FindVisible(root, "PreviewRecTally")!;
        var clock = FindVisible(root, "RecordingReelRotor")!;
        // Include the parent so the raster contains the child's composition transforms.
        var clockRow = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(clock);
        var dot = FindVisible(tally, "RecTallyDot")!;
        var bars = (FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(FindVisible(tally, "RecBar1")!);
        var dotLevels = new System.Collections.Generic.HashSet<int>();
        var barLevels = new System.Collections.Generic.HashSet<int>();
        var reelLevels = new System.Collections.Generic.HashSet<int>();
        async Task<(byte[] Pixels, int Width, int Height)> Render(FrameworkElement view)
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(view, (int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight));
            return ((await bitmap.GetPixelsAsync()).ToArray(), bitmap.PixelWidth, bitmap.PixelHeight);
        }
        static int Measure((byte[] Pixels, int Width, int Height) image, FrameworkElement parent, FrameworkElement part)
        {
            var center = part.TransformToVisual(parent).TransformPoint(new Point(part.ActualWidth / 2, part.ActualHeight / 2));
            int x = (int)Math.Round(center.X - part.ActualWidth / 2);
            int y = (int)Math.Round(center.Y - part.ActualHeight / 2);
            var hash = new HashCode();
            for (int row = Math.Max(0, y); row < Math.Min(image.Height, y + part.ActualHeight); row++)
                for (int col = Math.Max(0, x); col < Math.Min(image.Width, x + part.ActualWidth); col++)
                    hash.Add(BitConverter.ToUInt32(image.Pixels, (row * image.Width + col) * 4));
            return hash.ToHashCode();
        }
        for (int i = 0; i < 9; i++)
        {
            await Task.Delay(107);
            var badge = await Render(tally);
            dotLevels.Add(Measure(badge, tally, dot));
            barLevels.Add(Measure(await Render(bars), bars, bars));
            reelLevels.Add(Measure(await Render(clockRow), clockRow, clock));
        }
        bool enabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var readings = new { enabled, dot = dotLevels.Count, bars = barLevels.Count, reel = reelLevels.Count };
        File.WriteAllText(Path.Combine(directory, "recording-motion.json"), JsonSerializer.Serialize(readings));
        if (new[] { readings.dot, readings.bars, readings.reel }.Any(n => enabled ? n < 2 : n != 1))
            throw new InvalidDataException("Unexpected recording indicator motion: " + readings);
    }

    private static async Task CheckPreviewMenuAsync(FrameworkElement root, string directory)
    {
        var preview = FindVisible(root, "MonitorOptionsButton") as Button ?? throw new InvalidDataException("Missing preview menu");
        var mute = FindVisible(root, "AudioMonitorMuteButton") as Button ?? throw new InvalidDataException("Missing monitor mute action");
        if (preview.Flyout is not Flyout flyout || flyout.Content is not FrameworkElement menu)
            throw new InvalidDataException("Missing preview settings content");
        (double X, double Y, double Width) Bounds(FrameworkElement item)
        {
            var origin = item.TransformToVisual(root).TransformPoint(new Point());
            return (origin.X, origin.Y, item.ActualWidth);
        }
        var before = (Bounds(preview), Bounds(mute));
        flyout.ShowAt(preview);
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!flyout.IsOpen || FindVisible(menu, "SafeAreaCheckBox") == null)
            {
                if (clock.Elapsed.TotalSeconds > 5) throw new InvalidDataException("Preview guides were unavailable in the opened menu");
                await Task.Delay(30);
            }
            if (FindVisible(menu, "PreviewAspectPicker") is not ComboBox aspect || aspect.Items.Count < 2)
                throw new InvalidDataException("Preview aspect choices unavailable");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LANGUAGE") == "zh-Hans")
            {
                if (FindVisible(menu, "SafeAreaCheckBox") is not CheckBox { Content: "安全框与中心十字" })
                    throw new InvalidDataException("Preview menu did not use Simplified Chinese");
                File.WriteAllText(Path.Combine(directory, "preview-menu.json"), JsonSerializer.Serialize(new
                {
                    width = menu.ActualWidth, aspectChoices = aspect.Items.Count, language = "zh-Hans"
                }));
                await WriteCaptureBitmapAsync(menu, (int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight),
                    Path.Combine(directory, "preview-menu.bmp"));
            }
            if (FindVisible(menu, "Ntsc480GuideCheckBox") is not CheckBox crop || crop.Content is not string caption || !caption.Contains("480"))
                throw new InvalidDataException("NTSC test generator lost the 480 guide option");
            var original = aspect.SelectedIndex;
            try { aspect.SelectedIndex = original == 0 ? 1 : 0; root.UpdateLayout(); }
            finally { aspect.SelectedIndex = original; }
            if (before != (Bounds(preview), Bounds(mute))) throw new InvalidDataException("Opening preview options moved the monitor toolbar");
        }
        finally { flyout.Hide(); }
        await Task.Delay(150);
        root.UpdateLayout();
        if (before != (Bounds(preview), Bounds(mute))) throw new InvalidDataException("Closing preview options moved the monitor toolbar");
    }

    private static async Task WriteCaptureBitmapAsync(FrameworkElement root, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(root, width, height);
        byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
        if (pixels.Length != bitmap.PixelWidth * bitmap.PixelHeight * 4 || pixels.Length == 0)
            throw new InvalidDataException("Invalid desktop screenshot");
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((ushort)0x4d42);
        writer.Write(54 + pixels.Length);
        writer.Write(0); writer.Write(54); writer.Write(40);
        writer.Write(bitmap.PixelWidth); writer.Write(-bitmap.PixelHeight);
        writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(0); writer.Write(pixels.Length);
        writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        writer.Write(pixels);
    }

    internal static async Task StopFromSettingsAsync(FrameworkElement root, Action<Button> press,
        Func<Func<bool>, string, Task> until, Func<Task> stop)
    {
        FrameworkElement? Visible(string name) => FindVisible(root, name);
        var record = (Button?)Visible("RecordButton") ?? throw new InvalidDataException("No recording command.");
        press((Button)Visible("OpenSettingsButton")!);
        await until(() => Visible("BackButton") != null && ReferenceEquals(record, Visible("RecordButton")) &&
            record.IsEnabled && Visible("RecordingElapsed") != null, "stop available in Settings");
        await stop();
        await until(() => Visible("RecordingElapsed") == null && Visible("BackButton") != null &&
            ReferenceEquals(record, Visible("RecordButton")), "recording finished in Settings without losing preview");
        press((Button)Visible("CaptureModeButton")!);
        await until(() => Visible("LayoutFocusBtn") != null, "return from Settings after stop");
    }

    internal static async Task CheckRecordingNavigationAsync(FrameworkElement root, FrameworkElement header,
        FrameworkElement output, Func<string, string> label, Action<Button> press, Func<Func<bool>, string, Task> until)
    {
        FrameworkElement? Visible(string name) => FindVisible(root, name);
        void Go(string name)
        {
            if (Visible(name) is not Button { IsEnabled: true } button)
                throw new InvalidDataException($"Cannot use {name} during recording.");
            press(button);
        }

        var clock = (TextBlock?)Visible("RecordingElapsed") ?? throw new InvalidDataException("Missing recording clock.");
        var stop = (Button?)Visible("RecordButton") ?? throw new InvalidDataException("Missing stop command.");
        foreach (var (command, marker) in new[] { ("QcModeButton", "CheckFileButton"), ("OpenSettingsButton", "BackButton") })
        {
            Go(command);
            await until(() => Visible(marker) != null, $"recording navigation to {marker}");
            var tick = clock.Text;
            await until(() => ReferenceEquals(Visible("RecordingElapsed"), clock) && clock.Text != tick,
                $"same recording clock advancing on {marker}");
            CheckTestSignalRack(header, label, true);
            CheckDestination(output, false, label);
            if (!ReferenceEquals(Visible("RecordButton"), stop) || !stop.IsEnabled ||
                new[] { "RecordingOutputPicker", "VideoCodecPicker", "AudioCodecPicker" }.Any(name =>
                    ((Control)output.FindName(name)).IsEnabled))
                throw new InvalidDataException("Navigation changed the stop command or unlocked the encoding.");
            if (command == "QcModeButton" && (Visible("CheckFileButton") is not Button { IsEnabled: false } ||
                Visible("RecoverMkvButton") is not Button { IsEnabled: false }))
                throw new InvalidDataException("Manual QC or recovery unlocked during recording.");
        }
        Go("OpenSettingsButton");
        await until(() => Visible("CheckFileButton") != null, "return from settings to QC during recording");
        Go("CaptureModeButton");
        await until(() => Visible("LayoutFocusBtn") != null, "return to the same monitor during recording");
        CheckCaptureActions(root, true);
    }

    internal static async Task CheckRecordingTransitionAsync(Border pill, ProgressRing spinner, TextBlock label,
        string expected, Action press, Func<Task> settle)
    {
        // The writer can finish between two dispatcher ticks. Observe the real controls during the command.
        bool shown = false;
        void Observe(DependencyObject sender, DependencyProperty property) =>
            shown |= pill.Visibility == Visibility.Visible && spinner.IsActive && label.Text == expected;

        long visibility = pill.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, Observe);
        long active = spinner.RegisterPropertyChangedCallback(ProgressRing.IsActiveProperty, Observe);
        long text = label.RegisterPropertyChangedCallback(TextBlock.TextProperty, Observe);
        try
        {
            press();
            await settle();
            if (!shown || pill.Visibility != Visibility.Collapsed || spinner.IsActive)
                throw new InvalidDataException($"Recording transition '{expected}': shown={shown}, pill={pill.Visibility}, active={spinner.IsActive}, label={label.Text}");
        }
        finally
        {
            label.UnregisterPropertyChangedCallback(TextBlock.TextProperty, text);
            spinner.UnregisterPropertyChangedCallback(ProgressRing.IsActiveProperty, active);
            pill.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, visibility);
        }
    }

    internal static void CheckCaptureActions(FrameworkElement root, bool recording)
    {
        root.UpdateLayout();
        var start = FindVisible(root, "StartButton") as Button ?? throw new InvalidDataException("Preview action not arranged");
        var record = FindVisible(root, "RecordButton") as Button ?? throw new InvalidDataException("Recording action not arranged");
        var sweep = FindVisible(root, "RecordingSweepTrack");
        if (recording && FindVisible(root, "QcResultsButton") != null)
            throw new InvalidDataException("The QC result button appeared during recording.");
        var finalizing = FindVisible(root, "FooterFinalizingPill");
        if ((sweep != null) != recording || sweep is { Height: not 2 } ||
            sweep != null && (sweep.IsHitTestVisible || FindVisible(sweep, "RecordingSweepBeam") is not { Width: 220 }) ||
            finalizing != null)
            throw new InvalidDataException($"Unexpected recording footer while recording={recording}: " +
                $"sweep={sweep != null}, height={sweep?.Height}, hitTest={sweep?.IsHitTestVisible}, finalizing={finalizing != null}.");
        var label = FindVisible(record, "RecordActionLabel") as TextBlock ?? throw new InvalidDataException("Recording label not arranged");
        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(record) != label.Text ||
            string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(start)) ||
            (FindVisible(record, "RecordActionDot") != null) == recording ||
            (FindVisible(record, "RecordActionStopIcon") != null) != recording ||
            FindVisible(record, "RecordActionSpinner") != null)
            throw new InvalidDataException($"Unexpected capture controls during recording={recording}: {label.Text}");
    }

    internal static async Task CheckUnavailableSourceAsync(FrameworkElement root, Action<Button> press, string? evidence = null)
    {
        async Task<FrameworkElement> Visible(string name)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (FindVisible(root, name) is { } element) return element;
                if (elapsed.Elapsed.TotalSeconds > 5) throw new InvalidDataException($"Missing {name} on the unavailable source.");
                await Task.Delay(30);
                root.UpdateLayout();
            }
        }

        var title = await Visible("BackendTitle");
        var footer = await Visible("CaptureFooter");
        var start = (Button)await Visible("StartButton");
        var record = (Button)await Visible("RecordButton");
        if (start.IsEnabled || record.IsEnabled) throw new InvalidDataException("An unavailable source allowed capture.");
        if (evidence != null)
        {
            var bounds = new[] { title, footer, start, record }.Select(element =>
            {
                var point = element.TransformToVisual(root).TransformPoint(new Point());
                return new { element.Name, point.X, point.Y, element.ActualWidth, element.ActualHeight };
            });
            File.WriteAllText(Path.Combine(evidence, "unavailable-source.json"), JsonSerializer.Serialize(bounds));
        }
        press((Button)await Visible("QcModeButton"));
        await Visible("CheckFileButton");
        if (!ReferenceEquals(footer, await Visible("CaptureFooter")))
            throw new InvalidDataException("QC replaced the unavailable source footer.");
        press((Button)await Visible("OpenSettingsButton"));
        await Visible("BackButton");
        if (FindVisible(root, "CaptureFooter") != null) throw new InvalidDataException("Idle settings showed capture commands.");
        press((Button)await Visible("BackButton"));
        await Visible("CheckFileButton");
        press((Button)await Visible("CaptureModeButton"));
        if (!ReferenceEquals(title, await Visible("BackendTitle")))
            throw new InvalidDataException("Leaving QC replaced the selected source.");
    }

    internal static async Task CheckSettingsAsync(Window window, FrameworkElement panel, string folder, Action<Button> press)
    {
        var root = (FrameworkElement)window.Content;
        async Task Go(string buttonName, string expected, string hidden)
        {
            var button = FindVisible(root, buttonName) as Button ?? throw new InvalidDataException($"Missing navigation button {buttonName}.");
            press(button);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (FindVisible(root, expected) == null || FindVisible(root, hidden) != null)
            {
                if (elapsed.Elapsed.TotalSeconds > 5) throw new InvalidDataException($"{buttonName} did not navigate to {expected}.");
                await Task.Delay(30);
                root.UpdateLayout();
            }
        }
        // Return to the caller's original workspace before continuing the settings comparison.
        var gear = (Button)(FindVisible(root, "OpenSettingsButton") ?? throw new InvalidDataException("Settings hid the studio header."));
        press(gear);
        await Task.Delay(100);
        root.UpdateLayout();
        if (panel.Visibility != Visibility.Collapsed) throw new InvalidDataException("The gear did not close settings.");
        bool fromQc = FindVisible(root, "CheckFileButton") != null;
        var captureFooter = FindVisible(root, "CaptureFooter") ?? throw new InvalidDataException("Missing capture footer.");
        foreach (var (tab, content) in new[] { ("CaptureModeButton", "LayoutFocusBtn"), ("QcModeButton", "CheckFileButton") })
        {
            await Go("OpenSettingsButton", "BackButton", content);
            if (FindVisible(root, "CaptureFooter") != null) throw new InvalidDataException("Idle settings showed capture commands.");
            await Go(tab, content, "BackButton");
            var layout = System.Diagnostics.Stopwatch.StartNew();
            while (FindVisible(root, "CaptureFooter") == null && layout.Elapsed.TotalSeconds < 3)
            {
                await Task.Delay(30);
                root.UpdateLayout();
            }
            if (!ReferenceEquals(captureFooter, FindVisible(root, "CaptureFooter")))
                throw new InvalidDataException($"{tab} replaced or hid the current capture footer.");
            await Go("OpenSettingsButton", "BackButton", content);
            await Go("BackButton", content, "BackButton");
        }
        await Go("OpenSettingsButton", "BackButton", "CheckFileButton");
        await Go("ToggleInspectorButton", "LayoutFocusBtn", "BackButton");
        await Go("ToggleInspectorButton", "LayoutFocusBtn", "BackButton");
        await Go(fromQc ? "QcModeButton" : "CaptureModeButton", fromQc ? "CheckFileButton" : "LayoutFocusBtn", "BackButton");
        await Go("OpenSettingsButton", "BackButton", fromQc ? "CheckFileButton" : "LayoutFocusBtn");
        await CheckSettingsCardAsync(panel);
        if (!OperatingSystem.IsWindows())
        {
            await Task.Delay(250);
            panel.UpdateLayout();
            WriteSettings(panel, folder, "settings-window");
            await CheckOutputRefreshAsync(panel);
            return;
        }
        var original = window.AppWindow.Size;
        double originalWidth = panel.ActualWidth, originalHeight = panel.ActualHeight;
        try
        {
            // Match the usable settings viewport across the native title bar and Uno shell.
            int width = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_WIDTH") ?? "900");
            int height = int.Parse(Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_HEIGHT") ?? "600");
            double scale = panel.XamlRoot!.RasterizationScale;
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                original.Width + (int)Math.Round((width - panel.ActualWidth) * scale),
                original.Height + (int)Math.Round((height - panel.ActualHeight) * scale)));
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (Math.Abs(panel.ActualWidth - width) > 2 || Math.Abs(panel.ActualHeight - height) > 2)
            {
                if (until.Elapsed.TotalSeconds > 8)
                    throw new InvalidDataException($"Settings viewport {panel.ActualWidth} x {panel.ActualHeight}");
                await Task.Delay(30);
            }
            // The ScrollView arranges its children on a later composition tick.
            var settle = System.Diagnostics.Stopwatch.StartNew();
            var row = (ComboBox)FindVisible(panel, "ThemePicker")!;
            while (row.TransformToVisual(panel).TransformPoint(new Point()).X + row.ActualWidth > width)
            {
                if (settle.Elapsed.TotalSeconds > 5) throw new InvalidDataException("Settings row outside the resized viewport");
                await Task.Delay(30);
            }
            await Task.Delay(250);
            panel.UpdateLayout();
            WriteSettings(panel, folder, "settings-matched");
        }
        finally { window.AppWindow.Resize(original); }
        var restore = System.Diagnostics.Stopwatch.StartNew();
        while (Math.Abs(panel.ActualWidth - originalWidth) > 2 || Math.Abs(panel.ActualHeight - originalHeight) > 2)
        {
            if (restore.Elapsed.TotalSeconds > 8) throw new InvalidDataException("Settings viewport failed to restore");
            await Task.Delay(30);
        }
        // Both checkouts now have the same prior viewport and ScrollPresenter layout history.
        await Task.Delay(250);
        panel.UpdateLayout();
        WriteSettings(panel, folder, "settings-window");
        await CheckOutputRefreshAsync(panel);
    }

    private static async Task CheckOutputRefreshAsync(FrameworkElement panel)
    {
        var picker = (ComboBox)panel.FindName("AudioOutputPicker");
        var refresh = panel.GetType().GetEvent("AudioOutputsRequested")!;
        int requests = 0;
        EventHandler count = (_, _) => requests++;
        refresh.AddEventHandler(panel, count);
        try
        {
            picker.IsDropDownOpen = true;
            await Task.Delay(80);
            if (!picker.IsDropDownOpen || requests != 1)
                throw new InvalidDataException($"Opening the output selector requested {requests} device lists");
        }
        finally
        {
            picker.IsDropDownOpen = false;
            refresh.RemoveEventHandler(panel, count);
            ((Control)panel.FindName("BackButton")).Focus(FocusState.Programmatic);
        }
    }

    private static async Task CheckSettingsCardAsync(FrameworkElement panel)
    {
        var card = (Control)panel.FindName("ThemeCard");
        var picker = (ComboBox)panel.FindName("ThemePicker");
        var originalWidth = card.Width;
        try
        {
            foreach (double width in new[] { 540d, 440d, 260d, 540d })
            {
                card.Width = width;
                panel.UpdateLayout();
                await Task.Delay(80);
                panel.UpdateLayout();
                var header = FindVisible(card, "HeaderPanel") ?? throw new InvalidDataException("Missing settings header");
                var origin = header.TransformToVisual(card).TransformPoint(new Point());
                var editor = picker.TransformToVisual(card).TransformPoint(new Point());
                bool wrapped = editor.Y >= origin.Y + header.ActualHeight - 1;
                bool icon = FindVisible(card, "PART_HeaderIconPresenterHolder") != null;
                if (Math.Abs(card.ActualWidth - width) > 1 || wrapped != (width < 476) || icon != (width >= 286) ||
                    editor.X < 0 || editor.X + picker.ActualWidth > width + 1 || card.IsTabStop || !picker.IsTabStop ||
                    (!wrapped && editor.X < origin.X + header.ActualWidth - 1))
                    throw new InvalidDataException($"Settings row at {width}: header={origin}, editor={editor}, icon={icon}");
            }
            if (!picker.Focus(FocusState.Keyboard) || !ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot!), picker))
                throw new InvalidDataException("Settings selector did not receive keyboard focus");
            var selected = picker.SelectedIndex;
            picker.IsDropDownOpen = true;
            await Task.Delay(80);
            if (!picker.IsDropDownOpen) throw new InvalidDataException("Could not open the focused settings selector");
            picker.IsDropDownOpen = false;
            if (selected != picker.SelectedIndex) throw new InvalidDataException("Opening the selector changed the preference");
        }
        finally
        {
            card.Width = originalWidth;
            ((Control)panel.FindName("BackButton")).Focus(FocusState.Programmatic);
            panel.UpdateLayout();
        }
    }

    private static void WriteSettings(FrameworkElement panel, string folder, string file)
    {
        var names = new[] { "ThemePicker", "LanguagePicker", "AudioOutputPicker", "SettingsDeinterlacePicker" };
        var rows = names.Select(name =>
        {
            var control = FindVisible(panel, name) as ComboBox ?? throw new InvalidDataException(name);
            var position = control.TransformToVisual(panel).TransformPoint(new Point());
            // TransformToVisual uses float matrices. Elide sub-millidip noise from equivalent transform chains.
            return new { name, X = Math.Round(position.X, 3), Y = Math.Round(position.Y, 3), width = control.ActualWidth, height = control.ActualHeight,
                automationName = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control), control.IsTabStop,
                tags = control.Items.OfType<ComboBoxItem>().Select(item => item.Tag?.ToString()).ToArray() };
        }).ToArray();
        var back = (Button)FindVisible(panel, "BackButton")!;
        var focused = FocusManager.GetFocusedElement(panel.XamlRoot!) as FrameworkElement;
        var notice = (InfoBar)panel.FindName("SettingsNotice");
        File.WriteAllText(Path.Combine(folder, file + ".json"), JsonSerializer.Serialize(new
        {
            scale = panel.XamlRoot!.RasterizationScale, panel.ActualWidth, panel.ActualHeight,
            backVisible = back.ActualWidth > 0, focused = focused?.Name,
            noticeTitle = notice.IsOpen ? notice.Title : null, rows
        }));
    }
}
