using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App.Views;

#if WINDOWS_CAPTURE
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
public sealed partial class DirectShowCapabilitiesView : UserControl, Studio.IStudioCameraInput, ILiveMediaInspector
{
    private Button RefreshButton => SourceCard.RefreshButton;
    private ComboBox DevicePicker => SourceCard.DevicePicker;
    private ProgressBar BusyBar => SourceCard.BusyBar;
    private Border NoticeBanner => SourceCard.NoticeBanner;
    private FontIcon NoticeIcon => SourceCard.NoticeIcon;
    private TextBlock NoticeTitle => SourceCard.NoticeTitle;
    private TextBlock NoticeMessage => SourceCard.NoticeMessage;
    private StackPanel FormatPanel => SourceCard.FormatPanel;
    private Border PreviewUnavailableBanner => SourceCard.PreviewUnavailableBanner;
    private TextBlock PreviewUnavailable => SourceCard.PreviewUnavailable;
    private Border RecordingHintBanner => SourceCard.RecordingHintBanner;
    private TextBlock RecordingHint => SourceCard.RecordingHint;
    private Button OpenRecordingReportButton => SourceCard.OpenRecordingReportButton;

    private Func<string, string> localize = key => key;
    private DirectShowDeviceCapabilities? capabilities;
    private DirectShowCaptureResult? negotiated;
    private DirectShowCaptureResult? sampled;
    private CancellationTokenSource? operation;
    private DirectShowSettings savedSelection = new();
    private bool deviceSelectionIsFallback;
    private InfoBarSeverity? activeNoticeSeverity;
    private bool populated;
    private bool updatingPickers;
    private Studio.StudioCameraFormatDetails Details => SourceCard.FormatDetails;
    private ComboBox VideoStreamPicker => Details.VideoStreamPicker;
    private ComboBox VideoFormatPicker => Details.VideoFormatPicker;
    private ComboBox AudioPicker => Details.AudioPicker;
    private StackPanel AudioGroup => Details.AudioGroup;

    public bool HasOpenDropdown =>
        DevicePicker.IsDropDownOpen ||
        SourceCard.HasOpenFormatDropdown ||
        CameraSettings.HasOpenDropdown ||
        VideoStreamPicker.IsDropDownOpen ||
        VideoFormatPicker.IsDropDownOpen ||
        AudioPicker.IsDropDownOpen;

    public event EventHandler? SettingsPersistenceRequested;

    public DirectShowCapabilitiesView()
    {
        InitializeComponent();
        Details.VideoStreamPicker.SelectionChanged += VideoOptionsChanged;
        Details.VideoFormatPicker.SelectionChanged += FormatChanged;
        Details.AudioPicker.SelectionChanged += FormatChanged;
        Details.NegotiateButton.Click += NegotiateClicked;
        Details.SampleButton.Click += SampleClicked;
        Details.CopyDiagnosticsButton.Click += CopyDiagnosticsClicked;
        CameraSettings.Access = AccessCameraControlsAsync;
        SourceCard.RefreshButton.Click += RefreshClicked;
        DevicePicker.SelectionChanged += DeviceChanged;
        SourceCard.VideoSourcePicker.SelectionChanged += VideoInputChanged;
        SourceCard.FormatChanged += VideoOptionsChanged;
        OpenRecordingReportButton.Click += OpenRecordingReportClicked;
        ActualThemeChanged += (_, _) => RefreshTheme();
        Loaded += (_, _) =>
        {
            RefreshTheme();
            if (!populated)
                _ = RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            operation?.Cancel();
            StopPreview();
        };
    }

    internal void RestoreSettings(DirectShowSettings settings) =>
        savedSelection = settings ?? new();

    internal DirectShowSettings ExportSettings()
    {
        var device = DevicePicker.SelectedItem as DirectShowDevice;
        var video = VideoFormat;
        var snapshot = video is null ? null : new DirectShowFormatSnapshot(
            video.PinId,
            video.IsInfrared,
            video.Width,
            video.Height,
            FrameRate(video),
            Encoding(video),
            video.Index);
        return DirectShowSettingsResolver.Export(
            savedSelection,
            device?.Id,
            deviceSelectionIsFallback,
            capabilities?.Device.Id,
            snapshot,
            AudioFormat?.Index);
    }

