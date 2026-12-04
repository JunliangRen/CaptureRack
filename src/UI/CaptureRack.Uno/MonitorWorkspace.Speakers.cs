using System.Diagnostics;
using System.Text.Json;
using CaptureRack.Audio;
using CaptureRack.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    internal static string PreferencesPath => Environment.GetEnvironmentVariable("CAPTURERACK_UNO_PREFERENCES") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureRack", "Uno", "preferences.json");
    private readonly SettingsFile<UnoSpeakerPreferences> preferenceStore = UnoSpeakerPreferences.Store(PreferencesPath);
    private Task preferenceWrite = Task.CompletedTask;
    private UnoSpeakerPreferences? savedPreferences;
    private bool speakerReady;
    private SpeakerMonitor? speaker;
    private SpeakerPlaybackState? displayedSpeakerState;

    internal ISpeakerBackend SpeakerBackend { get; } = SpeakerBackends.Create();
    internal UnoSpeakerPreferences SpeakerPreferences { get; private set; } = new();

    private void LoadSpeakerPreferences()
    {
        try { SpeakerPreferences = preferenceStore.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine(ex);
        }
        savedPreferences = SpeakerPreferences;
        speakerReady = true;
        UpdateSpeakerRoutes();
        UpdateSpeakerStatus();
    }

    internal void RememberRfSettings(CaptureRack.App.RfSettings settings)
    {
        if (settings == SpeakerPreferences.Rf) return;
        SpeakerPreferences = SpeakerPreferences with { Rf = settings };
        SaveSpeakerPreferences();
    }

    internal void SetInspectorPinned(bool pinned)
    {
        SpeakerPreferences = SpeakerPreferences with { InspectorPinned = pinned };
        SaveSpeakerPreferences();
    }

    internal void SetAppearance(string theme, string language)
    {
        SpeakerPreferences = SpeakerPreferences with { Theme = theme, LanguageOverride = language };
        SaveSpeakerPreferences();
    }

    internal void SetSpeakerDevice(PlaybackDevice device)
    {
        if (device.Id == SpeakerPreferences.DeviceId) return;
        SpeakerPreferences = SpeakerPreferences with { DeviceId = device.Id, DeviceName = device.Name };
        speaker?.DeviceId = device.Id;
        if (camera is DesktopCameraInspector desktop) desktop.UpdateSpeakerDevice();
        if (camera is DeckLinkMonitorInput deckLink) deckLink.UpdateSpeakerDevice();
#if PORTABLE_FIREWIRE
        if (camera is global::CaptureRack.App.Views.FireWireCaptureView tape) tape.SetSpeakerDevice(device.Id);
#endif
        if (OperatingSystem.IsWindows()) PlaybackDevices.SelectedId = device.Id;
        SaveSpeakerPreferences();
    }

    internal void SaveSpeakerPreferences()
    {
        var snapshot = SpeakerPreferences;
        preferenceWrite = preferenceWrite.ContinueWith(_ =>
        {
            if (snapshot == savedPreferences) return;
            try
            {
                preferenceStore.Save(snapshot);
                savedPreferences = snapshot;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning("{0}", ex); }
        }, TaskScheduler.Default);
    }

    internal void SetListening(bool enabled)
    {
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorEnabled = enabled };
        speaker?.Enabled = enabled;
        camera?.SetAudioMonitor(enabled, SpeakerPreferences.AudioMonitorVolume);
        if (fullscreen) UpdateCommands();
        displayedSpeakerState = null;
        UpdateSpeakerStatus();
        SaveSpeakerPreferences();
    }

    internal void SetVolume(double gain)
    {
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorVolume = gain };
        speaker?.Volume = gain;
        camera?.SetAudioMonitor(SpeakerPreferences.AudioMonitorEnabled, gain);
        SaveSpeakerPreferences();
    }

    private void ScenarioChanged()
    {
        if (speakerReady)
        {
            SpeakerPreferences = SpeakerPreferences with { TestSignalScenario = TestInspector.SelectedScenarioTag };
            SaveSpeakerPreferences();
            UpdateSpeakerRoutes();
        }
        UpdateCommands();
    }

    private void UpdateSpeakerRoutes()
    {
        var channels = SourceChannels;
        var route = SpeakerPreferences.Route.ClampForChannels(channels);
        MonitorOptions.UpdateAudioMonitorRoute(channels, AudioChannelLayoutHelper.Detect(null, channels), route, (1 << (channels / 2)) - 1);
    }

    internal void SelectRoute(AudioMonitorRoute route)
    {
        SpeakerPreferences = SpeakerPreferences with { Route = route };
        if (session != null) session.MonitorRoute = route;
        camera?.SetAudioMonitorRoute(route);
        UpdateSpeakerRoutes();
        SaveSpeakerPreferences();
    }

    private void UpdateSpeakerStatus()
    {
        var state = (camera as DeckLinkMonitorInput)?.SpeakerState ?? speaker?.State ?? SpeakerPlaybackState.Off;
        if (state == displayedSpeakerState) return;
        displayedSpeakerState = state;
        var text = state switch
        {
            SpeakerPlaybackState.Playing => "Playing",
            SpeakerPlaybackState.Connecting => "Connecting to audio output…",
            SpeakerPlaybackState.Unavailable => "Audio output unavailable. Reconnecting…",
            _ => SpeakerPreferences.AudioMonitorEnabled ? "Waiting for preview" : "Muted"
        };
        ToolTipService.SetToolTip(AudioPanel, text);
    }

    private void CloseSpeaker()
    {
        speaker?.Dispose();
        speaker = null;
        UpdateSpeakerStatus();
    }
}
