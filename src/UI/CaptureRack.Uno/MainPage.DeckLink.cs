using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;

namespace CaptureRack.Uno;

public sealed partial class MainPage
{
    private static bool UnixDeckLinkAvailable => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    private readonly global::CaptureRack.App.Views.DeckLinkInspectorView DeckLinkInspector = new();
    private DeckLinkMonitorInput? deckLinkInput;
    private UnixDeckLinkCatalog? deckLinkCatalog;
    private bool DeckLinkReady => selectedSource == StudioSourceCatalog.DeckLink && UnixDeckLinkAvailable &&
        !scanningDeckLink && DeckLinkInspector.SelectedDevice != null;
    private string deckLinkStatus = "CheckingDevices";
    private bool scanningDeckLink;

    private void BindDeckLinkInspector()
    {
        DeckLinkCatalogInspector.Content = DeckLinkInspector;
        deckLinkInput = new(DeckLinkInspector, MonitorContent.SpeakerBackend, () => MonitorContent.SpeakerPreferences.DeviceId,
            () => $"Blackmagic DeckLink API {DeckLinkVersion()}");
        DeckLinkInspector.BindModeDetection(UnixDeckLinkCapture.GetLockedVideoInputMode,
            () => DeckLinkReady && !closing && !deckLinkInput.IsCapturing, (mode, changed) =>
            {
                if (!changed) return;
                DeckLinkInspector.UpdateBitrateBadge(mode);
                MonitorContent.RefreshDeckLinkSelection();
            });
        deckLinkInput.StateChanged += (_, _) =>
        {
            DeckLinkInspector.UpdateModeDetection();
            if (selectedSource == StudioSourceCatalog.DeckLink) UpdateInspectorNotice();
        };
        DeckLinkInspector.VancScanRequested += async (_, _) =>
        {
            Task Scan() => DeckLinkInspector.RunVancScanAsync(UnixDeckLinkCapture.ScanVanc, () => closing, RenderDeckLinkCatalog);
            if (!closing && runningQc == null && deckLinkInput.CanChangeFormat)
                deckLinkInput.RequestPreviewRestart(Scan);
            else if (DeckLinkInspector.ActiveVancScan != null ||
                (DeckLinkReady && !closing && runningQc == null && MonitorContent.CanSwitchSource))
                await Scan();
        };
        DeckLinkInspector.RefreshDevicesRequested += (_, _) => _ = RefreshDeckLinkCatalog();
        void SaveSelection(object? sender, EventArgs args)
        {
            if (scanningDeckLink || closing || selectedSource != StudioSourceCatalog.DeckLink) return;
            RenderDeckLinkCatalog();
            var preferences = MonitorContent.SpeakerPreferences;
            var settings = DeckLinkInspector.ExportSettings(preferences.DeckLink ?? new());
            if (settings != preferences.DeckLink)
                MonitorContent.SetDisplayPreferences(preferences with { DeckLink = settings });
            UpdateInspectorNotice();
        }
        void ReopenAndSave(object? sender, EventArgs args)
        {
            deckLinkInput.RequestPreviewRestart();
            SaveSelection(sender, args);
        }
        DeckLinkInspector.SelectionChanged += ReopenAndSave;
        DeckLinkInspector.AudioChannelsChanged += SaveSelection;
        DeckLinkInspector.AudioFormatChanged += SaveSelection;
        DeckLinkInspector.VideoFormatChanged += ReopenAndSave;
        DeckLinkInspector.AnalogSettingsChanged += ReopenAndSave;
        DeckLinkInspector.VancSettingsChanged += ReopenAndSave;
    }

    private string DeckLinkVersion() => deckLinkCatalog?.ApiVersion is { } v
        ? DeckLinkCapture.FormatApiVersion(v) : "";

