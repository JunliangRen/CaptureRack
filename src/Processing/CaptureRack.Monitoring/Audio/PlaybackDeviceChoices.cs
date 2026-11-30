namespace CaptureRack.Audio;

public static class PlaybackDeviceChoices
{
    /// <summary>Keep an absent pinned endpoint selectable until it returns or the operator chooses another.</summary>
    public static (List<PlaybackDevice> Choices, PlaybackDevice Selected) Create(
        IReadOnlyList<PlaybackDevice> devices, string selectedId, string storedName,
        string defaultLabel, string unavailableFormat)
    {
        List<PlaybackDevice> choices = [new("", defaultLabel), .. devices];
        var selected = choices.Find(device => device.Id == selectedId);
        if (selected is null)
        {
            selected = new(selectedId, string.Format(unavailableFormat, string.IsNullOrEmpty(storedName) ? selectedId : storedName));
            choices.Add(selected);
        }
        return (choices, selected);
    }
}
