namespace CaptureRack.Core;

public static class FfmpegTools
{
    public static string BobWeaver(bool topFirst, bool doubleRate) =>
        $"setfield={(topFirst ? "tff" : "bff")},bwdif=mode={(doubleRate ? "send_field" : "send_frame")}:parity=auto:deint=interlaced";

    public static string? FindTool(string name)
    {
        var filename = OperatingSystem.IsWindows() ? $"{name}.exe" : name;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var folders = path.Split(Path.PathSeparator).Prepend(AppContext.BaseDirectory);
        // Finder-launched apps do not inherit the interactive shell's Homebrew PATH.
        if (OperatingSystem.IsMacOS())
            folders = folders.Append("/opt/homebrew/bin").Append("/usr/local/bin");

        foreach (var entry in folders)
        {
            var folder = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder))
                continue;

            var executable = Path.Combine(folder, filename);
            if (File.Exists(executable))
                return executable;
        }
        return null;
    }
}
