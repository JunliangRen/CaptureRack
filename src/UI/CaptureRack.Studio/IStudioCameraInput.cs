using CaptureRack.Monitoring.Session;
using CaptureRack.Recording;

namespace CaptureRack.Studio;

internal interface IStudioCameraInput : ILiveMediaSource
{
    int RecordingAudioRate { get; }
    int RecordingAudioChannels { get; }
    double? EstimateSoftwareRate(RecordingEncoding encoding);
    void Bind(Func<string, string> translate);
    void SetRecordingTarget(Func<string> directory, Func<string> label, Func<RecordingEncoding> encoding, Func<RecordingEncoding> output);
    void NotifyOutputFolderChanged();
}