    public void Bind(Func<string, string> translate)
    {
        localize = translate;
        SourceCard.ApplyLanguage(localize, "DsDeviceSectionHeading");
        Details.ApplyLanguage(localize);
        CameraSettings.ApplyLanguage(localize);
        if (capabilities is not null)
            PopulateFormats();
        RenderEvidence();
    }

    internal void RefreshTheme()
    {
        UpdateCameraControlState();
        if (NoticeBanner.Visibility == Visibility.Visible && activeNoticeSeverity is { } severity)
            ApplyNoticeTheme(severity);
    }

    private string L(string key) => localize(key);

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        await RunAsync(async token =>
        {
            var wasFallback = deviceSelectionIsFallback;
            var previous = DirectShowSettingsResolver.ResolveRefreshTargetDeviceId(
                savedSelection, (DevicePicker.SelectedItem as DirectShowDevice)?.Id, wasFallback);
            var video = wasFallback ? null : VideoFormat;
            var audio = wasFallback ? null : AudioFormat;
            var devices = await DirectShowInspectionClient.RunAsync<DirectShowDevice[]>(
                new(DirectShowInspectionOperation.List), token);
            token.ThrowIfCancellationRequested();
            ResetDeviceEvidence();
            var choice = DirectShowSettingsResolver.SelectDevice(devices, device => device.Id, previous,
                StringComparison.OrdinalIgnoreCase, out deviceSelectionIsFallback);
            updatingPickers = true;
            DevicePicker.ItemsSource = devices;
            DevicePicker.SelectedItem = choice;
            updatingPickers = false;
            populated = true;
            if (DevicePicker.SelectedItem is DirectShowDevice selected)
                await InspectAsync(selected, token, video, audio);
            else if (devices.Length == 0)
                ShowNotice("DsNoDevices", InfoBarSeverity.Informational);
        });
    }

    private async void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPickers || DevicePicker.SelectedItem is not DirectShowDevice selected)
            return;
        deviceSelectionIsFallback = false;
        ResetDeviceEvidence();
        await RunAsync(token => InspectAsync(selected, token));
        savedSelection = ExportSettings();
        SettingsPersistenceRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void VideoInputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPickers || operation != null || IsCapturing || capabilities is not { } previous ||
            SourceCard.VideoSourcePicker.SelectedItem is not CaptureRack.Camera.CameraInput input) return;
        var route = Array.Find(previous.Inputs, candidate => candidate.Input == input);
        if (route == null || route == previous.CurrentInput) return;
        var video = VideoFormat;
        var audio = AudioFormat;
        ResetDeviceEvidence();
        await RunAsync(token => InspectAsync(previous.Device, token, video, audio, route));
    }

    private async Task InspectAsync(DirectShowDevice device, CancellationToken token,
        DirectShowFormat? video = null, DirectShowFormat? audio = null, DirectShowInputRoute? route = null)
    {
        DirectShowDeviceCapabilities report;
        try
        {
            report = await DirectShowInspectionClient.RunAsync<DirectShowDeviceCapabilities>(
                new(DirectShowInspectionOperation.Probe, device.Id) { InputRoute = route }, token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            formatDiscoveryFailure = DirectShowDiagnosticFailure.FromException("Read advertised media types", error);
            throw;
        }
        token.ThrowIfCancellationRequested();
        capabilities = report;
        PopulateFormats(video, audio);
        if (report.InputError is { } message) ShowNotice("DsFailed", InfoBarSeverity.Warning, message);
        else if (VideoStreamPicker.Items.Count == 0)
            ShowNotice("DsNoVideo", InfoBarSeverity.Warning);
    }

    private void PopulateFormats() => PopulateFormats(VideoFormat, AudioFormat);

    private void PopulateFormats(DirectShowFormat? previousVideo, DirectShowFormat? previousAudio)
    {
        updatingPickers = true;
        SourceCard.SetVideoInputs(capabilities!.Inputs.Select(route => route.Input).ToArray(), capabilities.CurrentInput?.Input);
        var formats = capabilities.Formats;
        var matchesSaved = string.Equals(capabilities.Device.Id, savedSelection.DeviceId, StringComparison.OrdinalIgnoreCase);
        if (previousVideo is null && matchesSaved)
        {
            var videoCandidates = formats.Where(f => f.Kind == "video").ToArray();
            var snapshots = videoCandidates.Select(f => new DirectShowFormatSnapshot(
                f.PinId, f.IsInfrared, f.Width, f.Height, FrameRate(f), Encoding(f), f.Index)).ToArray();
            var matchedIndex = DirectShowSettingsResolver.FindMatchingVideoFormatIndex(savedSelection, snapshots);
            if (matchedIndex is { } idx)
                previousVideo = videoCandidates.FirstOrDefault(f => f.Index == idx);
        }
        if (previousAudio is null && matchesSaved && savedSelection.AudioFormatIndex is { } savedAudioIdx)
        {
            previousAudio = formats.FirstOrDefault(f => f.Kind == "audio" && f.Index == savedAudioIdx);
        }

        var video = formats.Where(format => format.Kind == "video")
            .GroupBy(format => new { format.PinId, format.IsInfrared })
            .Select(group => new FormatGroup<(string PinId, bool IsInfrared)>((group.Key.PinId, group.Key.IsInfrared), group.ToArray(),
                $"{L(group.Key.IsInfrared ? "DsInfrared" : "DsVideo")} · {Pin(group.First())}"))
            .ToArray();
        VideoStreamPicker.ItemsSource = video;
        VideoStreamPicker.SelectedItem = video.FirstOrDefault(stream => stream.Key == (previousVideo?.PinId, previousVideo?.IsInfrared))
            ?? video.FirstOrDefault();
        PopulateVideoFormats(previousVideo);

        var audio = new List<FormatOption> { new(L("DsWithoutAudio"), null) };
        audio.AddRange(formats.Where(format => format.Kind == "audio")
            .Select(format => new FormatOption($"{Pin(format)} · {Describe(format)}", format)));
        AudioPicker.ItemsSource = audio;
        AudioPicker.SelectedItem = audio.FirstOrDefault(item => item.Format == previousAudio) ?? audio[0];
        updatingPickers = false;
    }

    private void PopulateVideoFormats(DirectShowFormat? previous, ComboBox? changed = null)
    {
        var formats = (VideoStreamPicker.SelectedItem as FormatGroup<(string, bool)>)?.Formats ?? [];
        var color = SourceCard.SelectFormats(formats, previous, changed, Mode);
        var options = color.Select(format => new FormatOption($"{L(ScanOrder(format))} · #{format.Index}", format)).ToArray();
        VideoFormatPicker.ItemsSource = options;
        VideoFormatPicker.SelectedItem = options.FirstOrDefault(option => option.Format == previous)
            ?? options.FirstOrDefault(option => option.Format?.FieldOrder is not null) ?? options.FirstOrDefault();
    }

    private static CameraModeKey Mode(DirectShowFormat format) =>
        new(format.Width, format.Height, FrameRate(format), Encoding(format));

    private static double? FrameRate(DirectShowFormat format) => format.FramesPerSecond is { } fps ? Math.Round(fps, 3) : null;
    private static string Encoding(DirectShowFormat format) => DirectShowPreviewVideo.Encoding(format)
        ?? (format.IsMpeg2Video ? "MPEG-2" : format.FourCc ?? format.Subtype.ToString());

    private static string ScanOrder(DirectShowFormat format) => format.FieldOrder switch
    {
        "progressive" => "DsProgressive",
        "top-first" => "DsTopFirst",
        "bottom-first" => "DsBottomFirst",
        _ => "DsFieldUnknown"
    };

    private string Pin(DirectShowFormat format) => string.Format(L("DsPin"), format.PinName, format.PinId);

    private string Describe(DirectShowFormat format)
    {
        if (format.Kind == "audio" && format.SampleRate is { } sampleRate)
        {
            return Details.DescribeAudio(format.IsPcm ? "PCM" : format.Subtype.ToString(),
                sampleRate, format.Channels, format.BitsPerSample);
        }
        return Details.DescribeVideo(Encoding(format), format.Width, format.Height, format.FramesPerSecond, ScanOrder(format));
    }

    private void VideoOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPickers)
            return;
        deviceSelectionIsFallback = false;
        updatingPickers = true;
        PopulateVideoFormats(VideoFormat, (ComboBox)sender);
        updatingPickers = false;
        ClearTests();
        savedSelection = ExportSettings();
        SettingsPersistenceRequested?.Invoke(this, EventArgs.Empty);
        RenderEvidence();
    }

    private void FormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingPickers)
            return;
        deviceSelectionIsFallback = false;
        ClearTests();
        savedSelection = ExportSettings();
        SettingsPersistenceRequested?.Invoke(this, EventArgs.Empty);
        RenderEvidence();
    }

    private async void NegotiateClicked(object sender, RoutedEventArgs e) => await VerifyAsync(false);
    private async void SampleClicked(object sender, RoutedEventArgs e) => await VerifyAsync(true);

    private async Task VerifyAsync(bool sample)
    {
        if (capabilities?.Device is not { } device || VideoFormat is not { } video)
            return;
        var audio = AudioFormat;
        if (sample)
            sampled = null;
        else
            negotiated = null;
        await RunAsync(async token =>
        {
            DirectShowDiagnosticCheck check;
            try
            {
                check = await DirectShowInspectionClient.RunAsync<DirectShowDiagnosticCheck>(
                    new(DirectShowInspectionOperation.DiagnosticCheck, device.Id, video, audio, Sample: sample) { InputRoute = capabilities?.CurrentInput }, token);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                formatChecks.SetResult(sample, new(null, null, null,
                    DirectShowDiagnosticFailure.FromException("Run inspection worker", error)));
                throw;
            }
            token.ThrowIfCancellationRequested();
            formatChecks.SetResult(sample, check);
            negotiated = check.Result;
            if (sample)
                sampled = check.Result;
            if (check.Failure is { } failure)
                ShowNotice("DsFailed", InfoBarSeverity.Error, failure.Message);
        });
    }

    private void ResetDeviceEvidence()
    {
        updatingPickers = true;
        SourceCard.SetVideoInputs([], null);
        VideoStreamPicker.ItemsSource = null;
        SourceCard.ClearFormats();
        VideoFormatPicker.ItemsSource = null;
        AudioPicker.ItemsSource = null;
        updatingPickers = false;
        capabilities = null;
        formatDiscoveryFailure = null;
        CameraSettings.ResetControls();
        ClearTests();
    }

    private void ClearTests()
    {
        negotiated = null;
        sampled = null;
        formatChecks.Clear();
        previewDiagnostic = null;
        HideNotice();
    }

    private void RenderEvidence()
    {
        var video = VideoFormat;
        var audio = AudioFormat;
        var visible = video is not null;
        FormatPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Details.VideoStreamGroup.Visibility = VideoStreamPicker.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Details.VideoFormatGroup.Visibility = VideoFormatPicker.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        AudioGroup.Visibility = capabilities?.Formats.Any(format => format.Kind == "audio") == true
            ? Visibility.Visible : Visibility.Collapsed;
        var idle = operation is null && !IsCapturing && !IsRecording;
        SourceCard.VideoSourcePicker.IsEnabled = idle;
        RefreshButton.IsEnabled = idle;
        DevicePicker.IsEnabled = idle && DevicePicker.Items.Count > 0;
        VideoStreamPicker.IsEnabled = idle && VideoStreamPicker.Items.Count > 0;
        SourceCard.EnableFormats(idle && visible);
        VideoFormatPicker.IsEnabled = idle && visible;
        AudioPicker.IsEnabled = idle && visible;
        Details.SetAvailability(DevicePicker.SelectedItem is DirectShowDevice, visible, idle && visible,
            operation is null && !IsStopping && !IsRecording);
        BusyBar.Visibility = operation is null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreviewControls();
        StateChanged?.Invoke(this, EventArgs.Empty);

        if (video is null)
            return;
        if (liveSession.Preview is { } preview)
        {
            ShowLiveEvidence(preview, video);
            return;
        }
        Details.ShowEvidence(DescribeSelection(video, audio), negotiated is null ? null :
            DescribeSelection(negotiated.VideoFormat, negotiated.AudioFormat), sampled is null ? null :
            string.Join("\n", new[]
            {
                string.Format(L("DsSamples"), L("DsVideo"), sampled.Video.Samples),
                sampled.Audio is { } stats ? string.Format(L("DsSamples"), L("DsAudio"), stats.Samples) : null,
                sampled.DriverDroppedFrames is { } drops ? string.Format(L("DsDriverDrops"), drops) : null
            }.OfType<string>()));
    }

    private void ShowLiveEvidence(DirectShowPreviewSession session, DirectShowFormat selected)
    {
        var evidence = session.ReadPreviewEvidence();
        var videoSample = evidence.Video is { } format && evidence.VideoBytes is { } bytes
            ? Details.DescribeVideoSample(bytes, ScanOrder(format), bytes > 0) : null;
        var audioSample = evidence.Pcm is { } pcm ? Details.DescribeAudioSample(pcm.Bytes) : null;
        Details.ShowEvidence(DescribeSelection(selected, AudioFormat),
            evidence.Video is { } video ? DescribeSelection(video, evidence.Audio) : null,
            Studio.StudioCameraFormatDetails.JoinStreams(videoSample, audioSample), live: true);
    }

    private string DescribeSelection(DirectShowFormat video, DirectShowFormat? audio) =>
        Studio.StudioCameraFormatDetails.JoinStreams(Describe(video), audio is null ? null : Describe(audio));

    private async Task RunAsync(Func<CancellationToken, Task> action, bool allowPreview = false)
    {
        if (operation is not null || (!allowPreview && IsCapturing))
            return;
        using var stop = new CancellationTokenSource();
        operation = stop;
        HideNotice();
        RenderEvidence();
        try { await action(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (FileNotFoundException) { ShowNotice("DsProbeMissing", InfoBarSeverity.Error); }
        catch (TimeoutException) { ShowNotice("DsTimedOut", InfoBarSeverity.Error); }
        catch (Exception error)
        {
            ShowNotice("DsFailed", InfoBarSeverity.Error, error.Message);
        }
        finally
        {
            operation = null;
            RenderEvidence();
        }
    }

    private void HideNotice()
    {
        activeNoticeSeverity = null;
        NoticeBanner.Visibility = Visibility.Collapsed;
    }

    private void ShowNotice(string key, InfoBarSeverity severity, string? detail = null)
    {
        activeNoticeSeverity = severity;
        NoticeTitle.Text = L(key);
        NoticeMessage.Text = detail ?? "";
        NoticeMessage.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        ApplyNoticeTheme(severity);
        NoticeBanner.Visibility = Visibility.Visible;
    }

    private void ApplyNoticeTheme(InfoBarSeverity severity)
    {
        var (bgKey, borderKey, glyph) = severity switch
        {
            InfoBarSeverity.Error => ("StudioDangerSoftBrush", "StudioDangerBrush", "\uE783"),
            InfoBarSeverity.Warning => ("StudioCautionSoftBrush", "StudioCautionBrush", "\uE7BA"),
            InfoBarSeverity.Success => ("StudioSignalLockSoftBrush", "StudioSignalLockBrush", "\uE73E"),
            _ => ("StudioInfoSoftBrush", "StudioInfoBrush", "\uE946")
        };
        NoticeBanner.Background = StudioBrushes.Resolve(this, bgKey);
        NoticeBanner.BorderBrush = StudioBrushes.Resolve(this, borderKey);
        NoticeIcon.Foreground = StudioBrushes.Resolve(this, borderKey);
        NoticeIcon.Glyph = glyph;
    }

    public sealed record FormatGroup<TKey>(TKey Key, DirectShowFormat[] Formats, string Label);
    public sealed record FormatOption(string Label, DirectShowFormat? Format);
}
