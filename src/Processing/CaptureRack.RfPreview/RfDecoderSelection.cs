using CaptureRack.Monitoring.Rf;
using VHSDecode.Preview;

namespace CaptureRack.App;

internal readonly record struct RfDecoderSelection(int Family, int Standard, int VhsProfile,
    int BetaProfile, int LdTrack, bool BetaAudio, bool HifiFile)
{
    internal static int ResolveFamily(int selected, int preferred, int count, bool available, bool canDecode, bool hifiFile)
    {
        if (!available || selected < 0) return selected;
        if (!canDecode) return 0;
        return !hifiFile && selected == 0 && preferred > 0 && count > 0
            ? Math.Min(preferred, count - 1) : selected;
    }

    internal RealtimePreviewOptions Options(RfPreviewType type, int rate, bool restoreCvbs, double threads, double delay) =>
        RfDecoderOptions.Create(type, rate, Standard == 1, restoreCvbs, BetaProfile, LdTrack, threads, delay);

    internal RfPreviewType Type => Family switch
    {
        1 => HifiFile ? RfPreviewType.VhsHifi : RfPreviewType.VideoOnly,
        2 => BetaProfile is 1 or 3 or 4 && BetaAudio ? RfPreviewType.BetamaxHifi : RfPreviewType.Betamax,
        3 => RfPreviewType.LaserDisc,
        4 when Standard == 2 => RfPreviewType.SecamVhs,
        4 when Standard == 3 => RfPreviewType.MesecamVhs,
        4 when VhsProfile == 1 => RfPreviewType.SVhs,
        4 when VhsProfile == 2 => RfPreviewType.VhsHifi,
        4 => RfPreviewType.Vhs,
        _ => RfPreviewType.RfOnly
    };
}
