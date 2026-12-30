using System.Globalization;

internal static class ClipFilenameCheck
{
    // Read the actual timestamp independently of the production filename builder.
    internal static void Verify(string preview, string path, bool rf = false)
    {
        const string marker = "CaptureRack_";
        const string clock = "yyyyMMdd_HHmmss_fff";
        var name = Path.GetFileName(path);
        int stamp = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
        if (stamp < marker.Length || name.Length <= stamp + clock.Length || name[stamp + clock.Length] != '_' ||
            !DateTime.TryParseExact(name.AsSpan(stamp, clock.Length), clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidDataException($"Invalid recording timestamp in '{path}'.");

        // Only a trailing extension list is metadata. Parentheses in a reel label belong to the name.
        var list = preview.EndsWith(')') ? preview.LastIndexOf(" (.", StringComparison.Ordinal) : -1;
        var template = list < 0 ? preview : preview[..list];
        var token = !rf && preview.StartsWith(name[..stamp] + "YYYYMMDD_HHmmss_fff", StringComparison.Ordinal)
            ? "YYYYMMDD_HHmmss_fff" : "YYYYMMDD_HHmmss";
        var normalized = name[..stamp] + token + name[(stamp + clock.Length)..];
        bool matches = list < 0 ? normalized == template :
            preview[(list + 2)..^1].Split(" / ").Any(ext => Path.ChangeExtension(template, ext) == normalized);
        if (!matches) throw new InvalidDataException($"Filename preview '{preview}' does not match '{path}'.");
    }
}
