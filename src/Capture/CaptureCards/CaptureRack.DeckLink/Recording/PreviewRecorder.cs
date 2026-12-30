using CaptureRack.Audio;
using System.Runtime.ExceptionServices;
using CaptureRack.DeckLink.Capture;
using CaptureRack.Recording;

namespace CaptureRack.DeckLink;

// Each instance belongs to one preview. Each clip uses the mode of its attached callback.
public sealed class PreviewRecorder
{
    private readonly object gate = new();
    private CaptureCallback? callback;
    private MovRecording? recording;
    private bool finishingTestClip;
    private CaptureStats? savedOnDisconnect;
    private ExceptionDispatchInfo? finishError;
    private AudioMonitorRoute audioMonitorRoute = AudioMonitorRoute.Default;

    internal int PendingPackets
    {
        get { lock (gate) return recording?.PendingPackets ?? 0; }
    }

    internal void Connect(CaptureCallback input)
    {
        lock (gate)
        {
            callback = input;
            input.SetAudioMonitorRoute(audioMonitorRoute);
        }
    }

    public void SetAudioMonitorRoute(AudioMonitorRoute route)
    {
        CaptureCallback? current;
        lock (gate)
        {
            audioMonitorRoute = route;
            current = callback;
        }
        current?.SetAudioMonitorRoute(route);
    }

    internal void Disconnect()
    {
        lock (gate)
        {
            if (recording is not null)
            {
                try
                {
                    savedOnDisconnect = FinishAttachedRecording("The capture stream disconnected before recording was stopped.");
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
                {
                    finishError = ExceptionDispatchInfo.Capture(ex);
                }
            }
            callback = null;
        }
    }

    public bool ReadAudioFromUi { get; init; }

    public StereoLevels? ReadAudioLevels()
    {
        CaptureCallback? current;
        lock (gate)
            current = callback;
        return current?.ReadAudioLevels();
    }

    public DateTimeOffset Start(string path, CaptureAudioFormat? outputAudioFormat = null, RecordingEncoding? encoding = null) =>
        StartClip(path, outputAudioFormat, encoding).Started;

    internal (DateTimeOffset Started, MovRecording Writer) StartClip(string path, CaptureAudioFormat? outputAudioFormat, RecordingEncoding? encoding)
    {
        lock (gate)
        {
            var input = callback ?? throw new InvalidOperationException("Wait for the preview input to be ready before recording.");
            if (recording is not null || finishingTestClip || savedOnDisconnect is not null || finishError is not null)
                throw new InvalidOperationException("A recording is already running.");

            recording = input.AttachRecording(path, outputAudioFormat, encoding);
            return (DateTimeOffset.UtcNow, recording);
        }
    }

    public CaptureStats Finish(string? captureError = null)
    {
        MovRecording movie;
        CaptureStats stats;
        lock (gate)
        {
            if (savedOnDisconnect is { } saved)
            {
                savedOnDisconnect = null;
                return saved;
            }
            if (finishError is { } failure)
            {
                finishError = null;
                failure.Throw();
            }
            if (recording is not { PairsTestSignal: true } signal)
                return FinishAttachedRecording(captureError);

            // The UI reads the live meters through this gate. Reserve the clip slot, but
            // allow those reads while the detached test clip drains, encodes and publishes.
            movie = signal;
            stats = callback!.DetachRecording();
            recording = null;
            finishingTestClip = true;
        }
        try
        {
            using (movie) return FinishDetached(movie, stats, captureError);
        }
        finally
        {
            lock (gate) finishingTestClip = false;
        }
    }

    private CaptureStats FinishAttachedRecording(string? captureError)
    {
        using var active = recording ?? throw new InvalidOperationException("The recording is no longer active.");
        recording = null;
        return FinishDetached(active, callback!.DetachRecording(), captureError);
    }

    private static CaptureStats FinishDetached(MovRecording active, CaptureStats stats, string? captureError)
    {
        stats.Error ??= captureError;
        try
        {
            stats.Recording = active.Finish(stats.Error);
            return stats;
        }
        catch (Exception error) when (stats.RecordingError is { } first && first != error.Message &&
            error is IOException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            throw new IOException($"{first} {error.Message}", error);
        }
    }
}
