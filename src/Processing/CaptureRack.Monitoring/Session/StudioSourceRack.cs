namespace CaptureRack.Monitoring.Session;

public sealed record StudioSourceItem(
    StudioSource Source, string Name, string Subtitle, string? Badge, bool Writing, bool Selected);

public sealed record StudioSourceRack(
    StudioSourceItem Current, string AccessibleName, IReadOnlyList<StudioSourceItem> Items)
{
    public static StudioSourceRack Create(IReadOnlyList<StudioSource> sources, string selectedId, bool writing,
        Func<string, string> localize, Func<StudioSource, bool>? nativeAvailable = null)
    {
        var items = sources.Select(source =>
        {
            bool selected = source.Id == selectedId;
            bool recording = selected && writing;
            string? badge = recording ? "RecordingClock" : source.Support switch
            {
                StudioSourceSupport.Planned => "SourceStatusPlanned",
                StudioSourceSupport.Native when nativeAvailable?.Invoke(source) == false => "StudioNativeSource",
                _ => null
            };
            return new StudioSourceItem(source, localize(source.Name), localize(source.Description),
                badge == null ? null : localize(badge), recording, selected);
        }).ToArray();
        var current = items.Single(item => item.Selected);
        return new(current, $"{localize("Capture")} · {current.Name}", items);
    }
}
