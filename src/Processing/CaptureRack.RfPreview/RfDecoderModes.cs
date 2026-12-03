using VHSDecode.Preview;

namespace CaptureRack.App;

internal sealed record RfDecoderMode(string Family, string Standard, string Profile, RealtimePreviewOptions Options)
{
    internal string ProfileChoice => Options.SourceFormat == PreviewSourceFormat.Betamax ? Options.BetamaxProfile.ToString() : Profile;

    public static IEnumerable<RfDecoderMode> Available(int rate, bool iq)
    {
        if (iq) yield break;
        foreach (var mode in RealtimePreviewCapabilities.SupportedCombinations.OrderBy(m => !m.HasVideo))
        {
            if (mode.InputSampleRateHz != rate) continue;
            bool secam = mode.SourceFormat is PreviewSourceFormat.SecamVhs or PreviewSourceFormat.MesecamVhs;
            if (secam && mode.Standard != PreviewVideoStandard.Secam ||
                mode.BetamaxProfile == BetamaxVideoProfile.Standard && mode.AudioTrack == PreviewAudioTrack.BetamaxHiFi) continue;
            var family = mode.SourceFormat switch
            {
                PreviewSourceFormat.Cvbs => "CVBS",
                PreviewSourceFormat.Betamax => "Betamax",
                PreviewSourceFormat.LaserDisc => "LaserDisc",
                _ => "VHS"
            };
            var standard = mode.SourceFormat == PreviewSourceFormat.MesecamVhs ? "MESECAM" : mode.Standard.ToString().ToUpperInvariant();
            var profile = mode.SourceFormat switch
            {
                PreviewSourceFormat.Betamax => mode.BetamaxProfile.ToString() +
                    (mode.AudioTrack == PreviewAudioTrack.None ? " · video" : " · Hi-Fi audio"),
                PreviewSourceFormat.LaserDisc => mode.AudioTrack switch
                {
                    PreviewAudioTrack.LaserDiscAnalog => "Analog",
                    PreviewAudioTrack.LaserDiscDigitalPcm => "Digital PCM",
                    PreviewAudioTrack.LaserDiscDts => "DTS",
                    PreviewAudioTrack.LaserDiscAc3Rf => "AC-3 RF",
                    _ => "Video only"
                },
                PreviewSourceFormat.Cvbs => "CVBS",
                PreviewSourceFormat.SVhs => "S-VHS",
                _ => mode.AudioTrack == PreviewAudioTrack.VhsHiFi ? "Hi-Fi audio" : "VHS"
            };
            yield return new(family, standard, profile, RfDecoderOptions.Defaults(mode.SourceFormat, mode.Standard, rate, mode.HasVideo) with
            {
                AudioTrack = mode.AudioTrack,
                BetamaxProfile = mode.BetamaxProfile
            });
        }
    }
}
