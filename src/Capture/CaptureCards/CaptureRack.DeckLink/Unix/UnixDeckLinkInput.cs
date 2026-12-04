using CaptureRack.Audio;
using CaptureRack.DeckLink.Capture;

namespace CaptureRack.DeckLink;

public static class UnixDeckLinkCapture
{
    public static uint? GetLockedVideoInputMode(CaptureDevice device, uint connection)
    {
        using var input = UnixDeckLinkInput.OpenForStatus(device);
        if (input == null) return null;
        // Only the physically routed connector has a meaningful status. Never change it to probe another input.
        return DeckLinkCapture.ReadLockedMode(input, connection, () => input.SignalLocked == true, () => input.DetectedMode);
    }

    public static VancScanResult ScanVanc(CaptureDevice device, CaptureRouting routing, uint? requestedMode,
        AnalogInputOptions analog, IProgress<VancScanProgress> progress, CancellationToken stop)
    {
        if (!DeckLinkCapture.IsVancScanInput(routing.Video))
            throw new ArgumentException("VANC/VBI scanning is unavailable on this input.", nameof(routing));
        stop.ThrowIfCancellationRequested();
        using var input = new UnixDeckLinkInput(device);
        if (input.IsBusy == true)
            throw new InvalidOperationException("The DeckLink is already in use. Stop capture or playback before scanning.");
        return new DeckLinkCapture.InputRoutingScope(input, routing with { VancInput = null }, analog).Run(() =>
        {
            var modes = device.VideoSources.FirstOrDefault(source => source.Id == routing.Video)?.TenBitModes
                ?? throw new InvalidOperationException("The selected DeckLink video input is unavailable.");
            return DeckLinkCapture.ScanVancInput(input, input, routing.Video, modes, requestedMode, input.HasStatus, progress, stop);
        });
    }

    public static CaptureStats Run(CaptureDevice device, CaptureRouting routing, uint? requestedMode,
        CapturePixelFormat pixelFormat, CaptureAudioFormat audioFormat, uint audioChannels, AnalogInputOptions? analog,
        PreviewFeed preview, PreviewRecorder recorder, SpeakerMonitor? speaker, Action<VideoMode, CaptureStats> progress,
        CancellationToken stop)
    {
        if (audioFormat is not (CaptureAudioFormat.Pcm16 or CaptureAudioFormat.Pcm32))
            throw new ArgumentOutOfRangeException(nameof(audioFormat));
        if (!CaptureAudio.IsValidChannelCount(audioChannels))
            throw new ArgumentOutOfRangeException(nameof(audioChannels));
        var modes = device.VideoSources.FirstOrDefault(source => source.Id == routing.Video)?.ModesFor(pixelFormat)
            ?? throw new InvalidOperationException("The selected DeckLink video input is unavailable.");
        stop.ThrowIfCancellationRequested();
        using var input = new UnixDeckLinkInput(device);
        var channels = CaptureAudio.NormalizeChannels(audioChannels, device.MaxAudioChannels, routing.Audio);
        return new DeckLinkCapture.InputRoutingScope(input, routing, analog).Run(() =>
            DeckLinkCapture.RunCapture(input, device with { Modes = modes }, requestedMode, null, progress,
                preview, pixelFormat, null, audioFormat, recorder, speaker, channels, stop));
    }
}

// A single worker owns this handle and all changes to routing. Frame callbacks run on the SDK's threads.
internal sealed class UnixDeckLinkInput : IVancScanInput, IInputConfiguration, IDisposable
{
    private IntPtr handle;
    private DeckLinkNative.Samples? samples;
    private DeckLinkNative.Mode? modeChanged;

    internal UnixDeckLinkInput(CaptureDevice device)
    {
        DeckLinkCapture.Check(DeckLinkNative.Open(device.Index, device.PersistentId.HasValue ? 1 : 0,
            device.PersistentId.GetValueOrDefault(), out handle), "Open DeckLink input");
    }

    private UnixDeckLinkInput(IntPtr opened) => handle = opened;

    internal static UnixDeckLinkInput? OpenForStatus(CaptureDevice device)
    {
        var hr = DeckLinkNative.OpenForStatus(device.Index, device.PersistentId.HasValue ? 1 : 0,
            device.PersistentId.GetValueOrDefault(), out var opened);
        DeckLinkCapture.Check(hr, "Open DeckLink status");
        return opened == IntPtr.Zero ? null : new(opened);
    }

    internal bool HasStatus => DeckLinkNative.HasStatus(handle) != 0;
    internal bool? IsBusy => DeckLinkNative.Busy(handle, out var busy) == 0 ? busy != 0 : null;
    public uint DetectedMode => DeckLinkNative.Detected(handle, out var id) == 0 ? (uint)id : 0;
    public bool? SignalLocked => DeckLinkNative.Lock(handle, out var locked) == 0 ? locked != 0 : null;
    public int EnableVideoInput(uint mode, uint format, uint flags) => DeckLinkNative.EnableVideo(handle, mode, format, flags);
    public int EnableAudioInput(uint rate, uint depth, uint channels) => DeckLinkNative.EnableAudio(handle, rate, depth, channels);
    public int GetInt(uint id, out long value) => DeckLinkNative.GetInt(handle, id, out value);
    public int SetInt(uint id, long value) => DeckLinkNative.SetInt(handle, id, value);
    public int GetFloat(uint id, out double value) => DeckLinkNative.GetFloat(handle, id, out value);
    public int SetFloat(uint id, double value) => DeckLinkNative.SetFloat(handle, id, value);
    public int GetFlag(uint id, out int value) => DeckLinkNative.GetFlag(handle, id, out value);
    public int SetFlag(uint id, int value) => DeckLinkNative.SetFlag(handle, id, value);
    public int StartStreams() => DeckLinkNative.Start(handle);
    public int StopStreams() => DeckLinkNative.Stop(handle);
    public int DisableAudioInput() => DeckLinkNative.DisableAudio(handle);
    public int DisableVideoInput() => DeckLinkNative.DisableVideo(handle);

    public int SetScanCallback(VancFrameCollector? collector)
    {
        if (collector == null) return SetCallback(null);
        samples = (video, _) => CaptureCallback.ObserveVanc(video, collector);
        return DeckLinkNative.Callback(handle, samples, null);
    }

    public int SetCallback(CaptureCallback? callback)
    {
        if (callback != null)
        {
            samples = callback.AcceptUnixSamples;
            modeChanged = callback.ObserveDetectedMode;
            return DeckLinkNative.Callback(handle, samples, modeChanged);
        }
        var hr = DeckLinkNative.Callback(handle, null, null);
        // The native adapter drains active delegates before returning, including failed SDK disconnects.
        samples = null;
        modeChanged = null;
        return hr;
    }

    public void Dispose()
    {
        if (handle == IntPtr.Zero) return;
        DeckLinkNative.Close(handle);
        handle = IntPtr.Zero;
        GC.KeepAlive(samples);
        GC.KeepAlive(modeChanged);
    }
}
