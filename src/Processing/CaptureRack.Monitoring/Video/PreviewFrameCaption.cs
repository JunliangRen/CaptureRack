using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

public readonly record struct PreviewFrameCaption(bool NoInput, int Width, int Height, string Format,
    PreviewScanMode ScanMode, long Frames, string? FilterError)
{
    public static PreviewFrameCaption From(PreviewFrame frame, long frames) =>
        new(frame.NoInput, frame.SignalWidth, frame.SignalHeight,
            frame.SignalFormat ?? (frame.Format == CapturePixelFormat.Bgra ? "—" : CaptureFourCc.Format((uint)frame.Format)),
            frame.SignalScanMode, frames, frame.FilterError);
}
