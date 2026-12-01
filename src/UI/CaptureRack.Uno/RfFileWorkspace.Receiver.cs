using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Globalization.NumberFormatting;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace
{
    private RfReceiverMonitor? receiver;
    private RfReceiverClip? recording;
    private bool receiverMode, discovering, transitioning, pickingFolder, supportsVga;
    private int deviceGeneration;

    private bool domesdayMode;
    private RfUsbProbeResult? domesdayProbe;

    internal void UseReceiver(bool enabled, bool domesday)
    {
        if (receiverMode == enabled && domesdayMode == domesday) return;
        domesdayMode = domesday;
        domesdayProbe = null;
        receiverMode = enabled;
        deviceGeneration++;
        playGeneration++;
        RetireDecoder();
        BindDecoders();
        ResetInstruments();
        var show = enabled ? Visibility.Visible : Visibility.Collapsed;
        var hide = enabled ? Visibility.Collapsed : Visibility.Visible;
        ReceiverControls.Visibility = ReceiverTransport.Visibility = show;
        FileControls.Visibility = FileTransport.Visibility = SampleRate.Visibility = hide;
        DomesdayOptionsPanel.Visibility = domesday ? Visibility.Visible : Visibility.Collapsed;
        InputRate.Visibility = FrequencyHz.Visibility = Vga.Visibility = domesday ? Visibility.Collapsed : Visibility.Visible;
        Receivers.Header = domesday ? "Domesday Duplicator" : "RTL-SDR receiver";
        Receivers.DisplayMemberPath = domesday ? nameof(RfUsbDevice.Model) : nameof(RtlSdrDevice.Name);
        IqFolder.Header = domesday ? "RF recording folder" : "I/Q recording folder";
        if (domesday && DddSwitches.Items.Count == 0)
        {
            DddSwitches.Items.Add("Unspecified");
            foreach (var (pattern, gain) in DomesdayOptions.Switches()) DddSwitches.Items.Add($"{pattern} · ×{gain:F2}");
            DddSwitches.SelectedIndex = 0;
        }
        bool iq = enabled ? !domesday : file?.IsIq == true;
        TraceALabel.Text = iq ? "I" : "ADC";
        TraceBLabel.Visibility = MeterB.Visibility = iq ? Visibility.Visible : Visibility.Collapsed;
        if (enabled)
        {
            ((DecimalFormatter)InputRate.NumberFormatter).FractionDigits = 3;
            _ = RefreshReceiversAsync();
        }
        else
        {
            discovering = false;
            displayedState = null;
            displayedPosition = null;
            if (session?.Snapshot.Measurement is { } saved)
            {
                MeterA.Show(iq ? "I" : "ADC", saved.A, saved.FullScale);
                if (saved.B is { } q) MeterB.Show("Q", q, saved.FullScale);
            }
            RefreshNow();
        }
    }

    private async void RefreshReceivers_Click(object sender, RoutedEventArgs e) => await RefreshReceiversAsync();

    private async Task RefreshReceiversAsync()
    {
        int generation = ++deviceGeneration;
        discovering = true;
        supportsVga = false;
        var previous = Receivers.SelectedItem;
        domesdayProbe = null;
        State.Text = "Looking for receivers…";
        UpdateReceiverCommands();
        try
        {
            IReadOnlyList<object> devices = domesdayMode ? await Task.Run(DomesdayDevices.List) : await Task.Run(RtlSdrProbe.List);
            if (closed || generation != deviceGeneration) return;
            Receivers.ItemsSource = devices;
            Receivers.SelectedItem = devices.Contains(previous) ? previous : devices.FirstOrDefault();
            if (Receivers.SelectedItem is { } selected)
                await ReadCapabilitiesAsync(selected, generation);
            else State.Text = "No receiver found.";
        }
        catch (Exception ex)
        {
            if (!closed && generation == deviceGeneration)
            {
                Receivers.ItemsSource = null;
                State.Text = ex.GetBaseException().Message;
            }
        }
        finally
        {
            if (!closed && generation == deviceGeneration) { discovering = false; UpdateReceiverCommands(); }
        }
    }

    private async void Receiver_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (discovering || !receiverMode || Receivers.SelectedItem is not { } device) return;
        int generation = ++deviceGeneration;
        discovering = true;
        UpdateReceiverCommands();
        try { await ReadCapabilitiesAsync(device, generation); }
        catch (Exception ex) { if (!closed && generation == deviceGeneration) State.Text = ex.GetBaseException().Message; }
        finally { if (!closed && generation == deviceGeneration) { discovering = false; UpdateReceiverCommands(); } }
    }

    private async Task ReadCapabilitiesAsync(object selected, int generation)
    {
        supportsVga = false;
        domesdayProbe = null;
        if (selected is RfUsbDevice usb)
        {
            var probe = await Task.Run(() => DomesdayDevices.Probe(usb));
            if (closed || generation != deviceGeneration) return;
            domesdayProbe = probe;
            bool v1 = probe.Firmware == RfUsbFirmware.ProtocolV1;
            var rates = new[] { 40, 20, 10, 5 };
            int previous = DddRate.SelectedIndex;
            DddRate.ItemsSource = rates.Select(rate => $"{rate} MSPS · {(DomesdayOptions.HardwareRateMsps(v1, rate) == rate ? "hardware" : "software")}").ToArray();
            DddRate.SelectedIndex = previous < 0 ? 0 : previous;
            State.Text = $"{usb.Model} {probe.FirmwareRelease ?? probe.Firmware.ToString()} · {probe.LinkSpeedHint}";
            return;
        }
        var device = (RtlSdrDevice)selected;
        var capabilities = await Task.Run(() => RtlSdrProbe.Probe(device.Index));
        if (closed || generation != deviceGeneration) return;
        if (capabilities.Device != device) throw new IOException("Receiver changed. Refresh the device list.");
        supportsVga = capabilities.SupportsManualVga;
        Vga.Value = 8;
        State.Text = $"{capabilities.Tuner} · manual gain 0 dB";
    }

    private void Vga_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (supportsVga && double.IsFinite(args.NewValue))
        {
            int value = Math.Clamp((int)Math.Round(args.NewValue), 0, 8);
            if (args.NewValue != value) sender.Value = value;
            receiver?.SetVga(value);
        }
    }

    private void IqFolder_Changed(object sender, TextChangedEventArgs e)
    {
        if (receiverMode) UpdateReceiverCommands();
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

    private async void ReceiverPreview_Click(object sender, RoutedEventArgs e)
    {
        if (receiver != null)
        {
            transitioning = true;
            UpdateReceiverCommands();
            try { await receiver.DisposeAsync(); }
            catch (Exception ex) { if (!closed) State.Text = ex.GetBaseException().Message; }
            finally { transitioning = false; if (!closed) UpdateReceiverCommands(); }
            return;
        }
        if (Receivers.SelectedItem is not { } device) return;
        try
        {
            ResetInstruments();
            int? selectedVga = supportsVga && double.IsFinite(Vga.Value) ? checked((int)Vga.Value) : null;
            RfReceiverMonitor active;
            if (device is RfUsbDevice usb && domesdayProbe is { } probe)
            {
                int output = 40 >> Math.Max(0, DddRate.SelectedIndex);
                int hardware = DomesdayOptions.HardwareRateMsps(probe.Firmware == RfUsbFirmware.ProtocolV1, output);
                var format = DddFormat.SelectedIndex switch { 1 => RfFileFormat.Raw, 2 => RfFileFormat.Ldf, _ => RfFileFormat.Flac };
                var pattern = DddSwitches.SelectedIndex > 0 ? ((string)DddSwitches.SelectedItem)[..4] : null;
                var request = new RfRecording(usb, null, hardware == 20, 0, false, format, DddRamp.IsChecked == true, pattern, hardware / output);
                var ffmpeg = request.Flac ? CaptureRack.QualityControl.QcReports.FindTools().FfmpegPath : null;
                active = new RfReceiverMonitor(request, ffmpeg);
            }
            else if (device is RtlSdrDevice rtl)
            {
                int rate = checked((int)Math.Round(InputRate.Value * 1e6));
                uint hz = checked((uint)Math.Round(FrequencyHz.Value));
                active = new RtlIqMonitor(rtl, hz, rate);
            }
            else throw new IOException("Refresh the receiver list before starting preview.");
            receiver = active;
            try
            {
                BindDecoders();
                ReplaceDecoder();
                if (domesdayMode) active.PreviewSamples += OfferDecode;
                if (selectedVga is int gain) active.SetVga(gain);
                State.Text = "Opening receiver…";
                UpdateReceiverCommands();
                clock.Start();
                await active.Completion;
                if (!closed) State.Text = "Stopped";
            }
            finally
            {
                active.PreviewSamples -= OfferDecode;
                await active.DisposeAsync();
            }
        }
        catch (Exception ex) { if (!closed) State.Text = ex.GetBaseException().Message; }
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
        if (recording is { } existing)
        {
            await existing.StopAsync();
            if (recording == existing) recording = null;
            if (!closed) UpdateReceiverCommands();
            return;
        }
        if (receiver == null || !Path.IsPathFullyQualified(IqFolder.Text)) return;
        RfReceiverClip? clip = null;
        try
        {
            string directory = IqFolder.Text;
            Directory.CreateDirectory(directory);
            string prefix = Path.Combine(directory, DateTime.Now.ToString("'CaptureRack_'yyyyMMdd_HHmmss_fffffff", CultureInfo.InvariantCulture));
            clip = recording = receiver.StartClip(prefix);
            UpdateReceiverCommands();
            await clip.Ready;
            if (!closed) UpdateReceiverCommands();
            await clip.Completion;
            if (!closed) ClipStatus.Text = $"Saved {clip.Path}";
        }
        catch (Exception ex) { if (!closed) ClipStatus.Text = ex.GetBaseException().Message; }
        finally { if (recording == clip) recording = null; if (!closed) UpdateReceiverCommands(); }
    }

    private void UpdateReceiverCommands()
    {
        bool idle = receiver == null && !transitioning && !discovering && !pickingFolder && recording == null;
        if (idle != CanSwitchSource) { CanSwitchSource = idle; SourceAvailabilityChanged?.Invoke(); }
        RefreshReceivers.IsEnabled = Receivers.IsEnabled = FrequencyHz.IsEnabled = InputRate.IsEnabled = idle;
        DddRate.IsEnabled = DddFormat.IsEnabled = DddSwitches.IsEnabled = DddRamp.IsEnabled = idle;
        Vga.IsEnabled = supportsVga && !discovering && !transitioning;
        IqFolder.IsEnabled = BrowseIq.IsEnabled = !pickingFolder && recording == null;
        ReceiverPreview.Content = receiver == null ? "Start preview" : "Stop preview";
        ReceiverPreview.IsEnabled = !discovering && !transitioning && recording == null && Receivers.SelectedItem != null && (!domesdayMode || domesdayProbe != null);
        RecordIq.Content = recording != null ? "Stop recording" : domesdayMode ? "Record RF" : "Record I/Q";
        RecordIq.IsEnabled = recording != null ? recording.Ready.IsCompletedSuccessfully :
            !transitioning && !pickingFolder && receiver?.Latest != null && Path.IsPathFullyQualified(IqFolder.Text);
    }

    private void PaintReceiver()
    {
        if (receiver is not { } active) return;
        var reading = active.TakeMeasurement();
        if (reading != null)
        {
            var q = reading.B;
            string channel = q == null ? "ADC" : "I";
            MeterA.Show(channel, reading.A, reading.FullScale, false);
            if (q != null) MeterB.Show("Q", q, reading.FullScale, false);
            if (Instrument.SelectedIndex == 1)
            {
                TraceA.Points = WaveformPoints(reading.A, reading.FullScale);
                if (q != null) TraceB.Points = WaveformPoints(q, reading.FullScale);
            }
            long now = Environment.TickCount64;
            if (now >= nextTextUpdate)
            {
                if (domesdayMode)
                {
                    string fifo = reading.FifoDisabled ? "FIFO telemetry unavailable" : reading.Fifo is { } f
                        ? $"FIFO {f.UsedWords}/{f.DepthWords} · peak {f.RunPeakWords} · near full {f.NearFullSamples:N0} samples"
                        : reading.LegacyMarkerState ?? "Waiting for FIFO";
                    State.Text = $"Receiving · {reading.Frames:N0} samples · {fifo}";
                }
                else State.Text = $"Receiving · {reading.Frames:N0} I/Q pairs · device-side loss unavailable";
                Reading.Text = q == null ? LevelsText(channel, reading.A) : $"{LevelsText(channel, reading.A)}    {LevelsText("Q", q)}";
                UpdateReceiverCommands();
                nextTextUpdate = now + 150;
            }
        }
        MeterA.StepBallistics();
        MeterB.StepBallistics();
        if (Instrument.SelectedIndex == 0 && active.ReadSpectrum(reading) is { } frame && frame != displayedSpectrum)
        {
            SpectrumPlot.Show(frame.Levels, frame.StartHz, frame.EndHz);
            displayedSpectrum = frame;
        }
    }

    private void CloseReceiver()
    {
        if (receiver == null) return;
        try { receiver.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
