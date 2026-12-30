using CaptureRack.Core;

namespace CaptureRack.SignalCapture;

// Transport commands run on the owner's context. Acquisition and verification run off that context.
public sealed class RfCaptureSession
{
    private CaptureOperation? preview;
    private CaptureOperation? recording;
    private RfPreviewSession? receiver;
    private Task? readerTask;
    private bool closing;
    private readonly Func<RfRampQc, Task>? verify;
    private readonly Func<RfRecording, string, string?, Func<int?>, Action<RfMeasurement>, CancellationToken, RfRampQc?>? capture;
    private readonly Action<Action<byte[], int>, CancellationToken>? read;

    public RfCaptureSession() : this(null, null) { }

    internal RfCaptureSession(Func<RfRampQc, Task>? verify,
        Func<RfRecording, string, string?, Func<int?>, Action<RfMeasurement>, CancellationToken, RfRampQc?>? capture,
        Action<Action<byte[], int>, CancellationToken>? read = null)
    {
        this.read = read;
        this.verify = verify;
        this.capture = capture;
    }

    public bool PreviewActive => preview is not null;
    public bool PreviewStopping => preview?.IsStopping == true;
    public bool RecordingActive => recording is not null;
    public bool RecordingStopping => recording?.IsStopping == true;
    private readonly RfRampVerificationQueue checks = new();
    public RfClipHistory ClipHistory { get; } = new();
    private Task historyIdle = Task.CompletedTask;
    public Task HistoryIdle => historyIdle;
    public Task VerificationIdle => checks.Completion;
    public event Action<RfRampQc, Task, Task>? VerificationQueued;

    public async Task StartPreviewAsync(RfRecording? input, Func<CancellationToken, Task> present)
    {
        if (closing || preview is not null || recording is not null)
            throw new InvalidOperationException("RF source is busy.");
        var operation = preview = new();
        receiver = input is null ? null : new RfPreviewSession(input);
        try { await present(operation.Token); }
        finally
        {
            try
            {
                if (readerTask is { IsCompleted: false } reading)
                {
                    operation.RequestStop();
                    await reading;
                }
            }
            finally
            {
                readerTask = null;
                receiver = null;
                preview = null;
                operation.Dispose();
            }
        }
    }

    public Task ReadReceiverAsync(Func<int?> vga, Action<RfMeasurement> report, CancellationToken token,
        Action<byte[], int, long>? previewSamples = null)
    {
        var live = receiver;
        if (live is null || preview is null || preview.Token != token)
            throw new InvalidOperationException("RF receiver does not belong to this preview.");
        if (readerTask is not null) throw new InvalidOperationException("RF receiver already started.");
        return readerTask = Task.Run(() =>
        {
            if (read is null) live.Run(vga, report, token, previewSamples);
            else live.Run(read, report, token, previewSamples);
        });
    }

    public async Task RecordAsync(bool filePlayback, RfRecording request, string prefix, string? ffmpeg,
        Func<int?> vga, Action<RfMeasurement> report)
    {
        if (filePlayback || (PreviewActive && receiver is null))
            throw new InvalidOperationException("RF file playback cannot record.");
        if (closing || recording is not null || PreviewStopping)
            throw new InvalidOperationException("RF source is busy.");
        if (receiver is not null && readerTask is not { IsCompleted: false })
            throw new InvalidOperationException("RF preview receiver is not running.");
        if (receiver is not null && !receiver.Matches(request))
            throw new InvalidOperationException("RF recording configuration differs from the active receiver.");
        var operation = recording = new();
        var token = operation.Token;
        var live = receiver;
        try
        {
            RfReceiverClip.DirectWriter write = capture == null ? request.Capture :
                (path, tool, gain, measure, _, _, stop) => capture(request, path, tool, gain, measure, stop);
            if (!request.TestRamp)
            {
                var clip = new RfReceiverClip(prefix + request.Suffix) { Progress = report };
                if (live == null)
                    clip.BeginDirect(write, prefix, ffmpeg, vga, checks, createDirectory: true, token);
                else
                    clip.BeginAttached(live, prefix, ffmpeg, checks, createDirectory: true, detach: null, token);
                TrackHistory(ClipHistory.ObserveAsync(clip, request.Rtl != null));
                await clip.Completion;
                return;
            }
            var qc = await Task.Run(() =>
            {
                RfReceiverClip.PrepareOutput(prefix + request.Suffix);
                return live is null
                    ? write(prefix, ffmpeg, vga, report, null, null, token)
                    : live.Record(prefix, ffmpeg, token, report);
            });
            if (qc is not null)
            {
                var check = new RfRampCheck(checks, qc, verify);
                TrackHistory(ClipHistory.ObserveRampAsync(check));
                VerificationQueued?.Invoke(qc, check.Previous, check.Result);
            }
        }
        finally
        {
            recording = null;
            operation.Dispose();
        }
    }

    private void TrackHistory(Task observation) =>
        historyIdle = historyIdle.IsCompletedSuccessfully ? observation : Task.WhenAll(historyIdle, observation);

    public void StopRecording() => recording?.RequestStop();

    public void StopPreview()
    {
        if (!RecordingActive) preview?.RequestStop();
    }

    public async Task StopForCloseAsync()
    {
        closing = true;
        if (recording is { } clip)
        {
            await clip.StopAsync();
        }
        if (preview is { } source)
        {
            await source.StopAsync();
        }
        await Task.WhenAll(VerificationIdle, HistoryIdle);
    }
}
