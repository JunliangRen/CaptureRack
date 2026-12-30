using System.Text.Json;
#if WINDOW_LOOPBACK
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;
#endif
using CaptureRack.Audio;
using CaptureRack.QualityControl;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

#if WINDOW_LOOPBACK
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
#endif
public static partial class StartupHook
{
    private static async Task<object> ExerciseRtlHifiAsync(UserControl workspace, FrameworkElement page)
    {
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(workspace, name);
        T? Field<T>(string name) where T : class => workspace.GetType().GetField(name, Members)!.GetValue(workspace) as T;
        var preview = Control<Button>("ReceiverPreview");
        var record = Control<Button>("RecordIq");
        var (ffmpeg, ffprobe) = QcReports.FindTools();
        Control<ComboBox>("RtlMode").SelectedIndex = 0;
        await Until(() => StudioWindowContract.RfChipValues(workspace).FirstOrDefault() == "8 MSPS", "Hi-Fi output rate before preview");
        await StudioWindowContract.CheckRfInputRateAsync(workspace, "1.024", Until);
        var formats = Control<ComboBox>("Format");
        var files = new List<string>();
        bool overlap = false;
        for (int format = 0; format < 2; format++)
        {
            formats.SelectedIndex = format;
            Press(preview);
            await Until(() => record.IsEnabled, "Hi-Fi receiver ready");
            var live = Field<RfReceiverMonitor>("receiver")!;
            using var resume = new ManualResetEventSlim();
            Task? verification = null;
            try
            {
                for (int segment = 0; segment < (format == 0 ? 2 : 1); segment++)
                {
                    Press(record);
                    var clip = Field<RfReceiverClip>("recording")!;
                    await clip.Ready;
                    await Until(() => StudioWindowContract.RfChipValues(workspace).FirstOrDefault() == "8 MSPS", "Hi-Fi output rate while recording");
                    long first = live.Latest!.Frames;
                    if (verification != null)
                    {
                        overlap = !verification.IsCompleted && Field<RfReceiverMonitor>("receiver") == live;
                        resume.Set();
                    }
                    await Until(() => live.Latest.Frames > first + 524288, "Hi-Fi clip input");
                    Press(record);
                    await clip.Completion;
                    if (verification != null) await verification;
                    files.Add(clip.Path);
                    long stopped = live.Latest.Frames;
                    await Until(() => record.IsEnabled && Field<RfReceiverClip>("recording") == null &&
                        live.Latest.Frames > stopped, "Hi-Fi monitoring after stop");
                    var report = JsonSerializer.Deserialize<RtlHifiReport>(File.ReadAllText(clip.Path + ".json"))!;
                    var file = RfPlaybackFile.Open(clip.Path, ffprobe);
                    if (!file.IsHifiRecording || file.IsIq || file.Rate != 8000000 ||
                        file.Samples != report.WrittenRfSamples || report.Error != null ||
                        report.ReceivedIqPairs != report.AcceptedIqPairs || report.QueueOverflows != 0 ||
                        file.Samples != (report.AcceptedIqPairs * 8000000 + 1023999) / 1024000)
                        throw new InvalidDataException(clip.Path);
                    if (format == 0 && segment == 0)
                    {
                        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        verification = Task.Run(() =>
                        {
                            long count = 0;
                            file.ReadBlocks(0, file.Samples, ffmpeg, (_, length, _) =>
                            {
                                reading.TrySetResult();
                                if (!resume.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("QC overlap");
                                count += length / 2;
                            }, CancellationToken.None);
                            if (count != report.WrittenRfSamples) throw new InvalidDataException("Decoded FLAC count");
                        });
                        await (await Task.WhenAny(reading.Task, verification));
                    }
                }
            }
            finally { resume.Set(); if (verification != null) await verification; }
            Press(preview);
            await Until(() => preview.IsEnabled && Field<RfReceiverMonitor>("receiver") == null, "Hi-Fi receiver close");
        }
        if (!overlap) throw new InvalidOperationException("First FLAC verification did not overlap the second clip");
        await ChooseSourceAsync(page, "RfFile");
        async Task Open(string path, bool focus)
        {
            ChooseLayout(workspace, focus ? "Focus" : "Split");
            Func<Task<string?>> choose = () => Task.FromResult<string?>(path);
            await (Task)workspace.GetType().GetMethod("OpenAsync", Members)!.Invoke(workspace, [choose])!;
            if (Control<TextBlock>("PlaybackPath").Text != path) throw new InvalidOperationException("RF file did not open: " + path);
            if (!Equals(Control<ComboBox>("Family").SelectedItem, "VHS Hi-Fi") ||
                !Equals(Control<ComboBox>("Standard").SelectedItem, "NTSC"))
                throw new InvalidOperationException("Hi-Fi playback defaults");
            StudioWindowContract.CheckHiFiLayout(Control<Grid>("PictureSlot"), focus);
        }
        foreach (var path in files)
        {
            await Open(path, focus: false);
            await Open(path, focus: true);
        }
        await Open(Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RTL_AUDIO")!, focus: true);
        var play = Control<Button>("PlayButton");
        var listen = Control<Button>("Listen");
        var left = Control<TextBlock>("LeftLevel");
        var right = Control<TextBlock>("RightLevel");
        var state = Control<TextBlock>("PreviewTrackStatus");
        bool Locked() => state.Text == "Hi-Fi audio" && HasPeak(left) && HasPeak(right);
#if WINDOW_LOOPBACK
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) throw new PlatformNotSupportedException("WASAPI process loopback");
        using var endpoints = new MMDeviceEnumerator();
        bool hasOutput = endpoints.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Count > 0;
        using var loopback = !hasOutput ? null : await Task.Run(async () => await new WasapiRecorderBuilder()
            .WithProcessLoopback((uint)Environment.ProcessId, ProcessLoopbackMode.IncludeTargetProcessTree)
            .WithFormat(new WaveFormat(48000, 16, 2)).BuildAsync()).WaitAsync(TimeSpan.FromSeconds(12));
        var peaks = new int[2];
        if (loopback != null) loopback.DataAvailable += (bytes, flags, _, _) =>
        {
            if ((flags & AudioClientBufferFlags.Silent) != 0) return;
            var pcm = MemoryMarshal.Cast<byte, short>(bytes);
            lock (peaks)
                for (int i = 0; i < pcm.Length; i++)
                    peaks[i % 2] = Math.Max(peaks[i % 2], Math.Abs((int)pcm[i]));
        };
        bool Audible() { lock (peaks) return peaks.All(peak => peak > 10); }
        loopback?.StartRecording();
#endif
        ChooseLayout(workspace, "Spectrum");
        var switcher = Control<Button>("RfSpectrumPcmBtn");
        await Until(() => StudioWindowContract.FindVisible(workspace, "RfSpectrumPcmBtn") == switcher, "RF/PCM switcher");
        Press(switcher);
        var pcmTrace = Control<Microsoft.UI.Xaml.Shapes.Polyline>("SpectrumTrace");
        var body = Control<FrameworkElement>("SpectrumBody");
        var plot = (Grid)body.FindName("SpectrumPlot");
        var grid = (Canvas)body.FindName("SpectrumGridLines");
        var paint = body.GetType().GetMethod("PaintRfPcm", Members)!;
        var held = new StereoLevels(.5, .5, 0, 0, null, [-96f, -6f, -96f]) { SampleRate = 48000, SpectrumFloorDbfs = -96 };
        double originalWidth = plot.Width;
        try
        {
            foreach (int width in new[] { 146, 108 })
            {
                plot.Width = width;
                workspace.UpdateLayout();
                await Until(() => Math.Abs(plot.ActualWidth - width) < .5, "resize PCM spectrum");
                paint.Invoke(body, [held, System.Globalization.CultureInfo.InvariantCulture]);
                if (pcmTrace.Points.Count != 3 || Math.Abs(pcmTrace.Points[2].X - (width - 1)) > .5 ||
                    grid.Children[0] is not Microsoft.UI.Xaml.Shapes.Line line || Math.Abs(line.X2 - (width - 1)) > .5)
                    throw new InvalidDataException("Resizing a held RF audio window left its trace or axis at the old width.");
            }
        }
        finally
        {
            plot.Width = originalWidth;
            body.GetType().GetMethod("Clear", Members)!.Invoke(body, null);
        }
        var ordinary = Part(page, "MonitorContent");
        bool CaptureListening() => ((CaptureRack.Core.Settings.DesktopPreferences)ordinary.GetType()
            .GetProperty("SpeakerPreferences", Members)!.GetValue(ordinary)!).AudioMonitorEnabled;
        bool captureBefore = CaptureListening();
        Press(play);
        await Until(() => Locked() && pcmTrace.Points.Count > 0, "Hi-Fi stereo lock and PCM spectrum");
        if (Field<SpeakerMonitor>("decodedSpeaker")?.Enabled != true)
            throw new InvalidOperationException("RF listening should start enabled independently of capture.");
        Press(listen);
        await Until(() => Field<SpeakerMonitor>("decodedSpeaker")?.Enabled == false && Locked(), "muted RF with active meters");
        if (CaptureListening() != captureBefore) throw new InvalidOperationException("RF mute changed capture monitoring.");
        Press(listen);
        await Until(() => Field<SpeakerMonitor>("decodedSpeaker")?.Enabled == true, "Hi-Fi speaker enabled");
#if WINDOW_LOOPBACK
        if (hasOutput) await Until(() =>
        {
            if (Audible()) return true;
            var speaker = Field<SpeakerMonitor>("decodedSpeaker");
            if (speaker == null) throw new InvalidOperationException("Playback ended before WASAPI loopback received stereo PCM.");
            if (speaker.State == SpeakerPlaybackState.Unavailable)
                throw new InvalidOperationException("WASAPI endpoint unavailable during RF playback.");
            return false;
        }, "WASAPI process loopback received both Hi-Fi channels");
#endif
        await Until(() => Control<FrameworkElement>("WaitingStatusOverlay").Visibility == Visibility.Visible && !HasPeak(left) && !HasPeak(right) && pcmTrace.Points.Count == 0, "Hi-Fi RF gap and cleared PCM spectrum");
#if WINDOW_LOOPBACK
        await Task.Delay(250);
        lock (peaks) Array.Clear(peaks);
        await Task.Delay(250);
        lock (peaks)
            if (peaks.Any(peak => peak > 2)) throw new InvalidDataException("Audible PCM during carrier loss.");
#endif
        ChooseLayout(workspace, "Focus");
        await Until(Locked, "Hi-Fi stereo reacquired with the spectrum hidden");
        ChooseLayout(workspace, "Spectrum");
        await Until(() => Locked() && pcmTrace.Points.Count > 0, "Hi-Fi PCM spectrum restored");
#if WINDOW_LOOPBACK
        if (hasOutput) await Until(Audible, "WASAPI process loopback recovered");
        File.WriteAllText(Path.Combine(Evidence, "rtl-speaker.json"), JsonSerializer.Serialize(new { available = hasOutput, peaks, silentGap = hasOutput ? true : (bool?)null }));
#endif
        Press(play);
        await Until(() => !HasPeak(left) && !HasPeak(right) && Field<SpeakerMonitor>("decodedSpeaker") == null, "Hi-Fi pause");
        return new { files, overlap, stereo = true, loss = true, relock = true };
    }
}
