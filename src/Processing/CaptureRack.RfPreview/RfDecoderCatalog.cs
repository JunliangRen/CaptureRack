using VHSDecode.Preview;

namespace CaptureRack.App;

internal sealed class RfDecoderCatalog(int sampleRate, bool iq)
{
    private static readonly string[] StandardOrder = ["NTSC", "PAL", "SECAM", "MESECAM"];
    private readonly RfDecoderMode[] modes = [.. RfDecoderMode.Available(sampleRate, iq)];
    internal int SampleRate => sampleRate;
    internal IEnumerable<string> Families => modes.Select(m => m.Family).Distinct();

    internal IEnumerable<string> Standards(string? family) =>
        StandardOrder.Where(s => modes.Any(m => m.Family == family && m.Standard == s));

    internal IEnumerable<string> Profiles(string? family, string? standard) =>
        modes.Where(m => m.Family == family && m.Standard == standard).Select(m => m.ProfileChoice).Distinct();

    internal RfDecoderMode? PreferredHifi(uint centerFrequency) =>
        modes.FirstOrDefault(m => m.Options.AudioTrack == PreviewAudioTrack.VhsHiFi &&
            m.Standard == (centerFrequency == 1_600_000 ? "PAL" : "NTSC"));

    internal RfDecoderMode? Select(string? family, string? standard, string? profile)
    {
        var variants = modes.Where(m => m.Family == family && m.Standard == standard && m.ProfileChoice == profile);
        return variants.FirstOrDefault(m => m.Options.AudioTrack == PreviewAudioTrack.BetamaxHiFi) ?? variants.FirstOrDefault();
    }

    internal static (int Family, int Standard, int Profile) RestoreVhs(int family, bool pal, int? standard, int profile)
    {
        int selectedStandard = family switch { 6 => 2, 7 => 3, _ => Math.Clamp(standard ?? (pal ? 1 : 0), 0, 3) };
        int selectedProfile = family switch { 5 => 1, 6 or 7 => 0, _ => VhsProfileIndex(profile) };
        return (Math.Clamp(family, 0, 4), selectedStandard, selectedProfile);
    }

    // Stored indices use Hi-Fi before S-VHS. The toolbar uses S-VHS before Hi-Fi.
    internal static int VhsProfileIndex(int index) => index switch { 1 => 2, 2 => 1, _ => 0 };

    // Match the package identity only. Display settings and thread budgets do not select a different track.
    internal bool Supports(RealtimePreviewOptions options) => modes.Any(m =>
        m.Options.SourceFormat == options.SourceFormat && m.Options.Standard == options.Standard &&
        m.Options.InputSampleRateHz == options.InputSampleRateHz && m.Options.BetamaxProfile == options.BetamaxProfile &&
        m.Options.AudioTrack == options.AudioTrack);
}
