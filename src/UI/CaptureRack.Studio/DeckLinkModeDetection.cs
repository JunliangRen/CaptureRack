using System.Runtime.InteropServices;
using CaptureRack.DeckLink;

namespace CaptureRack.Studio;

// Accessed on the window dispatcher. Only the read-only SDK call runs on a worker.
internal sealed class DeckLinkModeDetection(Func<CaptureDevice, uint, uint?> read)
{
    internal sealed record Input(CaptureDevice Device, VideoInputSource Route, CapturePixelFormat Format);
    private Input? selected;
    private long generation;
    private bool reading;
    public VideoMode? Observed { get; private set; }
    public VideoMode? LastLocked { get; private set; }

    public bool Select(Input? input)
    {
        if (selected == input) return false;
        selected = input;
        generation++;
        LastLocked = Observed = null;
        return true;
    }

    public async Task RefreshAsync(Func<bool> canPublish, Action<VideoMode?, bool> publish)
    {
        if (reading || selected is not { } input || !canPublish()) return;
        var start = generation;
        reading = true;
        try
        {
            uint? id;
            try { id = await Task.Run(() => read(input.Device, input.Route.Id)); }
            catch (COMException) { return; }

            if (generation != start || !canPublish()) return;
            var mode = id.HasValue ? input.Route.ModesFor(input.Format).FirstOrDefault(m => m.Id == id) : null;
            var changed = mode != Observed;
            Observed = mode;
            if (mode != null) LastLocked = mode;
            publish(mode, changed);
        }
        finally { reading = false; }
    }
}
