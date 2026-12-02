using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private string statusTitle = "Idle";
    private string signalDotBrushKey = "StudioTextMutedBrush";
    private Func<string>? statusMessage;
    private string? sdkVersion;
    private CaptureStats? displayedStats;
    private PreviewCaption? previewCaption;
    private CaptureAudioInfo? previewAudio;

    private void ApplyWorkspaceLanguage()
    {
        Navigation.SetLabels(L("CaptureModeTab"), L("QcCenterTab"));
        SourceRackHeading.Text = L("SourceRackHeading");
        LayoutSegmentTrack.ApplyLanguage(L);

        ScopeScaleCodeBtn.Content = L("ScopeScaleCode");
        ToolTipService.SetToolTip(ScopeLumaBtn, L("LumaHeading"));
        ToolTipService.SetToolTip(ScopeParadeBtn, L("RgbParadeHeading"));
        ToolTipService.SetToolTip(SplitResizeHandle, L("SplitResizeTooltip"));

        SplitRightSwitcher.ApplyLanguage(L);
        EventsToolbar.ApplyLanguage(L);
        ToolTipService.SetToolTip(ToggleInspectorButton, L("Capture"));
        ToolTipService.SetToolTip(PinInspectorButton, L("PinInspector"));
        ToolTipService.SetToolTip(CloseInspectorButton, L("CloseInspector"));

        AutomationProperties.SetName(PreviewImage, L("PreviewImage"));
        UpdatePreviewFullscreenIcon();
        AutomationProperties.SetName(VectorPlot, L("VectorPlot"));
        AutomationProperties.SetName(SpectrumBody.SpectrumPlot, L("AudioSpectrum"));
        AutomationProperties.SetName(EventsBody.EventList, L("EventTimeline"));
        ToolTipService.SetToolTip(RecordingElapsed, L("ElapsedHelp"));

        PreviewPlaceholderText.Text = L(LiveMediaSource?.PreviewHint ?? "WaitingPreview");
        PreviewPlaceholderHint.Text = LiveMediaSource is null ? L("PreviewBeforeRecording") : "";
        PlaceholderStartLabel.Text = L("StartPreview");
        VectorAxes.Text = L("VectorAxes");

        RenderCaptureActions();
        RelocalizeQcHistory();
        QcCenterPage.ApplyLanguage(L, settingsCulture);
        RenderSourceRackList();

        if (qcStop is not null)
            FooterQcStageText.Text = activeQcStage is { } stage ? L($"Qc{stage}") : L("QcStarting");
        else if (BackgroundQcPendingCount > 0)
            FooterQcStageText.Text = BackgroundQcLabel;

        RenderApiVersion();
        RenderStatus();
        RenderPreviewCaption();
        RenderPreviewAudioCaption();
        RenderQcSummaryBadge();
        RenderCounts(HasLiveCapture ? displayedStats : null);
        RefreshLocalizedMonitoring();
        SyncFullscreenPreviewWindow();
    }

    private void RelocalizeQcHistory()
    {
        if (qcHistory.Entries.Count == 0)
            return;

        qcHistory.TransformAll(entry => entry.Relocalize(L, settingsCulture));

        if (latestQcEntry is not null && qcHistory.Find(latestQcEntry.Id) is { } updatedLatest)
            latestQcEntry = updatedLatest;

        var displayedId = QcCenterPage.DisplayedEntry?.Id;
        if (displayedId is { } id && qcHistory.Find(id) is { } updatedDisplayed)
            QcCenterPage.RenderEntry(updatedDisplayed);
        QcCenterPage.RenderHistory(qcHistory.Entries, displayedId);
    }

    private void RenderStatus()
    {
        SignalStatus.Title = L(statusTitle);
        SignalStatus.Message = statusMessage?.Invoke() ?? L("SelectInputs");
        StatusFileName.Text = Path.GetFileName(statusFilePath) ?? "";
        StatusFileName.Visibility = statusFilePath is not null &&
            QcPresentationHelper.ShouldShowStatusFileName(IsCaptureRecording, qcStop is not null, statusTitle)
            ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(StatusFileName, statusFilePath);
        RenderCompactStatus();
    }

    private void RenderCaptureActions()
    {
        var previewActive = IsCaptureInputActive;
        var recordingActive = IsCaptureRecording && qcStop is null;
        var finalizing = (recordingTransition && qcStop is null) || LiveMediaSource?.IsFinalizing == true;

        bool playback = IsRfActive && rfInspector.IsPlayback;
        var captureOnly = LiveMediaSource is { HasPreview: false };
        var previewLabel = L(playback ? previewActive ? "RfPause" : "RfPlay" : captureOnly
            ? previewActive ? "DsStopInput" : "DsStartInput"
            : previewActive ? "StopPreview" : "StartPreview");
        CaptureCommands.ShowActions(previewLabel, L(recordingActive ? "StopRecording" : "StartRecording"),
            previewActive, recordingActive, finalizing, playback);
        PlaceholderStartLabel.Text = previewLabel;

        FooterFinalizingPill.Visibility = finalizing && qcStop is null ? Visibility.Visible : Visibility.Collapsed;
        FooterFinalizingSpinner.IsActive = FooterFinalizingPill.Visibility == Visibility.Visible;
        if (FooterFinalizingPill.Visibility == Visibility.Visible)
        {
            FooterFinalizingText.Text = LiveMediaSource is { IsFinalizing: true } media && !string.IsNullOrWhiteSpace(media.RecordingDetail)
                ? media.RecordingDetail!
                : L(statusTitle is "StartingRecording" or "FinalizingMov" or "StopRecording" ? statusTitle : "QcFinishing");
        }

        ToolTipService.SetToolTip(CancelQcButton, L("CancelQc"));
        AutomationProperties.SetName(CancelQcButton, L("CancelQc"));

        SyncFullscreenPreviewWindow();
    }

    private void RenderCompactStatus()
    {
        var recordingWithoutInput = recordingClock.IsRunning && liveSignal == VideoSignal.NoInput;
        var severity = recordingWithoutInput ? InfoBarSeverity.Warning : SignalStatus.Severity;
        var dotBrush = severity switch
        {
            InfoBarSeverity.Error => ThemeBrush("StudioDangerBrush"),
            InfoBarSeverity.Warning => ThemeBrush("StudioCautionBrush"),
            InfoBarSeverity.Success => ThemeBrush("StudioSignalLockBrush"),
            _ => ThemeBrush("StudioInfoBrush")
        };

        StatusDot.Fill = dotBrush;
        StatusTitleText.Text = recordingWithoutInput ? L("NoInputSignal") : SignalStatus.Title;
        AutomationProperties.SetName(StatusDetailsButton, StatusTitleText.Text);
        ToolTipService.SetToolTip(StatusDetailsButton, recordingWithoutInput ? L("RecordingNoInput") : SignalStatus.Message);

        if (IsRfActive)
        {
            var (rfDotKey, rfLabelKey, rfSoftKey) = ResolveRfStageBadge();
            signalDotBrushKey = rfDotKey;
            StageSignalDot.Fill = ThemeBrush(signalDotBrushKey);
            StageSignalText.Text = L(rfLabelKey);
            StageSignalBadge.Background = ThemeBrush(rfSoftKey);
        }
        else if (IsCaptureInputActive)
        {
            var isLocked = liveSignal == VideoSignal.Present;
            signalDotBrushKey = isLocked
                ? "StudioSignalLockBrush"
                : liveSignal == VideoSignal.NoInput
                    ? "StudioCautionBrush"
                    : "StudioInfoBrush";
            StageSignalDot.Fill = ThemeBrush(signalDotBrushKey);
            StageSignalText.Text = L(isLocked ? "VideoLocked" :
                liveSignal == VideoSignal.NoInput ? "VideoUnlocked" : "WaitingFrames");
            StageSignalBadge.Background = ThemeBrush(isLocked ? "StudioSignalLockSoftBrush" :
                liveSignal == VideoSignal.NoInput ? "StudioCautionSoftBrush" : "StudioNeutralPillBrush");
        }
        else
        {
            signalDotBrushKey = "StudioTextMutedBrush";
            StageSignalDot.Fill = ThemeBrush(signalDotBrushKey);
            StageSignalText.Text = L("Idle");
            StageSignalBadge.Background = ThemeBrush("StudioNeutralPillBrush");
        }
        SyncFullscreenPreviewWindow();
    }

    private void RenderPreviewCaption()
    {
        if (previewCaption is { } caption)
        {
            PreviewHudPill.Show(caption.NoInput, caption.Width, caption.Height, caption.Format, caption.ScanMode, caption.Frames,
                L, settingsCulture, previewFrame?.FilterError);
        }
    }

    private void SetPreviewAudio(CaptureAudioInfo? audio)
    {
        if (audio == previewAudio)
            return;
        previewAudio = audio;
        RenderPreviewAudioCaption();
    }

    private void RenderPreviewAudioCaption()
    {
        PreviewAudioDetail.Visibility = previewAudio is null ? Visibility.Collapsed : Visibility.Visible;
        if (previewAudio is not { } audio)
            return;
        var depth = audio.BitDepth is { } bits ? LocalFormat("PreviewAudioBitDepth", bits) : LocalFormat("PreviewAudioBitDepth", "—");
        var rate = audio.SampleRateHz is { } hz ? LocalFormat("PreviewAudioSampleRate", (hz / 1000d).ToString("0.###", settingsCulture))
            : LocalFormat("PreviewAudioSampleRate", "—");
        var channels = LocalFormat("PreviewAudioChannels", audio.Channels?.ToString(settingsCulture) ?? "—");
        var bitrate = audio.BitRate is { } bps ? (audio.BitRateEstimated ? "≈" : "") + (bps / 1000d).ToString("N0", settingsCulture)
            : "—";
        PreviewAudioDetail.Text = LocalFormat("PreviewAudioDetail", L("PreviewAudioHeading"), audio.Codec, depth, rate,
            channels, LocalFormat("PreviewAudioBitRate", bitrate));
    }

    private void RenderCounts(CaptureStats? stats)
    {
        var metrics = IsRfActive ? RfTelemetry() : LiveMediaSource is { } media ? BuildDecodedMediaTelemetry(media) :
            stats is not null && activeModule is (DeckLinkWorkspaceModule or TestSignalWorkspaceModule)
                ? DeckLinkWorkspaceModule.BuildVideoTelemetry(stats, displayedPreviewSkips, L, settingsCulture)
                : activeModule.BuildIdleTelemetry(L);
        TelemetryStrip.Show(metrics);
    }

    private void RenderQcSummaryBadge()
    {
        QcResultsLabel.Text = L("QcResults");
        if (latestQcEntry is not { } entry)
            return;

        if (entry.Warnings.Count > 0)
            QcResultsLabel.Text = entry.Warnings.Count == 1 ? L("QcOneWarning") : LocalFormat("QcWarningCount", entry.Warnings.Count);
        else
            QcResultsLabel.Text = L(entry.TitleKey);

        var (toneSoft, toneSolid) = entry.Severity switch
        {
            TelemetrySeverity.Normal => ("StudioSignalLockSoftBrush", "StudioSignalLockBrush"),
            TelemetrySeverity.Info => ("StudioInfoSoftBrush", "StudioInfoBrush"),
            TelemetrySeverity.Caution => ("StudioCautionSoftBrush", "StudioCautionBrush"),
            _ => ("StudioDangerSoftBrush", "StudioDangerBrush")
        };

        QcResultsDot.Fill = ThemeBrush(toneSolid);
        QcResultsButton.Background = ThemeBrush(toneSoft);
        QcResultsButton.BorderBrush = ThemeBrush(toneSolid);
    }

    private readonly record struct PreviewCaption(bool NoInput, int Width, int Height, string Format, PreviewScanMode ScanMode, long Frames);
}
