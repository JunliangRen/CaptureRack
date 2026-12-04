using Uno.UI.Hosting;

namespace CaptureRack.Uno;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if WINDOWS_CAPTURE
        if (args is ["directshow", "inspect-worker", var request, var result])
        {
            // The UI entry point is STA. The DirectShow worker initializes an MTA.
            return Task.Run(() => OperatingSystem.IsWindows()
                ? CaptureRack.DirectShow.Windows.Capture.DirectShowInspectionWorker.Run(request, result) : 1)
                .GetAwaiter().GetResult();
        }
#endif
        UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseWin32()
            .UseX11()
            .UseMacOS()
            .Build()
            .Run();
        return 0;
    }
}
