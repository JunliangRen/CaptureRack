using CaptureRack.Monitoring.Session;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VHSDecode.Preview;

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
        InstrumentDeck.SpectrumBody.Clear();
        AudioMeter.Reset();
        AudioMeter.SetPreviewTrackStatus(StudioLabels.Get("RfWaitingAudio"), waiting: true);
    }

    internal global::CaptureRack.App.Controls.PreviewMonitorOptionsBar Options => MonitorOptions;
    private UnoSpeakerPreferences settings = new();
    private StudioPreviewDisplay display = StudioPreviewDisplay.From(new UnoSpeakerPreferences());

    internal void ApplyPreferences(UnoSpeakerPreferences preferences)
    {
        var previous = display;
        display = StudioPreviewDisplay.From(preferences);
        bool scopeChanged = settings.ScopeWaveformMode != preferences.ScopeWaveformMode || settings.ScopeLumaScale != preferences.ScopeLumaScale;
        settings = preferences;
        if (scopeChanged) ClearVideoScopes();
        UpdateDecodedSpeaker();
        if (fullscreen) UpdateFullscreenControls();
        if (previous.Deinterlace != display.Deinterlace || scopeChanged) RepaintHeld();
        FitDecodedPicture();
    }

    private VideoScopes? videoScopes;
    private VideoScopeWaveformMode ScopeMode => settings.ScopeWaveformMode == "RgbParade" ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma;
    private bool ScopeIre => settings.ScopeLumaScale == "Ire";
    internal event Action<string>? ScopeOptionSelected;

    private void ChangeScopeOption(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) ScopeOptionSelected?.Invoke(tag);
    }

    private void RefreshVideoScopeAxis()
    {
        var card = InstrumentDeck.LumaCard;
        card.RenderAxis(new VideoScopeAxis(ScopeMode, ScopeIre, videoScopes?.LumaScaleBits), StudioLabels.Culture);
        bool parade = ScopeMode == VideoScopeWaveformMode.RgbParade;
        card.LumaHeading.Text = StudioLabels.Get(parade ? "RgbParadeHeading" : "LumaHeading");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card.WaveformPlot, card.LumaHeading.Text);
        card.LumaScaleDescription.Text = videoScopes == null ? "—" : $"{videoScopes.InputBits}-bit";
        Studio.StudioNavigation.ApplySegmentState(this, card.ScopeLumaBtn, !parade);
        Studio.StudioNavigation.ApplySegmentState(this, card.ScopeParadeBtn, parade);
        Studio.StudioNavigation.ApplySegmentState(this, card.ScopeScaleIreBtn, ScopeIre);
        Studio.StudioNavigation.ApplySegmentState(this, card.ScopeScaleCodeBtn, !ScopeIre);
    }

    private void PaintVideoScopes(VideoScopes scopes)
    {
        if (!instrumentLayout.ShowsLuma || scopes.WaveformMode != ScopeMode || scopes.IreScale != ScopeIre) return;
        if (ReferenceEquals(scopes, videoScopes)) return;
        bool updateAxis = videoScopes?.LumaScaleBits != scopes.LumaScaleBits || videoScopes.InputBits != scopes.InputBits;
        videoScopes = scopes;
        InstrumentDeck.PaintVideo(scopes);
        if (updateAxis) RefreshVideoScopeAxis();
    }

    private void ClearVideoScopes()
    {
        videoScopes = null;
        InstrumentDeck.LumaCard.WaveformPlot.Source = null;
        InstrumentDeck.VectorBody.VectorPlot.Source = null;
        RefreshVideoScopeAxis();
    }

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
            Select(Family, modes.Select(mode => mode.Family).Distinct().Prepend(StudioLabels.Get("RfOnly")), preferred?.Family);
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
            MonitorOptions.ApplyCapabilities(WorkspaceCapabilities.Rf.WithDecodedTracks(video, selectedMode is { Options.AudioTrack: not PreviewAudioTrack.None }), video, false, true);
            Raster.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            foreach (int index in new[] { 2, 3, 4 }) ((ComboBoxItem)SignalPlane.Items[index]).IsEnabled = video;
            if (!video && SignalPlane.SelectedIndex is >= 2 and <= 4) SignalPlane.SelectedIndex = 0;
            bool tape = video && selectedMode!.Options.SourceFormat is not (PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc);
            SwitchPlane.IsEnabled = tape;
            if (!tape && ScopeSignal == RfScopeSignal.HeadSwitch) SignalPlane.SelectedIndex = 0;
            if (preferred != null) SelectLayout(WorkspaceLayoutMode.Focus);
            UpdateInstrument();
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
        DecodedAudio.Visibility = !fullscreen && (selectedLayout is WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split) && selectedMode is { Options.AudioTrack: not PreviewAudioTrack.None }
            ? Visibility.Visible : Visibility.Collapsed;

    private void Decoder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (bindingDecoders || MonitorViewport == null || closed) return;
        BindDecoders();
        if (selectedMode != null && DisplayedLayout != WorkspaceLayoutMode.Split) SelectLayout(WorkspaceLayoutMode.Focus);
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
            MeasureSwitch = !receiverMode || ScopeSignal == RfScopeSignal.HeadSwitch,
            FieldMode = SelectedFieldMode,
            FullRaster = Raster.SelectedIndex == 1
        };
        next.ScopeFeed.DeinterlaceMode = display.Deinterlace;
        Volatile.Write(ref decoder, next);
    }

    private void UpdateDecodedSpeaker()
    {
        if (decodedSpeaker is not { } speaker) return;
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
        active.ScopeFeed.DeinterlaceMode = display.Deinterlace;
        var feed = active.ScopeFeed;
        feed.RenderScopes = instrumentLayout.ShowsLuma;
        if (feed.RenderScopes)
        {
            feed.ScopeWaveformMode = ScopeMode;
            feed.ScopeIreScale = ScopeIre;
            var plot = InstrumentDeck.LumaCard.WaveformPlot;
            var vector = InstrumentDeck.VectorBody.VectorPlot;
            feed.SetScopeDisplaySize(plot.ActualWidth, plot.ActualHeight,
                Math.Min(vector.ActualWidth, vector.ActualHeight), XamlRoot?.RasterizationScale ?? 1);
        }
        DrawDecodedFrame(active);
        if (feed.RenderScopes) feed.VisitScopes(PaintVideoScopes);
        if (decodedAudio is { } audio)
        {
            var reading = audio.ReadForDisplay(ShowPcm);
            if (reading.Generation != meterGeneration)
            {
                AudioMeter.Reset();
                InstrumentDeck.SpectrumBody.Clear();
                meterGeneration = reading.Generation;
            }
            AudioMeter.SetPreviewTrackStatus(reading.MeterStatus(StudioLabels.Get("RfWaitingAudio")), waiting: !reading.Locked);
            if (reading.Locked && reading.Levels is { } levels)
                AudioMeter.UpdateLevels(levels, System.Globalization.CultureInfo.CurrentCulture);
            if (ShowPcm && reading is { Locked: true, Levels: { Spectrum: { } bins } pcm })
            {
                if (InstrumentDeck.SpectrumBody.SpectrumLevelAxis.Children.Count == 0)
                    InstrumentDeck.SpectrumBody.SetScale(pcm.SampleRate, pcm.SpectrumFloorDbfs, StudioLabels.Culture);
                InstrumentDeck.SpectrumBody.Paint(bins, pcm.SpectrumFloorDbfs);
            }
            AudioMeter.StepBallistics();
        }
    }

    private void DrawDecodedFrame(RfPreviewDecoder active)
    {
        var previous = decodedFrame?.SourceTag;
        var fresh = active.ScopeFeed.TryTakeLatest(ref decodedFrame);
        if (fresh)
        {
            decodedPictures++;
            IdlePreview.Visibility = Visibility.Collapsed;
        }
        string flags = active.Locks is { } locks
            ? string.Join(" · ", new[] { Flag("H", locks.HorizontalLocked), Flag("V", locks.VerticalLocked),
                Flag("C", locks.ColorLocked) }.Where(s => s != null)) : "";
        string status = active.Error ?? decodedFrame?.FilterError ?? $"{StudioLabels.Get("RfFieldFrame")} {decodedPictures}  {flags}";
        if (DecoderStatus.Text != status) DecoderStatus.Text = status;
        static string? Flag(string label, bool? value) => value.HasValue ? $"{label} {(value.Value ? "✓" : "–")}" : null;
        if (decodedFrame is not { } frame) return;
        if (!fresh && ScopeSignal == RfScopeSignal.HeadSwitch && Environment.TickCount64 - lastDecodedAt > 1000)
        {
            if (DecodedTrace.Points.Count != 0) DecodedTrace.Points.Clear();
            string noEdge = StudioLabels.Get("RfHeadSwitchNone");
            if (ScopeReading.Text != noEdge) ScopeReading.Text = noEdge;
        }
        if (fresh)
        {
            PictureHud.Visibility = Visibility.Visible;
            PictureHud.Show(frame.NoInput, frame.SignalWidth, frame.SignalHeight, frame.SignalFormat ?? "—", frame.SignalScanMode,
                decodedPictures, StudioLabels.Get, StudioLabels.Culture, frame.FilterError);
            if (instrumentLayout.ShowsPreview) MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
            lastDecodedAt = Environment.TickCount64;
            displayFirstField = display.Deinterlace == PreviewDeinterlaceMode.BobWeave2x && !ReferenceEquals(previous, frame.SourceTag);
            DrawSignalLine();
            FitDecodedPicture();
        }
    }

    private bool displayFirstField;
    private long lastDecodedAt;

    private void DrawSignalLine()
    {
        if (!instrumentLayout.ShowsRfOscilloscope || ScopeSignal is RfScopeSignal.Input or RfScopeSignal.Spectrum ||
            decodedFrame?.SourceTag is not RfPreviewDecoder.FieldPair pair) return;
        var field = held is { Mode: 2 or 3 } inspection ? inspection.Field :
            held == null && displayFirstField ? pair.First : pair.Second;
        DecodedScope.DrawDecoded(ScopeSignal, field, pair.FullRaster, pair.SwitchTrace, StudioLabels.Get);
    }

    private void FitDecodedPicture()
    {
        if (decodedFrame is not { SourceTag: RfPreviewDecoder.FieldPair pair } frame) return;
        var aspect = PreviewGeometry.DisplayAspectRatio(display.Aspect,
            frame.SignalWidth, frame.SignalHeight, frame.DisplayAspectRatio);
        var size = PreviewGeometry.FitSurface(PictureCanvas.ActualWidth, PictureCanvas.ActualHeight, aspect, fullscreen ? 0 : 14);
        PictureBounds.Width = size.Width;
        PictureBounds.Height = size.Height;
        var guides = PreviewGeometry.MeasureGuides(size.Width, size.Height, pair.Geometry);
        ActiveBounds.Visibility = settings.ShowSafeArea ? Visibility.Visible : Visibility.Collapsed;
        var (left, top, right, bottom) = guides.ActiveInsets;
        ActiveBounds.Margin = new(left, top, right, bottom);
        bool ntsc = selectedMode?.Options.Standard == PreviewVideoStandard.Ntsc;
        MonitorOptions.SetNtscGuideAvailable(ntsc && guides.CropLines.HasValue);
        MonitorOptions.SetCropLines(ntsc ? guides.CropLines : null);
        CropBands.Visibility = ntsc && settings.ShowNtsc480Guide && guides.CanDrawCrop ? Visibility.Visible : Visibility.Collapsed;
        if (CropBands.Visibility == Visibility.Visible)
        {
            CropTop.Height = guides.CropHeights.Top;
            CropBottom.Height = guides.CropHeights.Bottom;
        }
    }
}
