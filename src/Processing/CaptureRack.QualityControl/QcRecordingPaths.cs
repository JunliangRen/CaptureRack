namespace CaptureRack.QualityControl;

public enum QcRecordingPathMatch { Independent, PublishedMedia, SharedReportNames, Unresolved }

/// <summary>Compares a picked media file with a recording and the report names reserved for it.</summary>
public static class QcRecordingPaths
{
    public static Task<QcRecordingPathMatch> CompareAsync(string selection, string requestedPath, string? publishedPath)
    {
        var selected = Path.GetFullPath(selection);
        var requested = Path.GetFullPath(requestedPath);
        var published = publishedPath is null ? null : Path.GetFullPath(publishedPath);
        if (selected == published) return Task.FromResult(QcRecordingPathMatch.PublishedMedia);
        if (selected == requested && published is null) return Task.FromResult(QcRecordingPathMatch.SharedReportNames);
        return Task.Run(() => CompareExisting(selected, requested, published));
    }

    private static QcRecordingPathMatch CompareExisting(string selected, string requested, string? published)
    {
        try
        {
            var media = PhysicalPath(selected, directory: false);
            if (media is null) return QcRecordingPathMatch.Independent;
            if (published is not null && PhysicalPath(published, directory: false) is { } saved && SameEntry(media, saved))
                return QcRecordingPathMatch.PublishedMedia;

            // QC names its outputs beside the path passed to it, including when the media itself is a symlink.
            // Only the parent directories are resolved when comparing these names.
            var selectedStem = Path.GetFileNameWithoutExtension(selected);
            var recordingStem = Path.GetFileNameWithoutExtension(requested);
            if (!EqualFolded(selectedStem, recordingStem)) return QcRecordingPathMatch.Independent;
            var selectedFolder = PhysicalPath(Path.GetDirectoryName(selected)!, directory: true);
            var recordingFolder = PhysicalPath(Path.GetDirectoryName(requested)!, directory: true);
            if (selectedFolder is null || recordingFolder is null || !SameEntry(selectedFolder, recordingFolder))
                return QcRecordingPathMatch.Independent;
            if (selectedStem == recordingStem) return QcRecordingPathMatch.SharedReportNames;

            var sibling = Path.Combine(selectedFolder, recordingStem + Path.GetExtension(selected));
            return File.Exists(sibling) && SameEntry(Path.Combine(selectedFolder, Path.GetFileName(selected)), sibling)
                ? QcRecordingPathMatch.SharedReportNames : QcRecordingPathMatch.Independent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return QcRecordingPathMatch.Unresolved;
        }
    }

    // Resolve each component. A relative symlink target can itself contain a linked parent.
    private static string? PhysicalPath(string path, bool directory)
    {
        for (int hop = 0; hop <= 40; hop++)
        {
            if (!(directory ? Directory.Exists(path) : File.Exists(path))) return null;
            var current = Path.GetPathRoot(path)!;
            var parts = path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            bool followed = false;
            for (int i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
                FileSystemInfo entry = directory || i < parts.Length - 1 ? new DirectoryInfo(current) : new FileInfo(current);
                if (entry.ResolveLinkTarget(false) is not { } target) continue;
                path = target.FullName;
                for (int j = i + 1; j < parts.Length; j++)
                    path = Path.Combine(path, parts[j]);
                followed = true;
                break;
            }
            if (!followed) return current;
        }
        throw new IOException("Too many symbolic links in the selected recording path.");
    }

    // Both entries exist. On a case-sensitive volume there can be two actual directory entries
    // whose spellings differ only by case or Unicode normalization.
    private static bool SameEntry(string left, string right)
    {
        if (!EqualFolded(left, right)) return false;
        while (left != right && Path.GetDirectoryName(right) is { } folder)
        {
            var name = Path.GetFileName(right);
            if (Path.GetFileName(left) != name && Directory.EnumerateFileSystemEntries(folder)
                .Where(entry => EqualFolded(Path.GetFileName(entry), name)).Take(2).Count() != 1)
                return false;
            left = Path.GetDirectoryName(left)!;
            right = folder;
        }
        return true;
    }

    private static bool EqualFolded(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(left.Normalize(), right.Normalize(), StringComparison.OrdinalIgnoreCase);
}
