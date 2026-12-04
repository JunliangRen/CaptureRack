using CaptureRack.Core;

namespace CaptureRack.Camera;

public sealed record CameraSampleEvidence(int Bytes, CameraScan Scan, TimeSpan? Start, TimeSpan? End,
    bool Discontinuity, bool Complete)
{
    public static CameraSampleEvidence From(CameraVideoFormat format, CaptureSample sample, CameraScan scan, bool corrupt) =>
        new(sample.Bytes.Length, scan, sample.StartTime, sample.EndTime, sample.Discontinuity,
            !corrupt && format.IsComplete(sample.Bytes.Length));
}

public sealed record CameraFormatCheck(CameraVideoFormat? Negotiated, CameraSampleEvidence? Sample, string? Failure)
{
    public static CameraFormatCheck Run(string device, CameraInspectorMode mode, bool sample, CancellationToken token) =>
        Inspect((format, receive, stop) => CameraVideoStream.Run(device, mode, format, receive, () => { }, stop),
            sample, TimeSpan.FromSeconds(5), token);

    internal static CameraFormatCheck Inspect(Action<Action<CameraVideoFormat>, CameraVideoHandler, CancellationToken> stream,
        bool sample, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        CameraVideoFormat? format = null;
        CameraSampleEvidence? first = null;
        try
        {
            stream(value =>
            {
                if (stop.IsCancellationRequested) return;
                format = value;
                if (!sample) stop.Cancel();
            }, (packet, scan, corrupt) =>
            {
                if (!sample || first != null || stop.IsCancellationRequested) return;
                if (format == null) throw new InvalidDataException("Received a camera sample before its format.");
                first = CameraSampleEvidence.From(format, packet, scan, corrupt);
                stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            token.ThrowIfCancellationRequested();
            return new(format, first, error.Message);
        }
        token.ThrowIfCancellationRequested();
        if (format == null || sample && first == null)
            return new(format, first, deadline.IsCancellationRequested ? "Camera inspection timed out." : "Camera inspection ended before delivery.");
        return new(format, first, first is { Complete: false } ? "Incomplete camera sample." : null);
    }
}