    private async Task RefreshDeckLinkCatalog()
    {
        if (scanningDeckLink || closing || DeckLinkInspector.ActiveVancScan != null || deckLinkInput?.IsCapturing == true) return;
        scanningDeckLink = true;
        deckLinkStatus = "CheckingDevices";
        RenderDeckLinkCatalog();
        var saved = MonitorContent.SpeakerPreferences.DeckLink ?? new();
        try
        {
            var catalog = await Task.Run(UnixDeckLinkCatalog.Discover);
            if (closing) return;
            deckLinkCatalog = catalog;
            var inputs = catalog.Inputs.Select(i => i.Device).Where(d => d.HasVideoInput).ToArray();
            deckLinkStatus = catalog.ApiVersion == null ? "DeckLinkDriverUnavailable" :
                inputs.Length == 0 ? "NoDevice" : "DeckLinkCatalog";
            var first = saved.DeviceId == null && saved.DeviceName == null ? inputs.FirstOrDefault() : null;
            DeckLinkInspector.SetFormats(saved.VideoFormat, saved.AudioFormat);
            DeckLinkInspector.SetDevices(inputs, saved.DeviceId, saved.DeviceName,
                saved.VideoSource ?? first?.VideoSources.FirstOrDefault(v => v.Name == first.VideoInput)?.Id,
                saved.AudioSource ?? first?.AudioSources.FirstOrDefault(a => a.Name == first.AudioInput)?.Id,
                saved.ModeSelected, saved.ModeId);
            DeckLinkInspector.SetFormats(saved.VideoFormat, saved.AudioFormat, saved.AudioChannels);
            DeckLinkInspector.RestoreAnalogSettings(saved.AnalogNtscIre, saved.AnalogComponentLevel, saved.AnalogAudioLevel,
                saved.AnalogAudioGainOverride, saved.AnalogAudioGainLeftDb, saved.AnalogAudioGainRightDb, saved.AnalogAudioGainLinked);
            DeckLinkInspector.RestoreVancSettings(saved.VancInput);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("DeckLink device scan: {0}", ex);
            if (closing) return;
            deckLinkCatalog = null;
            deckLinkStatus = "ScanFailed";
            DeckLinkInspector.SetDevices(null, null, null, null, null, false, null);
        }
        finally
        {
            scanningDeckLink = false;
            if (!closing) RenderDeckLinkCatalog();
        }
    }

    private void RenderDeckLinkCatalog()
    {
        DeckLinkInspector.UpdateModeDetection();
        if (selectedSource != StudioSourceCatalog.DeckLink || !UnixDeckLinkAvailable) return;
        if (DeckLinkReady)
        {
            DeckLinkCatalogInspector.Content = null;
            MonitorContent.SelectMediaInput(StudioSourceCatalog.DeckLink, deckLinkInput, DeckLinkInspector);
        }
        else
        {
            MonitorContent.SelectMediaInput(null);
            DeckLinkCatalogInspector.Content = DeckLinkInspector;
        }
        UpdateMonitorPresentation();
        if (deckLinkInput?.IsCapturing == true) return;
        DeckLinkInspector.UpdateEnabledState(!scanningDeckLink && DeckLinkInspector.ActiveVancScan == null, false, null);
        MonitorContent.RefreshDeckLinkSelection();
        var route = DeckLinkInspector.SelectedVideoSource;
        DeckLinkInspector.UpdateBitrateBadge(deckLinkInput?.Mode);
        string badge = deckLinkStatus;
        if (deckLinkStatus == "DeckLinkCatalog" && DeckLinkInspector.SelectedDevice is { } device)
        {
            var locked = deckLinkCatalog?.Inputs.FirstOrDefault(i => i.Device == device)?.LockFor(route);
            badge = locked switch { true => "DeckLinkInputLocked", false => "NoInputSignal", _ => badge };
        }
        var hint = deckLinkStatus switch
        {
            "NoDevice" => "ConnectDevice",
            "CheckingDevices" => "CheckingDeckLink",
            "ScanFailed" or "DeckLinkDriverUnavailable" => deckLinkStatus,
            _ => "DeckLinkCatalogHint"
        };
        SourceInfoStage.Bind(StudioSourceCatalog.DeckLink, StudioLabels.Get,
            badge == "DeckLinkDriverUnavailable" ? "DeckLinkUnavailable" : badge,
            new WorkspaceCapabilities(false, false, false, false, false, false, false, false, false),
            null, hint, "StudioReturnTestSignal");
    }
}
