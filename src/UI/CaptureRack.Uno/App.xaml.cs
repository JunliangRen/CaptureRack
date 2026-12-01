using Microsoft.UI.Xaml;

namespace CaptureRack.Uno;

public sealed partial class App : Application
{
    private Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var page = new MainPage();
        window = new Window
        {
            Title = "CaptureRack QC",
            Content = page
        };
        page.AttachWindow(window);
        window.Closed += (_, _) => page.Close();
        window.Activate();
    }
}
