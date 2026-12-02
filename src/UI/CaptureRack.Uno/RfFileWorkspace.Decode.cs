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
    private ComboBox Family => Selectors.PreviewTypeBoxPart;
    private ComboBox Standard => Family.SelectedItem as string == "VHS" ? Selectors.VhsStandardPart : Selectors.VideoStandardPart;
    private ComboBox Profile => (Family.SelectedItem as string) switch
    {
        "Betamax" => Selectors.BetaProfilePart,
        "LaserDisc" => Selectors.LdTrackPart,
        _ => Selectors.VhsProfilePart
    };

    private void InitializeSelectors()
    {
        // Uno binds the negotiated package catalog, which also includes audio-only files.
        foreach (var box in new[] { Family, Selectors.VideoStandardPart, Selectors.VhsStandardPart,
            Selectors.VhsProfilePart, Selectors.BetaProfilePart, Selectors.LdTrackPart })
        {
            box.Items.Clear();
            box.SelectionChanged += Decoder_Changed;
        }
    }

    private RfDecoderMode? selectedMode;
    private bool bindingDecoders;
    private RfPreviewDecoder? decoder;
    private Task retiring = Task.CompletedTask;
    private int playGeneration;
    private long decodedPictures;
    private PreviewFrame? decodedFrame;
    private RfPreviewAudio? decodedAudio;
    private SpeakerMonitor? decodedSpeaker;
    private long meterGeneration = -1;

    private void ClearAudioMeter()
    {
        meterGeneration = -1;
        AudioMeter.Reset();
        AudioMeter.SetPreviewTrackStatus(StudioLabels.Get("RfWaitingAudio"), waiting: true);
    }

    internal Func<UnoSpeakerPreferences>? SpeakerSettings { get; set; }

    private void BindDecoders(bool selectHifiFile = false)
    {
        bindingDecoders = true;
        try
        {
            int rate = receiverMode ? receiver?.SampleRate ?? 0 : file?.Rate ?? 0;
            var modes = RfDecoderMode.Available(rate, receiverMode ? !domesdayMode : file?.IsIq == true).ToArray();
            var preferred = selectHifiFile && file is { IsHifiRecording: true } source
                ? modes.FirstOrDefault(m => m.Options.AudioTrack == PreviewAudioTrack.VhsHiFi &&
                    m.Standard == (source.CenterFrequency == 1_600_000 ? "PAL" : "NTSC")) : null;
            Select(Family, modes.Select(mode => mode.Family).Distinct().Prepend("RF only"), preferred?.Family);
            var family = modes.Where(mode => mode.Family == Family.SelectedItem as string).ToArray();
            Select(Standard, new[] { "NTSC", "PAL", "SECAM", "MESECAM" }.Where(s => family.Any(mode => mode.Standard == s)), preferred?.Standard);
            var profiles = family.Where(mode => mode.Standard == Standard.SelectedItem as string).ToArray();
            static string ProfileName(RfDecoderMode mode) => mode.Options.SourceFormat == PreviewSourceFormat.Betamax
                ? mode.Options.BetamaxProfile.ToString() : mode.Profile;
            Select(Profile, profiles.Select(ProfileName).Distinct(), preferred?.Profile);
            var variants = profiles.Where(mode => ProfileName(mode) == Profile.SelectedItem as string).ToArray();
            bool hasBetaAudio = variants.Any(mode => mode.Options.AudioTrack == PreviewAudioTrack.BetamaxHiFi);
            var choice = variants.FirstOrDefault(mode => mode.Options.AudioTrack == PreviewAudioTrack.BetamaxHiFi)
                ?? variants.FirstOrDefault();
            selectedMode = choice == null ? null : choice with
            {
                Options = RfDecoderOptions.Configure(choice.Options, Threads.Value, Ac3Delay.Value,
                    RestoreCvbs.IsChecked == true, BetaAudio.IsChecked == true)
            };
            BetaAudio.Visibility = hasBetaAudio ? Visibility.Visible : Visibility.Collapsed;
            RestoreCvbs.Visibility = selectedMode?.Options.SourceFormat == PreviewSourceFormat.Cvbs ? Visibility.Visible : Visibility.Collapsed;
            Ac3Delay.Visibility = selectedMode?.Options.AudioTrack == PreviewAudioTrack.LaserDiscAc3Rf ? Visibility.Visible : Visibility.Collapsed;
            OptionsButton.IsEnabled = selectedMode != null;
            Family.IsEnabled = modes.Length > 0;
            foreach (var box in new[] { Selectors.VideoStandardPart, Selectors.VhsStandardPart,
                Selectors.VhsProfilePart, Selectors.BetaProfilePart, Selectors.LdTrackPart })
                if (box != Standard && box != Profile) box.Visibility = Visibility.Collapsed;
            Standard.Visibility = family.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Profile.Visibility = Profile.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            bool video = selectedMode != null && selectedMode.Options.AudioTrack != PreviewAudioTrack.VhsHiFi;
            DecoderMenu.FieldViewPanelPart.Visibility = DecoderMenu.RegionPanelPart.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            Aspect.Visibility = Raster.Visibility = Safe.Visibility = Filter.Visibility = SignalPlane.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            bool tape = video && selectedMode!.Options.SourceFormat is not (PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc);
            SwitchPlane.Visibility = tape ? Visibility.Visible : Visibility.Collapsed;
            if (!tape && SignalPlane.SelectedIndex == 3) SignalPlane.SelectedIndex = 0;
            DecodedItem.IsEnabled = selectedMode != null;
            DecodedItem.Visibility = selectedMode != null ? Visibility.Visible : Visibility.Collapsed;
            if (preferred != null) Instrument.SelectedIndex = 2;
            SplitItem.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            InspectionButtons.Visibility = video && !receiverMode ? Visibility.Visible : Visibility.Collapsed;
            if (!video && Instrument.SelectedIndex == 3) Instrument.SelectedIndex = selectedMode == null ? 0 : 2;
            if (selectedMode == null && Instrument.SelectedIndex == 2) Instrument.SelectedIndex = 0;
            UpdateOptionsIndicator();
            UpdateAudioVisibility();
        }
        finally { bindingDecoders = false; }

        static void Select(ComboBox box, IEnumerable<string> choices, string? preferred = null)
        {
            var items = choices.ToArray();
            var previous = box.SelectedItem as string;
            if (box.ItemsSource is not string[] current || !current.SequenceEqual(items)) box.ItemsSource = items;
            else if (preferred == null) return;
            box.SelectedIndex = items.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(items, preferred ?? previous));
        }
    }

    private void UpdateOptionsIndicator() =>
        OptionsButton.HasOverrides = selectedMode != null &&
            (Raster.Visibility == Visibility.Visible && (Raster.SelectedIndex > 0 || SelectedFieldMode > 0) ||
             RestoreCvbs.Visibility == Visibility.Visible && RestoreCvbs.IsChecked == true ||
             BetaAudio.Visibility == Visibility.Visible && BetaAudio.IsChecked != true ||
             Ac3Delay.Visibility == Visibility.Visible && RfDecoderOptions.Ac3DelayMilliseconds(Ac3Delay.Value) != 128 ||
             RfDecoderOptions.ThreadCount(Threads.Value) != Math.Min(4, Environment.ProcessorCount));

    private void UpdateAudioVisibility() =>
        DecodedAudio.Visibility = Instrument.SelectedIndex >= 2 && selectedMode is { Options.AudioTrack: not PreviewAudioTrack.None }
            ? Visibility.Visible : Visibility.Collapsed;

    private void Decoder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (bindingDecoders || DecodedPanel == null || closed) return;
        BindDecoders();
        if (selectedMode != null && Instrument.SelectedIndex != 3) Instrument.SelectedIndex = 2;
        ReloadDecoder();
    }

    private void DecodeSettingChanged()
    {
        if (bindingDecoders || selectedMode == null || closed) return;
        var previous = selectedMode.Options;
        BindDecoders();
        if (selectedMode?.Options != previous) ReloadDecoder();
    }

    private void ReloadDecoder()
    {
        if (receiver != null || session?.Snapshot.IsPlaying == true) ReplaceDecoder();
        else
        {
            var fieldMode = held?.Mode ?? SelectedFieldMode;
            RetireDecoder();
            _ = InspectAsync(fieldMode: fieldMode);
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
            MeasureSwitch = !receiverMode || SignalPlane.SelectedIndex == 3,
            FieldMode = SelectedFieldMode,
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
        ClearAudioMeter();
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
            ClearAudioMeter();
        }
    }

    private void PaintDecoded()
    {
        if (decoder is not { } active) return;
        UpdateDecodedSpeaker();
        active.FieldMode = SelectedFieldMode;
        active.FullRaster = Raster.SelectedIndex == 1;
        active.ScopeFeed.DeinterlaceMode = (PreviewDeinterlaceMode)Math.Max(0, Filter.SelectedIndex);
        if (Instrument.SelectedIndex < 2) return;
        DrawDecodedFrame(active);
        if (decodedAudio is { } audio)
        {
            var reading = audio.ReadForDisplay();
            if (reading.Generation != meterGeneration)
            {
                AudioMeter.Reset();
                meterGeneration = reading.Generation;
            }
            AudioMeter.SetPreviewTrackStatus(reading.MeterStatus(StudioLabels.Get("RfWaitingAudio")), waiting: !reading.Locked);
            if (reading.Locked && reading.Levels is { } levels)
                AudioMeter.UpdateLevels(levels, System.Globalization.CultureInfo.CurrentCulture);
            AudioMeter.StepBallistics();
        }
    }

    private void DrawDecodedFrame(RfPreviewDecoder active)
    {
        var previous = decodedFrame?.SourceTag;
        var fresh = active.ScopeFeed.TryTakeLatest(ref decodedFrame);
        if (fresh) decodedPictures++;
        string flags = active.Locks is { } locks
            ? string.Join(" · ", new[] { Flag("H", locks.HorizontalLocked), Flag("V", locks.VerticalLocked),
                Flag("C", locks.ColorLocked) }.Where(s => s != null)) : "";
        string status = active.Error ?? decodedFrame?.FilterError ?? $"Frame {decodedPictures}  {flags}";
        if (DecoderStatus.Text != status) DecoderStatus.Text = status;
        static string? Flag(string label, bool? value) => value.HasValue ? $"{label} {(value.Value ? "✓" : "–")}" : null;
        if (decodedFrame is not { } frame) return;
        if (!fresh && SignalPlane.SelectedIndex == 3 && Environment.TickCount64 - lastDecodedAt > 1000)
        {
            if (DecodedTrace.Points.Count != 0) DecodedTrace.Points.Clear();
            if (ScopeReading.Text != "No trigger") ScopeReading.Text = "No trigger";
        }
        if (fresh)
        {
            MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
            lastDecodedAt = Environment.TickCount64;
            displayFirstField = Filter.SelectedIndex == (int)PreviewDeinterlaceMode.BobWeave2x && !ReferenceEquals(previous, frame.SourceTag);
            DrawSignalLine();
            FitDecodedPicture();
        }
    }

    private bool displayFirstField;
    private long lastDecodedAt;
    private (int Top, int Bottom)? displayedCropLines;

    private void DrawSignalLine()
    {
        if (decodedFrame?.SourceTag is not RfPreviewDecoder.FieldPair pair) return;
        var trace = new PointCollection();
        void PointAt(double x, double y) => trace.Add(new Point(x, y));
        if (SignalPlane.SelectedIndex == 3)
        {
            ScopeReading.Text = RfSignalLine.PlotSwitch(pair.SwitchTrace, PointAt) ? "Triggered" : "No trigger";
        }
        else
        {
            int component = Math.Clamp(SignalPlane.SelectedIndex, 0, 2);
            var field = held is { Mode: 2 or 3 } inspection ? inspection.Field :
                held == null && displayFirstField ? pair.First : pair.Second;
            var range = RfSignalLine.Plot(RfSignalLine.CenterRow(field, pair.FullRaster), component, PointAt);
            ScopeReading.Text = RfSignalLine.RangeText(range, component);
        }
        DecodedTrace.Points = trace;
    }

    private void FitDecodedPicture()
    {
        if (decodedFrame is not { SourceTag: RfPreviewDecoder.FieldPair pair } frame) return;
        var aspect = PreviewGeometry.DisplayAspectRatio((PreviewAspectMode)Math.Max(0, Aspect.SelectedIndex),
            frame.SignalWidth, frame.SignalHeight, frame.DisplayAspectRatio);
        var size = PreviewGeometry.FitSurface(PictureCanvas.ActualWidth, PictureCanvas.ActualHeight, aspect, 0);
        PictureBounds.Width = size.Width;
        PictureBounds.Height = size.Height;
        var guides = PreviewGeometry.MeasureGuides(size.Width, size.Height, pair.Geometry);
        ActiveBounds.Visibility = Safe.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var (left, top, right, bottom) = guides.ActiveInsets;
        ActiveBounds.Margin = new(left, top, right, bottom);
        bool ntsc = selectedMode?.Options.Standard == PreviewVideoStandard.Ntsc;
        Crop480.Visibility = ntsc && guides.CropLines.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (ntsc && guides.CropLines is { } lines && displayedCropLines != lines)
        {
            displayedCropLines = lines;
            Crop480.Content = $"NTSC 480 (top {lines.Top} / bottom {lines.Bottom})";
        }
        CropBands.Visibility = ntsc && Crop480.IsChecked == true && guides.CanDrawCrop ? Visibility.Visible : Visibility.Collapsed;
        if (CropBands.Visibility == Visibility.Visible)
        {
            CropTop.Height = guides.CropHeights.Top;
            CropBottom.Height = guides.CropHeights.Bottom;
        }
    }
}
