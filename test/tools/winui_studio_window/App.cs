using Microsoft.UI.Xaml;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace CaptureRack.App;

public partial class App : Application
{
    private Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var evidence = Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_CHECK")!;
        Directory.CreateDirectory(evidence);
        UnhandledException += (_, failure) => File.WriteAllText(Path.Combine(evidence, "unhandled.txt"), failure.Exception.ToString());
        bool rf = Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_RF") == "1";
        var profile = Path.Combine(evidence, "settings.json");
        if (Environment.GetEnvironmentVariable("CAPTURERACK_ENCODING_RESTART") != "load")
            File.WriteAllText(profile, Environment.GetEnvironmentVariable("CAPTURERACK_STUDIO_BAD_SETTINGS") == "1" ? "{" : JsonSerializer.Serialize(new
            {
                CaptureBackendId = rf ? "windows.signalcapture" : "builtin.test-signal", Rf = new { DeviceKey = "rf:playback" }, DeckLink = new { }, OutputFolder = evidence,
                LanguageOverride = Environment.GetEnvironmentVariable("CAPTURERACK_CAPTURE_LANGUAGE") ?? "en", WorkspaceLayout = "Focus"
            }));
        // Isolate all settings reads and deferred saves without changing production configuration.
        var store = typeof(CaptureSettingsStore).GetField("Store", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        store.GetType().GetField("filePath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(store, profile);
        var main = new MainWindow();
        bool sawCloseRequest = false;
        main.AppWindow.Closing += (_, _) => sawCloseRequest = true;
        main.Closed += (_, _) =>
        {
            var error = Path.Combine(evidence, "error.txt");
            if (!sawCloseRequest && !File.Exists(error))
                File.WriteAllText(error, "The window closed without running the operator's close handler.");
        };
        window = main;
        main.Activate();
        if (rf) main.CheckRfWindow(evidence);
        else main.CheckStudioWindow(evidence);
    }
}
