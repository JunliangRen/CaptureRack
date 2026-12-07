using CaptureRack.Audio;

namespace CaptureRack.Monitoring.Session;

public readonly record struct FullscreenSpeaker(bool Visible, bool Active, string Tooltip, string? RouteBadge)
{
    public static FullscreenSpeaker ForSource(bool available, bool listening, double volume, Func<string, string> localize,
        AudioMonitorRoute route = default, int channels = 0)
    {
        bool active = SpeakerListening.ShowActiveIcon(listening, volume);
        return new(available, active, localize(active ? "AudioMonitorOnTooltip" : "AudioMonitorOffTooltip"),
            route.BadgeLabel(channels, localize));
    }
}
