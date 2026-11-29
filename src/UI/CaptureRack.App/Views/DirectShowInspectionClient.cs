using System.Diagnostics;
using System.Text.Json;
using CaptureRack.DirectShow.Windows.Capture;

namespace CaptureRack.App.Views;

internal static class DirectShowInspectionClient
{
    internal static async Task<T> RunAsync<T>(DirectShowInspectionRequest request, CancellationToken cancellation)
    {
        var executable = ResolveProbeExecutable() ?? throw new FileNotFoundException();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var temporary = Directory.CreateTempSubdirectory("capturerack-directshow-");
        try
        {
            var requestPath = Path.Combine(temporary.FullName, "request.json");
            var resultPath = Path.Combine(temporary.FullName, "result.json");
            await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request), deadline.Token).ConfigureAwait(false);

            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[] { "directshow", "inspect-worker", requestPath, resultPath })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException();
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var stderr = process.StandardError.ReadToEndAsync();

            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                await stdout.ConfigureAwait(false);
                var detail = (await stderr.ConfigureAwait(false)).Trim();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(detail);
                var json = await File.ReadAllTextAsync(resultPath, deadline.Token).ConfigureAwait(false);
                return JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException();
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
                if (!cancellation.IsCancellationRequested)
                    throw new TimeoutException();
                throw;
            }
        }
        finally
        {
            foreach (var file in temporary.EnumerateFiles())
                file.Delete();
            temporary.Delete();
        }
    }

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
