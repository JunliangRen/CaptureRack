namespace CaptureRack.Monitoring.Session;

public record CameraPreviewDiagnostic<TVideo, TAudio, TFailure>(
    string State, TVideo? NegotiatedVideo, TAudio? NegotiatedAudio,
    long ReceivedFrames, long DecodedFrames, long UnreadableFrames, TFailure? Failure)
    where TVideo : class where TAudio : class where TFailure : class;
