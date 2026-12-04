using System.Globalization;
using CaptureRack.Audio;

namespace CaptureRack.Monitoring.Session;

public readonly record struct InstrumentCaption(string Title, string Subtitle)
{
    public static InstrumentCaption For(SplitSecondaryInstrument panel, StereoLevels? audio, AudioMonitorRoute route,
        (int Count, long Losses, TimeSpan Unlocked) events, Func<string, string> label, CultureInfo culture)
    {
        if (panel == SplitSecondaryInstrument.Vector)
            return new(label("VectorHeading"), label("VectorAxes"));
        if (panel == SplitSecondaryInstrument.Events)
        {
            string summary = events.Losses > 0 || events.Unlocked > TimeSpan.Zero
                ? string.Format(culture, label("VideoLockSummary"), events.Losses, events.Unlocked.TotalSeconds)
                : events.Count > 0 ? string.Format(culture, label("EventsCountBadge"), events.Count) : "";
            return new(label("EventsTab"), summary);
        }

        string title = label("SpectrumTitle");
        if (audio is null) return new(title, "");
        var selected = route.ClampForChannels(audio.ChannelCount);
        string suffix = "";
        if (audio.ChannelCount > 2)
            suffix = selected.Mode == AudioMonitorMode.Downmix
                ? $" · {label("AudioMonitorDownmixShort")}"
                : $" · Ch {AudioChannelLayoutHelper.PairCompactLabel(selected.PairIndex, audio.ChannelCount)}";
        return new(title, $"{audio.SampleBits}-bit · {audio.SampleRate / 1000d:0.##} kHz{suffix}");
    }
}
