using CaptureRack.Audio;
using CaptureRack.Core;
using CaptureRack.Camera;
using CaptureRack.Camera.MacOS;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector
{
    private readonly ISpeakerBackend speakerBackend;
    private readonly Func<string> readSpeakerDevice;
    private IReadOnlyList<PcmInputDevice> audioDevices = [];
    private PcmInputDevice? pcmInput;
    private string? audioCameraId;
    private CameraAccess? microphoneAccess;
    private volatile bool pcmReady;
    private volatile Exception? pcmFailure;
    private readonly Lock audioGate = new();
    private StereoMonitor? meter;
    private SpeakerMonitor? pcmSpeaker;
    private AudioMonitorRoute route;
    private bool listen;
    private double gain = 0.8;

    private void RefreshAudioChoices()
    {
        string? selectedId = pcmInput?.Id;
        var options = audioDevices.Select(d => new StudioCameraSourceCard.Option<PcmInputDevice?>(d, d.Name))
            .Prepend(new(null, StudioLabels.Get("RfVideoOnly"))).ToArray();
        var selectedOption = options.FirstOrDefault(o => o.Value?.Id == selectedId) ?? options[0];
        bool wasUpdating = updating;
        updating = true;
        try
        {
            Card.AudioSourcePicker.ItemsSource = options;
            Card.AudioSourcePicker.SelectedItem = selectedOption;
            pcmInput = selectedOption.Value;
            bool ask = microphoneAccess == CameraAccess.NotDetermined;
            bool unavailable = microphoneAccess is CameraAccess.Denied or CameraAccess.Restricted;
            Card.MicrophoneControls.Visibility = probe != null && (ask || unavailable) ? Visibility.Visible : Visibility.Collapsed;
            Card.MicrophoneAccess.Content = StudioLabels.Get("AvMicrophoneRequest");
            Card.MicrophoneAccess.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
            Card.MicrophoneNotice.Text = StudioLabels.Get(microphoneAccess == CameraAccess.Restricted ? "AvMicrophoneRestricted" : "AvMicrophoneDenied");
            Card.MicrophoneNotice.Visibility = unavailable ? Visibility.Visible : Visibility.Collapsed;
            Card.AudioSourcePanel.Visibility = audioDevices.Count > 0 && probe != null ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { updating = wasUpdating; }
    }

    public void SetAudioMonitor(bool enabled, double volume)
    {
        lock (audioGate)
        {
            listen = enabled;
            gain = volume;
            if (pcmSpeaker == null) return;
            pcmSpeaker.Volume = gain;
            pcmSpeaker.Enabled = listen;
        }
    }

    public SpeakerPlaybackState SpeakerState => Volatile.Read(ref pcmSpeaker)?.State ?? SpeakerPlaybackState.Off;

    internal void UpdateSpeakerDevice()
    {
        lock (audioGate)
            if (pcmSpeaker != null) pcmSpeaker.DeviceId = readSpeakerDevice();
    }

    public void SetAudioMonitorRoute(AudioMonitorRoute value)
    {
        lock (audioGate)
        {
            if (route == value) return;
            route = value;
            if (meter != null) meter.Route = route;
            pcmSpeaker?.Reset();
        }
    }

    public StereoLevels? ReadAudioLevels()
    {
        StereoMonitor.AudioWindow? window;
        lock (audioGate) window = meter?.ReadForDisplay();
        return window?.Analyze();
    }

    private void OpenPcm(PcmInputDevice input)
    {
        lock (audioGate)
        {
            meter = new(CaptureAudioFormat.Pcm32, (uint)input.Rate, (uint)input.Bits, input.Channels) { Route = route };
            pcmSpeaker = new(speakerBackend, input.Rate) { DeviceId = readSpeakerDevice(), Volume = gain, Enabled = listen };
        }
    }

    private void ReceivePcm(PcmInputDevice input, CaptureOperation run, CaptureSample sample)
    {
        lock (writerGate) writer?.Accept(false, sample);
        lock (audioGate)
        {
            if (meter == null) return;
            int align = input.Channels * (input.Bits / 8);
            PackedPcm.Monitor(input.Channels, input.Bits, align, sample.Bytes, meter, pcmSpeaker, sample.EndTime);
        }
        if (pcmReady) return;
        observedPcm ??= new(input.Format, CameraPcmSampleEvidence.From(input, sample));
        pcmReady = true;
        Card.DispatcherQueue.TryEnqueue(() => { if (capture == run) StateChanged?.Invoke(this, EventArgs.Empty); });
    }

    private void FailPcm(CaptureOperation run, Exception error)
    {
        bool hadWriter;
        lock (writerGate)
        {
            pcmReady = false;
            pcmFailure = error;
            hadWriter = writer != null;
            writer?.Complete(error);
        }
        Card.DispatcherQueue.TryEnqueue(() =>
        {
            if (capture != run) return;
            ClosePcm();
            if (!hadWriter && RecordingReportPath == null) RecordingDetail = error.Message;
            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void ClosePcm()
    {
        pcmReady = false;
        SpeakerMonitor? speaker;
        lock (audioGate) { meter = null; speaker = pcmSpeaker; pcmSpeaker = null; }
        speaker?.Dispose();
    }

    private async Task StartPcmAsync(PcmInputDevice? input, long hostOrigin, CaptureOperation run)
    {
        if (input == null || !OperatingSystem.IsLinux()) return;
        try
        {
            OpenPcm(input);
            await Task.Run(() =>
            {
                if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
                try { PulseAudioCapture.Run(input, hostOrigin, sample => ReceivePcm(input, run, sample), run.Token); }
                catch (Exception ex) when (!run.IsStopping) { FailPcm(run, ex); }
            });
        }
        catch (OperationCanceledException) when (run.IsStopping) { }
        catch (Exception ex) { FailPcm(run, ex); }
        finally { ClosePcm(); }
    }
}
