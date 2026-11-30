namespace CaptureRack.Monitoring.Rf;

public enum RfPreviewType { RfOnly, VideoOnly, BetamaxHifi, LaserDisc, Vhs, Betamax, VhsHifi, SVhs, SecamVhs, MesecamVhs }

public static class RfPreviewTracks
{
    public static bool HasPicture(this RfPreviewType mode) => mode is not (RfPreviewType.RfOnly or RfPreviewType.VhsHifi);

    public static bool HasAudio(this RfPreviewType mode, int laserDiscTrack) =>
        mode is RfPreviewType.VhsHifi or RfPreviewType.BetamaxHifi || mode == RfPreviewType.LaserDisc && laserDiscTrack != 4;
}
