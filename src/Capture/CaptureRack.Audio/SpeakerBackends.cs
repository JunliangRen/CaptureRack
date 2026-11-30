namespace CaptureRack.Audio;

public static class SpeakerBackends
{
    public static ISpeakerBackend Create()
    {
        if (OperatingSystem.IsWindows()) return new WasapiSpeakerBackend();
        if (OperatingSystem.IsLinux()) return new PulseAudioSpeakerBackend();
        if (OperatingSystem.IsMacOS()) return new CoreAudioSpeakerBackend();
        throw new PlatformNotSupportedException("No desktop speaker backend is available on this operating system.");
    }
}
