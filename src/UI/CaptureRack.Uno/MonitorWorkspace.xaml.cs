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
    private readonly BroadcastMeterBallistics meter = new();
    private TestSignalMonitorSession? session;
    private PreviewFrame? frame;
    private VideoScopes? visibleScopes;
    private string? filterError;
    private WorkspaceLayoutMode requestedLayout = WorkspaceLayoutMode.Focus;
    private TestSignalRecording? recording;
    private bool recordingTransition;
    private bool pickingOutput;
    private bool canRecord;
    internal event Action<Task<TestSignalRecording>>? RecordingStarted;
    private bool presented;
    private bool stopping;
    private bool closed;

    public MonitorWorkspace()
    {
        InitializeComponent();
        LoadSpeakerPreferences();
        clock.Tick += Paint;
    }

    internal void SetPresented(bool visible)
    {
        presented = visible;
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
        Picture.Source = Waveform.Source = null;
        FrameNumber.Text = "";
        meter.Reset();
        LeftMeter.Value = RightMeter.Value = 0;
        ShowFilterError(null);
    }

    private void Directory_TextChanged(object sender, TextChangedEventArgs e) => UpdateCommands();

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
                var audioTag = Scenario.SelectedIndex == 2 ? "16bit-8ch-PCM" : "16bit-PCM";
                var localTime = DateTime.Now;
                var start = Task.Run(() => active.StartRecording(RecordingPaths.BuildMovPath(directory,
                    "TestSignal", localTime, "10bit-Uncompressed", audioTag)));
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
        if (RecordButton is null || OutputDirectory is null) return;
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
        PreviewButton.Content = session == null ? "Start preview" : "Stop preview";
        PreviewButton.IsEnabled = commands.PreviewOrPlayback.Enabled;
        Scenario.IsEnabled = commands.Idle;
        RecordButton.Content = recording == null ? "Record MOV" : "Stop recording";
        RecordButton.IsEnabled = commands.Recording.Enabled;
        OutputDirectory.IsEnabled = ChooseDirectory.IsEnabled = commands.CanChooseOutput;
    }

    private void SelectLayout_Click(object sender, RoutedEventArgs e)
    {
        requestedLayout = sender == SplitButton ? WorkspaceLayoutMode.Split : WorkspaceLayoutMode.Focus;
        RefreshLayout();
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshLayout();

    private void RefreshLayout()
    {
        var layout = Presentation.Arrange(requestedLayout, SplitSecondaryInstrument.Vector);
        FocusButton.IsChecked = layout.Mode == WorkspaceLayoutMode.Focus;
        SplitButton.IsChecked = layout.Mode == WorkspaceLayoutMode.Split;
        var stacked = ActualWidth < 680;
        Grid.SetColumn(DirectoryControls, stacked ? 0 : 1);
        Grid.SetColumnSpan(DirectoryControls, stacked ? 4 : 1);
        Grid.SetRow(DirectoryControls, stacked ? 1 : 0);
        WaveColumn.Width = new GridLength(layout.ShowsLuma && !stacked ? 2 : 0, GridUnitType.Star);
        WaveRow.Height = new GridLength(layout.ShowsLuma && stacked ? 2 : 0, GridUnitType.Star);
        Grid.SetColumn(WavePanel, stacked ? 0 : 1);
        Grid.SetRow(WavePanel, stacked ? 1 : 0);
        WavePanel.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
        WavePanel.Visibility = layout.ShowsLuma ? Visibility.Visible : Visibility.Collapsed;
        AudioPanel.Visibility = Presentation.ShowsAudioMeter(ActualWidth, false) ? Visibility.Visible : Visibility.Collapsed;
        if (session is { } active)
        {
            active.RenderScopes = presented && layout.ShowsLuma;
            UpdateWaveformSize();
        }
    }

    private void PictureArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var aspect = PreviewGeometry.DisplayAspectRatio(PreviewAspectMode.Auto,
            frame?.Width ?? 0, frame?.Height ?? 0, frame?.DisplayAspectRatio ?? 0);
        var bounds = PreviewGeometry.FitSurface(e.NewSize.Width, e.NewSize.Height, aspect, 0);
        Picture.Width = bounds.Width;
        Picture.Height = bounds.Height;
    }

    private void Waveform_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateWaveformSize();

    private void UpdateWaveformSize()
    {
        if (session is { RenderScopes: true } active && Waveform.ActualWidth > 0 && Waveform.ActualHeight > 0)
            active.SetScopeDisplaySize(Waveform.ActualWidth, Waveform.ActualHeight, 64, XamlRoot?.RasterizationScale ?? 1);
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
            PaintPixels(Picture, frame.Pixels, frame.Width, frame.Height);
            InputState.Text = frame.NoInput ? "No signal" : "Input present";
            ShowFilterError(frame.FilterError);
            FrameNumber.Text = $"Frame {frame.SourceTag}";
        }
        if (active.RenderScopes)
            active.VisitScopes(PaintScope);
        if (AudioPanel.Visibility == Visibility.Visible && active.AudioLevels is { } levels)
        {
            meter.UpdateInput(levels.LeftPeak, levels.RightPeak, levels.LeftClips, levels.RightClips);
            meter.StepFrame();
            LeftMeter.Value = meter.LeftNormalized;
            RightMeter.Value = meter.RightNormalized;
        }
    }

    private void ShowFilterError(string? error)
    {
        if (filterError == error)
            return;
        filterError = error;
        FilterWarning.Text = error is null ? "" : $"BWDIF unavailable. Showing interlaced video. {error}";
        FilterWarning.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PaintScope(VideoScopes scopes)
    {
        if (ReferenceEquals(visibleScopes, scopes))
            return;
        PaintPixels(Waveform, scopes.LumaWaveform, scopes.Raster.WaveWidth, scopes.Raster.WaveHeight);
        visibleScopes = scopes;
    }

    private static void PaintPixels(Image target, byte[] pixels, int width, int height)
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
