using CaptureRack.DeckLink;

namespace CaptureRack.App.Views;

public sealed record DeckLinkModeOption(string Label, uint? Id);

internal readonly record struct DeckLinkInputSelection(CaptureDevice? Device, uint? Video, uint? Audio, DeckLinkModeOption? Mode)
{
    private static bool Matches(CaptureDevice device, long? id, string? name) =>
        id.HasValue ? device.PersistentId == id : device.Name == name;

    internal static CaptureDevice? FindDevice(CaptureDevice[] devices, long? id, string? name)
    {
        if (id is null && name is null) return devices.FirstOrDefault();

        CaptureDevice? found = null;
        foreach (var device in devices)
        {
            if (!Matches(device, id, name)) continue;
            if (found != null) return null;
            found = device;
        }
        return found;
    }

    internal static DeckLinkSettings InitialRouting(CaptureDevice[] inputs, DeckLinkSettings saved)
    {
        if (saved.DeviceId != null || saved.DeviceName != null || inputs.Length == 0) return saved;
        var first = inputs[0];
        return saved with
        {
            VideoSource = saved.VideoSource ?? first.VideoSources.FirstOrDefault(v => v.Name == first.VideoInput)?.Id,
            AudioSource = saved.AudioSource ?? first.AudioSources.FirstOrDefault(a => a.Name == first.AudioInput)?.Id
        };
    }

    internal DeckLinkSettings Save(DeckLinkSettings saved)
    {
        if (Device == null) return saved;
        bool sameDevice = Matches(Device, saved.DeviceId, saved.DeviceName);
        // Missing routes stay recoverable on this card. An explicit automatic mode has a null ID.
        bool keepMode = sameDevice && (Video is null || Video == saved.VideoSource) && saved.ModeSelected;
        return saved with
        {
            DeviceId = Device.PersistentId,
            DeviceName = Device.Name,
            VideoSource = Video ?? (sameDevice ? saved.VideoSource : null),
            AudioSource = Audio ?? (sameDevice ? saved.AudioSource : null),
            ModeSelected = Mode != null || keepMode,
            ModeId = Mode != null ? Mode.Id : keepMode ? saved.ModeId : null
        };
    }
}
