namespace CaptureRack.Monitoring.Session;

public readonly record struct CameraModeKey(int? Width, int? Height, double? FrameRate, string? Encoding)
{
    public (int? Width, int? Height) Size => (Width, Height);
}

public sealed record CameraFormatChoices<T>((int? Width, int? Height)[] Sizes, double?[] Rates,
    string?[] Encodings, CameraModeKey Selected, T[] Formats)
{
    // Keep the driver's enumeration order at every level, including variants with the same visible keys.
    public static CameraFormatChoices<T> Resolve(IReadOnlyList<T> formats, Func<T, CameraModeKey> key, CameraModeKey preferred)
    {
        if (formats.Count == 0) return new([], [], [], default, []);
        var entries = formats.Select(format => (Format: format, Key: key(format))).ToArray();
        var sizes = entries.Select(e => e.Key.Size).Distinct().ToArray();
        var size = sizes.Contains(preferred.Size) ? preferred.Size : sizes[0];
        var matchingSize = entries.Where(e => e.Key.Size == size).ToArray();
        var rates = matchingSize.Select(e => e.Key.FrameRate).Distinct().ToArray();
        var rate = rates.Contains(preferred.FrameRate) ? preferred.FrameRate : rates[0];
        var matchingRate = matchingSize.Where(e => e.Key.FrameRate == rate).ToArray();
        var encodings = matchingRate.Select(e => e.Key.Encoding).Distinct().ToArray();
        var encoding = encodings.Contains(preferred.Encoding) ? preferred.Encoding : encodings[0];
        var matches = matchingRate.Where(e => e.Key.Encoding == encoding).Select(e => e.Format).ToArray();
        return new(sizes, rates, encodings, new(size.Width, size.Height, rate, encoding), matches);
    }
}
