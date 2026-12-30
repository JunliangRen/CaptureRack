using CaptureRack.Monitoring.Session;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Rf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VHSDecode.Preview;

namespace CaptureRack.Uno;

public sealed partial class RfFileWorkspace
{
    private RfFieldInspection? held;
    private readonly RfInspectionRequests inspections = new();
    internal bool InspectionPending => inspections.IsPending;
    private bool stepping;
    private bool CanInspect => !receiverMode && !closed && FileReader is { Snapshot.IsPlaying: false }
        && selectedMode is { Options.AudioTrack: not PreviewAudioTrack.VhsHiFi };

    private async Task PauseForInspectionAsync(RfFileMonitorSession active)
    {
        playGeneration++;
        // A selection made in the same turn must retire the old field before pause captures it.
        decoders.ApplyPendingSwitch();
        var mode = selectedMode;
        var pair = !pictureContinuity.AwaitingReplacement && selectedLayout is (WorkspaceLayoutMode.Focus or WorkspaceLayoutMode.Split)
            ? decodedFrame?.SourceTag as RfPreviewDecoder.FieldPair : null;
        await active.PauseAsync();
        if (active != FileReader || closed) return;
        RetireDecoder(clearPicture: false, pausing: true);
        if (!CanInspect) return;
        if (pair == null || selectedMode != mode) await InspectAsync();
        else
        {
            held = new(pair, SelectedFieldMode);
            await active.SeekAsync(held.Position(active.File));
            await InspectAsync(held);
        }
    }

    private void RepaintHeld(bool changeFieldView = false)
    {
        // An in-flight seek or step owns the destination. It will render with the latest display options.
        if (!CanInspect || InspectionPending || HasSeekTarget) return;
        if (changeFieldView) _ = InspectAsync(held is null ? null : held with { Mode = SelectedFieldMode });
        else if (held != null) _ = InspectAsync(held);
    }

    private async Task InspectAsync(RfFieldInspection? selection = null, bool? forward = null)
    {
        if (!CanInspect || FileReader is not { } active || selectedMode is not { Options: var options }) return;
        using var request = inspections.Begin(lifetime.Token);
        var token = request.Token;
        long target = active.Snapshot.Position;
        int fieldView = SelectedFieldMode;
        bool full = Raster.SelectedIndex == 1;
        var filter = display.Deinterlace;
        bool renderScopes = instrumentLayout.ShowsLuma;
        var scope = scopeSelection;
        try
        {
            var (next, moved) = await request.ResolveAsync(active.File, options, target, fieldView, selection, forward);
            if (!request.IsCurrent || active != FileReader || !CanInspect) return;
            if (next == null)
            {
                ClearInspection();
                SetFileDecoderError(fileDecoderError, missingField: true);
                return;
            }
            using var feed = await request.RenderAsync(next, full, filter, renderScopes ? scope : null);
            if (!request.IsCurrent || active != FileReader || !CanInspect) return;
            PreviewFrame? picture = null;
            if (!feed.TryTakeLatest(ref picture) || picture == null)
            {
                ClearInspection();
                SetFileDecoderError(fileDecoderError, missingField: true);
                return;
            }
            if (moved) await active.SeekAsync(next.Position(active.File));
            if (!request.IsCurrent || active != FileReader || !CanInspect) return;
            held = next;
            if (fieldView != SelectedFieldMode)
            {
                await InspectAsync(next with { Mode = SelectedFieldMode });
                return;
            }
            if (moved)
            {
                DecoderToolbar.EnterTemporaryFieldHold(next.Mode);
            }
            if (full != (Raster.SelectedIndex == 1) || filter != display.Deinterlace ||
                (instrumentLayout.ShowsLuma && (!renderScopes || scope != scopeSelection)))
            {
                await InspectAsync(next);
                return;
            }
            if (renderScopes) feed.VisitScopes(PaintVideoScopes);
            decodedFrame = picture;
            pictureContinuity.Presented(Environment.TickCount64);
            PictureHud.ShowFrame(picture, feed.PresentedSequence, StudioLabels.Get, StudioLabels.Culture);
            PictureHud.Visibility = Visibility.Visible;
            MonitorOptions.Scan.Observe(picture.IsInterlaced);
            if (IdlePreview.Visibility == Visibility.Visible) IdlePreview.SetStatus(false, false);
            MonitorWorkspace.PaintPixels(DecodedPicture, picture.Pixels, picture.Width, picture.Height);
            DrawSignalLine();
            FitDecodedPicture();
            if (moved || noLockedField) SetFileDecoderError(null);
            ShowPlaybackStatus(active.Snapshot);
            ShowPosition(active.Snapshot.Position);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCurrent && !closed && active == FileReader)
            {
                var message = ex.GetBaseException().Message;
                ClearInspection();
                SetFileDecoderError(message);
            }
        }
        finally
        {
            if (!closed) UpdateCommands();
        }
    }

    private void ClearInspection(string receiverStatus = "")
    {
        DecoderToolbar.ExitTemporaryFieldHold();
        held = null;
        decodedFrame = null;
        PictureHud.Caption = null;
        MonitorOptions.Scan.Observe(null);
        ClearVideoScopes();
        UpdatePlaceholder();
        DecodedPicture.Source = null;
        if (ScopeSignal is not (RfScopeSignal.Input or RfScopeSignal.Spectrum)) DecodedTrace.Points.Clear();
        ScopeReading.Text = "";
        MonitorOptions.SetNtscGuideAvailable(false);
        PictureLayers.ClearGuides();
        if (receiverMode) DecoderStatus.Text = receiverStatus;
    }

    private async void Step_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenFile || stepping || FileReader is not { } active) return;
        stepping = true;
        UpdateCommands();
        try
        {
            if (active.Snapshot.IsPlaying) await PauseForInspectionAsync(active);
            if (active == FileReader && !closed) await InspectAsync(held, sender == NextField);
        }
        catch (Exception ex)
        {
            if (!closed && active == FileReader)
            {
                SetFileDecoderError(ex.GetBaseException().Message);
            }
        }
        finally { stepping = false; if (!closed) RefreshNow(); }
    }

    private async void WholeFrame_Click(object sender, RoutedEventArgs e)
    {
        if (held == null || stepping || !DecoderToolbar.ExitTemporaryFieldHold()) return;
        await InspectAsync(held with { Mode = SelectedFieldMode });
    }

    internal bool CanEnterFullscreen => StudioShortcutPolicy.CanEnterFullscreen(instrumentLayout.Mode, HasDecodedVideo);
    internal Action? ToggleFullscreen { get; set; }
    private bool fullscreen;
    internal void SetFullscreen(bool enabled)
    {
        if (fullscreen == enabled) return;
        fullscreen = enabled;
        FullscreenBar.SetActive(enabled);
        MonitorViewport.MonitorPicture.SetFullscreen(enabled);
        if (receiverMode) UpdateReceiverCommands(); else UpdateCommands();
        Toolbar.Visibility = TransportFooter.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        FileTransport.Visibility = receiverMode || enabled ? Visibility.Collapsed : Visibility.Visible;
        UpdateInstrument();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullScreenButton, StudioLabels.Get(enabled ? "ExitPreviewFullScreen" : "PreviewFullScreen"));
    }
}
