using VHSDecode.Preview;

namespace CaptureRack.App;

internal sealed class RfDecoderCatalog(int sampleRate, bool iq)
{
    private readonly RfDecoderMode[] modes = [.. RfDecoderMode.Available(sampleRate, iq)];
    internal int SampleRate => sampleRate;
    internal bool HasModes => modes.Length > 0;
    internal bool AudioOnly => HasModes && Array.TrueForAll(modes, mode => mode.Options.AudioTrack == PreviewAudioTrack.VhsHiFi);

    internal static (int Family, int Standard, int Profile) RestoreVhs(int family, bool pal, int? standard, int profile)
    {
        int selectedStandard = family switch { 6 => 2, 7 => 3, _ => Math.Clamp(standard ?? (pal ? 1 : 0), 0, 3) };
        int selectedProfile = family switch { 5 => 1, 6 or 7 => 0, _ => VhsProfileIndex(profile) };
        return (Math.Clamp(family, 0, 4), selectedStandard, selectedProfile);
    }

    // Stored indices use Hi-Fi before S-VHS. The toolbar uses S-VHS before Hi-Fi.
    internal static int VhsProfileIndex(int index) => index switch { 1 => 2, 2 => 1, _ => 0 };

    // Match the package identity only. Display settings and thread budgets do not select a different track.
    internal bool Supports(RealtimePreviewOptions options) => Find(options) != null;

    internal RfDecoderMode? Find(RealtimePreviewOptions options) => modes.FirstOrDefault(m =>
        m.Options.SourceFormat == options.SourceFormat && m.Options.Standard == options.Standard &&
        m.Options.InputSampleRateHz == options.InputSampleRateHz && m.Options.BetamaxProfile == options.BetamaxProfile &&
        m.Options.AudioTrack == options.AudioTrack);
}
