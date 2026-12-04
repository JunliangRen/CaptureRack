namespace CaptureRack.Monitoring.Session;

public readonly record struct FullscreenTransport(bool ShowPlayback, bool ShowClock, bool ShowFieldStep)
{
    public static FullscreenTransport ForSource(bool filePlayback, bool fileLoaded = false, bool hasDecoderVideo = false, bool recording = false)
    {
        bool loadedPlayback = filePlayback && fileLoaded;
        return new(filePlayback, recording || loadedPlayback, loadedPlayback && hasDecoderVideo);
    }
}
