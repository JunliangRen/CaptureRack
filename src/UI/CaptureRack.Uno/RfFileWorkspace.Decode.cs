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
    private RfDecoderMode? selectedMode;
    private bool bindingDecoders;
    private RfPreviewDecoder? decoder;
    private Task retiring = Task.CompletedTask;
    private int playGeneration;
    private long decodedPictures;
    private PreviewFrame? decodedFrame;
    private RfPreviewAudio? decodedAudio;
    private SpeakerMonitor? decodedSpeaker;

    private void ClearAudioMeter()
    {
        InstrumentDeck.ResetRfAudio(AudioMeter);
        InstrumentDeck.SpectrumBody.Clear();
        ShowDecodedSpeakerStatus();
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
        if (fullscreen || externalPreview != null) UpdateFullscreenControls();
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
        card.ShowScale(new VideoScopeAxis(ScopeMode, ScopeIre, videoScopes?.LumaScaleBits), videoScopes?.InputBits,
            StudioLabels.Get, StudioLabels.Culture);
        card.ShowRange(videoScopes, false, StudioLabels.Get, StudioLabels.Culture);
        card.SelectScale(ScopeMode, ScopeIre, StudioLabels.Get);
    }

    private void PaintVideoScopes(VideoScopes scopes)
    {
        if (!instrumentLayout.ShowsLuma || scopes.WaveformMode != ScopeMode || scopes.IreScale != ScopeIre) return;
        if (ReferenceEquals(scopes, videoScopes)) return;
        bool updateAxis = videoScopes?.LumaScaleBits != scopes.LumaScaleBits || videoScopes.InputBits != scopes.InputBits;
        videoScopes = scopes;
        InstrumentDeck.PaintVideo(scopes);
        if (updateAxis) RefreshVideoScopeAxis();
        else InstrumentDeck.LumaCard.ShowRange(scopes, false, StudioLabels.Get, StudioLabels.Culture);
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
            bool iq = receiverMode ? !domesdayMode : file?.IsIq == true;
            var catalog = DecoderToolbar.Catalog(rate);
            bool canDecode = !iq && catalog.HasModes;
            bool hifi = !iq && catalog.AudioOnly;
            DecoderToolbar.Update(canDecode, true, hifi, rate, selectHifiFile ? file : null);
            selectedMode = DecoderToolbar.SelectedMode(rate);
            bool video = selectedMode != null && DecoderToolbar.PreviewType.HasPicture();
            MonitorOptions.ApplyCapabilities(WorkspaceCapabilities.Rf.WithDecodedTracks(video, selectedMode is { Options.AudioTrack: not PreviewAudioTrack.None }), video, false, true);
            foreach (int index in new[] { 2, 3, 4 }) ((ComboBoxItem)SignalPlane.Items[index]).IsEnabled = video;
            if (!video && SignalPlane.SelectedIndex is >= 2 and <= 4) SignalPlane.SelectedIndex = 0;
            bool tape = video && selectedMode!.Options.SourceFormat is not (PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc);
            SwitchPlane.IsEnabled = tape;
            if (!tape && ScopeSignal == RfScopeSignal.HeadSwitch) SignalPlane.SelectedIndex = 0;
            if (selectHifiFile && hifi && selectedMode != null) SelectLayout(WorkspaceLayoutMode.Focus);
            UpdateInstrument();
            UpdateAudioVisibility();
        }
        finally { bindingDecoders = false; }
    }

    private void UpdateAudioVisibility() =>
        CapturePage.ShowMeter(RfPresentation, ActualWidth, HasDecodedAudio, fullscreen);

    private void DecoderChanged(bool trackChanged)
    {
        if (bindingDecoders || closed) return;
        var previous = selectedMode;
        BindDecoders();
        if (selectedMode == previous) return;
        if (trackChanged && selectedMode != null && DisplayedLayout != WorkspaceLayoutMode.Split)
            SelectLayout(WorkspaceLayoutMode.Focus);
        ReloadDecoder();
    }

    private void ReloadDecoder()
    {
        if (receiver != null || session?.Snapshot.IsPlaying == true) ReplaceDecoder(switching: true);
        else
        {
            RetireDecoder();
            _ = InspectAsync();
        }
    }

    private void ReplaceDecoder(bool switching = false)
    {
        bool keepPicture = pictureContinuity.BeginDecoder(switching, DecoderToolbar.PreviewType,
            selectedMode != null && decodedFrame != null, Environment.TickCount64);
        RetireDecoder(clearPicture: !keepPicture);
        decodedPictures = 0;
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
        if (decodedSpeaker is { } speaker)
        {
            speaker.DeviceId = settings.DeviceId;
            speaker.Volume = settings.AudioMonitorVolume;
            speaker.Enabled = settings.AudioMonitorEnabled;
        }
        ShowDecodedSpeakerStatus();
    }

    private void ShowDecodedSpeakerStatus() =>
        AudioMeter.ShowSpeakerStatus(settings.AudioMonitorEnabled, settings.AudioMonitorVolume,
            decodedSpeaker?.State ?? SpeakerPlaybackState.Off);

    private void RetireDecoder(bool clearPicture = true)
    {
        inspections.Cancel();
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

    private void StartPlayback(RfFileMonitorSession active, long? position = null)
    {
        ReplaceDecoder(switching: position.HasValue);
        int generation = ++playGeneration;
        _ = CompletePlaybackAsync(active, generation, active.PlayAsync(position, OfferDecode, lifetime.Token));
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
            DrawDecodedFrame(last, playing: false);
            if (CanInspect && decodedFrame?.SourceTag is RfPreviewDecoder.FieldPair pair)
            {
                held = new(pair, pair.FieldMode);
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
        DrawDecodedFrame(active, playing: true);
        if (feed.RenderScopes && decodedFrame != null && !pictureContinuity.AwaitingReplacement) feed.VisitScopes(PaintVideoScopes);
        if (decodedAudio is { } audio)
            InstrumentDeck.PaintRfAudio(audio, AudioMeter, ShowPcm, StudioLabels.Get("RfWaitingAudio"),
                System.Globalization.CultureInfo.CurrentCulture, StudioLabels.Culture);
    }

    private void DrawDecodedFrame(RfPreviewDecoder active, bool playing)
    {
        var previous = decodedFrame?.SourceTag;
        // A pending BWDIF second field can only be presented by the feed that produced it.
        var incoming = pictureContinuity.AwaitingReplacement ? null : decodedFrame;
        var fresh = active.ScopeFeed.TryTakeLatest(ref incoming);
        if (fresh)
        {
            decodedFrame = incoming;
            pictureContinuity.Presented(Environment.TickCount64);
            decodedPictures++;
            if (IdlePreview.Visibility == Visibility.Visible) IdlePreview.SetStatus(false, false);
        }
        string flags = active.Locks is { } locks
            ? string.Join(" · ", new[] { Flag("H", locks.HorizontalLocked), Flag("V", locks.VerticalLocked),
                Flag("C", locks.ColorLocked) }.Where(s => s != null)) : "";
        string status = active.Error ?? incoming?.FilterError ?? $"{StudioLabels.Get("RfFieldFrame")} {decodedPictures}  {flags}";
        if (DecoderStatus.Text != status) DecoderStatus.Text = status;
        static string? Flag(string label, bool? value) => value.HasValue ? $"{label} {(value.Value ? "✓" : "–")}" : null;
        if (decodedFrame is not { } frame) return;
        if (!fresh && pictureContinuity.ShouldClear(playing, Environment.TickCount64))
        {
            ClearInspection(status);
            return;
        }
        if (fresh)
        {
            MonitorOptions.Scan.Observe(frame.IsInterlaced);
            PictureHud.Visibility = Visibility.Visible;
            PictureHud.Show(frame.NoInput, frame.SignalWidth, frame.SignalHeight, frame.SignalFormat ?? "—", frame.SignalScanMode,
                decodedPictures, StudioLabels.Get, StudioLabels.Culture, frame.FilterError);
            if (instrumentLayout.ShowsPreview || externalPreview != null) MonitorWorkspace.PaintPixels(DecodedPicture, frame.Pixels, frame.Width, frame.Height);
            displayFirstField = frame.IsInterlaced && display.Deinterlace == PreviewDeinterlaceMode.BobWeave2x &&
                !ReferenceEquals(previous, frame.SourceTag);
            DrawSignalLine();
            FitDecodedPicture();
        }
    }

    private bool displayFirstField;
    private readonly RfPictureContinuity pictureContinuity = new();

    private void DrawSignalLine()
    {
        if (!instrumentLayout.ShowsRfOscilloscope || ScopeSignal is RfScopeSignal.Input or RfScopeSignal.Spectrum ||
            decodedFrame?.SourceTag is not RfPreviewDecoder.FieldPair pair) return;
        var field = pair.SelectField(pair.FieldMode, held == null && displayFirstField);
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
        bool ntsc = selectedMode?.Options.Standard == PreviewVideoStandard.Ntsc;
        bool crop = ntsc && settings.ShowNtsc480Guide;
        var guides = PictureLayers.ApplyGuides(size.Width, size.Height, pair.Geometry, true, settings.ShowSafeArea, crop);
        externalPreview?.SetPreviewImage(DecodedPicture.Source, true);
        externalPreview?.UpdateGeometry(aspect, settings.ShowSafeArea, crop, pair.Geometry);
        MonitorOptions.SetNtscGuideAvailable(ntsc && guides.CropLines.HasValue);
        MonitorOptions.SetCropLines(ntsc ? guides.CropLines : null);
    }
}
