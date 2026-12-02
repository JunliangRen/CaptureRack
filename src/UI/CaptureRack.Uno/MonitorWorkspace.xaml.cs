using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace : UserControl
{
    private static readonly WorkspacePresentation Presentation = new(WorkspaceCapabilities.TestSignal, false, true);
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1d / 60) };
    private Image Picture => PictureLayers.Picture;
    private TestSignalMonitorSession? session;
    private PreviewFrame? frame;
    private VideoScopes? visibleScopes;
    private StereoLevels? displayedSpectrum;
    private TestSignalEvents? displayedEvents;
    private string? filterError;
    private WorkspaceLayoutMode requestedLayout = WorkspaceLayoutMode.Focus;
    private TestSignalRecording? recording;
    private bool recordingTransition;
    private bool pickingOutput;
    private bool canRecord;
    internal event Action<Task<TestSignalRecording>>? RecordingStarted;
    internal event Action? SourceAvailabilityChanged;
    internal bool CanSwitchSource => Scenario.IsEnabled;
    private bool presented;
    private bool stopping;
    private bool closed;

    private TextBox OutputDirectory => OutputCard.OutputPath;
    private Button ChooseDirectory => OutputCard.BrowseButton;
    private Studio.StudioOutputPicker RecordingFormat => OutputCard.RecordingOutputPicker;
    private Studio.StudioVideoPicker VideoCodec => OutputCard.VideoCodecPicker;
    private Studio.StudioAudioPicker AudioCodec => OutputCard.AudioCodecPicker;
    private TextBox VideoBitrate => OutputCard.RecordingBitrateBox;
    private TextBox VideoLevel => OutputCard.RecordingLevelBox;
    private CheckBox Deinterlace => OutputCard.RecordingDeinterlaceBox;
    private TextBlock CapacityText => OutputCard.InspectorStorageStatus;
    private ComboBox Scenario => TestInspector.Scenario;
    private Button PreviewButton => CaptureCommands.StartButtonPart;
    private Button RecordButton => CaptureCommands.RecordButtonPart;

    private Studio.StudioLayoutStrip LayoutStrip => Toolbar.LayoutSegmentTrack;
    internal void ApplyLayoutLanguage()
    {
        IdlePreview.PreviewPlaceholderText.Text = StudioLabels.Get("WaitingPreview");
        IdlePreview.PreviewPlaceholderHint.Text = StudioLabels.Get("PreviewBeforeRecording");
        IdlePreview.PlaceholderStartLabel.Text = StudioLabels.Get("StartPreview");
        LayoutStrip.ApplyLanguage(StudioLabels.Get);
        TestInspector.ApplyLanguage(StudioLabels.Get);
    }

    internal Studio.StudioCaptureWorkbench CaptureWorkbench => Workbench;

    public MonitorWorkspace()
    {
        InitializeComponent();
        FooterLayout.SizeChanged += (_, args) => FooterLayout.ArrangeTelemetry(ClipStatus,
            StudioShellLayout.Footer(args.NewSize.Width, false).Compact);
        AudioPanel.Loaded += (_, _) => AudioPanel.RefreshTheme();
        AudioPanel.ActualThemeChanged += (_, _) => AudioPanel.RefreshTheme();
        Toolbar.StageSignalBadge.Visibility = Visibility.Collapsed;
        OutputCard.RecordingEncodingPanel.Visibility = Visibility.Visible;

        ChooseDirectory.Click += ChooseDirectory_Click;
        OutputDirectory.TextChanged += Directory_TextChanged;
        VideoBitrate.TextChanged += Directory_TextChanged;
        VideoLevel.TextChanged += Directory_TextChanged;
        RecordingFormat.SelectionChanged += RecordingFormat_SelectionChanged;
        VideoCodec.SelectionChanged += Encoding_SelectionChanged;
        AudioCodec.SelectionChanged += Encoding_SelectionChanged;
        Deinterlace.Click += Deinterlace_Click;
        OutputCard.BitratePresetAutoBtn.Click += (_, _) => VideoBitrate.Text = "";
        foreach (var button in new[] { OutputCard.BitratePreset15Btn, OutputCard.BitratePreset25Btn, OutputCard.BitratePreset50Btn })
            button.Click += (_, _) => VideoBitrate.Text = button.Tag.ToString();
        OutputCard.EnableDeinterlaceQuickButton.Click += (_, _) => { Deinterlace.IsChecked = true; UpdateCommands(); };
        IdlePreview.PlaceholderStartButton.Click += Preview_Click;
        TestInspector.ScenarioChanged += (_, _) => ScenarioChanged();
        LayoutStrip.Selected += SelectLayout_Click;
        PreviewButton.Click += Preview_Click;
        RecordButton.Click += Record_Click;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Picture, "Test signal picture");
        AudioPanel.ApplyLanguage(StudioLabels.Get, System.Globalization.CultureInfo.CurrentCulture);
        AudioPanel.MonitorRouteSelected += (_, route) => SpeakerRoute.SelectedIndex = route.PairIndex;
        LoadSpeakerPreferences();
        WaveformMode.SelectedIndex = SpeakerPreferences.ScopeWaveformMode == "RgbParade" ? 1 : 0;
        WaveformScale.SelectedIndex = SpeakerPreferences.ScopeLumaScale == "Ire" ? 1 : 0;
        scopeControlsReady = true;
        RestoreEncoding();
        spaceTimer.Tick += (_, _) => RefreshCapacity(true);
        encodingControlsReady = true;
        UpdateCommands();
        clock.Tick += Paint;
    }

    internal void SetPresented(bool visible)
    {
        presented = visible;
        if (visible) spaceTimer.Start(); else spaceTimer.Stop();
        RefreshCapacity(true);
        RefreshLayout();
        UpdateClock();
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (closed || stopping)
            return;
        if (session is { } active)
        {
            stopping = true;
            speaker?.Enabled = false;
            UpdateClock();
            UpdateCommands();
            _ = active.StopAsync(); // ObserveCompletionAsync owns completion for this run.
            return;
        }

        var scenario = Scenario.SelectedIndex switch
        {
            1 => TestSignalScenario.TimingFaults,
            2 => TestSignalScenario.MultiChannel,
            _ => TestSignalScenario.Normal
        };
        speaker = new SpeakerMonitor(SpeakerBackend)
        {
            DeviceId = SpeakerPreferences.DeviceId,
            Volume = SpeakerPreferences.AudioMonitorVolume,
            Enabled = SpeakerPreferences.AudioMonitorEnabled
        };
        session = TestSignalMonitorSession.Start(scenario, speaker, SpeakerPreferences.Route);
        InputState.Text = "Starting";
        RefreshLayout();
        UpdateCommands();
        UpdateClock();
        _ = ObserveCompletionAsync(session);
    }

    private async Task ObserveCompletionAsync(TestSignalMonitorSession active)
    {
        string status = "Stopped";
        try { await active.Completion; }
        catch (Exception ex) { status = $"Preview failed: {ex.GetBaseException().Message}"; }
        if (closed || !ReferenceEquals(active, session))
            return;

        session = null;
        CloseSpeaker();
        stopping = false;
        UpdateClock();
        ClearPreview();
        InputState.Text = status;
        UpdateCommands();
    }

    private void ClearPreview()
    {
        frame = null;
        visibleScopes = null;
        Picture.Source = Waveform.Source = VectorPlot.Source = null;
        RefreshScopeAxis();
        FrameNumber.Text = "";
        ClearSpectrum();
        displayedEvents = null;
        LockSummary.Text = "Stopped";
        FrameSummary.Text = "";
        EventList.ItemsSource = null;
        EmptyEvents.Visibility = Visibility.Visible;
        AudioPanel.Reset();
        ShowFilterError(null);
    }

    private void Directory_TextChanged(object sender, TextChangedEventArgs e) => UpdateCommands();

    private void RecordingFormat_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCommands();

    private async void ChooseDirectory_Click(object sender, RoutedEventArgs e)
    {
        pickingOutput = true;
        UpdateCommands();
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (!closed && folder is not null)
                OutputDirectory.Text = folder.Path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or NotImplementedException or COMException or Win32Exception)
        {
            if (!closed) ShowClipStatus($"Could not choose folder. {ex.Message}");
        }
        finally
        {
            pickingOutput = false;
            if (!closed) UpdateCommands();
        }
    }

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (closed || stopping || recordingTransition || session is not { } active)
            return;
        recordingTransition = true;
        UpdateCommands();
        try
        {
            if (recording is { } current)
            {
                ShowClipStatus($"Saving {Path.GetFileName(current.Path)}");
                await active.StopRecordingAsync();
            }
            else
            {
                var directory = OutputDirectory.Text;
                if (!Path.IsPathFullyQualified(directory))
                    throw new ArgumentException("Enter an absolute output folder.");
                var channels = SourceChannels;
                var encoding = SelectedEncoding().Encoding;
                var localTime = DateTime.Now;
                string label = string.IsNullOrWhiteSpace(OutputCard.RecordingLabelBox.Text) ? "TestSignal" : OutputCard.RecordingLabelBox.Text;
                var start = Task.Run(() =>
                {
                    var path = encoding.IsSoftware
                        ? Path.Combine(directory, $"{RecordingPaths.BuildPrefix(label, localTime)}_{encoding.FileTagForAudioChannels(channels)}.mkv")
                        : RecordingPaths.BuildMovPath(directory, label, localTime, "10bit-Uncompressed",
                            channels == 8 ? "16bit-8ch-PCM" : "16bit-PCM");
                    return active.StartRecording(path, encoding);
                });
                RecordingStarted?.Invoke(start);
                var handle = await start;
                if (closed) return;
                recording = handle;
                ShowClipStatus($"Recording {Path.GetFileName(handle.Path)}");
                _ = ObserveRecordingAsync(handle);
            }
        }
        catch (Exception ex)
        {
            if (!closed) ShowClipStatus($"Recording failed. {ex.Message}");
        }
        finally
        {
            recordingTransition = false;
            if (!closed) UpdateCommands();
        }
    }

    private async Task ObserveRecordingAsync(TestSignalRecording handle)
    {
        string status;
        try
        {
            var clip = await handle.Completion;
            status = clip.Capture.CaptureError is { } error
                ? $"Recording interrupted. {error} · {clip.Path}"
                : $"Saved {Path.GetFileName(clip.Path)}";
        }
        catch (Exception ex) { status = $"Recording failed. {ex.Message}"; }
        if (closed || !ReferenceEquals(recording, handle)) return;
        recording = null;
        ShowClipStatus(status);
        UpdateCommands();
    }

    private void ShowClipStatus(string text)
    {
        ClipStatus.Text = text;
        ToolTipService.SetToolTip(ClipStatus, text);
    }

    private void UpdateCommands()
    {
        if (CaptureCommands is null || OutputDirectory is null || !encodingControlsReady) return;
        IdlePreview.Visibility = session == null ? Visibility.Visible : Visibility.Collapsed;
        canRecord = session?.CanStartRecording == true;
        var commands = new WorkspaceCommandState
        {
            Input = WorkspaceInputKind.Capture,
            SettingsReady = true,
            SourceReady = true,
            Closing = closed,
            PreviewActive = session != null,
            PreviewReady = canRecord,
            SourceCanRecord = canRecord,
            CanRecordAudio = true,
            HasRecorder = true,
            SupportsRecording = true,
            PickingOutput = pickingOutput,
            RecordingActive = recording != null,
            RecordingTransition = recordingTransition,
            HasOutputPath = !string.IsNullOrWhiteSpace(OutputDirectory.Text),
            PreviewStop = stopping ? PreviewStopState.Stopping : PreviewStopState.Available
        }.Evaluate();
        CaptureCommands.ShowActions(StudioLabels.Get(session == null ? "StartPreview" : "StopPreview"),
            recording != null ? StudioLabels.Get("StopRecording") : RecordingFormat.SelectedIndex == 0 ? "Record MOV" : "Record",
            session != null, recording != null, recordingTransition);
        PreviewButton.IsEnabled = commands.PreviewOrPlayback.Enabled;
        if (Scenario.IsEnabled != commands.Idle)
        {
            Scenario.IsEnabled = commands.Idle;
            SourceAvailabilityChanged?.Invoke();
        }
        var valid = UpdateEncodingControls();
        RememberEncoding();
        RefreshCapacity();
        RecordButton.IsEnabled = commands.Recording.Enabled && (recording != null || valid);
        OutputCard.RecordingLabelBox.IsEnabled = commands.CanChooseOutput;
        VideoCodec.IsEnabled = AudioCodec.IsEnabled = VideoBitrate.IsEnabled =
            VideoLevel.IsEnabled = Deinterlace.IsEnabled = commands.CanChooseOutput;
        OutputCard.BitratePresetAutoBtn.IsEnabled = OutputCard.BitratePreset15Btn.IsEnabled =
            OutputCard.BitratePreset25Btn.IsEnabled = OutputCard.BitratePreset50Btn.IsEnabled =
            OutputCard.EnableDeinterlaceQuickButton.IsEnabled = commands.CanChooseOutput;
        RecordingFormat.IsEnabled = OutputDirectory.IsEnabled = ChooseDirectory.IsEnabled = commands.CanChooseOutput;
    }

    private void SelectLayout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceLayoutMode>(tag, out var mode))
            requestedLayout = mode;
        RefreshLayout();
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshLayout();

    private void RefreshLayout()
    {
        var layout = Presentation.Arrange(requestedLayout, SplitSecondaryInstrument.Vector);
        LayoutStrip.SetActive(layout.Mode);
        SpectrumPanel.Visibility = layout.Mode == WorkspaceLayoutMode.Spectrum ? Visibility.Visible : Visibility.Collapsed;
        EventsPanel.Visibility = layout.Mode == WorkspaceLayoutMode.Events ? Visibility.Visible : Visibility.Collapsed;
        var stacked = ActualWidth < 680;
        var split = layout.ShowsSplitDivider;
        WaveColumn.Width = new GridLength(split && !stacked ? 2 : 0, GridUnitType.Star);
        WaveRow.Height = new GridLength(split && stacked ? 2 : 0, GridUnitType.Star);
        Grid.SetColumn(WavePanel, split && !stacked ? 1 : 0);
        Grid.SetRow(WavePanel, split && stacked ? 1 : 0);
        WavePanel.Margin = !split ? default : stacked ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
        PicturePanel.Visibility = layout.ShowsPreview ? Visibility.Visible : Visibility.Collapsed;
        WavePanel.Visibility = layout.ShowsLuma ? Visibility.Visible : Visibility.Collapsed;
        var sideBySide = layout.Mode == WorkspaceLayoutMode.Scopes && !stacked;
        VectorColumn.Width = new GridLength(sideBySide ? 1 : 0, GridUnitType.Star);
        VectorRow.Height = new GridLength(sideBySide ? 0 : 1, GridUnitType.Star);
        Grid.SetColumn(VectorPanel, sideBySide ? 1 : 0);
        Grid.SetRow(VectorPanel, sideBySide ? 0 : 1);
        AudioPanel.Visibility = Presentation.ShowsAudioMeter(ActualWidth, false) ? Visibility.Visible : Visibility.Collapsed;
        if (session is { } active)
        {
            active.SetScopeDisplayMode(SelectedScopeMode, IreScale);
            active.RenderScopes = presented && layout.ShowsLuma;
            active.RenderSpectrum = presented && layout.Mode == WorkspaceLayoutMode.Spectrum;
            if (!active.RenderSpectrum && displayedSpectrum is not null)
                ClearSpectrum();
            UpdateWaveformSize();
        }
    }

    private void PictureArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var aspect = PreviewGeometry.DisplayAspectRatio(PreviewAspectMode.Auto,
            frame?.Width ?? 0, frame?.Height ?? 0, frame?.DisplayAspectRatio ?? 0);
        var bounds = PreviewGeometry.FitSurface(e.NewSize.Width, e.NewSize.Height, aspect, 0);
        PictureLayers.Width = bounds.Width;
        PictureLayers.Height = bounds.Height;
    }

    private void UpdateClock()
    {
        if (presented && session is not null && !stopping && !closed)
            clock.Start();
        else
            clock.Stop();
    }

    private void Paint(object? sender, object e)
    {
        if (!presented || stopping || session is not { } active)
            return;
        UpdateSpeakerStatus();
        if (canRecord != active.CanStartRecording)
            UpdateCommands();
        if (active.TryTakeLatest(ref frame) && frame != null)
        {
            if (PicturePanel.Visibility == Visibility.Visible)
                PaintPixels(Picture, frame.Pixels, frame.Width, frame.Height);
            InputState.Text = frame.NoInput ? "No signal" : "Input present";
            ShowFilterError(frame.FilterError);
            FrameNumber.Text = frame.NoInput && PicturePanel.Visibility == Visibility.Collapsed && EventsPanel.Visibility == Visibility.Collapsed
                ? $"No signal · Frame {frame.SourceTag}" : $"Frame {frame.SourceTag}";
        }
        if (active.RenderScopes)
            active.VisitScopes(PaintScope);
        if (active.RenderSpectrum)
            PaintSpectrum(active.AudioSpectrum);
        if (EventsPanel.Visibility == Visibility.Visible)
            PaintEvents(active.ReadEvents());
        if (AudioPanel.Visibility == Visibility.Visible && active.AudioLevels is { } levels)
        {
            AudioPanel.UpdateLevels(levels, System.Globalization.CultureInfo.CurrentCulture);
            AudioPanel.StepBallistics();
        }
    }

    private void ClearSpectrum()
    {
        displayedSpectrum = null;
        SpectrumPlot.Clear();
        SpectrumHeading.Text = "PCM spectrum";
    }

    private void PaintSpectrum(StereoLevels? levels)
    {
        if (ReferenceEquals(displayedSpectrum, levels)) return;
        if (levels?.Spectrum is not { } bins)
        {
            ClearSpectrum();
            return;
        }
        if (displayedSpectrum is { } previous && previous.MonitorRoute != levels.MonitorRoute)
            SpectrumPlot.Clear();
        if (displayedSpectrum?.SampleRate != levels.SampleRate)
            SpectrumHeading.Text = $"PCM spectrum · {levels.SampleRate / 1000d:G} kHz · 0–{levels.SampleRate / 2000d:G} kHz";
        SpectrumPlot.Show(bins as float[] ?? [.. bins], 0, levels.SampleRate / 2d, levels.SpectrumFloorDbfs);
        displayedSpectrum = levels;
    }

    private void PaintEvents(TestSignalEvents status)
    {
        if (displayedEvents == status) return;
        var signal = status.NoInput switch { true => "No signal", false => "Input present", _ => "Waiting for input" };
        LockSummary.Text = $"{signal} · Lock losses {status.SignalLossCount:N0} · Time unlocked {status.SignalLossDuration.TotalSeconds:F3} s";
        FrameSummary.Text = $"No-input frames {status.NoInputFrames:N0} · Suspected input drops {status.MissingFrames:N0} · Preview skips {status.PreviewSkippedFrames:N0}";
        if (!ReferenceEquals(displayedEvents?.Events, status.Events))
        {
            EmptyEvents.Visibility = status.Events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EventList.ItemsSource = status.Events.Select(item => $"{item.TimeLabel}   {item.Description}").ToArray();
        }
        displayedEvents = status;
    }

    private void ShowFilterError(string? error)
    {
        if (filterError == error)
            return;
        filterError = error;
        FilterWarning.Text = error is null ? "" : $"BWDIF unavailable. Showing interlaced video. {error}";
        FilterWarning.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static void PaintPixels(Image target, byte[] pixels, int width, int height)
    {
        if (target.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
        {
            bitmap = new WriteableBitmap(width, height);
            target.Source = bitmap;
        }
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(pixels, 0, checked(width * height * 4));
        bitmap.Invalidate();
    }

    internal void Close()
    {
        closed = true;
        spaceTimer.Stop();
        space.Clear();
        clock.Stop();
        clock.Tick -= Paint;
        // Window.Closed has no deferral. The producer uses a dedicated worker and never waits on this dispatcher.
        var completion = session?.StopAsync();
        CloseSpeaker();
        try { completion?.GetAwaiter().GetResult(); }
        catch (Exception ex) { Debug.WriteLine(ex); }
        session = null;
        SaveSpeakerPreferences();
        preferenceWrite.GetAwaiter().GetResult();
        ClearPreview();
    }
}
