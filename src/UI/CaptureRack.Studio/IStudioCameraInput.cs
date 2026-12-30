using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.Studio;

internal interface IStudioMediaInput : ILiveMediaSource
{
    // Raised once on the command context after the writer publishes the file, including during close.
    event Action<string, QcCaptureLog?>? RecordingPublished;
    string? RecordingReportError => null;
    SpeakerPlaybackState SpeakerState { get; }
    string? BuildFilenamePreview(string label);
    void Bind(Func<string, string> translate);
    void NotifyOutputFolderChanged();
}

internal interface IStudioCameraInput : IStudioMediaInput
{
    int RecordingAudioRate { get; }
    int RecordingAudioChannels { get; }
    double? EstimateSoftwareRate(RecordingEncoding encoding);
    void SetRecordingTarget(Func<string> directory, Func<string> label, Func<RecordingEncoding> encoding, Func<RecordingEncoding> output);
}
