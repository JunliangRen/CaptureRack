using System.Globalization;
using System.Resources;

namespace CaptureRack.Uno;

internal static class StudioLabels
{
    private static readonly ResourceManager Labels = new("CaptureRack.Studio.Labels", typeof(StudioLabels).Assembly);

    internal static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en");

    internal static void SetLanguage(string? saved) => Culture = CultureInfo.GetCultureInfo(
        CaptureRack.Core.Settings.SettingsLanguage.Resolve(saved, CultureInfo.CurrentUICulture.Name));

    internal static string Get(string key) => Labels.GetString(key, Culture) ?? key;
}
