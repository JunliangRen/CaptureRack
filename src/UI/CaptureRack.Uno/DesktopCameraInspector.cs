using CaptureRack.App;
using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;
using CaptureRack.Monitoring.Session;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector : IDisposable
{
    internal StudioCameraSourceCard Card { get; } = new();
    private readonly CameraInspectorQueries queries = new();
    private CameraInspectorFormats? probe;
    private AvCameraCatalog? apple;
    private CameraInspectorMode? selected;
    private bool updating;
    private bool disposed;
    private CameraInspectorActivity Activity => new(queries.IsBusy, IsCapturing, IsRecording, IsStopping, IsFinalizing);
    private string? language;
    private string? noticeKey;
    private string? detail;
    private CameraNodeError[] discoveryErrors = [];
    private DirectShowSettings settings;
    private bool fallbackDevice;
    internal event Action<DirectShowSettings>? SettingsChanged;

    internal DesktopCameraInspector(CaptureRack.Audio.ISpeakerBackend output, Func<string> outputDevice, DirectShowSettings settings)
    {
        this.settings = settings;
        speakerBackend = output;
        readSpeakerDevice = outputDevice;
        Card.CameraSettings.Access = AccessCameraPropertiesAsync;
        Card.OpenRecordingReport = path => Task.Run(() => DesktopReportFile.OpenReportAsync(path));
        Card.RecordingReportOpenFailed += path => Card.SourceNotice.Show(StudioLabels.Get("DsOpenRecordingReport"),
            InfoBarSeverity.Error, string.Format(StudioLabels.Get("DsReportOpenFailed"), path));
        Card.FormatDetails.NegotiateButton.Click += async (_, _) => await VerifyFormatAsync(false);
        Card.FormatDetails.SampleButton.Click += async (_, _) => await VerifyFormatAsync(true);
        Card.FormatDetails.CopyDiagnosticsButton.Click += async (_, _) => await CopyFormatDiagnosticsAsync();
        StateChanged += (_, _) =>
        {
            UpdatePropertyAvailability();
            UpdateFormatDetails();
            UpdateRecordingFeedback();
        };
        Localize();
        Card.VideoSourcePicker.SelectionChanged += (_, _) =>
        {
            if (!updating && !disposed && Activity.CanChangeSource && Card.VideoSourcePicker.SelectedItem is CameraInput input)
                _ = LoadAsync(false, requestedInput: input.Index);
        };
        Card.AudioSourcePicker.SelectionChanged += (_, _) =>
        {
            if (updating || disposed || !Activity.CanChangeSource) return;
            var next = (Card.AudioSourcePicker.SelectedItem as StudioCameraSourceCard.Option<CaptureRack.Audio.PcmInputDevice?>)?.Value;
            if (next?.Id == pcmInput?.Id) return;
            pcmInput = next;
            ClearFormatChecks();
            if (!fallbackDevice && probe != null) Remember(this.settings with { AudioDeviceId = pcmInput?.Id });
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
        Card.MicrophoneAccess.Click += (_, _) => _ = LoadAsync(true, requestMicrophone: true);
        Card.RefreshButton.Click += (_, _) => _ = LoadAsync(true, requestAccess: true);
        Card.DevicePicker.SelectionChanged += (_, _) =>
        {
            if (updating || disposed || !Activity.CanChangeSource || Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
            fallbackDevice = false;
            if (device.Id != this.settings.DeviceId) Remember(new() { DeviceId = device.Id });
            _ = LoadAsync(false);
        };
        Card.FormatChanged += (sender, _) =>
        {
            if (!updating && !disposed && Activity.CanChangeSource)
            {
                var previous = selected;
                SelectFormat((ComboBox)sender);
                if (selected != previous)
                {
                    ClearFormatChecks();
                    RememberFormat();
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    private void Remember(DirectShowSettings value)
    {
        if (settings == value || disposed) return;
        settings = value;
        SettingsChanged?.Invoke(value);
    }

    private static DirectShowFormatSnapshot Snapshot(CameraInspectorMode mode, int index) =>
        new(mode.Group.ToString(System.Globalization.CultureInfo.InvariantCulture), false,
            (int?)mode.Size?.Width, (int?)mode.Size?.Height, mode.Interval?.FramesPerSecond, mode.Encoding, index);

    private void RememberFormat()
    {
        if (fallbackDevice || probe == null || selected == null || Card.DevicePicker.SelectedItem is not CameraInspectorDevice device) return;
        var video = Snapshot(selected, Array.IndexOf(probe.Choices, selected));
        Remember(DirectShowSettingsResolver.Export(settings, device.Id, false, device.Id, video, null) with
        {
            AudioDeviceId = settings.AudioDeviceId,
            VideoInputIndex = settings.VideoInputIndex
        });
    }

    private string deviceDirectory = "/dev";

    internal void Refresh(string? directory = null)
    {
        if (directory != null) deviceDirectory = directory;
        _ = LoadAsync(true);
    }

    internal void Localize()
    {
        if (language == StudioLabels.Culture.Name) return;
        language = StudioLabels.Culture.Name;
        Card.FormatDetails.ApplyLanguage(StudioLabels.Get);
        Card.CameraSettings.ApplyLanguage(StudioLabels.Get);
        Card.ApplyLanguage(StudioLabels.Get, OperatingSystem.IsMacOS() ? "AvCameraName" : "V4l2CameraName");
        RefreshAudioChoices();
        DisplayNotice();
        SelectFormat(null);
        UpdateFormatDetails();
        UpdateRecordingFeedback();
    }

    private void DisplayNotice()
    {
        if (propertyError != null)
            Card.SourceNotice.Show(StudioLabels.Get("CameraInspectionFailed"), InfoBarSeverity.Error, propertyError);
        else if (noticeKey != null)
            Card.SourceNotice.Show(StudioLabels.Get(noticeKey), StudioNoticeStyle.CameraCatalogSeverity(noticeKey, selected != null), detail);
        else
            Card.SourceNotice.Hide();
    }

    private void SelectFormat(ComboBox? changed)
    {
        updating = true;
        try
        {
            if (probe == null || probe.Choices.Length == 0)
            {
                selected = null;
                Card.ReportedFormatText.Visibility = Visibility.Collapsed;
                Card.ClearFormats();
                Card.FormatPanel.Visibility = Visibility.Collapsed;
                return;
            }
            Card.FormatPanel.Visibility = Visibility.Visible;
            var matches = Card.SelectFormats(probe.Choices, selected, changed, m => new CameraModeKey(
                (int?)m.Size?.Width, (int?)m.Size?.Height, m.Interval?.FramesPerSecond, m.Encoding));
            selected = matches.FirstOrDefault(m => m == selected) ?? matches.FirstOrDefault();
            ShowReportedFormat();
        }
        finally { updating = false; }
    }

    private void ShowReportedFormat()
    {
        var lines = new List<string>();
        static string Size(CameraSize s) => $"{s.Width} × {s.Height}";
        static string Interval(FrameInterval t) => $"{t.Numerator}/{t.Denominator} s";
        if (selected is { } mode)
        {
            var active = probe?.Active.FirstOrDefault(a => a.Group == mode.Group);
            if (active?.Size is { } activeSize)
            {
                lines.Add($"{StudioLabels.Get("CameraCurrent")}: {Size(activeSize)} · {active.Encoding}" +
                    (active.Interval is { } t ? $" · {Interval(t)}" : active.IntervalRange is { } range
                        ? $" · {Interval(range.Minimum)} – {Interval(range.Maximum)}" : ""));
            }
            if (mode.SizeRange is { } sizes)
                lines.Add($"{StudioLabels.Get("DsResolution")}: {Size(sizes.Minimum)} – {Size(sizes.Maximum)} ({StudioLabels.Get("CameraStep")} {Size(sizes.Step)})");
            if (mode.IntervalRange is { } rates)
                lines.Add($"{StudioLabels.Get("CameraInterval")}: {Interval(rates.Minimum)} – {Interval(rates.Maximum)}" +
                    (rates.Step is { } step ? $" ({StudioLabels.Get("CameraStep")} {Interval(step)})" : ""));
        }
        Card.ReportedFormatText.Text = string.Join(Environment.NewLine, lines);
        Card.ReportedFormatText.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task LoadAsync(bool refresh, bool requestAccess = false, bool requestMicrophone = false, uint? requestedInput = null)
    {
        if (disposed || IsCapturing || IsRecording || IsStopping) return Task.CompletedTask;
        return queries.RunAsync(token => ReadCameraAsync(refresh, requestAccess, requestMicrophone, requestedInput, token), () =>
        {
            DisplayNotice();
            QueryFinished();
        }, replace: true);
    }

    private void QueryFinished() => StateChanged?.Invoke(this, EventArgs.Empty);

    private async Task ReadCameraAsync(bool refresh, bool requestAccess, bool requestMicrophone, uint? requestedInput, CancellationToken token)
    {
        var previous = Card.DevicePicker.SelectedItem as CameraInspectorDevice;
        var previousMode = refresh ? selected : null;
        var target = DirectShowSettingsResolver.ResolveRefreshTargetDeviceId(settings, previous?.Id, fallbackDevice);
        probe = null;
        reportedInput = null;
        catalogFailure = formatDiscoveryFailure = routeFailure = null;
        bool catalogReady = !refresh;
        ClearFormatChecks();
        Card.FormatDetails.Visibility = Visibility.Collapsed;
        Card.CameraSettings.ResetControls();
        UpdatePropertyAvailability();
        selected = null;
        Card.VideoSourcePanel.Visibility = Visibility.Collapsed;
        Card.AudioSourcePanel.Visibility = Card.MicrophoneControls.Visibility = Visibility.Collapsed;
        noticeKey = detail = propertyError = null;
        DisplayNotice();
        SelectFormat(null);
        UpdateFormatDetails();
        try
        {
            if (refresh)
            {
                CameraInspectorDevice[] devices;
                if (OperatingSystem.IsMacOS())
                {
                    var catalog = await Task.Run(AvCamera.Discover, token);
                    token.ThrowIfCancellationRequested();
                    if (requestAccess && catalog.Access == CameraAccess.NotDetermined)
                    {
                        await AvCamera.RequestAccessAsync(token);
                        catalog = await Task.Run(AvCamera.Discover, token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (catalog.Devices.Length > 0)
                    {
                        var microphones = await Task.Run(AvCamera.DiscoverAudio, token);
                        token.ThrowIfCancellationRequested();
                        if (requestMicrophone && microphones.Access == CameraAccess.NotDetermined)
                        {
                            await AvCamera.RequestMicrophoneAccessAsync(token);
                            microphones = await Task.Run(AvCamera.DiscoverAudio, token);
                            token.ThrowIfCancellationRequested();
                        }
                        microphoneAccess = microphones.Access;
                        audioDevices = microphones.Devices;
                    }
                    else
                    {
                        microphoneAccess = null;
                        audioDevices = [];
                    }
                    apple = catalog;
                    devices = catalog.Devices.Select(d => new CameraInspectorDevice(d.Id, d.Name)).ToArray();
                }
                else
                {
                    var found = await Task.Run(() => OperatingSystem.IsLinux()
                        ? V4l2Camera.Discover(deviceDirectory, token) : throw new PlatformNotSupportedException(), token);
                    token.ThrowIfCancellationRequested();
                    var errors = found.Errors;
                    IReadOnlyList<CaptureRack.Audio.PcmInputDevice> inputs;
                    try
                    {
                        inputs = found.Devices.Length == 0 ? [] : await Task.Run(() => OperatingSystem.IsLinux()
                            ? CaptureRack.Audio.PulseAudioCapture.ListDevices(token) : [], token);
                    }
                    catch (Exception ex) when (ex is IOException or DllNotFoundException or EntryPointNotFoundException)
                    {
                        token.ThrowIfCancellationRequested();
                        inputs = [];
                        errors = [.. errors, new("PulseAudio", ex.Message)];
                    }
                    token.ThrowIfCancellationRequested();
                    audioDevices = inputs;
                    discoveryErrors = errors;
                    devices = found.Devices.Select(d => new CameraInspectorDevice(d.PreferredPath, d.Name)).ToArray();
                }
                updating = true;
                try
                {
                    Card.DevicePicker.ItemsSource = devices;
                    Card.DevicePicker.SelectedItem = DirectShowSettingsResolver.SelectDevice(devices, d => d.Id, target,
                        StringComparison.Ordinal, out fallbackDevice);
                }
                finally { updating = false; }
            }
            catalogReady = true;
            if (Card.DevicePicker.SelectedItem is CameraInspectorDevice device)
            {
                bool restore = device.Id == settings.DeviceId;
                bool editedInput = requestedInput.HasValue;
                if (apple != null)
                    probe = CameraInspectorFormats.FromAvFoundation(apple.Devices.Single(d => d.Id == device.Id));
                else
                {
                    requestedInput ??= restore ? settings.VideoInputIndex : null;
                    var result = await Task.Run(() => OperatingSystem.IsLinux()
                        ? V4l2Camera.Inspect(device.Id, requestedInput, token) : throw new PlatformNotSupportedException(), token);
                    token.ThrowIfCancellationRequested();
                    probe = CameraInspectorFormats.FromV4l2(result.Probe);
                    reportedInput = result.Probe.CurrentInput;
                    routeFailure = result.RoutingError;
                    Card.SetVideoInputs(result.Probe.Inputs, reportedInput);
                    if (editedInput && !fallbackDevice && result.RoutingError == null)
                        Remember(settings with { VideoInputIndex = result.Probe.CurrentInput?.Index });
                    if (result.RoutingError != null)
                    {
                        noticeKey = "CameraInspectionFailed";
                        detail = result.RoutingError;
                    }
                }
                if (restore)
                    pcmInput = audioDevices.FirstOrDefault(input => input.Id == settings.AudioDeviceId);
                else if (audioCameraId != device.Id) pcmInput = null;
                audioCameraId = device.Id;
                RefreshAudioChoices();
                var index = restore && !editedInput ? DirectShowSettingsResolver.FindMatchingVideoFormatIndex(settings,
                    probe.Choices.Select(Snapshot).ToArray()) : null;
                selected = index is int i ? probe.Choices[i] : probe.Restore(previous?.Id == device.Id ? previousMode : null);
                SelectFormat(null);
                if (settings.DeviceId == null || editedInput || !refresh) RememberFormat();
            }
            else noticeKey = apple?.Access switch
            {
                CameraAccess.NotDetermined => "AvCameraRequestAccess",
                CameraAccess.Denied => "AvCameraDenied",
                CameraAccess.Restricted => "AvCameraRestricted",
                CameraAccess.Authorized => "AvCameraNoDevices",
                _ => "V4l2NoDevices"
            };
            if (probe == null)
            {
                pcmInput = null;
                audioCameraId = null;
                RefreshAudioChoices();
            }
            if (discoveryErrors.Length > 0)
            {
                noticeKey = "CameraInspectionFailed";
                var errors = discoveryErrors.Select(e => e.Path + " · " + e.Message);
                detail = string.Join(Environment.NewLine, detail == null ? errors : errors.Prepend(detail));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            if (!catalogReady) catalogFailure = error.Message;
            else if (probe == null) formatDiscoveryFailure = error.Message;
            noticeKey = "CameraInspectionFailed";
            detail = error.Message;
        }
    }

    public void Dispose()
    {
        disposed = true;
        queries.Dispose();
    }
}
