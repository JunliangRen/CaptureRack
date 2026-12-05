using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using CaptureRack.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace
{
    private RfReceiverMonitor? receiver;
    private RfReceiverClip? recording;
    private RfReceiverReadings? directReadings;
    private readonly RfRampVerificationQueue rampChecks = new();
    private readonly HashSet<Task> directWriters = [];
    private RfReceiverReadings? Readings => receiver?.Readings ?? directReadings;
    private int directVga = -1;
    private bool stoppingDirect;
    internal bool WritingClip => recording?.Ready.IsCompletedSuccessfully == true && !transitioning;
    private bool receiverMode, discovering, transitioning, pickingFolder, supportsVga;


    private readonly RfClipHistory rfHistory = new();
    internal event Action<RfClipEntry>? ClipChanged;
    private readonly RecordingFolderProbe<(ulong AvailableBytes, ulong TotalBytes)> folderSpace = new(RecordingFolderSpace.QueryVolume);
    private readonly DispatcherTimer spaceClock = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? measuredFolder;
    private (ulong AvailableBytes, ulong TotalBytes)? volume;

    private CaptureRack.App.RfSettings rfSettings = new();
    private bool bindingTuning;
    private bool? boundProtocol;
    internal event Action<CaptureRack.App.RfSettings>? RfSettingsChanged;

    internal void RestoreRfSettings(CaptureRack.App.RfSettings settings)
    {
        rfSettings = settings;
        BindTuningChoices();
        bindingTuning = true;
        try { Tuning.RestoreSettings(settings); }
        finally { bindingTuning = false; }
        DecoderToolbar.RestoreSettings(settings);
        BindDecoders();
    }

    private void BindTuningChoices()
    {
        bindingTuning = true;
        try
        {
            bool protocol = SelectedDevice?.Probe?.Firmware == RfUsbFirmware.ProtocolV1;
            Tuning.BindChoices(protocol, rfSettings, StudioLabels.Get);
            boundProtocol = protocol;
        }
        finally { bindingTuning = false; }
    }

    private bool temporaryFormat;

    private void SaveTuning(bool formatEdited = false)
    {
        if (bindingTuning || bindingCatalog) return;
        if (formatEdited) temporaryFormat = false;
        var settings = Tuning.WriteSettings(rfSettings, (int)Math.Round(Vga.Value));
        RememberRfSettings(temporaryFormat ? settings with { FormatIndex = rfSettings.FormatIndex } : settings);
    }

    private void SaveDecoder()
    {
        if (!bindingDecoders)
            RememberRfSettings(DecoderToolbar.WriteSettings(rfSettings));
    }

    private void RememberRfSettings(CaptureRack.App.RfSettings settings)
    {
        if (settings == rfSettings) return;
        rfSettings = settings;
        RfSettingsChanged?.Invoke(settings);
    }

    private bool domesdayMode;
    private RfUsbProbeResult? domesdayProbe;
    private bool ReceiverReady => domesdayMode ? domesdayProbe != null : SelectedDevice?.Capabilities != null && TuningError == null;

    internal void UseReceiver(bool enabled, bool domesday)
    {
        if (receiverMode == enabled && domesdayMode == domesday) return;
        rfHistory.ClearSelection();
        Telemetry.SetTelemetry("");
        ClipStatus.Text = "";
        StatusFooter.FooterStorageButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        domesdayMode = domesday;
        domesdayProbe = null;
        receiverMode = enabled;

        playGeneration++;
        RetireDecoder();
        BindDecoders();
        ResetInstruments();
        var show = enabled ? Visibility.Visible : Visibility.Collapsed;
        var hide = enabled ? Visibility.Collapsed : Visibility.Visible;
        RfPanel.ShowSource(new(!enabled ? RfSourceKind.File : domesday ? RfSourceKind.Domesday : RfSourceKind.Rtl, file != null));
        ReceiverControls.Visibility = ReceiverOutput.Visibility = ReceiverCommands.Visibility = show;
        FileTransport.Visibility = hide;
        Tuning.LdfFormat.Visibility = domesday ? Visibility.Visible : Visibility.Collapsed;
        if (enabled)
        {
            bindingTuning = true;
            try
            {
                temporaryFormat = !domesday && rfSettings.FormatIndex == 2;
                HifiFormat.SelectedIndex = temporaryFormat ? 0 : Math.Clamp(rfSettings.FormatIndex, 0, 2);
            }
            finally { bindingTuning = false; }
        }
        VgaControl.Visibility = domesday ? Visibility.Collapsed : Visibility.Visible;
        bool iq = enabled ? !domesday : file?.IsIq == true;
        ShowInputChannels(iq);
        if (enabled)
        {
            BindCapabilities();
            RtlTuningChanged();
        }
        else
        {
            displayedState = null;
            displayedPosition = null;
            if (session?.Snapshot.Measurement is { } saved)
            {
                RfMeterRack.Show(saved);
            }
            RefreshNow();
            _ = InspectAsync();
        }
    }

    private async void RefreshReceivers_Click(object sender, RoutedEventArgs e) => await RefreshReceiversAsync();

    private async Task RefreshReceiversAsync()
    {
        if (discovering || !CanSwitchSource || closed) return;
        discovering = true;
        string? previous = rfSettings.DeviceKey ?? SelectedDevice?.Key;
        SourceCard.RefreshRing.Visibility = Visibility.Visible;
        SourceCard.RefreshRing.IsActive = true;
        SourceCard.RefreshIcon.Visibility = Visibility.Collapsed;
        try
        {
            RefreshCatalogCommands();
            var (devices, messages) = await Task.Run(() => RfDeviceCatalog.Discover(StudioLabels.Get));
            if (closed) return;
            discoveryMessages = messages;
            bindingCatalog = true;
            try
            {
                SourceKind.ItemsSource = devices;
                SourceKind.SelectedIndex = RfDeviceCatalog.ResolveSelectionIndex(devices.Select(d => d.Key).ToArray(), previous, rfSettings.DeviceKey);
            }
            finally { bindingCatalog = false; }
            ApplyReceiverSelection();
        }
        finally
        {
            discovering = false;
            if (!closed)
            {
                SourceCard.RefreshRing.Visibility = Visibility.Collapsed;
                SourceCard.RefreshRing.IsActive = false;
                SourceCard.RefreshIcon.Visibility = Visibility.Visible;
                RefreshCatalogCommands();
            }
        }
    }

    private void RefreshCatalogCommands()
    {
        if (receiverMode) UpdateReceiverCommands(); else UpdateCommands();
    }

    private void UpdateCatalogLanguage()
    {
        if (SourceKind.ItemsSource is IReadOnlyList<RfDeviceChoice> items && items.Count > 0 &&
            items[^1] is { File: true } fileChoice && fileChoice.Label != StudioLabels.Get("RfPlayback"))
        {
            string? key = SelectedDevice?.Key;
            var localized = items.Select(d => d.File ? d with { Label = StudioLabels.Get("RfPlayback") } : d).ToArray();
            bindingCatalog = true;
            try
            {
                SourceKind.ItemsSource = localized;
                SourceKind.SelectedItem = localized.FirstOrDefault(d => d.Key == key);
            }
            finally { bindingCatalog = false; }
        }
        SourceCard.Diagnostics.Text = string.Join(Environment.NewLine, discoveryMessages.Select(message => message()));
        SourceCard.DiagnosticsBanner.Visibility = discoveryMessages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SourceCard.CopyDiagnosticsButton.Visibility = SelectedDevice?.File == false || discoveryMessages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyReceiverSelection()
    {
        ReceiverKindChanged?.Invoke();
        BindCapabilities();
        RefreshCatalogCommands();
        UpdateCatalogLanguage();
    }

    private void BindCapabilities()
    {
        supportsVga = false;
        domesdayProbe = null;
        if (SelectedDevice is { Ddd: { } usb, Probe: { } probe })
        {
            domesdayProbe = probe;
            ShowCapacity();
            bool v1 = probe.Firmware == RfUsbFirmware.ProtocolV1;
            if (boundProtocol != v1)
            {
                bindingTuning = true;
                try { Tuning.BindRates(v1, rfSettings, StudioLabels.Get); }
                finally { bindingTuning = false; }
                boundProtocol = v1;
            }
            ShowRfStatus($"{usb.Model} {probe.FirmwareRelease ?? probe.Firmware.ToString()} · {probe.LinkSpeedHint}");
            return;
        }
        if (SelectedDevice?.Capabilities is not { } capabilities) return;
        supportsVga = capabilities.SupportsManualVga;
        ShowRfStatus(string.Format(StudioLabels.Culture, StudioLabels.Get("StudioRtlManualGain"), capabilities.Tuner));
    }

    private void Vga_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (supportsVga && double.IsFinite(args.NewValue))
        {
            int value = Math.Clamp((int)Math.Round(args.NewValue), 0, 8);
            if (args.NewValue != value) Vga.Value = value;
            Volatile.Write(ref directVga, value);
            receiver?.SetVga(value);
        }
    }

    private void IqFolder_Changed(object sender, TextChangedEventArgs e)
    {
        if (!receiverMode) return;
        UpdateReceiverCommands();
        RefreshCapacity();
    }

    private async void BrowseIq_Click(object sender, RoutedEventArgs e)
    {
        pickingFolder = true;
        UpdateReceiverCommands();
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            if (await picker.PickSingleFolderAsync() is { } folder && !closed) IqFolder.Text = folder.Path;
        }
        catch (Exception ex) { if (!closed) ClipStatus.Text = ex.GetBaseException().Message; }
        finally { pickingFolder = false; if (!closed) UpdateReceiverCommands(); }
    }

    private RfRecording DomesdayRequest(RfUsbDevice usb, RfUsbProbeResult probe)
    {
        int output = Tuning.OutputRate;
        int hardware = DomesdayOptions.HardwareRateMsps(probe.Firmware == RfUsbFirmware.ProtocolV1, output);
        var format = DddFormat.SelectedIndex switch { 1 => RfFileFormat.Raw, 2 => RfFileFormat.Ldf, _ => RfFileFormat.Flac };
        var pattern = Tuning.SwitchPattern;
        return new RfRecording(usb, null, hardware == 20, 0, false, format, DddRamp.IsChecked == true, pattern, hardware / output);
    }

    private bool HifiRecording => RtlMode.SelectedIndex == 0;
    private uint RtlFrequency => Tuning.SelectedFrequency;
    private int RtlRate => Tuning.SelectedRate;
    private string? TuningError => RtlTuning.ValidationError(RtlFrequency, RtlRate, HifiRecording);
    private RfRecording RtlRequest(RtlSdrDevice rtl) => RtlTuning.Recording(rtl, RtlFrequency, RtlRate,
        HifiRecording, HifiRecording && HifiFormat.SelectedIndex == 0 ? RfFileFormat.Flac : RfFileFormat.Raw);

    private RfRecording? SelectedRecording => ((object?)SelectedDevice?.Ddd ?? SelectedDevice?.Rtl) switch
    {
        RfUsbDevice usb when domesdayMode && domesdayProbe != null => DomesdayRequest(usb, domesdayProbe),
        RtlSdrDevice rtl when !domesdayMode && TuningError == null => RtlRequest(rtl),
        _ => null
    };

    private void RtlTuningChanged()
    {
        FrequencyHz.Visibility = FrequencyPreset.SelectedItem is RtlPreset { Hertz: 0 } ? Visibility.Visible : Visibility.Collapsed;
        InputRate.Visibility = RatePreset.SelectedItem is RtlPreset { Hertz: 0 } ? Visibility.Visible : Visibility.Collapsed;
        Tuning.FormatPanel.Visibility = domesdayMode || HifiRecording ? Visibility.Visible : Visibility.Collapsed;
        string? error = receiverMode && !domesdayMode ? TuningError : null;
        TuningWarning.Text = error == null ? "" : StudioLabels.Get(error);
        TuningWarning.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
        IqFolder.Header = StudioLabels.Get(domesdayMode || HifiRecording ? "StudioRfOutputFolder" : "StudioIqOutputFolder");
        ShowCapacity();
        UpdateReceiverCommands();
    }

    private void RefreshCapacity()
    {
        if (closed || !receiverMode || !presented) { folderSpace.Clear(); spaceClock.Stop(); return; }
        spaceClock.Start();
        string folder = IqFolder.Text.Trim();
        if (!Path.IsPathFullyQualified(folder))
        {
            folderSpace.Clear();
            measuredFolder = folder;
            volume = null;
        }
        else
        {
            _ = folderSpace.RefreshAsync(folder, (path, result) =>
            {
                measuredFolder = path;
                volume = result;
                ShowCapacity();
            });
        }
        ShowCapacity();
    }

    private void ShowCapacity()
    {
        if (!receiverMode || closed) return;
        var request = SelectedRecording;
        ReceiverOutput.RecordingFilenamePreview.Text = request == null ? "" :
            RecordingPaths.BuildPrefix(ReceiverOutput.RecordingLabelBox.Text, null) + request.Suffix;
        var folder = IqFolder.Text.Trim();
        RecordingCapacity? capacity = folder == measuredFolder && volume is { } current
            ? request?.Capacity(current.AvailableBytes) ?? RecordingCapacity.FreeSpaceOnly(current.AvailableBytes) : null;
        ReceiverOutput.ShowStorage(StatusFooter, folder, measuredFolder, capacity, volume?.TotalBytes ?? 0, StudioLabels.Get, StudioLabels.Culture);
    }

    private async void ReceiverPreview_Click(object sender, RoutedEventArgs e)
    {
        if (!ReceiverCommands.StartButtonPart.IsEnabled) return;
        if (receiver != null)
        {
            transitioning = true;
            UpdateReceiverCommands();
            try { await receiver.DisposeAsync(); }
            catch (Exception ex) { if (!closed) ShowRfStatus(StudioLabels.Get("PreviewFailed"), ex.GetBaseException().Message, InfoBarSeverity.Error); }
            finally { transitioning = false; if (!closed) UpdateReceiverCommands(); }
            return;
        }
        if (SelectedRecording is not { } request) return;
        try
        {
            ResetInstruments();
            int? selectedVga = supportsVga && double.IsFinite(Vga.Value) ? checked((int)Vga.Value) : null;
            var ffmpeg = request.Flac ? CaptureRack.QualityControl.QcReports.FindTools().FfmpegPath : null;
            var active = request.Rtl is { } rtl && !request.RealRf
                ? new RtlIqMonitor(rtl, request.Frequency, request.RtlSampleRate)
                : new RfReceiverMonitor(request, ffmpeg);
            receiver = active;
            try
            {
                BindDecoders();
                ReplaceDecoder();
                if (domesdayMode) active.PreviewSamples += OfferDecode;
                if (selectedVga is int gain) active.SetVga(gain);
                ShowRfStatus(StudioLabels.Get("StudioRfOpening"));
                UpdateReceiverCommands();
                clock.Start();
                await active.Completion;
                if (!closed) { Telemetry.SetTelemetry(""); ShowRfStatus(StudioLabels.Get("StudioMonitorStopped")); }
            }
            finally
            {
                active.PreviewSamples -= OfferDecode;
                await active.DisposeAsync();
            }
        }
        catch (Exception ex) { if (!closed) ShowRfStatus(StudioLabels.Get("PreviewFailed"), ex.GetBaseException().Message, InfoBarSeverity.Error); }
        finally
        {
            receiver = null;
            RetireDecoder();
            clock.Stop();
            if (!closed) UpdateReceiverCommands();
        }
    }

    private async void RecordIq_Click(object sender, RoutedEventArgs e)
    {
        if (!ReceiverCommands.RecordButtonPart.IsEnabled) return;
        if (recording is { } existing)
        {
            stoppingDirect = directReadings != null;
            if (stoppingDirect) UpdateReceiverCommands();
            await existing.StopAsync();
            stoppingDirect = false;
            if (recording == existing)
            {
                FinishDirectMeter();
                recording = null;
            }
            if (!closed) UpdateReceiverCommands();
            return;
        }
        if (!Path.IsPathFullyQualified(IqFolder.Text.Trim()) || SelectedRecording is not { } request) return;
        try
        {
            rfHistory.ClearSelection();
            string directory = IqFolder.Text.Trim();
            string prefix = Path.Combine(directory, RecordingPaths.BuildPrefix(ReceiverOutput.RecordingLabelBox.Text, DateTime.Now));
            if (receiver != null) recording = receiver.StartClip(prefix, createDirectory: true, rampChecks);
            else
            {
                ResetInstruments();
                var levels = new RfReceiverReadings(request.HardwareRate);
                Volatile.Write(ref directVga, supportsVga && double.IsFinite(Vga.Value) ? (int)Vga.Value : -1);
                var ffmpeg = request.Flac ? CaptureRack.QualityControl.QcReports.FindTools().FfmpegPath : null;
                recording = RfReceiverClip.StartDirect(request, prefix, ffmpeg, ReadDirectVga, levels, rampChecks);
                directReadings = levels;
                directWriters.Add(recording.Completion);
                clock.Start();
            }
            UpdateReceiverCommands();
            var clip = recording;
            try { await rfHistory.ObserveAsync(clip, !domesdayMode); }
            finally { directWriters.Remove(clip.Completion); }
        }
        catch (Exception ex) { if (!closed) ClipStatus.Text = ex.GetBaseException().Message; }
    }

    private int? ReadDirectVga()
    {
        int value = Volatile.Read(ref directVga);
        return value < 0 ? null : value;
    }

    private void FinishDirectMeter()
    {
        if (directReadings == null) return;
        if (!closed) PaintReceiver();
        directReadings = null;
        clock.Stop();
        if (closed) return;
        Telemetry.SetTelemetry("");
        ShowRfStatus(StudioLabels.Get("StudioMonitorStopped"));
    }

    private void PresentClip(RfClipEntry entry)
    {
        if (closed) return;
        if (rfHistory.Latest?.Id == entry.Id)
        {
            if (entry.Stage is RfClipStage.Finalizing or RfClipStage.Verifying or RfClipStage.Saved or RfClipStage.Failed)
            {
                FinishDirectMeter();
                recording = null;
            }
            var status = entry.Error ?? StudioLabels.Get(CaptureRack.App.QcSessionHistoryEntry.ForRfClip(entry).TitleKey);
            ClipStatus.Text = $"{(entry.Stage == RfClipStage.Saved ? entry.Path : Path.GetFileName(entry.Path))} · {status}";
            UpdateReceiverCommands();
        }
        ClipChanged?.Invoke(entry);
    }

    private void UpdateRecordingIndicators()
    {
        bool writing = WritingClip;
        MonitorViewport.MonitorPicture.ShowRecording(writing, presented);
        ClipClock.AnimateRecording(writing && presented && !fullscreen);
        CapturePage.ShowRecordingSweep(receiverMode && recording != null && rfHistory.Latest?.Stage == RfClipStage.Recording,
            presented && !fullscreen);
    }

    private void UpdateReceiverCommands()
    {
        ShowStageBadge();
        StatusFooter.SetRecordingState(WritingClip, transitioning);
        UpdateRecordingIndicators();
        CapturePage.ShowRecordingTransition(rfHistory.Latest?.Stage switch
        {
            RfClipStage.Opening => StudioLabels.Get("StartingRecording"),
            RfClipStage.Finalizing => StudioLabels.Get("DsRecordFinalizing"),
            _ => null
        });
        ClipClock.Update(recording != null);
        var commands = new WorkspaceCommandState
        {
            Input = WorkspaceInputKind.RfReceiver,
            ForegroundQc = foregroundQc,
            SettingsReady = true,
            Closing = closed,
            Loading = discovering,
            PickingOutput = pickingFolder,
            PreviewActive = receiver != null,
            RecordingActive = recording != null,
            RecordingTransition = transitioning || stoppingDirect,
            PreviewStop = PreviewStopState.Available,
            SourceReady = ReceiverReady,
            PreviewReady = receiver?.Latest != null,
            OutputDirectoryReady = Path.IsPathFullyQualified(IqFolder.Text.Trim()),
            FinalizingRecording = recording != null && directReadings == null && !recording.Ready.IsCompletedSuccessfully
        }.Evaluate();
        bool idle = commands.Idle;
        SetSourceAvailability(commands, receiver != null || recording != null || transitioning);
        SourceKind.IsEnabled = RefreshReceivers.IsEnabled = idle;
        FrequencyPreset.IsEnabled = FrequencyHz.IsEnabled = RatePreset.IsEnabled = InputRate.IsEnabled = idle;
        RtlMode.IsEnabled = HifiFormat.IsEnabled = idle;
        DddRate.IsEnabled = DddFormat.IsEnabled = DddSwitches.IsEnabled = DddRamp.IsEnabled = idle;
        VgaControl.IsEnabled = Vga.IsEnabled = supportsVga && !discovering && !transitioning;
        ReceiverOutput.RecordingLabelBox.IsEnabled = IqFolder.IsEnabled = BrowseIq.IsEnabled = !pickingFolder && recording == null;
        ReceiverCommands.ShowActions(StudioLabels.Get(receiver == null ? "StartPreview" : "StopPreview"),
            recording != null ? StudioLabels.Get("StopRecording") : StudioLabels.Get(domesdayMode || HifiRecording ? "StudioRfRecord" : "StudioIqRecord"),
            receiver != null, recording != null);
        ReceiverCommands.StartButtonPart.IsEnabled = commands.PreviewOrPlayback.Enabled && !discovering && ReceiverReady;
        ReceiverCommands.RecordButtonPart.IsEnabled = commands.Recording.Enabled && !transitioning && !stoppingDirect && !pickingFolder;
        UpdatePlaceholder();
        UpdateFullscreenControls();
    }

    private void PaintReceiver()
    {
        if (Readings is not { } active) return;
        var reading = active.TakeMeasurement();
        if (reading != null)
        {
            RfMeterRack.Show(reading, applyTransforms: false);
            if (ShowWaveform) PaintInput(reading);
            long now = Environment.TickCount64;
            if (now >= nextTextUpdate)
            {
                if (domesdayMode)
                {
                    var telemetry = RfFifoPresentation.From(reading, StudioLabels.Get, StudioLabels.Culture);
                    Telemetry.SetTelemetry(telemetry.Reading, telemetry.Percent);
                    ShowRfStatus(string.Format(StudioLabels.Culture, StudioLabels.Get("StudioRfReceiving"), reading.Frames), severity: InfoBarSeverity.Success);
                }
                else ShowRfStatus(string.Format(StudioLabels.Culture, StudioLabels.Get("StudioRfReceivingIq"), reading.Frames), severity: InfoBarSeverity.Success);
                if (recording is { } activeClip && rfHistory.Latest is { Stage: RfClipStage.Recording } entry)
                    ClipStatus.Text = string.Format(StudioLabels.Culture, StudioLabels.Get(entry.IsIq ? "StudioRfRecordedIq" : "StudioRfRecordedSamples"), Path.GetFileName(entry.Path), activeClip.InputSamples);
                ShowRfMetrics(reading);
                UpdateReceiverCommands();
                nextTextUpdate = now + 150;
            }
        }
        RfMeterRack.StepBallistics();
        if (InstrumentDeck.ShowsRfSpectrum && active.ReadDisplaySpectrum() is { } frame)
            InstrumentDeck.PaintRfSpectrum(frame);
    }

    private void CloseReceiver()
    {
        if (directReadings != null) recording?.StopAsync().GetAwaiter().GetResult();
        try { Task.WhenAll(directWriters).GetAwaiter().GetResult(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        if (receiver == null) return;
        try { receiver.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
