using System.Diagnostics;
using CaptureRack.Core;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using CaptureRack.QualityControl;

namespace CaptureRack.FireWire;

public abstract class FireWireReceiveSession
{
    private readonly object gate = new();
    private FireWireMediaFormat? format;
    private FireWireClipWriter? activeRecording;
    private long receivedBytes;
    private long lastInput;
    private FireWireTsMonitor? tsMonitor;
    private DvStreamAnalyzer? dvMonitor;
    private DvStatistics? dvInfo;
    private FireWireTsInfo? streamInfo;
    private FireWireTransportInfo? transportInfo;
    private int transportSupported = -1;
    internal static readonly TimeSpan InputGap = TimeSpan.FromSeconds(2);
    private bool ended;

    public FireWireTsInfo? StreamInfo => HasRecentInput ? Volatile.Read(ref streamInfo) : null;
    public DvStatistics? DvInfo => HasRecentInput ? Volatile.Read(ref dvInfo) : null;
    public FireWireTransportInfo? TransportInfo => Volatile.Read(ref transportInfo);
    public bool? SupportsTransportInfo => Volatile.Read(ref transportSupported) switch { 0 => false, 1 => true, _ => null };

    public long ReceivedBytes => Interlocked.Read(ref receivedBytes);
    public FireWireMediaFormat? Format { get { lock (gate) return format; } }
    public long ReceivedUnits => Format?.Transport is { } transport ? ReceivedBytes / transport.Stride : Volatile.Read(ref dvInfo)?.Frames ?? 0;
    public bool CanRecord
    {
        get
        {
            lock (gate)
                return CanRecordCore;
        }
    }
    private bool CanRecordCore => !ended && HasRecentInput && format is not null &&
        (dvMonitor is null || (dvInfo?.Frames > 0 && dvMonitor.BytesToFrameBoundary is not null));
    public bool HasRecentInput => Interlocked.Read(ref lastInput) is var input && input != 0 &&
        Stopwatch.GetElapsedTime(input) < InputGap;

    public FireWireClipWriter StartRecording(string path)
    {
        lock (gate)
        {
            if (!CanRecordCore || format is not { } negotiated || activeRecording is not null)
                throw new InvalidOperationException("Wait for i.LINK stream data before starting recording.");
            return activeRecording = new FireWireClipWriter(path, negotiated, dvMonitor?.BytesToFrameBoundary ?? 0);
        }
    }

    public void StopRecording(FireWireClipWriter writer)
    {
        lock (gate)
        {
            if (activeRecording != writer)
                return;
            activeRecording = null;
            writer.Finish(null);
        }
    }

    public virtual void Run(string deviceId, CaptureSampleHandler? preview, CancellationToken stop, Action? streamChanged = null,
        string? simulationFfmpeg = null)
    {
        string? error = null;
        try
        {
            stop.ThrowIfCancellationRequested();
            ReadSource(deviceId, Receive, ReportFailure, simulationFfmpeg, stop);

            if (error is not null)
                throw new FireWireException(6, error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error ??= ex.Message;
            throw;
        }
        finally
        {
            lock (gate)
            {
                ended = true;
                activeRecording?.Finish(error);
                activeRecording = null;
            }
        }

        bool Receive(CaptureSample sample)
        {
            if (stop.IsCancellationRequested)
                return true;
            lock (gate)
            {
                if (activeRecording is { } recording && !recording.Receive(sample))
                {
                    activeRecording = null;
                    recording.Finish(null);
                }
                Interlocked.Add(ref receivedBytes, sample.Bytes.Length);
                if (!sample.Bytes.IsEmpty)
                {
                    if (tsMonitor is { } monitor)
                    {
                        if (monitor.Feed(sample.Bytes))
                            streamChanged?.Invoke();
                        Volatile.Write(ref streamInfo, monitor.Snapshot);
                    }
                    if (dvMonitor is { } dv)
                    {
                        var previous = Volatile.Read(ref dvInfo);
                        dv.Feed(sample.Bytes, sample.Discontinuity);
                        var current = dv.Snapshot;
                        if (previous is not null && current.FormatChanges != previous.FormatChanges)
                            streamChanged?.Invoke();
                        Volatile.Write(ref dvInfo, current);
                    }
                    Interlocked.Exchange(ref lastInput, Stopwatch.GetTimestamp());
                }
            }
            return preview is null || preview(sample);
        }

        void ReportFailure(string message) => Interlocked.CompareExchange(ref error, message, null);
    }

    protected abstract void ReadSource(string deviceId, CaptureSampleHandler receive, Action<string> failure,
        string? simulationFfmpeg, CancellationToken stop);

    protected void SetFormat(FireWireMediaFormat negotiated)
    {
        lock (gate)
        {
            format = negotiated;
            tsMonitor = negotiated.Transport is { } layout ? new FireWireTsMonitor(layout) : null;
            dvMonitor = negotiated.IsDv ? new(negotiated.Encoding) : null;
        }
    }

    protected void SetTransportSupported(bool value) => Volatile.Write(ref transportSupported, value ? 1 : 0);
    protected void SetTransportInfo(FireWireTransportInfo value) => Volatile.Write(ref transportInfo, value);
}
