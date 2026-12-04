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
        var closingCamera = false;
        var cameraDrained = false;
        window.AppWindow.Closing += async (_, e) =>
        {
            if (cameraDrained || !page.CameraNeedsClose) return;
            e.Cancel = true;
            if (closingCamera) return;
            closingCamera = true;
            try { await page.StopCameraForCloseAsync(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("{0}", error); }
            finally
            {
                cameraDrained = true;
                window.DispatcherQueue.TryEnqueue(window.Close);
            }
        };
        window.Closed += (_, _) => page.Close();
        window.Activate();
    }
}
