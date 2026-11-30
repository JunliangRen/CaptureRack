using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.DirectShow.Windows.Capture;

// Transport commands run on one owner context. The graph and the writer run on workers;
// their completion returns to the owner before the next clip or graph can start.
internal sealed class DirectShowLiveSession(
    Func<DirectShowSampleSession.RawFrame, int, int, Task<byte[]>> decodeJpeg,
    DirectShowGraphRunner runGraph)
{
    internal DirectShowLiveSession(Func<DirectShowSampleSession.RawFrame, int, int, Task<byte[]>> decodeJpeg)
        : this(decodeJpeg, new DirectShowBackend().RunPreview) { }

    private CaptureOperation? source;
    private CaptureOperation? clip;
    internal bool Closing { get; private set; }
    internal bool IsCapturing => source is not null;
    internal bool IsStopping => source?.IsStopping == true;
    internal bool IsFinalizing => clip?.IsStopping == true;
    internal DirectShowPreviewSession? Preview { get; private set; }
    internal DirectShowRecording? Recording { get; private set; }
    internal long? RejectedPackets => Recording?.RejectedPackets ?? lastRejected;
    private long? lastRejected;
    internal bool CanRecord => !Closing && !IsStopping && Preview is { Received: > 0, NegotiatedVideo: { } video } active
        && DirectShowRecording.Supports(video, active.NegotiatedAudio);

    internal async Task RunPreviewAsync(DirectShowCaptureRequest request, PreviewFeed feed,
        Action started, Action<DirectShowPreviewSession, DirectShowCaptureResult?, Exception?> ended)
    {
        if (Closing || source is not null || clip is not null)
            return;
        using var operation = source = new CaptureOperation();
        var active = Preview = new DirectShowPreviewSession(feed, runGraph, decodeJpeg);
        lastRejected = null;
        DirectShowCaptureResult? result = null;
        Exception? failure = null;
        try
        {
            started();
            result = await active.RunAsync(request, operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsStopping) { }
        catch (Exception error) { failure = error; }
        finally
        {
            Preview = null;
            source = null;
            ended(active, result, failure);
        }
    }

    internal async Task RecordAsync(string path, (string?, string?) tools, string? device,
        RecordingEncoding encoding, Action<NativeContainerAttempt>? progress, Action started,
        Action<ClipResult> ended)
    {
        if (!CanRecord || clip is not null || Preview is not { } active)
            throw new InvalidOperationException("The DirectShow recording cannot start in the current preview state.");

        using var operation = clip = new CaptureOperation();
        string? published = null;
        Exception? failure = null;
        try
        {
            var writer = Recording = active.StartRecording(path, tools, device, progress, encoding);
            lastRejected = null;
            try { started(); }
            catch (Exception error)
            {
                failure = error;
                active.FinishRecording(writer);
            }
            published = await writer.Completion;
        }
        catch (Exception error) { failure ??= error; }
        finally
        {
            if (Recording is { } writer)
            {
                active.FinishRecording(writer);
                lastRejected = writer.RejectedPackets;
            }
            var finished = Recording;
            Recording = null;
            clip = null;
            ended(DescribeClip(finished, published, encoding, failure));
        }
    }

    private static ClipResult DescribeClip(DirectShowRecording? finished, string? published, RecordingEncoding encoding, Exception? failure)
    {
        string? report = null;
        var partial = finished?.PartialPath;
        if (finished is { ReportError: null })
        {
            if (published is not null)
            {
                var pathToReport = encoding.IsSoftware ? published + ".encoding.json" : NativeCaptureReport.PathFor(published);
                if (File.Exists(pathToReport)) report = pathToReport;
            }
            else
            {
                report = new[] { finished.PartialPath + ".checkpoint.json", NativeCaptureReport.PathFor(finished.PartialPath) }
                    .FirstOrDefault(File.Exists);
            }
        }
        return new(published, report, File.Exists(partial) ? partial : null, finished?.ReportError, failure);
    }

    internal sealed record ClipResult(string? PublishedPath, string? ReportPath, string? PartialPath, string? ReportError, Exception? Error);

    internal Task StopRecordingAsync()
    {
        if (clip is not { } operation)
            return Task.CompletedTask;

        if (!operation.IsStopping && Recording is { } writer)
        {
            operation.RequestStop();
            if (Preview is { } active)
                active.FinishRecording(writer);
            else
                writer.Complete();
        }
        return operation.Completion;
    }

    internal void StopPreview()
    {
        if (source is not { IsStopping: false } operation)
            return;
        _ = StopRecordingAsync();
        operation.RequestStop();
    }

    internal async Task StopForCloseAsync()
    {
        Closing = true;
        var sourceEnded = source?.Completion;
        var clipEnded = clip?.Completion;
        StopPreview();
        if (sourceEnded is not null) await sourceEnded;
        if (clipEnded is not null) await clipEnded;
    }
}
