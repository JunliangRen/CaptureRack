using CaptureRack.DirectShow.Windows.Capture;

namespace CaptureRack.App.Views;

internal static class DirectShowInspectionClient
{
    internal static Task<T> RunAsync<T>(DirectShowInspectionRequest request, CancellationToken cancellation) =>
        DirectShowInspectionProcess.RunAsync<T>(ResolveProbeExecutable() ?? throw new FileNotFoundException(), null, request, cancellation);

    private static string? ResolveProbeExecutable()
    {
        var basePath = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(basePath, "CaptureRack.Probe.exe"),
            Path.GetFullPath(Path.Combine(basePath, "..", "Probe", "CaptureRack.Probe.exe"))
        ];
        if (candidates.FirstOrDefault(File.Exists) is { } packaged)
            return packaged;

        // Fallback for running directly out of a local dotnet build output tree (src/UI/CaptureRack.App/bin/<platform>/<config>/<tfm>/<rid>/).
        var rid = new DirectoryInfo(basePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var tfm = rid.Parent;
        var config = tfm?.Parent;
        var platform = config?.Parent;
        var appBin = platform?.Parent;
        var appDir = appBin?.Parent;
        var uiDir = appDir?.Parent;
        var srcDir = uiDir?.Parent;
        if (srcDir is not null && string.Equals(srcDir.Name, "src", StringComparison.OrdinalIgnoreCase) &&
            platform is not null && config is not null)
        {
            var probeBin = Path.Combine(srcDir.FullName, "CaptureRack.Probe", "bin", platform.Name, config.Name);
            if (Directory.Exists(probeBin))
            {
                var devMatch = Directory.EnumerateFiles(probeBin, "CaptureRack.Probe.exe", SearchOption.AllDirectories)
                    .FirstOrDefault(path => path.Contains(Path.DirectorySeparatorChar + rid.Name + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    ?? Directory.EnumerateFiles(probeBin, "CaptureRack.Probe.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (devMatch is not null)
                    return devMatch;
            }
        }
        return null;
    }
}
