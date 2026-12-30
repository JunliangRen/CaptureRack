using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using VHSDecode.Preview;
using System.Text.Json;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;

public static partial class StartupHook
{
    private static Task CheckRfFooterAsync(FrameworkElement workspace, string title)
    {
        var footer = (TextBlock)Part(Part(workspace, "StatusFooter"), "StatusTitleText");
        return Until(() => footer.Text == title, $"RF footer: {title}");
    }

    private static async Task ExerciseDecodedFileAsync(FrameworkElement page)
    {
        bool checkPanels = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RF_DECODE") == "1";
        if (checkPanels)
        {
            await ChooseSourceAsync(page, "TestSignal");
            await StudioWindowContract.CheckSplitPanelAsync(page, Press, Until, leaveSpectrum: true);
        }
        await ChooseSourceAsync(page, "RfFile");
        var workspace = (UserControl)page.FindName("RfContent");
        CaptureRack.Monitoring.Rf.RfFileMonitorSession? Reader() => StudioWindowContract.ReadFileReader(workspace);
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(workspace, name);
        var decodedFrameSlot = workspace.GetType().GetField("decodedFrame", Members)!;
        var heldSlot = workspace.GetType().GetField("held", Members)!;
        var pending = workspace.GetType().GetProperty("InspectionPending", Members)!;
        bool Inspecting() => pending.GetValue(workspace) is true;
        CaptureRack.DeckLink.PreviewFrame? DisplayedFrame() => (CaptureRack.DeckLink.PreviewFrame?)decodedFrameSlot.GetValue(workspace);
        object? DisplayedPair() => DisplayedFrame()?.SourceTag;
        int RenderedMode() => DisplayedPair() is { } pair ? (int)pair.GetType().GetProperty("FieldMode")!.GetValue(pair)! : -1;
        bool HeldPair() => !Inspecting() && heldSlot.GetValue(workspace) != null && RenderedMode() is 0 or 1;
        bool HeldSingle() => !Inspecting() && heldSlot.GetValue(workspace) != null && RenderedMode() is 2 or 3;
        long FieldSample()
        {
            var cursor = heldSlot.GetValue(workspace)!;
            var field = (PreviewField)cursor.GetType().GetProperty("Field", Members)!.GetValue(cursor)!;
            var input = Reader()!.File;
            return Math.Clamp((long)Math.Round(field.Timestamp.TotalSeconds * input.Rate), 0, input.Samples);
        }
        var rfFooter = Part(workspace, "TransportFooter");
        Navigate(page, "QcModeButton");
        await Until(() => ReferenceEquals(StudioWindowContract.FindVisible(page, "CaptureFooter"), rfFooter) &&
            StudioWindowContract.FindVisible(page, "CheckFileButton") != null, "RF file transport and QC on the same page");
        Navigate(page, "CaptureModeButton");
        var previewFilter = Control<ComboBox>("Filter");
        var settingsFilter = (ComboBox)Part(Part(page, "SettingsPage"), "SettingsDeinterlacePicker");
        var placeholder = Part(workspace, "IdlePreview");
        StudioWindowContract.CheckPlaceholder(placeholder, true, false, "Open RF file",
            "Drop an RF file here or on the preview area, or press Ctrl+O to open", "Open RF file", openFile: true);
        var bar = (FrameworkElement)Part(workspace, "FileTransport");
        StudioWindowContract.CheckRfTimeline(bar, "Drop an RF file here or on the preview area, or press Ctrl+O to open",
            "--:--:--.- / --:--:--.-", false);
        StudioWindowContract.CheckCommandHint(bar, "RfPlayPauseButton",
            "Drop an RF file here or on the preview area, or press Ctrl+O to open");
        await CheckTimelineSeekRequestsAsync(Part(bar, "Timeline"));
        var folder = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_TEMP") ?? Evidence;
        Task Open(string path)
        {
            Func<Task<string?>> choose = () => Task.FromResult<string?>(path);
            return (Task)workspace.GetType().GetMethod("OpenAsync", Members)!.Invoke(workspace, [choose])!;
        }
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_RF_DECODE") == "seek")
        {
            await ExercisePlayingSeeksAsync(workspace, folder, Open);
            return;
        }
        await CheckRfFooterAsync(workspace, "No RF file");
        string[] pickerTitles = ["Paused", "Preview failed", "Preview failed", "Paused"];
        int attempt = 0;
        await StudioWindowContract.CheckRfFilePickerAsync(Part(workspace, "FilePicker"), folder, async path =>
        {
            await Open(path);
            await CheckRfFooterAsync(workspace, pickerTitles[attempt++]);
        }, "Open RF file", "Opening RF file…");
        await StudioWindowContract.CheckRfMeterFilesAsync(workspace, Part(workspace, "DecodedScope"), folder, Open, Press, Until);
        var tone = StudioWindowContract.WriteRfSpectrumFixture(folder);
        await Open(tone);
        StudioWindowContract.CheckRfTimeline(bar, Path.GetFileName(tone), "00:00:00.0 / 00:00:00.0", true);
        StudioWindowContract.CheckPlaceholder(placeholder, true, false, "RF / Audio monitoring active",
            "Select a video decoder (CVBS, VHS, Betamax, or LD) in the toolbar to view decoded video.", "Play");
        // Make the synthetic file disappear after probing, before the paused decoder reads it.
        var inputMode = Control<ComboBox>("Family");
        File.Move(tone, tone + ".away");
        try
        {
            inputMode.SelectedItem = "CVBS";
            await CheckRfFooterAsync(workspace, "Preview failed");
        }
        finally { File.Move(tone + ".away", tone); }
        StudioWindowContract.CheckRfComponents(Control<ComboBox>("SignalPlane"), true);
        inputMode.SelectedIndex = 0;
        StudioWindowContract.CheckRfComponents(Control<ComboBox>("SignalPlane"), false);
        StudioWindowContract.CheckCommandHint(bar, "RfPlayPauseButton", null);
        await CheckRfFooterAsync(workspace, "Paused");
        var toneSession = Reader()!;
        await StudioWindowContract.CheckRfSliderAsync(bar, Control<Slider>("Progress"), () => toneSession.Snapshot.Position, Reader, Until, Evidence);
        await Until(() => Control<Button>("PlayButton").IsEnabled, "completed sample inspection");
        await StudioWindowContract.CheckPausedRfRateAsync(Control<NumberBox>("SampleRate"), Control<Slider>("Progress"),
            Reader, Until);
        ChooseLayout(workspace, "Spectrum");
        Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.Spectrum;
        await StudioWindowContract.CheckRfSpectrumPanelsAsync(Control<Canvas>("ScopeFft"), Control<Canvas>("InstrumentFft"),
            () => ChooseLayout(workspace, "Focus"), () => ChooseLayout(workspace, "Spectrum"),
            position => Control<Slider>("Progress").Value = position / 20_000_000d, Until);
        await StudioWindowContract.CheckRfPagePlaybackAsync(page, folder, Open, Reader, Control<Button>("PlayButton"),
            Control<Slider>("Progress"), Press, Until, "Playing", "End of file");
        var evidence = new List<object>();
        foreach (bool pal in new[] { false, true })
        {
            string standard = pal ? "PAL" : "NTSC";
            string? real = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_" + standard + "_SVHS");
            string path = real ?? GenerateComposite(pal);
            var source = RfPlaybackFile.Open(path, null, CancellationToken.None) with { Rate = real == null ? 20_000_000 : 40_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = real == null ? "CVBS" : "VHS";
            Control<ComboBox>("Standard").SelectedItem = standard;
            if (real != null) Control<ComboBox>("Profile").SelectedIndex = 1;
            ChooseLayout(workspace, "Split");
            await Until(() => StudioWindowContract.FindVisible(workspace, "RfStage") != null, "arranged decoded scope");
            if (!pal && checkPanels)
            {
                FrameworkElement? Visible(string name) => StudioWindowContract.FindVisible(workspace, name);
                await Until(() => Visible("SplitRightSwitcher") != null && Visible("SpectrumBody") != null,
                    "decoded RF retained the test signal spectrum panel");
                if (Visible("SplitEventsBtn") != null) throw new InvalidDataException("RF offered a split Events panel.");
                var reader = Reader();
                Press((Button)Visible("SplitVectorBtn")!);
                await Until(() => Visible("VectorBody") != null, "RF vector panel");
                if (!ReferenceEquals(reader, Reader())) throw new InvalidDataException("Panel selection reopened RF playback.");
            }
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.Luma;
            var safe = Control<CheckBox>("Safe");
            if (safe.IsChecked != true) Press(safe);
            Control<ComboBox>("Filter").SelectedIndex = 0;
            Control<ComboBox>("Raster").SelectedIndex = 0;
            Press(Control<Button>("PlayButton"));
            long Frames() => (long)workspace.GetType().GetField("decodedPictures", Members)!.GetValue(workspace)!;
            var picture = Control<Image>("DecodedPicture");
            var trace = Control<Polyline>("DecodedTrace");
            await Until(() => Frames() >= 2 && picture.Source is WriteableBitmap && trace.Points.Count > 100,
                standard + " decoded picture and Y waveform");
            StudioWindowContract.CheckPlaceholder(placeholder, false, false);
            var deck = Control<FrameworkElement>("InstrumentDeck");
            var lumaCard = Part(deck, "LumaCard");
            var luma = (Image)Part(lumaCard, "WaveformPlot");
            var vectors = (Image)Part(Part(deck, "VectorBody"), "VectorPlot");
            await Until(() => StudioWindowContract.ShowsArrangedScopeRasters(luma, vectors),
                standard + " playing scopes match the arranged physical pixels");
            void CheckGuides()
            {
                workspace.UpdateLayout();
                var pair = DisplayedPair()!;
                var geometry = (CaptureRack.Monitoring.Video.PreviewRaster)pair.GetType().GetProperty("Geometry")!.GetValue(pair)!;
                var surface = Control<Border>("PictureBounds");
                StudioWindowContract.CheckPictureGuides(picture, surface.Width, surface.Height, geometry,
                    safe.IsChecked == true, !pal && Control<CheckBox>("Crop480").IsChecked == true);
            }
            CheckGuides();
            var active = (WriteableBitmap)picture.Source;
            Control<ComboBox>("Raster").SelectedIndex = 1;
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.ChromaU;
            long first = Frames();
            await Until(() => Frames() > first && picture.Source is WriteableBitmap full &&
                full.PixelHeight > active.PixelHeight && trace.Points.Count > 100, standard + " full raster and U");
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.ChromaV;
            Control<ComboBox>("Filter").SelectedIndex = 1;
            first = Frames();
            await Until(() => Frames() > first + 2 && trace.Points.Count > 100, standard + " advancing V and BWDIF");
            if (Control<Grid>("ActiveBounds").Visibility != Visibility.Visible ||
                Control<TextBlock>("DecoderStatus").Visibility != Visibility.Collapsed ||
                Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(Control<TextBlock>("DecoderStatus")) is FrameworkElement { ActualHeight: > 0 } ||
                DisplayedFrame() is not { FilterError: null })
                throw new InvalidOperationException("Missing guides, unexpected file status row or decoder/filter error.");
            StudioWindowContract.CheckDeinterlace(previewFilter, settingsFilter, false, "BobWeave2x");
            var raster = (WriteableBitmap)picture.Source;
            long liveFrames = Frames();
            Press(Control<Button>("PlayButton"));
            await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PlayButton")), "Play") && Control<Button>("PlayButton").IsEnabled, "pause decoded preview");
            StudioWindowContract.CheckPlaceholder(placeholder, false, false);
            var progress = Control<Slider>("Progress");
            long SliderSample() => (long)Math.Round(progress.Value * source.Rate);
            void SeekTo(long sample) => progress.Value = sample / (double)source.Rate;
            var play = Control<Button>("PlayButton");
            var session = Reader();
            if (pal && real != null)
            {
                SeekTo(source.Samples / 4);
                await Until(() => play.IsEnabled && SliderSample() == source.Samples / 4 &&
                    !Inspecting() && (heldSlot.GetValue(workspace) == null ? picture.Source == null && trace.Points.Count == 0
                        : HeldPair() && picture.Source != null &&
                          trace.Points.Count > 100), "picture and trace reflect the PAL lead-in");
            }
            long target = source.Samples / 2;
            SeekTo(source.Samples / 5);
            SeekTo(target);
            await Until(() => play.IsEnabled && HeldPair()
                && SliderSample() == target && picture.Source != null, "latest paused seek");
            long anchor = FieldSample();
            if (!pal && real == null)
            {
                await StudioWindowContract.CheckPausedPictureRateAsync(Control<NumberBox>("SampleRate"), progress, target,
                    () => play.IsEnabled, () => picture.Source != null && HeldPair() ? FieldSample() : null,
                    () => trace.Points.ToArray(), Until, Evidence);
                session = Reader();
            }
            var crop = Control<CheckBox>("Crop480");
            var bounds = Control<Border>("PictureBounds");
            var optionsButton = Control<Button>("OptionsButton");
            var heightBeforeOptions = workspace.ActualHeight;
            optionsButton.Flyout.ShowAt(optionsButton);
            await Until(() => optionsButton.Flyout.IsOpen, "decoder options flyout");
            if (workspace.ActualHeight != heightBeforeOptions)
                throw new InvalidOperationException("Decoder options resized the workspace");
            if ((crop.Visibility == Visibility.Visible) == pal ||
                (Control<CheckBox>("RestoreCvbs").Visibility == Visibility.Visible) != (real == null))
                throw new InvalidOperationException("Preview controls do not match the selected source and raster.");
            if (!pal && crop.IsChecked != true) Press(crop);
            var decoderMode = workspace.GetType().GetField("selectedMode", Members)!;
            RealtimePreviewOptions Settings()
            {
                var mode = decoderMode.GetValue(workspace)!;
                return (RealtimePreviewOptions)mode.GetType().GetProperty("Options")!.GetValue(mode)!;
            }
            Control<NumberBox>("Threads").Value = pal ? 3 : 2;
            async Task WaitForSettings()
            {
                await Until(() => play.IsEnabled && !Inspecting(),
                    "paused decode after changing settings");
                if (SliderSample() != target || Reader() != session)
                    throw new InvalidOperationException("Changing decoder settings replaced the file or moved its playhead.");
            }
            if (real == null)
            {
                Control<CheckBox>("RestoreCvbs").IsChecked = true;
                await WaitForSettings();
                if (!Settings().Cvbs50Ohms) throw new InvalidOperationException("CVBS compensation was ignored.");
                Control<CheckBox>("RestoreCvbs").IsChecked = false;
            }
            await WaitForSettings();
            if (Settings().DecodeThreads != (pal ? 3 : 2) || Settings().Cvbs50Ohms || picture.Source == null ||
                !HeldPair() || FieldSample() != anchor)
                throw new InvalidOperationException($"Expected field pair at {anchor}, got mode {RenderedMode()} after changing thread count.");
            Control<ComboBox>("Aspect").SelectedIndex = 2;
            await Until(() => bounds.Height > 0 && Math.Abs(bounds.Width / bounds.Height - 16d / 9) < .001, "16:9 held picture");
            CheckGuides();
            Control<ComboBox>("Aspect").SelectedIndex = 0;
            var selector = Control<ComboBox>("SignalPlane");
            Windows.Foundation.Rect ScopeBounds(FrameworkElement element) =>
                element.TransformToVisual(workspace).TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight));
            workspace.UpdateLayout();
            var selectorBounds = ScopeBounds(selector);
            var card = Control<FrameworkElement>("DecodedScope");
            var cardBounds = ScopeBounds(card);
            var plotBounds = ScopeBounds((FrameworkElement)Part(card, "RfScopeViewbox"));
            var rows = new List<object>();
            foreach (int index in real == null ? new[] { 0, 1, 2 } : new[] { 0, 1, 2, 3 })
            {
                Control<ComboBox>("SignalPlane").SelectedIndex = index == 3 ? (int)RfScopeSignal.HeadSwitch : index + (int)RfScopeSignal.Luma;
                workspace.UpdateLayout();
                // The native selector fits its label and anchors to the right side of the card.
                var arranged = ScopeBounds(selector);
                if (Math.Abs(arranged.Right - selectorBounds.Right) > .01 || Math.Abs(arranged.Top - selectorBounds.Top) > .01 ||
                    !ScopeBounds(card).Equals(cardBounds) || !ScopeBounds((FrameworkElement)Part(card, "RfScopeViewbox")).Equals(plotBounds))
                    throw new InvalidDataException($"Plane {index} moved its scope plot or selector anchor.");
                rows.Add(new { label = Control<TextBlock>("ScopeReading").Text,
                    scale = Control<TextBlock>("ScopeScaleHigh").Text,
                    points = trace.Points.Select(p => new[] { p.X, p.Y }).ToArray() });
            }
            File.WriteAllText(Path.Combine(Evidence, standard.ToLowerInvariant() + ".json"), JsonSerializer.Serialize(new { anchor, rows }));
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.ChromaV;
            optionsButton.Flyout.Hide();
            if (Math.Abs(anchor - SliderSample()) > source.Rate / 10 || trace.Points.Count < 100)
                throw new InvalidOperationException($"Stale paused field {anchor} at {SliderSample()} or waveform ({trace.Points.Count} points)");
            var transportBounds = ScopeBounds(progress);
            Press(Control<Button>("NextField"));
            Press((Button)Part(lumaCard, "ScopeParadeBtn"));
            await Until(() => HeldSingle() && FieldSample() > anchor && play.IsEnabled, "next field");
            long next = FieldSample();
            workspace.UpdateLayout();
            var steppedBounds = ScopeBounds(progress);
            if (Math.Abs(steppedBounds.X - transportBounds.X) > .1 || Math.Abs(steppedBounds.Width - transportBounds.Width) > .1)
                throw new InvalidDataException("Field inspection moved or shortened the seek slider.");
            if (SliderSample() != next || HasPeak(Control<TextBlock>("LeftLevel")))
                throw new InvalidOperationException("Field did not own its playhead or inspection produced audio");
            void VerifyFieldPixels(bool full)
            {
                var held = workspace.GetType().GetField("held", Members)!.GetValue(workspace)!;
                var field = (PreviewField)held.GetType().GetProperty("Field", Members)!.GetValue(held)!;
                var rect = full ? field.RasterRect : field.ActiveVideoRect;
                var bitmap = (WriteableBitmap)picture.Source;
                CheckHeldFrameCaption(workspace, rect.Width, rect.Height);
                using var stream = bitmap.PixelBuffer.AsStream();
                var row = new byte[rect.Width * 4];
                if (bitmap.PixelWidth != rect.Width || bitmap.PixelHeight != rect.Height || trace.Points.Count != rect.Width)
                    throw new InvalidOperationException($"Expected {rect.Width}×{rect.Height} and {rect.Width} trace points, got {bitmap.PixelWidth}×{bitmap.PixelHeight} and {trace.Points.Count} points.");
                for (int y = 0; y < rect.Height; y++)
                {
                    stream.ReadExactly(row);
                    if (!row.AsSpan().SequenceEqual(field.Bgra.Span.Slice((rect.Y + y) * field.Stride + rect.X * 4, row.Length)))
                        throw new InvalidOperationException($"Displayed {standard} pixels differ at row {y}");
                }
                int firstSample = ((rect.Y + rect.Height / 2) * field.Width + rect.X) * 3;
                var values = new List<double>();
                for (int x = 0; x < rect.Width; x++)
                {
                    values.Add(field.SignalYuv.Span[firstSample + 3 * x + 2] / 4096d);
                    double expected = Math.Clamp(50 - 50d * field.SignalYuv.Span[firstSample + 3 * x + 2] / 4096, 0, 100);
                    if (Math.Abs(trace.Points[x].Y - expected) > .001)
                        throw new InvalidOperationException($"Displayed V signal differs at column {x}");
                }
                if (Control<TextBlock>("ScopeReading").Text != $"{values.Min():0.##} … {values.Max():0.##}" ||
                    Control<CheckBox>("Crop480").Visibility == Visibility.Visible)
                    throw new InvalidOperationException("Single-field V range or crop option is incorrect.");
            }
            VerifyFieldPixels(true);
            Control<ComboBox>("Raster").SelectedIndex = 0;
            await Until(() => ((WriteableBitmap)picture.Source).PixelWidth == active.PixelWidth &&
                ((WriteableBitmap)picture.Source).PixelHeight < active.PixelHeight / 2 + 2, "paused active raster");
            VerifyFieldPixels(false);
            Control<ComboBox>("Raster").SelectedIndex = 1;
            await Until(() => ((WriteableBitmap)picture.Source).PixelHeight > active.PixelHeight / 2 + 2, "paused full raster");
            VerifyFieldPixels(true);
            Press(Control<Button>("PreviousField"));
            await Until(() => HeldSingle() && FieldSample() == anchor && play.IsEnabled, "previous field");
            VerifyFieldPixels(true);
            Press(Control<Button>("WholeFrame"));
            await Until(() => HeldPair(), "both fields");
            var fieldView = Control<ComboBox>("FieldView");
            foreach (int mode in new[] { 2, 3, 1, 0 })
            {
                fieldView.SelectedIndex = mode;
                await WaitForSettingsAtAnchor();
                StudioWindowContract.CheckDeinterlace(previewFilter, settingsFilter, mode != 0, "BobWeave2x");
                if (mode is 2 or 3) VerifyFieldPixels(true);
                else if (((WriteableBitmap)picture.Source).PixelHeight != raster.PixelHeight)
                    throw new InvalidDataException("Incorrect full-height field view " + mode);
            }
            async Task WaitForSettingsAtAnchor()
            {
                await Until(() => !Inspecting(),
                    "repaint selected field view");
                var selected = workspace.GetType().GetField("held", Members)!.GetValue(workspace)!;
                if ((int)selected.GetType().GetProperty("Mode")!.GetValue(selected)! != fieldView.SelectedIndex ||
                    Reader() != session || SliderSample() != anchor)
                    throw new InvalidDataException("Field view changed the file or playhead.");
            }
            ChooseLayout(workspace, "Split");
            Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.ChromaV;
            var fullScreen = Control<Button>("PreviewFullscreenButton");
            await Until(() => picture.ActualWidth > 0 && luma.Source is WriteableBitmap && vectors.Source is WriteableBitmap &&
                trace.Points.Count > 0, "split picture, signed signal, decoded waveform and vectorscope");
            byte[] HashWaveform()
            {
                using var pixels = ((WriteableBitmap)luma.Source).PixelBuffer.AsStream();
                return System.Security.Cryptography.SHA256.HashData(pixels);
            }
            var monitorCard = Part(Part(page, "MonitorContent"), "LumaCard");
            bool Selected(FrameworkElement card, string active, string inactive) =>
                ((Button)Part(card, active)).FontWeight.Weight > ((Button)Part(card, inactive)).FontWeight.Weight;
            bool BothSelected(string active, string inactive) =>
                Selected(lumaCard, active, inactive) && Selected(monitorCard, active, inactive);
            Press((Button)Part(lumaCard, "ScopeScaleIreBtn"));
            await Until(() => BothSelected("ScopeScaleIreBtn", "ScopeScaleCodeBtn") &&
                BothSelected("ScopeParadeBtn", "ScopeLumaBtn"), "both workspaces selected RGB parade and IRE");
            Press((Button)Part(lumaCard, "ScopeScaleCodeBtn"));
            await Until(() => BothSelected("ScopeScaleCodeBtn", "ScopeScaleIreBtn") &&
                BothSelected("ScopeParadeBtn", "ScopeLumaBtn"), "both workspaces restored code units");
            await WaitForSettingsAtAnchor();
            var paradeHash = HashWaveform();
            Press((Button)Part(lumaCard, "ScopeLumaBtn"));
            await Until(() => luma.Source is WriteableBitmap && !HashWaveform().SequenceEqual(paradeHash),
                "luma and RGB parade paint different pixels on the same field");
            if (Reader() != session || SliderSample() != anchor)
                throw new InvalidDataException("Changing the decoded scope moved its source sample.");
            Press(fullScreen);
            await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PreviewFullscreenButton")), "Exit full screen"), "enter full screen");
            CheckGuides();
            var fullBar = Control<FrameworkElement>("FullscreenBar");
            var transport = Control<FrameworkElement>("FullCommands");
            StudioWindowContract.CheckRfFullscreenButtons(bar, transport, "Play");
            if (Part(transport, "PlaybackButtonHost").Visibility != Visibility.Visible || Part(transport, "ClockText").Visibility != Visibility.Visible ||
                Part(transport, "StepForwardButton").Visibility != Visibility.Visible || Part(transport, "RecordButtonHost").Visibility != Visibility.Collapsed)
                throw new InvalidDataException("The decoded RF file did not expose the fullscreen file transport.");
            var exit = (Button)Part(transport, "ExitButton");
            if (!fullScreen.Focus(FocusState.Programmatic))
                throw new InvalidDataException("Cannot move focus from fullscreen controls to the picture");
            await Until(() => fullBar.Opacity == 0 && !fullBar.IsHitTestVisible, "hide idle fullscreen controls");
            if (!exit.Focus(FocusState.Keyboard)) throw new InvalidDataException("Cannot focus fullscreen controls");
            await Until(() => fullBar.Opacity == 1 && fullBar.IsHitTestVisible, "keyboard reveals fullscreen controls");
            await Task.Delay(2200);
            if (fullBar.Opacity != 1) throw new InvalidDataException("Fullscreen commands disappeared during keyboard focus");
            if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_DUAL_DISPLAY") == "1")
            {
                Press((Button)Part(Control<FrameworkElement>("FullCommands"), "SwitchDisplayButton"));
                var externalField = workspace.GetType().GetField("externalPreview", Members)!;
                await Until(() => externalField.GetValue(workspace) is Window, "secondary RF window");
                var window = (Window)externalField.GetValue(workspace)!;
                var root = (FrameworkElement)window.Content;
                var image = (Image)Part(Part(root, "PictureLayers"), "PreviewImage");
                var commands = Part(Part(root, "MiniBar"), "Commands");
                await Until(() => window.AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen &&
                    root.IsLoaded && image.ActualWidth > 0 && !ReferenceEquals(root.XamlRoot, workspace.XamlRoot) &&
                    image.Source != null && ReferenceEquals(image.Source, picture.Source), "detached held RF field");
                Press((Button)Part(commands, "StepForwardButton"));
                await Until(() => SliderSample() > anchor && play.IsEnabled && ReferenceEquals(image.Source, picture.Source),
                    "advance held field from secondary display");
                Press((Button)Part(commands, "StepBackButton"));
                await Until(() => SliderSample() == anchor && play.IsEnabled && ReferenceEquals(image.Source, picture.Source),
                    "restore held field from secondary display");
                Press((Button)Part(commands, "ExitButton"));
                await Until(() => externalField.GetValue(workspace) == null, "close secondary RF preview");
            }
            else
            {
                var shortcut = page.GetType().GetMethod("RunStudioShortcut", Members)!;
                void SendArrow(bool forward)
                {
                    var action = forward ? StudioShortcut.NextField : StudioShortcut.PreviousField;
                    if (shortcut.Invoke(page, [action]) is not true)
                        throw new InvalidOperationException($"Fullscreen shortcut {action} was not handled.");
                }
                await StudioWindowContract.CheckRfFullscreenStepsAsync(transport, anchor, SliderSample, RenderedMode, Press, SendArrow, Until);
                Press(exit);
            }
            await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PreviewFullscreenButton")), "Full screen preview"), "exit full screen");
            if (Reader() != session || SliderSample() != anchor)
                throw new InvalidOperationException("Layout or fullscreen replaced the reader or moved its playhead");
            CheckGuides();
            evidence.Add(new { standard, source = real == null ? "generated CVBS" : "recorded S-VHS",
                active = active.PixelHeight, full = raster.PixelHeight, frames = liveFrames, waveform = trace.Points.Count,
                target, anchor, next, returned = SliderSample(), decodedScopeWidth = ((WriteableBitmap)luma.Source).PixelWidth,
                sessionPreserved = Reader() == session });
            var reset = Control<Button>("WholeFrame");
            await StudioWindowContract.CheckRfFieldHoldAsync(fieldView, Control<Button>("PreviousField"), Control<Button>("NextField"),
                reset, () => session.Snapshot.Position, RenderedMode, Press, Until);
            if (real == null)
            {
                async Task HoldStackedView()
                {
                    fieldView.SelectedIndex = 1;
                    await Until(() => RenderedMode() == 1 && play.IsEnabled, "paused stacked view");
                    Press(Control<Button>("NextField"));
                    await Until(() => reset.Visibility == Visibility.Visible && play.IsEnabled, "temporary hold from stacked view");
                }
                await HoldStackedView();
                SeekTo(target);
                await Until(() => fieldView.SelectedIndex == 1 && RenderedMode() == 1 &&
                    reset.Visibility == Visibility.Collapsed && play.IsEnabled, "seek restores stacked view");
                await HoldStackedView();
            }
            Press(Control<Button>("PlayButton"));
            await Until(() => Frames() >= 2 && picture.Source != null, "decoded picture after seek");
            if (real == null)
            {
                await Until(() => fieldView.SelectedIndex == 1 && RenderedMode() == 1 && Reader() == session &&
                    reset.Visibility == Visibility.Collapsed, "resume restores stacked view on the same reader");
                foreach (int mode in new[] { 2, 3, 0 })
                {
                    fieldView.SelectedIndex = mode;
                    await Until(() => RenderedMode() == mode,
                        "live field view " + mode);
                    StudioWindowContract.CheckDeinterlace(previewFilter, settingsFilter, mode != 0, "BobWeave2x");
                    if (mode == 0) continue;
                    var pair = DisplayedPair()!;
                    var field = (PreviewField)pair.GetType().GetProperty(mode == 2 ? "Top" : "Bottom")!.GetValue(pair)!;
                    var rect = field.RasterRect;
                    int start = ((rect.Y + rect.Height / 2) * field.Width + rect.X) * 3 + 2;
                    if (trace.Points.Count != rect.Width) throw new InvalidDataException("Missing live field trace.");
                    for (int x = 0; x < rect.Width; x++)
                    {
                        double expected = Math.Clamp(50 - 50d * field.SignalYuv.Span[start + x * 3] / 4096, 0, 100);
                        if (Math.Abs(trace.Points[x].Y - expected) > .001)
                            throw new InvalidDataException($"Live field {mode}: V trace differs from the picture at {x}.");
                    }
                }
            }
            Press(Control<Button>("PlayButton"));
            await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PlayButton")), "Play") && Control<Button>("PlayButton").IsEnabled, "pause before file change");
            if (!pal)
            {
                long paused = SliderSample();
                async Task CheckPopup(string name)
                {
                    var box = Control<ComboBox>(name);
                    var neighbor = Control<Button>("PreviewFullscreenButton");
                    double NeighborX() => neighbor.TransformToVisual(workspace).TransformPoint(default).X;
                    workspace.UpdateLayout();
                    await Until(() => box.Visibility == Visibility.Visible && box.ActualWidth > 0, "arranged " + box.Name);
                    var position = NeighborX();
                    var width = box.ActualWidth;
                    box.IsDropDownOpen = true;
                    await Task.Delay(120);
                    workspace.UpdateLayout();
                    var popup = box.GetType().GetField("popupBorder", Members)?.GetValue(box) as FrameworkElement;
                    if (popup == null || Math.Abs(popup.ActualWidth - width) > .5)
                        throw new InvalidOperationException($"{name}: open width {popup?.ActualWidth}, button {width}");
                    box.IsDropDownOpen = false;
                    workspace.UpdateLayout();
                    if (width != box.ActualWidth || position != NeighborX())
                        throw new InvalidOperationException($"{box.Name}: width {width} to {box.ActualWidth}, neighbor {position} to {NeighborX()}");
                }
                await CheckPopup("Family");
                Control<ComboBox>("Family").SelectedItem = "Betamax";
                await CheckPopup("Standard");
                Control<ComboBox>("Profile").SelectedIndex = 3;
                await CheckPopup("Profile");
                Control<ComboBox>("Family").SelectedItem = "LD";
                await CheckPopup("Profile");
                Control<ComboBox>("Profile").SelectedIndex = 3;
                var delay = Control<NumberBox>("Ac3Delay");
                delay.Value = 240;
                if (delay.Visibility != Visibility.Visible || Settings().LaserDiscAc3PresentationDelay != TimeSpan.FromMilliseconds(240) ||
                    Settings().AudioTrack != PreviewAudioTrack.LaserDiscAc3Rf || Reader() != session || SliderSample() != paused)
                    throw new InvalidOperationException("Setting the LaserDisc AC-3 RF delay changed the file session or failed to reach the decoder.");
                Control<ComboBox>("Profile").SelectedIndex = 1;
                if (delay.Visibility != Visibility.Collapsed) throw new InvalidOperationException("AC-3 RF delay shown for PCM.");
                ChooseLayout(workspace, "Focus");
                Press(fullScreen);
                await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(fullScreen), "Exit full screen"), "fullscreen LaserDisc monitor");
                await StudioWindowContract.CheckFullscreenListeningAsync(transport,
                    (Button)Part(Control<FrameworkElement>("MonitorOptions"), "AudioMonitorMuteButton"), Press, Until);
                Press(exit);
                await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(fullScreen), "Full screen preview"), "exit LaserDisc monitor");
                if (Reader() != session || SliderSample() != paused)
                    throw new InvalidDataException("Fullscreen listening changed the paused RF file position.");
            }
        }
        await ExercisePlayingSeeksAsync(workspace, folder, Open);
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_BETA_HIFI") is { } tape)
        {
            var source = RfPlaybackFile.Open(tape, null, CancellationToken.None) with { Rate = 40_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = "Betamax";
            Control<ComboBox>("Standard").SelectedItem = "NTSC";
            var profiles = Control<ComboBox>("Profile");
            profiles.SelectedIndex = 3;
            var state = Control<TextBlock>("PreviewTrackStatus");
            var left = Control<TextBlock>("LeftLevel");
            var right = Control<TextBlock>("RightLevel");
            bool Locked() => state.Text == "SuperBetaHiFi · Hi-Fi audio" && HasPeak(left) && HasPeak(right);
            ChooseLayout(workspace, "Spectrum");
            Press(Control<Button>("RfSpectrumPcmBtn"));
            var pcm = Control<Microsoft.UI.Xaml.Shapes.Polyline>("SpectrumTrace");
            Press(Control<Button>("PlayButton"));
            await Until(() => Locked() && pcm.Points.Count > 0, "SuperBeta Hi-Fi stereo and spectrum");
            ChooseLayout(workspace, "Focus");
            await Until(() => Control<FrameworkElement>("WaitingStatusOverlay").Visibility == Visibility.Visible && !HasPeak(left) && !HasPeak(right),
                "both meters clear during the RF gap");
            if (pcm.Points.Count != 0) throw new InvalidDataException("Hi-Fi loss left a hidden PCM trace.");
            ChooseLayout(workspace, "Spectrum");
            await Until(() => Locked() && pcm.Points.Count > 0, "restored spectrum and stereo after the RF gap");
            Press(Control<Button>("PlayButton"));
            await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PlayButton")), "Play") && Control<Button>("PlayButton").IsEnabled &&
                HeldPair() &&
                !HasPeak(left) && !HasPeak(right) && Control<FrameworkElement>("WaitingStatusOverlay").Visibility == Visibility.Visible, "silent inspection on a locked Hi-Fi track");
            Press(Control<Button>("NextField"));
            await Until(() => HeldSingle() &&
                Control<Button>("PlayButton").IsEnabled, "silent Hi-Fi field step");
            if (HasPeak(left) || HasPeak(right) || workspace.GetType().GetField("decodedSpeaker", Members)!.GetValue(workspace) != null)
                throw new InvalidOperationException("Paused field step reopened the speaker");
            var meter = Control<FrameworkElement>("AudioMeter");
            foreach (var mode in new[] { "Scopes", "Spectrum", "Split" })
            {
                ChooseLayout(workspace, mode);
                workspace.UpdateLayout();
                if (meter.Visibility != Visibility.Visible || meter.ActualHeight <= 0 || Grid.GetColumn(meter) != 1 ||
                    Grid.GetRow(meter) != 1 || Grid.GetRowSpan(meter) != 2)
                    throw new InvalidOperationException("RF audio meter left its monitoring column in " + mode);
            }
            Control<CheckBox>("BetaAudio").IsChecked = false;
            if (Control<FrameworkElement>("AudioMeter").Visibility != Visibility.Collapsed || profiles.SelectedIndex != 3)
                throw new InvalidOperationException("Hi-Fi switch did not preserve the Betamax tape profile.");
            profiles.SelectedIndex = 2;
            if (Control<FrameworkElement>("AudioMeter").Visibility != Visibility.Collapsed || HasPeak(left) || HasPeak(right))
                throw new InvalidOperationException("Stale stereo reading on a video-only track.");
            File.WriteAllText(Path.Combine(Evidence, "rf-audio-window.json"), JsonSerializer.Serialize(
                new { track = "SuperBeta Hi-Fi", stereo = true, loss = true, reacquired = true, clearedOnSwitch = true }));
        }
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_LD_PCM") is { } disc)
        {
            var source = RfPlaybackFile.Open(disc, null, CancellationToken.None) with { Rate = 20_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = "LD";
            Control<ComboBox>("Standard").SelectedItem = "PAL";
            Control<ComboBox>("Profile").SelectedIndex = 1;
            Press(Control<Button>("PlayButton"));
            await Until(() => Control<TextBlock>("PreviewTrackStatus").Text == "Digital PCM" &&
                HasPeak(Control<TextBlock>("LeftLevel")) && HasPeak(Control<TextBlock>("RightLevel")) &&
                Control<Image>("DecodedPicture").Source is WriteableBitmap, "PAL LaserDisc picture and digital stereo");
            File.WriteAllText(Path.Combine(Evidence, "rf-disc-window.json"), JsonSerializer.Serialize(
                new { track = "Digital PCM", standard = "PAL", picture = true, stereo = true }));
        }
        Control<ComboBox>("Family").SelectedIndex = 0;
        await StudioWindowContract.ReplacePlayingFileBeforeCloseAsync(folder, Open, () => Press(Control<Button>("PlayButton")),
            Reader, Until);
        File.WriteAllText(Path.Combine(Evidence, "rf-decode-window.json"), JsonSerializer.Serialize(evidence));
    }

    private static async Task CheckTimelineSeekRequestsAsync(FrameworkElement mountedTimeline)
    {
        // Use another instance of the mounted control so test seeks cannot move the playback reader.
        var type = mountedTimeline.GetType();
        var timeline = Activator.CreateInstance(type)!;
        var slider = (Slider)((FrameworkElement)timeline).FindName("RfSeek");
        var raise = typeof(UIElement).GetMethod("RaiseEvent", Members)!;
        static object Construct(Type target, params object[] args) =>
            Activator.CreateInstance(target, Members, null, args, null)!;
        void Pointer(RoutedEvent routedEvent)
        {
            // The slider can mark pointer input handled before our listener receives it.
            var mouse = Construct(typeof(Windows.Devices.Input.PointerDevice), Windows.Devices.Input.PointerDeviceType.Mouse);
            var origin = new Windows.Foundation.Point(1, 1);
            var point = Construct(typeof(Microsoft.UI.Input.PointerPoint), 1u, 1ul, mouse, 1u, origin, origin,
                routedEvent == UIElement.PointerPressedEvent, Construct(typeof(Microsoft.UI.Input.PointerPointProperties)));
            var core = Construct(typeof(Windows.UI.Core.PointerEventArgs), point, Windows.System.VirtualKeyModifiers.None);
            var args = (Microsoft.UI.Xaml.Input.PointerRoutedEventArgs)Construct(typeof(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs), core, slider);
            args.Handled = true;
            raise.Invoke(slider, [routedEvent, args, Activator.CreateInstance(raise.GetParameters()[2].ParameterType)]);
        }
        var show = type.GetMethod("ShowPosition", Members)!;
        var cancel = type.GetMethod("CancelPendingSeek", Members)!;
        var delivered = new List<long>();
        var subscription = type.GetEvent("SeekRequested", Members)!;
        subscription.GetAddMethod(true)!.Invoke(timeline, [(Action<long>)delivered.Add]);
        var file = new RfPlaybackFile("gesture.s16", 20_000_000, 20_000_000, false);
        show.Invoke(timeline, [file, 0L, true]);
        slider.Value = .05;
        if (!delivered.SequenceEqual([1_000_000L])) throw new InvalidDataException("A keyboard seek was deferred.");
        foreach (var end in new[] { UIElement.PointerReleasedEvent, UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent })
        {
            int before = delivered.Count;
            Pointer(UIElement.PointerPressedEvent);
            slider.Value = .1;
            slider.Value = .2;
            if (delivered.Count != before) throw new InvalidDataException("A pointer seek bypassed the timer.");
            Pointer(end);
            Pointer(UIElement.PointerCaptureLostEvent);
            if (delivered.Count != before + 1 || delivered[^1] != 4_000_000)
                throw new InvalidDataException("Finishing one drag should publish just its last sample.");
        }
        int previous = delivered.Count;
        Pointer(UIElement.PointerPressedEvent);
        slider.Value = .3;
        await Until(() => delivered.Count == previous + 1 && delivered[^1] == 6_000_000, "seek coalescing timer commits a held pointer");
        Pointer(UIElement.PointerReleasedEvent);
        Pointer(UIElement.PointerPressedEvent);
        slider.Value = .4;
        cancel.Invoke(timeline, null);
        Pointer(UIElement.PointerCanceledEvent);
        Pointer(UIElement.PointerPressedEvent);
        slider.Value = .5;
        show.Invoke(timeline, [file with { }, 0L, true]);
        Pointer(UIElement.PointerReleasedEvent);
        await Task.Delay(150);
        if (delivered.Count != previous + 1) throw new InvalidDataException("A completed, canceled or superseded seek was delivered again.");
    }

    private static void CheckHeldFrameCaption(UserControl workspace, int width, int height)
    {
        var hud = (TextBlock)Part(Part(workspace, "PictureHud"), "PreviewDetail");
        string expected = $"Live frame · {width} × {height} — · Field order unspecified · 1 displayed";
        if (hud.Text != expected)
            throw new InvalidDataException($"Expected held frame caption '{expected}', got '{hud.Text}'.");
    }

    private static async Task ExercisePlayingSeeksAsync(UserControl workspace, string folder, Func<string, Task> open)
    {
        CaptureRack.Monitoring.Rf.RfFileMonitorSession? Reader() => StudioWindowContract.ReadFileReader(workspace);
        T Control<T>(string name) where T : FrameworkElement => RfPart<T>(workspace, name);
        var placeholder = Part(workspace, "IdlePreview");
        await open(StudioWindowContract.WritePalWithDropout(folder));
        Control<ComboBox>("Family").SelectedItem = "CVBS";
        Control<ComboBox>("Standard").SelectedItem = "PAL";
        ChooseLayout(workspace, "Split");
        Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.Luma;
        Control<ComboBox>("FieldView").SelectedIndex = 3;
        var gapPicture = Control<Image>("DecodedPicture");
        var gapTrace = Control<Polyline>("DecodedTrace");
        var gapDeck = Control<FrameworkElement>("InstrumentDeck");
        var gapWaveform = (Image)Part(Part(gapDeck, "LumaCard"), "WaveformPlot");
        var gapVector = (Image)Part(Part(gapDeck, "VectorBody"), "VectorPlot");
        var gapSession = Reader()!;
        Press(Control<Button>("PlayButton"));
        await Until(() => gapPicture.Source != null && gapTrace.Points.Count > 0 &&
            gapWaveform.Source != null && gapVector.Source != null, "RF picture and scopes before dropout");
        long beforeGap = gapSession.Snapshot.Position;
        await StudioWindowContract.SwitchDecoderDuringDropoutAsync(Part(workspace, "DecodedScope"), Control<NumberBox>("Threads"),
            () => gapSession.Snapshot.Position, () => gapPicture.Source, () => gapTrace.Points.Count > 0, Until);
        await Until(() => gapPicture.Source == null && gapTrace.Points.Count == 0 && gapWaveform.Source == null &&
            gapVector.Source == null && placeholder.Visibility == Visibility.Visible && gapSession.Snapshot.IsPlaying,
            "RF dropout clears picture and both decoded scopes");
        long duringGap = gapSession.Snapshot.Position;
        await Until(() => gapPicture.Source != null && gapTrace.Points.Count > 0 && gapWaveform.Source != null &&
            gapVector.Source != null && gapSession.Snapshot.IsPlaying, "RF picture and decoded scopes reacquired");
        long recovered = gapSession.Snapshot.Position;
        if (Reader() != gapSession || !(beforeGap < duringGap && duringGap < recovered))
            throw new InvalidDataException("The RF reader did not advance continuously across the dropout.");
        File.WriteAllText(Path.Combine(Evidence, "rf-dropout.json"), JsonSerializer.Serialize(new { beforeGap, duringGap, recovered }));
        await StudioWindowContract.SeekPlayingVideoAsync(Part(workspace, "DecodedScope"), Control<NumberBox>("Threads"),
            sample => Control<Slider>("Progress").Value = sample / (double)gapSession.File.Rate,
            () => gapSession.Snapshot.Position, () => Reader() == gapSession && gapSession.Snapshot.IsPlaying,
            () => gapPicture.Source, () => gapTrace.Points.Count > 0, Until);
        await StudioWindowContract.CheckRfNonVideoSwitchesAsync(Control<ComboBox>("Family"), () => Control<ComboBox>("Profile"),
            () => (bool)workspace.GetType().GetProperty("HasDecodedAudio", Members)!.GetValue(workspace)!,
            () => gapPicture.Source != null, () => gapWaveform.Source == null && gapVector.Source == null,
            () => Reader() == gapSession && gapSession.Snapshot.IsPlaying, Until);
        await CheckRfFooterAsync(workspace, "Playing");
        var gapPlay = Control<Button>("PlayButton");
        await StudioWindowContract.SeekPlayingVideoToEndAsync(gapSession.File.Samples, sample => Control<Slider>("Progress").Value = sample / (double)gapSession.File.Rate,
            async () =>
            {
                await CheckRfFooterAsync(workspace, "End of file");
                ChooseLayout(workspace, "Focus");
                Press(Control<Button>("PreviewFullscreenButton"));
                await Until(() => Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Control<Button>("PreviewFullscreenButton")), "Exit full screen"), "fullscreen at explicit EOF");
                var full = Control<FrameworkElement>("FullCommands");
                StudioWindowContract.CheckRfFullscreenButtons(Part(workspace, "FileTransport"), full, "Replay");
                Press((Button)Part(full, "PlaybackButton"));
                await Until(() => gapSession.Snapshot.IsPlaying, "replay from the fullscreen button");
                Press((Button)Part(full, "ExitButton"));
                ChooseLayout(workspace, "Split");
            }, () => gapSession.Snapshot.Position,
            () => !gapSession.Snapshot.IsPlaying && gapPlay.IsEnabled,
            () => gapPicture.Source != null, () => gapTrace.Points.Count > 0, Until);
        await CheckRfFooterAsync(workspace, "Playing");
        Control<Slider>("Progress").Value = 120_000_000d / gapSession.File.Rate;
        var heldField = workspace.GetType().GetField("held", Members)!;
        await Until(() => gapSession.Snapshot.Position == gapSession.File.Samples && !gapSession.Snapshot.IsPlaying &&
            heldField.GetValue(workspace) != null, "last decoded field at end of file");
        await CheckRfFooterAsync(workspace, "End of file");
        var last = heldField.GetValue(workspace)!;
        if (!Equals(last.GetType().GetProperty("Mode")!.GetValue(last), 3) || gapPicture.Source == null)
            throw new InvalidDataException("End of file did not retain the displayed bottom field.");
        var endRaster = Control<ComboBox>("Raster");
        var bottom = (PreviewField)last.GetType().GetProperty("Field", Members)!.GetValue(last)!;
        endRaster.SelectedIndex = endRaster.SelectedIndex == 0 ? 1 : 0;
        var retainedRect = endRaster.SelectedIndex == 1 ? bottom.RasterRect : bottom.ActiveVideoRect;
        await Until(() => gapPicture.Source is WriteableBitmap bitmap && bitmap.PixelHeight == retainedRect.Height &&
            workspace.GetType().GetField("decodedFrame", Members)!.GetValue(workspace) is CaptureRack.DeckLink.PreviewFrame { SourceTag: { } pair } &&
            Equals(pair.GetType().GetProperty("FieldMode")!.GetValue(pair), 3),
            "redraw the retained bottom field at end of file");
        CheckHeldFrameCaption(workspace, retainedRect.Width, retainedRect.Height);
        if (bottom.IsTopField || Reader() != gapSession ||
            gapSession.Snapshot.Position != gapSession.File.Samples || gapSession.Snapshot.IsPlaying)
            throw new InvalidDataException("Repainting the last field changed field parity or restarted playback.");
        Control<ComboBox>("FieldView").SelectedIndex = 0;
        // The audio-only switch reset the scope to ADC, which still has samples during a video dropout.
        Control<ComboBox>("SignalPlane").SelectedIndex = (int)RfScopeSignal.Luma;
        await Until(() => gapTrace.Points.Count > 0 && gapPlay.IsEnabled, "decoded luma before paused dropout");
        var timeline = Control<Slider>("Progress");
        timeline.Value = 3.4;
        await CheckRfFooterAsync(workspace, "No locked field at this position");
        if (gapPicture.Source != null || gapTrace.Points.Count != 0 ||
            Control<TextBlock>("DecoderStatus").Visibility != Visibility.Collapsed)
            throw new InvalidDataException($"Paused dropout: picture={gapPicture.Source != null}, luma={gapTrace.Points.Count}, row={Control<TextBlock>("DecoderStatus").Visibility}.");
        timeline.Value = 0.8;
        await Until(() => gapPicture.Source != null && gapTrace.Points.Count > 0, "paused recovery after dropout");
        await CheckRfFooterAsync(workspace, "Paused");
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_SEEK_HIFI") is { } stereo)
        {
            await open(stereo);
            ChooseLayout(workspace, "Spectrum");
            Press(Control<Button>("RfSpectrumPcmBtn"));
            var reader = Reader()!;
            var left = Control<TextBlock>("LeftLevel");
            var right = Control<TextBlock>("RightLevel");
            var waiting = Control<FrameworkElement>("WaitingStatusOverlay");
            var trace = Control<Polyline>("SpectrumTrace");
            Press(Control<Button>("PlayButton"));
            await StudioWindowContract.SeekPlayingHiFiAsync(sample => Control<Slider>("Progress").Value = sample / (double)reader.File.Rate,
                () => reader.Snapshot.Position, () => Reader() == reader && reader.Snapshot.IsPlaying,
                () => waiting.Visibility == Visibility.Collapsed && HasPeak(left) && HasPeak(right) && trace.Points.Count > 0,
                () => waiting.Visibility == Visibility.Visible && !HasPeak(left) && !HasPeak(right) && trace.Points.Count == 0, Until);
            StudioWindowContract.CheckPcmReselection(Control<Button>("RfSpectrumPcmBtn"), trace,
                Control<Polyline>("SpectrumPeakHold"), Press);
            long relocked = reader.Snapshot.Position;
            File.WriteAllText(Path.Combine(Evidence, "rf-seek.json"), JsonSerializer.Serialize(new { stereoRelockedAtSample = relocked }));
            Press(Control<Button>("PlayButton"));
            await Until(() => !reader.Snapshot.IsPlaying && Control<Button>("PlayButton").IsEnabled, "paused stereo after seek");
        }
    }

    private static string GenerateComposite(bool pal)
    {
        // The launcher owns this directory until the window and its last reader have exited.
        var directory = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_TEMP") ?? Evidence;
        var path = Path.Combine(directory, (pal ? "pal" : "ntsc") + "_20msps.s16");
        var signal = CompositeFixture.Generate(pal);
        using var stream = File.Create(path);
        for (int i = 0; i < 24; i++)
            stream.Write(MemoryMarshal.AsBytes(signal.AsSpan()));
        return path;
    }
}
