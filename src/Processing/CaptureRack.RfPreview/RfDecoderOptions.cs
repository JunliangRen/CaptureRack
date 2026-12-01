using CaptureRack.Monitoring.Rf;
using VHSDecode.Preview;

namespace CaptureRack.App;

internal static class RfDecoderOptions
{
    internal static RealtimePreviewOptions Create(RfPreviewType type, int rate, bool pal, bool cvbsRestore,
        int betaProfile, int ldTrack, double threads = double.NaN, double ac3DelayMs = 128)
    {
        var source = type switch
        {
            RfPreviewType.VideoOnly => PreviewSourceFormat.Cvbs,
            RfPreviewType.Betamax or RfPreviewType.BetamaxHifi => PreviewSourceFormat.Betamax,
            RfPreviewType.LaserDisc => PreviewSourceFormat.LaserDisc,
            RfPreviewType.SVhs => PreviewSourceFormat.SVhs,
            RfPreviewType.SecamVhs => PreviewSourceFormat.SecamVhs,
            RfPreviewType.MesecamVhs => PreviewSourceFormat.MesecamVhs,
            RfPreviewType.Vhs or RfPreviewType.VhsHifi => PreviewSourceFormat.Vhs,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var standard = type is RfPreviewType.SecamVhs or RfPreviewType.MesecamVhs
            ? PreviewVideoStandard.Secam : pal ? PreviewVideoStandard.Pal : PreviewVideoStandard.Ntsc;
        var mode = Defaults(source, standard, rate, type != RfPreviewType.VhsHifi) with
        {
            BetamaxProfile = source != PreviewSourceFormat.Betamax ? BetamaxVideoProfile.Standard : betaProfile switch
            {
                1 => BetamaxVideoProfile.HiFi, 2 => BetamaxVideoProfile.SuperBeta,
                3 => BetamaxVideoProfile.SuperBetaHiFi, 4 => BetamaxVideoProfile.EdBeta,
                _ => BetamaxVideoProfile.Standard
            },
            AudioTrack = type switch
            {
                RfPreviewType.VhsHifi => PreviewAudioTrack.VhsHiFi,
                RfPreviewType.Betamax or RfPreviewType.BetamaxHifi => PreviewAudioTrack.BetamaxHiFi,
                RfPreviewType.LaserDisc => ldTrack switch
                {
                    0 => PreviewAudioTrack.LaserDiscAnalog, 1 => PreviewAudioTrack.LaserDiscDigitalPcm,
                    2 => PreviewAudioTrack.LaserDiscDts, 3 => PreviewAudioTrack.LaserDiscAc3Rf,
                    _ => PreviewAudioTrack.None
                },
                _ => PreviewAudioTrack.None
            }
        };
        return Configure(mode, threads, ac3DelayMs, cvbsRestore, type == RfPreviewType.BetamaxHifi);
    }

    internal static int ThreadCount(double value) => double.IsFinite(value)
        ? (int)Math.Clamp(Math.Round(value), 1, 64) : Math.Min(4, Environment.ProcessorCount);

    internal static int Ac3DelayMilliseconds(double value) => double.IsFinite(value)
        ? (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue) : 128;

    internal static RealtimePreviewOptions Configure(RealtimePreviewOptions mode, double threads,
        double ac3DelayMs, bool restoreCvbs, bool betaAudio) => mode with
        {
            DecodeThreads = ThreadCount(threads),
            LaserDiscAc3PresentationDelay = TimeSpan.FromMilliseconds(Ac3DelayMilliseconds(ac3DelayMs)),
            Cvbs50Ohms = mode.SourceFormat == PreviewSourceFormat.Cvbs && restoreCvbs,
            AudioTrack = mode.AudioTrack == PreviewAudioTrack.BetamaxHiFi && !betaAudio
                ? PreviewAudioTrack.None : mode.AudioTrack
        };

    internal static RealtimePreviewOptions Defaults(PreviewSourceFormat source, PreviewVideoStandard standard, int rate, bool video) =>
        new(source, standard, rate)
        {
            Region = PreviewRegion.FullRaster,
            IncludeSignalScopes = video,
            DecodeThreads = Math.Min(4, Environment.ProcessorCount)
        };
}
