namespace CaptureRack.QualityControl;

public sealed class QcHistory<TEntry>(Func<TEntry, Guid> getId, int maxEntries = 30) where TEntry : class
{
    private readonly List<TEntry> entries = [];

    public IReadOnlyList<TEntry> Entries => entries;

    public void Record(TEntry entry)
    {
        var id = getId(entry);
        entries.RemoveAll(existing => getId(existing) == id);
        entries.Insert(0, entry);
        if (entries.Count > maxEntries)
            entries.RemoveRange(maxEntries, entries.Count - maxEntries);
    }

    public void TransformAll(Func<TEntry, TEntry> transform)
    {
        for (var i = 0; i < entries.Count; i++)
            entries[i] = transform(entries[i]);
    }

    public TEntry? Find(Guid id) =>
        entries.FirstOrDefault(entry => getId(entry) == id);

    public void Clear() => entries.Clear();
}
