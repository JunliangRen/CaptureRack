using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VHSDecode.Preview;
using Windows.Foundation;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace
{
    private RfDecoderMode? selectedMode;
    private bool bindingDecoders;
    private RfPreviewDecoder? decoder;
    private Task retiring = Task.CompletedTask;
    private int playGeneration;
    private long decodedPictures;
    private PreviewFrame? decodedFrame;
    private RfPreviewAudio? decodedAudio;
    private SpeakerMonitor? decodedSpeaker;
    private readonly BroadcastMeterBallistics audioMeter = new();
    internal Func<UnoSpeakerPreferences>? SpeakerSettings { get; set; }

    private void BindDecoders()
    {
        bindingDecoders = true;
        try
        {
            int rate = receiverMode ? receiver?.SampleRate ?? 0 : file?.Rate ?? 0;
            var modes = RfDecoderMode.Available(rate, receiverMode ? !domesdayMode : file?.IsIq == true).ToArray();
            Select(Family, modes.Select(mode => mode.Family).Distinct().Prepend("RF only"));
            var family = modes.Where(mode => mode.Family == Family.SelectedItem as string).ToArray();
            Select(Standard, new[] { "NTSC", "PAL", "SECAM", "MESECAM" }.Where(s => family.Any(mode => mode.Standard == s)));
            var profiles = family.Where(mode => mode.Standard == Standard.SelectedItem as string).ToArray();
            Select(Profile, profiles.Select(mode => mode.Profile));
            selectedMode = profiles.FirstOrDefault(mode => mode.Profile == Profile.SelectedItem as string);
            Family.IsEnabled = modes.Length > 0;
            Standard.Visibility = family.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Profile.Visibility = profiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            bool video = selectedMode != null && selectedMode.Options.AudioTrack != PreviewAudioTrack.VhsHiFi;
            Raster.Visibility = Safe.Visibility = Filter.Visibility = SignalPlane.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            DecodedItem.IsEnabled = selectedMode != null;
            DecodedItem.Visibility = selectedMode != null ? Visibility.Visible : Visibility.Collapsed;
            SplitItem.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            InspectionButtons.Visibility = video && !receiverMode ? Visibility.Visible : Visibility.Collapsed;
            if (!video && Instrument.SelectedIndex == 3) Instrument.SelectedIndex = selectedMode == null ? 0 : 2;
            if (selectedMode == null && Instrument.SelectedIndex == 2) Instrument.SelectedIndex = 0;
            DecodedAudio.Visibility = selectedMode is { Options.AudioTrack: not PreviewAudioTrack.None }
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { bindingDecoders = false; }

        static void Select(ComboBox box, IEnumerable<string> choices)
        {
            var items = choices.ToArray();
            var previous = box.SelectedItem as string;
            if (box.ItemsSource is string[] current && current.SequenceEqual(items)) return;
            box.ItemsSource = items;
            box.SelectedIndex = items.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(items, previous));
        }
    }

    private void Decoder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (bindingDecoders || DecodedPanel == null || closed) return;
        BindDecoders();
        if (selectedMode != null && Instrument.SelectedIndex != 3) Instrument.SelectedIndex = 2;
        if (receiver != null || session?.Snapshot.IsPlaying == true) ReplaceDecoder();
        else
        {
            RetireDecoder();
            _ = InspectAsync();
        }
    }

    private void ReplaceDecoder()
    {
        RetireDecoder();
        if (closed || selectedMode is not { Options: var options } || (!receiverMode && session == null)) return;
        if (options.AudioTrack != PreviewAudioTrack.None)
        {
            decodedAudio = new(selectedMode.Profile);
            var rate = options.AudioTrack is PreviewAudioTrack.LaserDiscDigitalPcm or PreviewAudioTrack.LaserDiscDts ? 44100 : 48000;
            decodedSpeaker = new(SpeakerBackends.Create(), rate);
            UpdateDecodedSpeaker();
        }
        var next = new RfPreviewDecoder(options, decodedAudio, selectedMode.Profile, decodedSpeaker)
        {
            FullRaster = Raster.SelectedIndex == 1
        };
        next.ScopeFeed.DeinterlaceMode = (PreviewDeinterlaceMode)Math.Max(0, Filter.SelectedIndex);
        Volatile.Write(ref decoder, next);
    }

    internal Action<bool>? SetListening { get; set; }
    private void Listen_Click(object sender, RoutedEventArgs e)
    {
        SetListening?.Invoke(Listen.IsChecked == true);
        UpdateDecodedSpeaker();
    }

    private void UpdateDecodedSpeaker()
    {
        if (decodedSpeaker is not { } speaker || SpeakerSettings?.Invoke() is not { } settings) return;
        Listen.IsChecked = settings.AudioMonitorEnabled;
        speaker.DeviceId = settings.DeviceId;
        speaker.Volume = settings.AudioMonitorVolume;
        speaker.Enabled = settings.AudioMonitorEnabled;
    }

    private void RetireDecoder(bool clearPicture = true)
    {
        inspectionRequest?.Cancel();
        held = null;
        if (decodedSpeaker != null) decodedSpeaker.Enabled = false;
        if (Interlocked.Exchange(ref decoder, null) is { } old)
        {
            var stopped = old.StopAsync();
            retiring = retiring.IsCompletedSuccessfully ? stopped : Task.WhenAll(retiring, stopped);
        }
        decodedSpeaker = null;
        decodedAudio = null;
        audioMeter.Reset();
        AudioLeft.Value = AudioRight.Value = 0;
        AudioState.Text = "Waiting for audio";
        if (clearPicture)
        {
            decodedPictures = 0;
            ClearInspection("");
        }
    }

    private void OfferDecode(byte[] samples, int length, long first) =>
        Volatile.Read(ref decoder)?.Offer(samples, length, first);

    private void StartPlayback(RfFileMonitorSession active)
    {
        ReplaceDecoder();
        int generation = ++playGeneration;
        _ = CompletePlaybackAsync(active, generation, active.PlayAsync(null, OfferDecode, lifetime.Token));
    }

    private async Task CompletePlaybackAsync(RfFileMonitorSession active, int generation, Task playback)
    {
        await playback;
        if (closed || generation != playGeneration || active != session ||
            active.Snapshot.IsPlaying || Interlocked.Exchange(ref decoder, null) is not { } last) return;
        // Retain the speaker until drainage ends so replay or seek can silence its tail.
        var stopped = last.StopAsync(drain: active.Snapshot.Error == null && active.Snapshot.Position == file?.Samples);
        retiring = retiring.IsCompletedSuccessfully ? stopped : Task.WhenAll(retiring, stopped);
        await stopped;
        if (!closed && generation == playGeneration && active == session && decoder == null)
        {
            decodedSpeaker = null;
            decodedAudio = null;
            DrawDecodedFrame(last);
            if (CanInspect && decodedFrame?.SourceTag is RfPreviewDecoder.FieldPair pair)
            {
                held = new(pair, 0);
                UpdateCommands();
            }
            AudioState.Text = "Waiting for audio";
            AudioLeft.Value = AudioRight.Value = 0;
        }
    }

    private void PaintDecoded()
    {
        if (decoder is not { } active) return;
        UpdateDecodedSpeaker();
        active.FullRaster = Raster.SelectedIndex == 1;
        active.ScopeFeed.DeinterlaceMode = (PreviewDeinterlaceMode)Math.Max(0, Filter.SelectedIndex);
        if (Instrument.SelectedIndex < 2) return;
        DrawDecodedFrame(active);
        if (decodedAudio is { } audio)
        {
            var reading = audio.ReadForDisplay();
            AudioState.Text = reading.Locked ? reading.Track : "Waiting for audio";
            if (reading.Levels is { } levels)
                audioMeter.UpdateInput(levels.LeftPeak, levels.RightPeak, levels.LeftClips, levels.RightClips);
            else audioMeter.Reset();
            audioMeter.StepFrame();
            AudioLeft.Value = audioMeter.LeftNormalized;
            AudioRight.Value = audioMeter.RightNormalized;
        }
    }

    private void DrawDecodedFrame(RfPreviewDecoder active)
    {
        var fresh = active.ScopeFeed.TryTakeLatest(ref decodedFrame);
        if (fresh) decodedPictures++;
        string flags = active.Locks is { } locks
            ? string.Join(" · ", new[] { Flag("H", locks.HorizontalLocked), Flag("V", locks.VerticalLocked),
                Flag("C", locks.ColorLocked) }.Where(s => s != null)) : "";
        string status = active.Error ?? decodedFrame?.FilterError ?? $"Frame {decodedPictures}  {flags}";
        if (DecoderStatus.Text != status) DecoderStatus.Text = status;
        static string? Flag(string label, bool? value) => value.HasValue ? $"{label} {(value.Value ? "✓" : "–")}" : null;
        if (decodedFrame is not { } frame) return;
        if (fresh)
        {
            MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
            DrawSignalLine();
            FitDecodedPicture();
        }
    }

    private void DrawSignalLine()
    {
        if (decodedFrame?.SourceTag is not RfPreviewDecoder.FieldPair pair) return;
        int component = Math.Clamp(SignalPlane.SelectedIndex, 0, 2);
        var row = RfSignalLine.CenterRow(held is { Mode: 2 or 3 } inspection ? inspection.Field : pair.Second, pair.FullRaster);
        int width = row.Length / 3;
        var trace = new PointCollection();
        for (int x = 0; x < width; x++)
        {
            var value = RfSignalLine.Level(row[x * 3 + component], component);
            trace.Add(new Point(x * 255d / Math.Max(1, width - 1), RfSignalLine.PlotY(value, component)));
        }
        DecodedTrace.Points = trace;
    }

    private void FitDecodedPicture()
    {
        if (decodedFrame is not { SourceTag: RfPreviewDecoder.FieldPair pair } frame) return;
        var size = PreviewGeometry.FitSurface(PictureCanvas.ActualWidth, PictureCanvas.ActualHeight, frame.DisplayAspectRatio, 0);
        PictureBounds.Width = size.Width;
        PictureBounds.Height = size.Height;
        ActiveBounds.Visibility = Safe.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (Safe.IsChecked != true) return;
        var (left, top, right, bottom) = PreviewGeometry.MeasureGuides(size.Width, size.Height, pair.Geometry).ActiveInsets;
        ActiveBounds.Margin = new(left, top, right, bottom);
        var w = Math.Max(0, size.Width - left - right);
        var h = Math.Max(0, size.Height - top - bottom);
        ActionGuide.Margin = new(.05 * w, .05 * h, .05 * w, .05 * h);
        TitleGuide.Margin = new(.1 * w, .1 * h, .1 * w, .1 * h);
    }
}
