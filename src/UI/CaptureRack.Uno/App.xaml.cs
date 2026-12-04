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
        var preparingClose = false;
        var readyToClose = false;
        window.AppWindow.Closing += async (_, e) =>
        {
            if (readyToClose || (!preparingClose && !page.NeedsDeferredClose)) return;
            e.Cancel = true;
            if (preparingClose) return;
            preparingClose = true;
            try
            {
                page.IsEnabled = false;
                await page.StopCameraForCloseAsync();
                await page.FinishCloseAsync();
            }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("{0}", error); }
            finally
            {
                readyToClose = true;
                window.DispatcherQueue.TryEnqueue(window.Close);
            }
        };
        // Programmatic closes can bypass the cancellable event. Queued checks run independently of the dispatcher.
        window.Closed += (_, _) => page.FinishCloseAsync().GetAwaiter().GetResult();
        window.Activate();
    }
}
