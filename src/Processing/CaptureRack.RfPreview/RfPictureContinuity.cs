using CaptureRack.Monitoring.Rf;

namespace CaptureRack.App;

internal sealed class RfPictureContinuity
{
    private long lastPictureAt;
    internal bool AwaitingReplacement { get; private set; }

    internal bool BeginDecoder(bool switching, RfPreviewType mode, bool hasPicture, long now)
    {
        AwaitingReplacement = switching && mode.HasPicture() && hasPicture;
        lastPictureAt = now;
        return AwaitingReplacement;
    }

    internal void Presented(long now)
    {
        AwaitingReplacement = false;
        lastPictureAt = now;
    }

    internal bool ShouldClear(bool playing, long now) =>
        playing ? now - lastPictureAt > 1000 : AwaitingReplacement;
}
