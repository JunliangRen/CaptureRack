using System.Diagnostics;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.QualityControl.UT;

public sealed class QcRecordingPathsTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("capturerack-qc-paths-");
    private string At(string relative) => Path.Combine(folder.FullName, relative);

    public void Dispose() => folder.Delete(recursive: true);

    [Fact]
    public async Task ExportThroughDirectoryAliasPreservesTheInputAndAllowsASeparateReport()
    {
        Directory.CreateDirectory(At("media"));
        LinkDirectory("alias", "media");
        var token = TestContext.Current.CancellationToken;
        var source = At("media/tape.dv");
        await File.WriteAllTextAsync(source, "input", token);
        var export = new QcJsonExport(source, ".dv-qc.json", "{}");
        await Assert.ThrowsAsync<IOException>(() => export.SaveAsync(At("alias/tape.dv"), "input"));
        Assert.Equal("input", await File.ReadAllTextAsync(source, token));

        var target = At("alias/tape.json");
        await File.WriteAllTextAsync(target, "old report", token);
        await export.SaveAsync(target, "input");
        Assert.Equal("{}", await File.ReadAllTextAsync(At("media/tape.json"), token));
    }

    [Fact]
    public async Task ExactPublishedAndRequestedNamesNeedNoFilesystemAccess()
    {
        var requested = At("absent.mkv");
        var saved = At("absent.mp4");
        Assert.Equal(QcRecordingPathMatch.PublishedMedia, await QcRecordingPaths.CompareAsync(saved, requested, saved));
        Assert.Equal(QcRecordingPathMatch.SharedReportNames, await QcRecordingPaths.CompareAsync(requested, requested, null));
    }

    [Fact]
    public async Task ReportConflictUsesDirectoryAndStemEvenWhenTheRequestedMkvDoesNotExist()
    {
        var requested = At("clip.mkv");
        var saved = At("clip.mp4");
        var old = At("clip.mov");
        File.WriteAllText(saved, "new");
        File.WriteAllText(old, "old");
        Assert.Equal(QcRecordingPathMatch.SharedReportNames, await QcRecordingPaths.CompareAsync(old, requested, saved));
        Assert.Equal(QcRecordingPathMatch.SharedReportNames, await QcRecordingPaths.CompareAsync(old, requested, null));
        var elsewhere = Directory.CreateDirectory(At("elsewhere")).FullName;
        var copy = Path.Combine(elsewhere, "clip.mov");
        File.Copy(old, copy);
        Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(copy, requested, saved));
        Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(At("missing.mov"), requested, saved));
    }

    [Fact]
    public async Task HardLinksInSeparateDirectoriesHaveIndependentReports()
    {
        Directory.CreateDirectory(At("first"));
        Directory.CreateDirectory(At("second"));
        var saved = At("first/clip.mp4");
        var selected = At("second/clip.mp4");
        File.WriteAllText(saved, "one stream");
        RunFixtureCommand(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", @"/d /c mklink /H second\clip.mp4 first\clip.mp4")
            : new ProcessStartInfo("ln", "first/clip.mp4 second/clip.mp4"));
        Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(selected, At("first/clip.mkv"), saved));
    }

    [Fact]
    public async Task CaseOnlyDifferencesFollowTheActualVolume()
    {
        var media = At("Media.mp4");
        File.WriteAllText(media, "recording");
        var other = At("MEDIA.mp4");
        bool insensitive = File.Exists(other);
        if (!insensitive) File.WriteAllText(other, "independent recording");
        Assert.Equal(insensitive ? QcRecordingPathMatch.PublishedMedia : QcRecordingPathMatch.Independent,
            await QcRecordingPaths.CompareAsync(other, At("Media.mkv"), media));
        var old = At("MEDIA.mov");
        File.WriteAllText(old, "earlier clip");
        Assert.Equal(insensitive ? QcRecordingPathMatch.SharedReportNames : QcRecordingPathMatch.Independent,
            await QcRecordingPaths.CompareAsync(old, At("Media.mkv"), media));
    }

    [Fact]
    public async Task NestedDirectoryLinksAndLinkedTargetsResolveForBothMediaAndReportNames()
    {
        var physical = Directory.CreateDirectory(At("store/one"));
        var saved = Path.Combine(physical.FullName, "clip.mp4");
        var old = Path.Combine(physical.FullName, "clip.mov");
        File.WriteAllText(saved, "new");
        File.WriteAllText(old, "old");
        LinkDirectory("alias", "store");
        LinkDirectory("nested", Path.Combine("alias", "one"));
        var request = At("alias/one/clip.mkv");
        Assert.Equal("new", File.ReadAllText(At("alias/one/clip.mp4")));
        Assert.Equal("new", File.ReadAllText(At("nested/clip.mp4")));
        Assert.Equal("old", File.ReadAllText(At("nested/clip.mov")));
        Assert.Equal(QcRecordingPathMatch.PublishedMedia, await QcRecordingPaths.CompareAsync(At("nested/clip.mp4"), request, saved));
        Assert.Equal(QcRecordingPathMatch.SharedReportNames, await QcRecordingPaths.CompareAsync(At("nested/clip.mov"), request, saved));
        Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(At("nested/missing.mov"), request, saved));
    }

    [Fact]
    public async Task FileLinksIdentifyTheirTargetButKeepTheirOwnReportDirectoryAndStem()
    {
        var source = Directory.CreateDirectory(At("source")).FullName;
        var saved = Path.Combine(source, "clip.mp4");
        var request = Path.Combine(source, "clip.mkv");
        var other = At("other.mov");
        File.WriteAllText(saved, "published");
        File.WriteAllText(other, "other");
        LinkDirectory("directory-link", "source");
        Assert.Equal(QcRecordingPathMatch.PublishedMedia,
            await QcRecordingPaths.CompareAsync(At("directory-link/clip.mp4"), request, saved));
        var selected = At("different-name.mov");
        if (TryLinkFile(selected, Path.Combine("directory-link", "clip.mp4")))
        {
            Assert.Equal("published", File.ReadAllText(selected));
            Assert.Equal(QcRecordingPathMatch.PublishedMedia, await QcRecordingPaths.CompareAsync(selected, request, saved));
            var conflict = Path.Combine(source, "clip.mov");
            File.CreateSymbolicLink(conflict, Path.Combine("..", "other.mov"));
            Assert.Equal("other", File.ReadAllText(conflict));
            Assert.Equal(QcRecordingPathMatch.SharedReportNames, await QcRecordingPaths.CompareAsync(conflict, request, saved));
            var independent = At("clip.mov");
            File.CreateSymbolicLink(independent, "other.mov");
            Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(independent, request, saved));
            File.Delete(other);
            Assert.Equal(QcRecordingPathMatch.Independent, await QcRecordingPaths.CompareAsync(independent, request, saved));
            var cycle = At("loop.mov");
            File.CreateSymbolicLink(cycle, "loop.mov");
            var result = await QcRecordingPaths.CompareAsync(cycle, request, saved)
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Contains(result, new[] { QcRecordingPathMatch.Independent, QcRecordingPathMatch.Unresolved });
        }
    }

    private void LinkDirectory(string name, string target)
    {
        try { Directory.CreateSymbolicLink(At(name), target); }
        catch (Exception ex) when (LacksLinkPrivilege(ex))
        {
            // A junction does not need the Windows symbolic-link privilege. These are fixture-relative names.
            RunFixtureCommand(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J {name} {target.Replace('/', '\\')}"));
        }
    }

    private void RunFixtureCommand(ProcessStartInfo command)
    {
        command.WorkingDirectory = folder.FullName;
        command.CreateNoWindow = true;
        command.UseShellExecute = false;
        using var process = Process.Start(command)!;
        Assert.True(process.WaitForExit(10000));
        Assert.Equal(0, process.ExitCode);
    }

    private static bool LacksLinkPrivilege(Exception ex) => OperatingSystem.IsWindows() &&
        ex is UnauthorizedAccessException or IOException && (ex.HResult & 0xffff) is 5 or 1314;

    private static bool TryLinkFile(string path, string target)
    {
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception ex) when (LacksLinkPrivilege(ex)) { return false; }
        return true;
    }
}
