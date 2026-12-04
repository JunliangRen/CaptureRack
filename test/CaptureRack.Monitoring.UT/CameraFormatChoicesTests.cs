using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraFormatChoicesTests
{
    private sealed record Mode(int Id, CameraModeKey Key);

    private static readonly Mode[] Modes =
    [
        new(31, new(1920, 1080, 59.94, "NV12")), new(7, new(720, 480, 29.97, "YUY2")),
        new(52, new(1920, 1080, 29.97, "NV12")), new(3, new(720, 480, 29.97, "NV12")),
        new(83, new(1920, 1080, 59.94, "NV12")), new(5, new(null, null, null, null))
    ];

    [Theory]
    [InlineData(1920, 1080, 59.94, "NV12", 31, 2)]
    [InlineData(1920, 1080, 29.97, "NV12", 52, 1)]
    [InlineData(1920, 1080, 25d, "MJPG", 31, 2)]
    [InlineData(720, 480, 29.97, "NV12", 3, 1)]
    [InlineData(720, 480, 59.94, "YUY2", 7, 1)]
    [InlineData(800, 600, 29.97, "YUY2", 52, 1)]
    [InlineData(null, null, null, null, 5, 1)]
    public void KeepsCompatibleSelectionsInDriverOrder(int? width, int? height, double? rate, string? encoding,
        int first, int count)
    {
        var choices = CameraFormatChoices<Mode>.Resolve(Modes, m => m.Key, new(width, height, rate, encoding));
        Assert.Equal(count, choices.Formats.Length);
        Assert.Equal(first, choices.Formats[0].Id);
        Assert.All(choices.Formats, m => Assert.Equal(choices.Selected, m.Key));
        Assert.Equal(Modes.Where(m => m.Key == choices.Selected), choices.Formats);
    }

    [Fact]
    public void ExposesOnlyRatesAndEncodingsAvailableAtSelectedResolution()
    {
        var choices = CameraFormatChoices<Mode>.Resolve(Modes, m => m.Key, Modes[1].Key);
        Assert.Equal(new (int?, int?)[] { (1920, 1080), (720, 480), (null, null) }, choices.Sizes);
        Assert.Equal(new double?[] { 29.97 }, choices.Rates);
        Assert.Equal(new[] { "YUY2", "NV12" }, choices.Encodings);
    }

    [Fact]
    public void NoFormatsClearsEverySelector()
    {
        var choices = CameraFormatChoices<Mode>.Resolve([], m => m.Key, Modes[0].Key);
        Assert.Empty(choices.Sizes);
        Assert.Empty(choices.Rates);
        Assert.Empty(choices.Encodings);
        Assert.Empty(choices.Formats);
    }
}
