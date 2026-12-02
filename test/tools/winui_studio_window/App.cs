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
        var profile = Path.Combine(evidence, "settings.json");
        File.WriteAllText(profile, JsonSerializer.Serialize(new
        {
            CaptureBackendId = "builtin.test-signal", DeckLink = new { }, OutputFolder = evidence,
            LanguageOverride = "en", WorkspaceLayout = "Focus"
        }));
        // Isolate all settings reads and deferred saves without changing production configuration.
        var store = typeof(CaptureSettingsStore).GetField("Store", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        store.GetType().GetField("filePath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(store, profile);
        var main = new MainWindow();
        window = main;
        main.Activate();
        main.CheckStudioWindow(evidence);
    }
}
