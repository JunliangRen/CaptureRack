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
    private readonly SettingsFile<UnoSpeakerPreferences> preferenceStore = UnoSpeakerPreferences.Store(
        Environment.GetEnvironmentVariable("CAPTURERACK_UNO_PREFERENCES") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureRack", "Uno", "preferences.json"));
    private Task preferenceWrite = Task.CompletedTask;
    private UnoSpeakerPreferences? savedPreferences;
    private bool updatingSpeakerControls = true;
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
        SpeakerMute.IsChecked = !SpeakerPreferences.AudioMonitorEnabled;
        SpeakerVolume.Value = SpeakerPreferences.AudioMonitorVolume * 100;
        updatingSpeakerControls = false;
        UpdateSpeakerRoutes();
        UpdateSpeakerStatus();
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

    private void SpeakerFlyout_Closed(object sender, object e) => SaveSpeakerPreferences();

    private void SpeakerMute_Click(object sender, RoutedEventArgs e) => SetListening(SpeakerMute.IsChecked != true);

    internal void SetListening(bool enabled)
    {
        SpeakerMute.IsChecked = !enabled;
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorEnabled = enabled };
        speaker?.Enabled = enabled;
        displayedSpeakerState = null;
        UpdateSpeakerStatus();
    }

    private void SpeakerVolume_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (updatingSpeakerControls) return;
        var gain = e.NewValue / 100;
        SpeakerPreferences = SpeakerPreferences with { AudioMonitorVolume = gain };
        speaker?.Volume = gain;
    }

    private void Scenario_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingSpeakerControls) UpdateSpeakerRoutes();
        UpdateCommands();
    }

    private void UpdateSpeakerRoutes()
    {
        var channels = Scenario.SelectedIndex == 2 ? 8 : 2;
        var route = SpeakerPreferences.Route.ClampForChannels(channels);
        var routes = Enumerable.Range(0, channels / 2)
            .Select(pair => AudioChannelLayoutHelper.PairCompactLabel(pair, channels)).ToList();
        if (channels > 2) routes.Add("Stereo downmix");
        updatingSpeakerControls = true;
        SpeakerRoute.ItemsSource = routes;
        SpeakerRoute.SelectedIndex = route.Mode == AudioMonitorMode.Downmix ? routes.Count - 1 : route.PairIndex;
        SpeakerRoute.IsEnabled = channels > 2;
        updatingSpeakerControls = false;
    }

    private void SpeakerRoute_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSpeakerControls || Scenario.SelectedIndex != 2 || SpeakerRoute.SelectedIndex < 0) return;
        var route = SpeakerRoute.SelectedIndex == SpeakerRoute.Items.Count - 1
            ? AudioMonitorRoute.Downmix : AudioMonitorRoute.Pair(SpeakerRoute.SelectedIndex);
        SpeakerPreferences = SpeakerPreferences with { Route = route };
        session?.MonitorRoute = route;
    }

    private void UpdateSpeakerStatus()
    {
        var state = speaker?.State ?? SpeakerPlaybackState.Off;
        if (state == displayedSpeakerState) return;
        displayedSpeakerState = state;
        SpeakerStatus.Text = state switch
        {
            SpeakerPlaybackState.Playing => "Playing",
            SpeakerPlaybackState.Connecting => "Connecting to audio output…",
            SpeakerPlaybackState.Unavailable => "Audio output unavailable. Reconnecting…",
            _ => SpeakerPreferences.AudioMonitorEnabled ? "Waiting for preview" : "Muted"
        };
    }

    private void CloseSpeaker()
    {
        speaker?.Dispose();
        speaker = null;
        UpdateSpeakerStatus();
    }
}
