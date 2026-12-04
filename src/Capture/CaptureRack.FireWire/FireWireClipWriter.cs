using CaptureRack.Core;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.TransportStream;

namespace CaptureRack.DirectShow.Windows.FireWire.MsTape;

public sealed record FireWireClip(string Path, long Bytes, TsStatistics? Analysis, DvStatistics? DvAnalysis, string? Error);

public sealed class FireWireClipWriter
{
    private readonly RawSampleRecording recording;
    private readonly TaskCompletionSource<FireWireClip> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string path;

    private int leadingBytes;

    internal FireWireClipWriter(string path, FireWireMediaFormat format, int leadingBytes = 0)
    {
        this.path = path;
        if (Path.Exists(path))
            throw new IOException($"Output already exists: {path}.");
        this.leadingBytes = leadingBytes;
        recording = format.Transport is { } layout ? new TsRecording(path, layout) : new DvRecording(path, format.Encoding);
    }

    public Task<FireWireClip> Completion => completion.Task;
    public long WrittenBytes => recording.WrittenBytes;
    internal bool Receive(CaptureSample sample)
    {
        if (leadingBytes != 0 && sample.Discontinuity && DvStreamAnalyzer.FrameSize(sample.Bytes) != 0)
            leadingBytes = 0;
        if (leadingBytes == 0)
            return recording.TryReceive(sample);
        var skipped = Math.Min(leadingBytes, sample.Bytes.Length);
        leadingBytes -= skipped;
        return skipped == sample.Bytes.Length || recording.TryReceive(new(sample.Bytes[skipped..],
            sample.Discontinuity, null, sample.EndTime));
    }

    // The session detaches this writer before calling Finish.
    internal void Finish(string? error)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using (recording)
                {
                    if (error is not null)
                        recording.Fail(6, error);
                    recording.Complete();
                    completion.TrySetResult(new(recording.Finalized ? path : recording.PartialPath,
                        recording.WrittenBytes, (recording as TsRecording)?.Analysis, (recording as DvRecording)?.Analysis,
                        recording.Failure?.Message));
                }
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
    }
}
