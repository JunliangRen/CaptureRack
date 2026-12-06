using System.Diagnostics;

namespace CaptureRack.Uno;

internal static class DesktopReportFile
{
    internal static Process? Start(string path)
    {
        if (OperatingSystem.IsWindows())
            return Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

        var launcher = OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open";
        return Process.Start(new ProcessStartInfo(launcher) { ArgumentList = { path } });
    }

    internal static async Task<bool> OpenReportAsync(string path)
    {
        if (!File.Exists(path)) return false;
        using var launcher = Start(path);
        if (launcher == null) return false;
        if (OperatingSystem.IsWindows()) return true;
        await launcher.WaitForExitAsync().ConfigureAwait(false);
        return launcher.ExitCode == 0;
    }
}
