using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;

namespace CaptureRack.Studio;

internal interface IStudioMediaInput : ILiveMediaSource
{
    SpeakerPlaybackState SpeakerState { get; }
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
