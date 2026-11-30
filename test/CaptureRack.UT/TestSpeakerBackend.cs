using CaptureRack.Audio;

namespace CaptureRack.UT;

internal sealed class TestSpeakerBackend(Action<SpeakerPlaybackSession, string> render) : ISpeakerBackend
{
    public IReadOnlyList<PlaybackDevice> ListDevices() => [];
    public void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation) =>
        render(session, deviceId);
}
