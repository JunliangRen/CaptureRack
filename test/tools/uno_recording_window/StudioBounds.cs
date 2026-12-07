using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

public static partial class StartupHook
{
    // The external X11 test clicks real controls and reads real pixels. Supply only their
    // arranged rectangles so changes in fonts, inspector docking or WM scale don't move the test.
    private static void ObserveStudioBounds(Window window, string path)
    {
        var page = window.Content as FrameworkElement ?? throw new InvalidOperationException("Missing window content");
        var watch = new HashSet<string>
        {
            "CaptureModeButton", "QcModeButton", "CaptureFooter", "QcHistoryList", "QuickSourceButton", "DeviceBox", "ToggleInspectorButton", "CloseInspectorButton", "InspectorPanel", "PictureSlot", "InstrumentFft", "QcCancelButton", "CheckFileButton", "QcToggleInlineLogButton", "QcInlineLogText", "SaveTsJsonButton",
            "ScenarioPicker", "FileRate", "RfOpenFile", "RfOpenFileLabel", "Housing", "RfPlaybackBar", "PlaybackFilePanel", "RfPlayPauseButton", "RfPlayPauseLabel", "RfPlaybackTime", "RfSeek", "BrowseButton", "BackButton", "AudioOutputPicker", "StartButton", "RecordButton", "PreviewDetail", "Metrics", "SplitResizeHandle",
            "OpenSettingsButton", "StageSignalText", "LayoutEventsBtn", "LayoutFocusBtn", "LayoutSplitBtn", "LayoutScopesBtn",
            "AudioMonitorMuteButton", "AudioMonitorVolumeButton", "MonitorOptionsButton", "LayoutSpectrumBtn", "PictureLayers", "ScopeLumaBtn", "ScopeParadeBtn", "ScopeScaleIreBtn", "ScopeScaleCodeBtn", "RfScopeViewbox", "WaveformPlot", "LumaScaleDescription", "ScopeStatus", "SecondaryInstrumentSubtitle", "SecondaryInstrumentTitle", "VectorPlot", "SpectrumPlot", "MeterRailsHost"
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        string? previous = null;
        timer.Tick += (_, _) =>
        {
            var boxes = new Dictionary<string, int[]>();
            void Visit(DependencyObject node)
            {
                if (node is FrameworkElement e)
                {
                    if (e.Visibility == Visibility.Collapsed) return;
                    if (watch.Contains(e.Name) && e.XamlRoot is { } root && e.ActualWidth > 0 && e.ActualHeight > 0)
                    {
                        var rect = e.TransformToVisual(page).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                        double scale = root.RasterizationScale;
                        boxes[e.Name] = [Px(rect.Left), Px(rect.Top), Px(rect.Right), Px(rect.Bottom)];
                        if (e is Microsoft.UI.Xaml.Controls.TextBlock { Name: "RfPlayPauseLabel" } action)
                            boxes["RfAction." + action.Text] = boxes[e.Name];
                        if (e is Microsoft.UI.Xaml.Controls.TextBlock { Name: "RfPlaybackTime" or "RfOpenFileLabel" or "LumaScaleDescription" or "ScopeStatus" or "StageSignalText" or "SecondaryInstrumentSubtitle" or "SecondaryInstrumentTitle" } caption)
                            boxes[e.Name + "." + caption.Text] = boxes[e.Name];
                        int Px(double dip) => (int)Math.Round(dip * scale);
                    }
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    Visit(VisualTreeHelper.GetChild(node, i));
            }
            Visit(page);
            if (page.XamlRoot is { } root)
                boxes["Viewport"] = [0, 0, (int)Math.Round(page.ActualWidth * root.RasterizationScale),
                    (int)Math.Round(page.ActualHeight * root.RasterizationScale)];
            string current = JsonSerializer.Serialize(boxes);
            if (current == previous) return;
            File.WriteAllText(path + ".tmp", current);
            File.Move(path + ".tmp", path, true);
            previous = current;
        };
        window.Closed += (_, _) => timer.Stop();
        timer.Start();
    }
}
