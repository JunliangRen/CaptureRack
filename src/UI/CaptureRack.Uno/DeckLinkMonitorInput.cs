using CaptureRack.App;
using CaptureRack.App.Views;
using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Studio;

namespace CaptureRack.Uno;

internal sealed class DeckLinkMonitorInput(DeckLinkInspectorView inspector, ISpeakerBackend output,
    Func<string> endpoint, Func<string> driver) : IStudioCameraInput
{
    private CaptureOperation? operation;
    private bool stopRequested;
    private bool restartRequested;
    private Func<Task>? scanBeforeRestart;
    internal bool CanChangeFormat => IsCapturing && stats != null && !IsStopping && !IsRecording && !IsFinalizing;

    internal void RequestPreviewRestart(Func<Task>? scan = null)
    {
        if (!CanChangeFormat) return;
        scanBeforeRestart = scan;
        restartRequested = true;
        operation!.RequestStop();
        Changed();
    }

    internal bool TakePreviewRestart()
    {
        var restart = restartRequested && PreviewFailure == null;
        restartRequested = false;
        return restart;
    }
    private PreviewRecorder? recorder;
    private SpeakerMonitor? speaker;
    private readonly DeckLinkClipSession clips = new();
    private CaptureStats? stats;
    private VideoMode? activeMode;
    private Func<string> outputFolder = () => "";
    private Func<string> tapeLabel = () => "";
    private Func<RecordingEncoding> recordingEncoding = () => new();
    public event Action<string, QcCaptureLog?>? RecordingPublished;
    public event EventHandler? StateChanged;
    public string BuildFilenamePreview(string label) => DeckLinkClip.PreviewName(label, inspector.SelectedVideoFormat,
        inspector.SelectedAudioFormat, (uint)RecordingAudioChannels, recordingEncoding());

    internal bool IsScanning => inspector.ActiveVancScan != null;
    public bool CanStart => !IsCapturing && !IsScanning && inspector.HasCompleteSelection;
    public bool IsCapturing => operation != null;
    public bool IsStopping => stopRequested || operation?.IsStopping == true;
    public bool SupportsRecording => inspector.HasCompleteSelection;
    public bool CanRecord => IsCapturing && !IsStopping && !IsFinalizing && stats?.CanStartRecording == true &&
        stats.SupportsRecordingAudioFormat(inspector.SelectedAudioFormat);
    public bool IsRecording => clips.IsRecording;
    public bool IsFinalizing => clips.IsTransitioning;
    internal VideoSignal Signal => stats?.Signal ?? VideoSignal.Unknown;
    public bool HasInput => Signal == VideoSignal.Present;
    internal global::CaptureRack.Monitoring.Session.TestSignalEvents? ReadEvents(long skipped) =>
        stats is { } s ? new(s.Signal switch { VideoSignal.Present => false, VideoSignal.NoInput => true, _ => null },
            s.NoInputFrames, s.MissingVideoFrames, skipped, s.VideoSignalLossCount, s.VideoSignalLossDuration, s.Events) : null;
    public long ReceivedUnits => DecodedFrames + (stats?.NoInputFrames ?? 0);
    public long DecodedFrames => stats?.VideoFrames ?? 0;
    public bool HasPreview => inspector.HasCompleteSelection;
    public bool HasAudio => inspector.SelectedAudioSource != null;
    public CaptureAudioInfo? AudioInfo => stats?.AudioInfo;
    internal VideoMode? Mode => activeMode ?? inspector.IdleDetectedMode ?? inspector.SelectedVideoSource?.ModesFor(inspector.SelectedVideoFormat)
        .FirstOrDefault(m => m.Id == inspector.SelectedMode?.Id);
    internal VideoMode? PictureMode => Mode ?? inspector.LastIdlePictureMode;
    public bool HasDeinterlace => Mode?.IsInterlaced != false;
    internal bool HasNtscGuide => DeckLinkCapture.IsNtscMode(inspector.SelectedMode?.Id ?? (HasInput ? activeMode?.Id : inspector.IdleDetectedMode?.Id));
    public int RecordingAudioRate => (int)CaptureAudio.SampleRate;
    public int RecordingAudioChannels => (int)(stats?.AudioChannels ?? inspector.SelectedAudioChannels);
    public string? PreviewHint => null;
    public string? PreviewFailure { get; private set; }
    public string? SavedPath { get; private set; }
    public string? RecordingReportPath => SavedPath is { } path && File.Exists(path + ".encoding.json") ? path + ".encoding.json" : null;
    public string? RecordingDetail { get; private set; }
    public SpeakerPlaybackState SpeakerState => speaker?.State ?? SpeakerPlaybackState.Off;

    public void Bind(Func<string, string> translate) => inspector.ApplyLanguage(translate, StudioLabels.Culture, true);
    public void NotifyOutputFolderChanged() { }
    public void SetRecordingTarget(Func<string> directory, Func<string> label, Func<RecordingEncoding> encoding,
        Func<RecordingEncoding> outputProfile) => (outputFolder, tapeLabel, recordingEncoding) = (directory, label, encoding);

    public double? EstimateSoftwareRate(RecordingEncoding encoding) =>
        RecordingEncodingRules.EstimateSoftwareBytesPerSecond(encoding.Output, encoding.VideoKbps, (uint)RecordingAudioChannels,
            (uint)inspector.SelectedAudioFormat, encoding.AudioCodec, Mode?.Width, Mode?.Height, Mode?.FramesPerSecond);
    internal RecordingCapacity NativeCapacity(ulong available) => Mode is { } mode
        ? RecordingCapacity.AtRate(available, DeckLinkCapture.EstimateRecordingBytesPerSecond(mode,
            inspector.SelectedVideoFormat, inspector.SelectedAudioFormat, (uint)RecordingAudioChannels))
        : RecordingCapacity.MissingVideoMode(available, inspector.SelectedMode is { Id: null });
    public IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(long skipped, Func<string, string> translate, IFormatProvider culture) =>
        stats is { } s ? VideoTelemetry.Format(s.VideoFrames, s.NoInputFrames, s.MissingVideoFrames, skipped, s.AudioPackets, translate, culture)
        : VideoTelemetry.IdleMetrics(translate);

    public async Task StartAsync(PreviewFeed feed)
    {
        if (!CanStart) return;
        var input = inspector.ReadCaptureSelection();
        var dispatcher = inspector.DispatcherQueue;
        using var monitor = new SpeakerMonitor(output) { DeviceId = endpoint() };
        using var run = new CaptureOperation();
        operation = run;
        speaker = monitor;
        var writer = recorder = new PreviewRecorder { ReadAudioFromUi = true };
        PreviewFailure = RecordingDetail = SavedPath = null;
        try
        {
            Changed();
            void Progress(VideoMode video, CaptureStats current) => dispatcher.TryEnqueue(() =>
            {
                if (operation != run || run.IsStopping) return;
                var modeChanged = activeMode != video;
                var controlsChanged = modeChanged || stats?.Signal != current.Signal ||
                    stats.CanStartRecording != current.CanStartRecording || stats.AudioInfo != current.AudioInfo;
                activeMode = video;
                stats = current;
                if (modeChanged) inspector.UpdateBitrateBadge(video);
                if (IsRecording && !IsFinalizing && (current.RecordingModeChanged || current.RecordingError != null))
                    _ = ChangeClipAsync(current.RecordingError);
                else if (controlsChanged)
                    Changed();
            });
            var final = await Task.Factory.StartNew(() => UnixDeckLinkCapture.Run(input.Device, input.Routing, input.Mode,
                input.Pixel, input.Audio, input.Channels, input.Analog, feed, writer, monitor, Progress, run.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            PreviewFailure = final.Error;
        }
        catch (OperationCanceledException) when (run.IsStopping) { }
        catch (Exception ex) { PreviewFailure = ex.Message; }
        finally
        {
            run.RequestStop();
            await clips.DrainAsync(() => ChangeClipAsync(PreviewFailure));
            stopRequested = false;
            operation = null;
            speaker = null;
            recorder = null;
            activeMode = null;
            stats = null;
            inspector.UpdateEnabledState(true, false, null);
            inspector.UpdateBitrateBadge(Mode);
            Changed();
        }

        var scan = scanBeforeRestart;
        scanBeforeRestart = null;
        if (restartRequested && PreviewFailure == null && scan != null)
            await scan();
    }

    public Task ToggleRecordingAsync()
    {
        if (IsFinalizing) return clips.WhenIdle;
        return IsRecording || CanRecord ? ChangeClipAsync(null) : Task.CompletedTask;
    }

    private async Task ChangeClipAsync(string? error)
    {
        try
        {
            if (IsRecording)
            {
                await clips.FinishAsync(error, Changed, (path, log) =>
                {
                    SavedPath = path;
                    RecordingDetail = log.CaptureError ?? path;
                    RecordingPublished?.Invoke(path, log);
                    return Task.CompletedTask;
                });
                return;
            }
            await clips.StartAsync(() =>
            {
                Changed();
                var folder = outputFolder();
                if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                    throw new IOException(StudioLabels.Get("ExistingOutput"));
                var writer = recorder!;
                var pixel = inspector.SelectedVideoFormat;
                var audio = inspector.SelectedAudioFormat;
                var channels = (uint)RecordingAudioChannels;
                var source = (inspector.SelectedDevice!.Name, driver(), inspector.SelectedVideoSource!.Name, inspector.SelectedAudioSource!.Name);
                var label = tapeLabel();
                var encoding = recordingEncoding();
                var now = DateTime.Now;
                SavedPath = RecordingDetail = null;
                return Task.Run(() => DeckLinkClip.Start(writer, folder, label, now, pixel, audio, channels, encoding, source));
            });
        }
        catch (Exception ex) { RecordingDetail = ex.Message; }
        finally { Changed(); }
    }

    private void Changed()
    {
        if (IsCapturing)
        {
            bool editable = CanChangeFormat;
            inspector.UpdateEnabledState(false, editable, editable ? stats!.InputAudioFormat : null);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
    public void StopPreview() => _ = StopForCloseAsync();
    public async Task StopForCloseAsync()
    {
        restartRequested = false;
        if (inspector.ActiveVancScan is { } scan)
        {
            inspector.CancelVancScan();
            await scan;
        }
        if (operation is not { } run) return;
        if (!stopRequested)
        {
            stopRequested = true;
            Changed();
            try
            {
                await clips.DrainAsync(() => ChangeClipAsync(null));
            }
            finally { run.RequestStop(); }
        }
        await run.Completion;
    }
    public StereoLevels? ReadAudioLevels() => recorder?.ReadAudioLevels();
    public void SetAudioMonitorRoute(AudioMonitorRoute route) => recorder?.SetAudioMonitorRoute(route);
    internal void UpdateSpeakerDevice() => speaker?.DeviceId = endpoint();
    public void SetAudioMonitor(bool enabled, double volume)
    {
        if (speaker == null) return;
        speaker.Volume = volume;
        speaker.Enabled = enabled;
    }
}
