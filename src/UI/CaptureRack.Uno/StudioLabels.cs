using System.Globalization;
using System.Resources;

namespace CaptureRack.Uno;

internal static class StudioLabels
{
    // The Uno shell currently presents its controls in English.
    private static readonly ResourceManager Labels = new("CaptureRack.Studio.Labels", typeof(StudioLabels).Assembly);

    internal static string Get(string key) => Labels.GetString(key, CultureInfo.InvariantCulture) ?? key;
}
