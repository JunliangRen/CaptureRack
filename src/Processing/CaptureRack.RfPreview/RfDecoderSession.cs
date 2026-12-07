using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using VHSDecode.Preview;

namespace CaptureRack.App;

// The workspace thread owns track selection and shutdown. Sample delivery may run on the capture thread.
internal sealed class RfDecoderSession
{
    private RfPreviewDecoder? current;
    internal RfPreviewDecoder? Current => Volatile.Read(ref current);
    private bool measureSwitch;
    private long selectionVersion;
    internal Task PendingStops { get; private set; } = Task.CompletedTask;

    internal void SelectScope(bool filePlayback, RfScopeSignal signal)
    {
        measureSwitch = filePlayback || signal == RfScopeSignal.HeadSwitch;
        if (Current is { } decoder) decoder.MeasureSwitch = measureSwitch;
    }

    internal void Start(RealtimePreviewOptions options, RfPreviewAudio? audio, string? label,
        Func<int, IPreviewSpeaker> openSpeaker, Action<RfPreviewDecoder>? configure = null)
    {
        if (Current != null) throw new InvalidOperationException("Stop the current RF decoder before starting another track.");
        selectionVersion++;
        IPreviewSpeaker? speaker = options.AudioTrack switch
        {
            PreviewAudioTrack.None => null,
            PreviewAudioTrack.LaserDiscDigitalPcm or PreviewAudioTrack.LaserDiscDts => openSpeaker(44_100),
            _ => openSpeaker(48_000)
        };
        RfPreviewDecoder? next = null;
        try
        {
            next = new(options, audio, label, speaker) { MeasureSwitch = measureSwitch };
            configure?.Invoke(next);
            Volatile.Write(ref current, next);
        }
        catch
        {
            if (next == null) speaker?.Dispose();
            else TrackStop(next, false);
            throw;
        }
    }

    internal void Offer(byte[] samples, int length, long firstSample) => Current?.Offer(samples, length, firstSample);

    internal Task StopCurrent(bool drain = false)
    {
        // A paused seek or track change supersedes the last field even if its decoder is already draining.
        selectionVersion++;
        return Interlocked.Exchange(ref current, null) is { } previous ? TrackStop(previous, drain) : Task.CompletedTask;
    }

    internal async Task FinishCurrentAsync(bool drain, Action<RfPreviewDecoder> present)
    {
        if (Current is not { } last) return;
        var stopped = StopCurrent(drain);
        long selection = selectionVersion;
        await stopped;
        if (selection == selectionVersion) present(last);
    }

    private Task TrackStop(RfPreviewDecoder previous, bool drain)
    {
        var stopped = previous.StopAsync(drain);
        PendingStops = PendingStops.IsCompletedSuccessfully ? stopped : Task.WhenAll(PendingStops, stopped);
        return stopped;
    }
}
