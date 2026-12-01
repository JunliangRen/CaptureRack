using System.Globalization;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Globalization.NumberFormatting;
using Windows.Storage.Pickers;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace
{
    private RtlIqMonitor? receiver;
    private RtlIqClip? recording;
    private bool receiverMode, discovering, transitioning, pickingFolder, supportsVga;
    private int deviceGeneration;

    internal void UseReceiver(bool enabled)
    {
        if (receiverMode == enabled) return;
        receiverMode = enabled;
        deviceGeneration++;
        ResetInstruments();
        var show = enabled ? Visibility.Visible : Visibility.Collapsed;
        var hide = enabled ? Visibility.Collapsed : Visibility.Visible;
        ReceiverControls.Visibility = ReceiverTransport.Visibility = show;
        FileControls.Visibility = FileTransport.Visibility = SampleRate.Visibility = hide;
        bool iq = enabled || file?.IsIq == true;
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
        var previous = Receivers.SelectedItem as RtlSdrDevice;
        State.Text = "Looking for RTL-SDR receivers…";
        UpdateReceiverCommands();
        try
        {
            var devices = await Task.Run(RtlSdrProbe.List);
            if (closed || generation != deviceGeneration) return;
            Receivers.ItemsSource = devices;
            Receivers.SelectedItem = devices.Contains(previous) ? previous : devices.FirstOrDefault();
            if (Receivers.SelectedItem is RtlSdrDevice selected)
                await ReadCapabilitiesAsync(selected, generation);
            else State.Text = "No RTL-SDR receiver found.";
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
        if (discovering || !receiverMode || Receivers.SelectedItem is not RtlSdrDevice device) return;
        int generation = ++deviceGeneration;
        discovering = true;
        UpdateReceiverCommands();
        try { await ReadCapabilitiesAsync(device, generation); }
        catch (Exception ex) { if (!closed && generation == deviceGeneration) State.Text = ex.GetBaseException().Message; }
        finally { if (!closed && generation == deviceGeneration) { discovering = false; UpdateReceiverCommands(); } }
    }

    private async Task ReadCapabilitiesAsync(RtlSdrDevice device, int generation)
    {
        supportsVga = false;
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
        if (Receivers.SelectedItem is not RtlSdrDevice device) return;
        try
        {
            int rate = checked((int)Math.Round(InputRate.Value * 1e6));
            uint hz = checked((uint)Math.Round(FrequencyHz.Value));
            ResetInstruments();
            int? selectedVga = supportsVga && double.IsFinite(Vga.Value) ? checked((int)Vga.Value) : null;
            var active = receiver = new RtlIqMonitor(device, hz, rate);
            if (selectedVga is int gain) active.SetVga(gain);
            State.Text = "Opening receiver…";
            UpdateReceiverCommands();
            clock.Start();
            try { await active.Completion; if (!closed) State.Text = "Stopped"; }
            finally
            {
                await active.DisposeAsync();
            }
        }
        catch (Exception ex) { if (!closed) State.Text = ex.GetBaseException().Message; }
        finally { receiver = null; clock.Stop(); if (!closed) UpdateReceiverCommands(); }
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
        RtlIqClip? clip = null;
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
        Vga.IsEnabled = supportsVga && !discovering && !transitioning;
        IqFolder.IsEnabled = BrowseIq.IsEnabled = !pickingFolder && recording == null;
        ReceiverPreview.Content = receiver == null ? "Start preview" : "Stop preview";
        ReceiverPreview.IsEnabled = !discovering && !transitioning && recording == null && Receivers.SelectedItem != null;
        RecordIq.Content = recording == null ? "Record I/Q" : "Stop recording";
        RecordIq.IsEnabled = recording != null ? recording.Ready.IsCompletedSuccessfully :
            !transitioning && !pickingFolder && receiver?.Latest != null && Path.IsPathFullyQualified(IqFolder.Text);
    }

    private void PaintReceiver()
    {
        if (receiver is not { } active) return;
        var reading = active.TakeMeasurement();
        if (reading?.B is { } q)
        {
            MeterA.Show("I", reading.A, reading.FullScale, false);
            MeterB.Show("Q", q, reading.FullScale, false);
            if (Instrument.SelectedIndex == 1)
            {
                TraceA.Points = WaveformPoints(reading.A, reading.FullScale);
                TraceB.Points = WaveformPoints(q, reading.FullScale);
            }
            long now = Environment.TickCount64;
            if (now >= nextTextUpdate)
            {
                State.Text = $"Receiving · {reading.Frames:N0} I/Q pairs · device-side loss unavailable";
                Reading.Text = $"{LevelsText("I", reading.A)}    {LevelsText("Q", q)}";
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
