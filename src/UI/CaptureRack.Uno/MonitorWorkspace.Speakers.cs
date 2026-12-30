using System.Diagnostics;
using CaptureRack.Audio;
using CaptureRack.Core.Settings;
using CaptureRack.Monitoring.Video;

namespace CaptureRack.Uno;

public sealed partial class MonitorWorkspace
{
    internal static string PreferencesPath => Environment.GetEnvironmentVariable("CAPTURERACK_UNO_PREFERENCES") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureRack", "Uno", "preferences.json");
    private readonly SettingsFile<UnoSpeakerPreferences> preferenceStore = UnoSpeakerPreferences.Store(PreferencesPath);
    private readonly SettingsWriteQueue<UnoSpeakerPreferences> preferenceWrites;
    internal event Action<string?>? PreferenceWriteStatus;
    private UnoSpeakerPreferences? savedPreferences;
    private string? readError;
    internal string? PreferenceReadError => Volatile.Read(ref readError);
    private bool restoringUnreadableProfile;
    private bool speakerReady;
    private SpeakerMonitor? speaker;

    internal SpeakerListening Listening { get; } = new();
    internal ISpeakerBackend SpeakerBackend { get; } = SpeakerBackends.Create();
    internal UnoSpeakerPreferences SpeakerPreferences { get; private set; } = new();

    private void LoadSpeakerPreferences()
    {
        var result = preferenceStore.LoadForStartup();
        SpeakerPreferences = result.Profile;
        scopeSelection = VideoScopeSelection.From(result.Profile);
        readError = result.Error?.Message;
        restoringUnreadableProfile = readError != null;
        Listening.CaptureEnabled = SpeakerPreferences.AudioMonitorEnabled;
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

    internal void FinishPreferenceRestore()
    {
        if (!restoringUnreadableProfile) return;
        savedPreferences = SpeakerPreferences;
        restoringUnreadableProfile = false;
    }

    internal void SaveSpeakerPreferences()
    {
        if (!speakerReady || restoringUnreadableProfile) return;
        if (SpeakerPreferences.WorkspaceLayout != LayoutSelection.DefaultTag ||
            SpeakerPreferences.SplitPreviewRatio != LayoutSelection.SavedRatio)
            SpeakerPreferences = SpeakerPreferences with
            {
                WorkspaceLayout = LayoutSelection.DefaultTag,
                SplitPreviewRatio = LayoutSelection.SavedRatio
            };
        preferenceWrites.Enqueue(SpeakerPreferences);
    }

    private void WritePreferences(UnoSpeakerPreferences snapshot)
    {
        if (snapshot == savedPreferences) return;
        preferenceStore.Save(snapshot);
        savedPreferences = snapshot;
        if (Interlocked.Exchange(ref readError, null) != null) ReportPreferenceWrite(null);
    }

    private void ReportPreferenceWrite(Exception? error)
    {
        if (error != null) Trace.TraceWarning("{0}", error);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) PreferenceWriteStatus?.Invoke(error?.Message);
        });
    }

    internal void ToggleListening(bool rfAudio)
    {
        Listening.Toggle(rfAudio);
        if (rfAudio) return;
        bool enabled = Listening.CaptureEnabled;
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorEnabled = enabled };
        speaker?.Enabled = enabled;
        camera?.SetAudioMonitor(enabled, SpeakerPreferences.AudioMonitorVolume);
        if (fullscreen || externalPreview != null) UpdateCommands();
        UpdateSpeakerStatus();
        SaveSpeakerPreferences();
    }

    internal void SetVolume(double gain)
    {
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorVolume = gain };
        speaker?.Volume = gain;
        camera?.SetAudioMonitor(SpeakerPreferences.AudioMonitorEnabled, gain);
        if (fullscreen || externalPreview != null) UpdateCommands();
        UpdateSpeakerStatus();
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

    private StereoLevels? monitorLevels;

    private void ResetMonitorAudio()
    {
        monitorLevels = null;
        ClearSpectrum();
        AudioPanel.Reset();
        UpdateSpeakerRoutes();
    }

    private void ShowMonitorLevels(StereoLevels? levels)
    {
        if (levels == null) return;
        if (!ReferenceEquals(monitorLevels, levels))
        {
            var channelsChanged = monitorLevels?.ChannelCount != levels.ChannelCount;
            monitorLevels = levels;
            AudioPanel.UpdateLevels(levels, StudioLabels.Culture, SpeakerPreferences.Route);
            UpdateSpeakerRoutes();
            if (channelsChanged && (fullscreen || externalPreview != null)) UpdateCommands();
        }
        if (AudioPanel.Visibility == Microsoft.UI.Xaml.Visibility.Visible) AudioPanel.StepBallistics();
    }

    private void UpdateSpeakerRoutes() =>
        MonitorOptions.UpdateAudioMonitorRoute(monitorLevels, SpeakerPreferences.Route, AudioPanel.ActivePairMask, SourceChannels);

    internal void SelectRoute(AudioMonitorRoute route)
    {
        if (displayedSpectrum is { } previous && previous.MonitorRoute != route.ClampForChannels(previous.ChannelCount))
            ClearSpectrum();
        SpeakerPreferences = SpeakerPreferences with { Route = route };
        if (session != null) session.MonitorRoute = route;
        camera?.SetAudioMonitorRoute(route);
        AudioPanel.SetMonitorRoute(route);
        UpdateSpeakerRoutes();
        if (fullscreen || externalPreview != null) UpdateCommands();
        SaveSpeakerPreferences();
    }

    private void UpdateSpeakerStatus() =>
        AudioPanel.ShowSpeakerStatus(SpeakerPreferences.AudioMonitorEnabled, SpeakerPreferences.AudioMonitorVolume,
            camera?.SpeakerState ?? speaker?.State ?? SpeakerPlaybackState.Off);

    private void CloseSpeaker()
    {
        speaker?.Dispose();
        speaker = null;
        UpdateSpeakerStatus();
    }
}
