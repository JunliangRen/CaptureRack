using System.Text.Json;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public static partial class StartupHook
{
    private static async Task CheckStudioSettingsAndReportsAsync(Window window, FrameworkElement page)
    {
        await ChooseSourceAsync(page, "Audio");
        await StudioWindowContract.CheckUnavailableSourceAsync(page, Press);
        Navigate(page, "QcModeButton");
        var report = (UserControl)page.FindName("Reports");
        var check = page.GetType().GetMethod("CheckFileAsync", Members)!;
        // Feed receiver notifications at the same boundary as an attached ramp writer.
        var update = page.GetType().GetMethod("UpdateRfClip", Members)!;
        var ramp = new RfClipEntry(Guid.NewGuid(), Path.Combine(Evidence, "ramp.raw"), RfClipStage.Verifying, false);
        var other = ramp with { Id = Guid.NewGuid(), Path = Path.Combine(Evidence, "second.raw") };
        void Ramp(RfClipEntry row) => update.Invoke(page, [row]);
        void ExpectRamp(int count)
        {
            foreach (var workspace in new[] { "MonitorContent", "RfContent" })
            {
                var footer = Part(Part(page, workspace), "Footer");
                var busy = (ProgressRing)Part(footer, "FooterQcActiveSpinner");
                var caption = ((TextBlock)Part(footer, "FooterQcStageText")).Text;
                if (busy.IsActive != (count > 0) || (count > 0 && caption != $"RF ramp QC ({count})") ||
                    ((Button)Part(footer, "CancelQcButton")).Visibility != Visibility.Collapsed)
                    throw new InvalidDataException($"RF ramp count {count} in {workspace}: {caption}");
            }
        }
        Ramp(ramp);
        Ramp(ramp);
        Ramp(other);
        ExpectRamp(2);
        await Until(() => StudioWindowContract.FindVisible(page, "CaptureFooter") != null, "capture footer in QC");
        var footerBeforeSettings = StudioWindowContract.FindVisible(page, "CaptureFooter");
        Press((Button)Header(page).FindName("OpenSettingsButton"));
        await Until(() => StudioWindowContract.FindVisible(page, "BackButton") != null, "settings during queued ramp QC");
        if (footerBeforeSettings == null || !ReferenceEquals(footerBeforeSettings, StudioWindowContract.FindVisible(page, "CaptureFooter")))
            throw new InvalidDataException("Settings hid the source footer while two ramp checks were pending.");
        Press((Button)Header(page).FindName("OpenSettingsButton"));
        Ramp(other with { Stage = RfClipStage.Failed, Error = "input error" });
        ExpectRamp(1);
        var cancelButtons = new[]
        {
            (Button)Part(report, "QcCancelButton"),
            (Button)Part(Part(Part(page, "MonitorContent"), "Footer"), "CancelQcButton"),
            (Button)Part(Part(Part(page, "RfContent"), "Footer"), "CancelQcButton")
        };
        var header = Header(page);
        var opener = (Button)header.FindName("QuickSourceButton");
        var rack = (ItemsControl)header.FindName("SourceRackList");
        var notice = (TextBlock)header.FindName("SourceRackLockNotice");
        var summary = (TextBlock)header.FindName("ConfigurationSummary");
        var selectSource = page.GetType().GetMethod("SelectSource", Members)!;
        foreach (var (button, source) in cancelButtons.Zip(new[] { "Audio", "RfFile", "TestSignal" }))
        {
            await ChooseSourceAsync(page, source);
            Navigate(page, "QcModeButton");
            opener.Flyout.ShowAt(opener);
            Button? TestSignalRow() => Descendants(rack).OfType<Button>().FirstOrDefault(row => Equals(row.Tag, "builtin.test-signal"));
            await Until(() => TestSignalRow() is { IsEnabled: true }, "background ramp QC allows source selection");
            var original = summary.Text;
            void AssertLocked()
            {
                if (notice.Visibility != Visibility.Visible || TestSignalRow() is not { IsEnabled: false } ||
                    ((Button)Part(report, "CheckFileButton")).IsEnabled || ((Button)Part(report, "RecoverMkvButton")).IsEnabled)
                    throw new InvalidDataException("Foreground QC left the open source rack selectable.");
                selectSource.Invoke(page, [source == "TestSignal" ? "windows.audio" : "builtin.test-signal"]);
                if (summary.Text != original)
                    throw new InvalidDataException("The source changed during foreground QC.");
            }
            var active = (Task)check.Invoke(page, [Path.Combine(Evidence, "fixtures", "clean.mov")])!;
            if (active.IsCompleted || cancelButtons.Any(b => !b.IsEnabled))
                throw new InvalidDataException("The foreground check should enable all cancellation controls.");
            page.UpdateLayout();
            AssertLocked();
            var visibleCancel = StudioWindowContract.FindVisible(page, "CancelQcButton");
            if (!ReferenceEquals(visibleCancel, cancelButtons[source == "RfFile" ? 2 : 1]))
                throw new InvalidDataException("The selected source did not expose foreground QC cancellation.");
            Press(button);
            if (cancelButtons.Any(b => b.IsEnabled))
                throw new InvalidDataException("Cancelling a foreground check left another cancel action enabled.");
            AssertLocked();
            await active;
            await Until(() => notice.Visibility == Visibility.Collapsed && TestSignalRow() is { IsEnabled: true },
                "the open rack unlocks after cancellation while background QC is pending");
            opener.Flyout.Hide();
            ExpectRamp(1);
        }
        await ChooseSourceAsync(page, "TestSignal");
        Navigate(page, "QcModeButton");
        var outcomes = new List<object>();
        foreach (var (file, title) in new[] { ("clean.mov", "QcPassed"), ("continuity.ts", "TsCheckWarnings"), ("truncated.dv", "DvCheckFailed") })
        {
            var path = Path.Combine(Evidence, "fixtures", file);
            var displayed = report.GetType().GetProperty("DisplayedEntry")!;
            var previous = displayed.GetValue(report);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reserved = RecordingQc(page).EnqueueOnWorker(path, () => release.Task);
            try
            {
                await (Task)check.Invoke(page, [path])!;
                var status = (InfoBar)page.FindName("Status");
                if (!ReferenceEquals(displayed.GetValue(report), previous) || !status.IsOpen || status.Title != "Recorded clip")
                    throw new InvalidDataException($"Opening {file} while its recording QC was pending ran another check.");
            }
            finally
            {
                release.TrySetResult();
                await reserved;
            }
            string[] stages = Path.GetExtension(file) switch
            {
                ".mov" => ["Starting file QC.", "Inspecting video and audio tracks.",
                    "Decoding video and PCM and writing FrameMD5.", "Analyzing video and audio for QCTools."],
                ".ts" => ["Analyzing transport stream\u2026"],
                _ => ["Checking DV"]
            };
            TextBlock Caption(string workspace) => (TextBlock)Part(Part(Part(page, workspace), "Footer"), "FooterQcStageText");
            await StudioWindowContract.CheckQcStagesAsync(Caption("MonitorContent"), stages, () =>
                StudioWindowContract.CheckQcStagesAsync(Caption("RfContent"), stages, () => (Task)check.Invoke(page, [path])!));
            var entry = displayed.GetValue(report)!;
            string? Get(string property) => entry.GetType().GetProperty(property)!.GetValue(entry)?.ToString();
            if (Get("FileName") != file || Get("TitleKey") != title) throw new InvalidDataException(file);
            var banner = (Border)Part(report, "QcOutcomeBanner");
            var titleText = ((TextBlock)Part(report, "QcOutcome")).Text;
            var warnings = (IReadOnlyList<string>)entry.GetType().GetProperty("Warnings")!.GetValue(entry)!;
            string? resultLabel = null;
            foreach (var workspace in new[] { "MonitorContent", "RfContent" })
            {
                var footer = Part(Part(page, workspace), "Footer");
                var badge = (Button)Part(footer, "QcResultsButton");
                var dot = (Microsoft.UI.Xaml.Shapes.Rectangle)Part(footer, "QcResultsDot");
                var label = ((TextBlock)Part(footer, "QcResultsLabel")).Text;
                static Windows.UI.Color Color(Microsoft.UI.Xaml.Media.Brush brush) =>
                    ((Microsoft.UI.Xaml.Media.SolidColorBrush)brush).Color;
                if (Color(dot.Fill) != Color(banner.BorderBrush) || Color(badge.BorderBrush) != Color(banner.BorderBrush)
                    || Color(badge.Background) != Color(banner.Background) || string.IsNullOrWhiteSpace(label)
                    || (warnings.Count == 0 && label != titleText) || (resultLabel != null && resultLabel != label))
                    throw new InvalidDataException($"{workspace} QC result for {file}: {label}");
                resultLabel = label;
            }
            outcomes.Add(new { file, title, severity = Get("Severity"), summary = Get("Summary"), resultLabel });
        }
        ExpectRamp(1);
        Ramp(ramp with { Stage = RfClipStage.Saved });
        ExpectRamp(0);
        var settings = (Button)Header(page).FindName("OpenSettingsButton");
        Press(settings);
        var panel = (UserControl)page.FindName("SettingsPage");
        if (panel.Visibility != Visibility.Visible) throw new InvalidOperationException("Settings did not open.");
        await Until(() => StudioWindowContract.FindVisible(panel, "LanguagePicker") != null, "render shared settings controls");
        var theme = (ComboBox)StudioWindowContract.FindVisible(panel, "ThemePicker")!;
        var language = (ComboBox)StudioWindowContract.FindVisible(panel, "LanguagePicker")!;
        await StudioWindowContract.CheckSettingsAsync(window, panel, Evidence, Press);
        var heading = (TextBlock)report.FindName("QcHeading");
        // The selected DV report remains in history while a new MOV is being decoded.
        // Switching the UI language must leave the foreground file and its progress visible.
        var pending = (Task)check.Invoke(page, [Path.Combine(Evidence, "fixtures", "clean.mov")])!;
        if (pending.IsCompleted) throw new InvalidOperationException("Expected an active MOV check");
        language.SelectedIndex = 1;
        if (((TextBlock)report.FindName("QcFileName")).Text != "clean.mov" ||
            ((ProgressBar)report.FindName("QcProgressBar")).Visibility != Visibility.Visible)
            throw new InvalidDataException("Changing language replaced the active QC presentation");
        await pending;
        var labels = new HashSet<string>();
        var deviceLabels = new HashSet<string>();
        var outputs = (ComboBox)StudioWindowContract.FindVisible(panel, "AudioOutputPicker")!;
        foreach (ComboBoxItem item in language.Items)
        {
            language.SelectedItem = item;
            if (!labels.Add(heading.Text)) throw new InvalidDataException("Duplicated QC heading for " + item.Tag);
            var systemDefault = (CaptureRack.Audio.PlaybackDevice)outputs.Items[0];
            if (systemDefault.Id != "" || !deviceLabels.Add(systemDefault.Name))
                throw new InvalidDataException("Stale default output label for " + item.Tag);
            foreach (ComboBoxItem appearance in theme.Items)
            {
                theme.SelectedItem = appearance;
                var expected = (string)appearance.Tag == "System" ? ElementTheme.Default : Enum.Parse<ElementTheme>((string)appearance.Tag);
                if (page.RequestedTheme != expected) throw new InvalidDataException("Theme " + appearance.Tag);
            }
        }
        language.SelectedIndex = 0;
        theme.SelectedIndex = 0;
        Press((Button)StudioWindowContract.FindVisible(panel, "BackButton")!);
        if (panel.Visibility != Visibility.Collapsed || report.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Settings did not return to QC.");
        File.WriteAllText(Path.Combine(Evidence, "configuration.json"), JsonSerializer.Serialize(new { outcomes, labels }));
        Navigate(page, "CaptureModeButton");
    }
}
