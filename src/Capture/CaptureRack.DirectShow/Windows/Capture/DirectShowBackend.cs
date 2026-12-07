using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Core;
using CaptureRack.DirectShow.Windows.Interop;
using static CaptureRack.DirectShow.Windows.Interop.DirectShowInterop;

namespace CaptureRack.DirectShow.Windows.Capture;

public sealed record DirectShowCaptureRequest(string Device, int VideoFormat, int? AudioFormat, TimeSpan Duration)
{
    public DirectShowInputRoute? InputRoute { get; init; }
    public DirectShowFormat? ExpectedVideo { get; init; }
    public DirectShowFormat? ExpectedAudio { get; init; }
}
public sealed record DirectShowStreamStats(long Samples, long Bytes, long TimestampedSamples,
    long DiscontinuitiesAfterFirst, long TimestampRegressions, long? FirstStart100ns, long? LastStart100ns, long? LastEnd100ns,
    int? MinSampleBytes, int? MaxSampleBytes)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal CapturePacketInfo? First { get; init; }

    internal static DirectShowStreamStats From(CapturePacketStatistics s) => new(s.Samples, s.Bytes, s.TimestampedSamples,
        s.DiscontinuitiesAfterFirst, s.TimestampRegressions, s.FirstStart100ns, s.LastStart100ns, s.LastEnd100ns,
        s.MinSampleBytes, s.MaxSampleBytes) { First = s.First };
}
public sealed record DirectShowCaptureResult(DirectShowDevice Device, DirectShowFormat VideoFormat, DirectShowFormat? AudioFormat,
    DirectShowStreamStats Video, DirectShowStreamStats? Audio, int? DriverDroppedFrames, string StopReason, string? Error)
{
    public bool ReceivedRequestedStreams => Video.Samples > 0 && (Audio is null || Audio.Samples > 0);
}

public sealed unsafe class DirectShowBackend : ICaptureBackend<DirectShowDevice, DirectShowCaptureRequest,
    DirectShowCaptureResult, DirectShowCaptureResult>
{
    public const string BackendId = "windows.directshow";
    public string Id => BackendId;
    public CaptureBackendCategory Category => CaptureBackendCategory.Video;

    public IReadOnlyList<DirectShowDevice> GetDevices(bool includeCapabilities = false)
    {
        CheckPlatform();
        using var apartment = new ComApartment();
        return CaptureSource.List();
    }

    public DirectShowDeviceCapabilities Probe(string selector) => Probe(selector, null);

    internal DirectShowDeviceCapabilities Probe(string selector, DirectShowInputRoute? requested)
    {
        CheckPlatform();
        using var apartment = new ComApartment();
        using var source = CaptureSource.Open(selector, out var device, readFormats: false);
        DirectShowInputRoute[] choices = [];
        DirectShowInputRoute? current = null;
        string? failure = null;
        using var graph = new DirectShowGraph();
        try
        {
            graph.AddSource(source.Filter, device.Name);
            using var bar = graph.FindCrossbar();
            if (requested != null)
            {
                try { DirectShowCrossbar.Select(bar.Value, requested, source.Filter); }
                catch (IOException error) { failure = error.Message; }
            }
            (choices, current) = DirectShowCrossbar.Read(bar.Value, source.Filter);
        }
        catch (Exception error) when (error is DirectShowException or InvalidDataException)
        {
            failure = error.Message;
        }
        source.ReadFormats();
        return new(device, source.HasDroppedFrameCounter, source.DescribeFormats(device.Id))
        {
            Inputs = choices, CurrentInput = current, InputError = failure
        };
    }

    public DirectShowControl[] CameraControls(string selector, DirectShowControlChange? change = null)
    {
        CheckPlatform();
        using var apartment = new ComApartment();
        using var source = CaptureSource.Open(selector, out var device, readFormats: false);
        return change is null ? DirectShowControls.Read(source.Filter, device.Id) : DirectShowControls.Apply(source.Filter, device.Id, change);
    }

    public DirectShowDiagnosticDevice DescribeDeviceForDiagnostics(string selector, bool includeControls)
    {
        CheckPlatform();
        var (hardwareId, version) = DirectShowDriverInfo.Read(selector);
        try
        {
            return new(hardwareId, version, includeControls ? CameraControls(selector) : null, null);
        }
        catch (Exception error)
        {
            return new(hardwareId, version, null, DirectShowDiagnosticFailure.FromException("Read camera controls", error));
        }
    }

    public DirectShowDiagnosticCheck CheckCaptureForDiagnostics(DirectShowCaptureRequest request, CancellationToken cancellation)
    {
        var stage = "Open device";
        DirectShowFormat? video = null, audio = null;
        try
        {
            var result = RunCore(request, _ => { }, cancellation, step =>
            {
                if (step != "Stop the DirectShow graph.")
                    stage = step;
            }, (activeVideo, activeAudio) => (video, audio) = (activeVideo, activeAudio), null, null, null);
            var failure = result.Error is { } error ? DirectShowDiagnosticFailure.FromCaptureError(error) : null;
            return new(video, audio, result, failure) { FirstVideoPacket = result.Video.First, FirstAudioPacket = result.Audio?.First };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(video, audio, null, DirectShowDiagnosticFailure.FromException(stage, error));
        }
    }

    public DirectShowCaptureResult Run(DirectShowCaptureRequest request, Action<DirectShowCaptureResult> progress,
        CancellationToken cancellation) => Run(request, progress, cancellation, null);

    public DirectShowCaptureResult Run(DirectShowCaptureRequest request, Action<DirectShowCaptureResult> progress,
        CancellationToken cancellation, Action<string>? trace) =>
        RunCore(request, progress, cancellation, trace, null, null, null, null);

    public DirectShowCaptureResult RunPreview(DirectShowCaptureRequest request,
        Action<DirectShowFormat, DirectShowFormat?> onFormats, CaptureSampleHandler video,
        CaptureSampleHandler audio, CancellationToken cancellation,
        Action<Func<DirectShowControlChange?, DirectShowControl[]>>? serviceControls = null, Action<string>? trace = null) =>
        RunCore(request with { Duration = TimeSpan.MaxValue }, _ => { }, cancellation, trace, onFormats, video, audio, serviceControls);

    private static DirectShowCaptureResult RunCore(DirectShowCaptureRequest request,
        Action<DirectShowCaptureResult> progress, CancellationToken cancellation, Action<string>? trace,
        Action<DirectShowFormat, DirectShowFormat?>? onFormats, CaptureSampleHandler? onVideo, CaptureSampleHandler? onAudio,
        Action<Func<DirectShowControlChange?, DirectShowControl[]>>? serviceControls)
    {
        CheckPlatform();
        if (onFormats is not null)
            cancellation.ThrowIfCancellationRequested();
        if (request.Duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(request), "Capture duration cannot be negative.");

        using var apartment = new ComApartment();
        trace?.Invoke("Open device and read advertised media types.");
        using var source = CaptureSource.Open(request.Device, out var device, readFormats: request.InputRoute == null);
        DirectShowSink? videoSink = null, audioSink = null;
        try
        {
            trace?.Invoke("Create DirectShow capture graph.");
            using var graph = new DirectShowGraph();
            graph.AddSource(source.Filter, device.Name);
            using var bar = request.InputRoute == null ? null : graph.FindCrossbar();
            if (request.InputRoute is { } route)
            {
                DirectShowCrossbar.Select(bar!.Value, route, source.Filter);
                source.ReadFormats();
            }
            var video = source.Select(request.VideoFormat, "video");
            var audio = request.AudioFormat is { } audioIndex ? source.Select(audioIndex, "audio") : null;
            if ((request.ExpectedVideo is { } expectedVideo && source.ResolveScanMode(video.Format, device.Id) != expectedVideo) ||
                (request.ExpectedAudio is { } expectedAudio && audio?.Format != expectedAudio))
                throw new InvalidOperationException("The requested device formats changed. Refresh the device and try again.");
            if (audio is not null && audio.Pin == video.Pin)
                throw new InvalidOperationException("The selected video and audio formats must be on separate output pins.");

            string? error = null;
            void ReportFailure(string message) => Interlocked.CompareExchange(ref error, message, null);

            var videoStats = new CapturePacketCounter();
            var audioStats = audio is null ? null : new CapturePacketCounter();
            videoSink = new DirectShowSink(video.MediaType, sample => videoStats.Receive(sample) && (onVideo?.Invoke(sample) ?? true), ReportFailure);
            audioSink = audio is null ? null : new DirectShowSink(audio.MediaType,
                sample => audioStats!.Receive(sample) && (onAudio?.Invoke(sample) ?? true), ReportFailure);
            trace?.Invoke("Set video media type.");
            CaptureSource.SetFormat(video);
            if (audio is not null)
            {
                trace?.Invoke("Set audio media type.");
                CaptureSource.SetFormat(audio);
            }

            trace?.Invoke("Connect video pin to the managed sink.");
            var videoFormat = source.ResolveScanMode(Connect(graph, video, videoSink), device.Id);
            if (audio is not null)
                trace?.Invoke("Connect audio pin to the managed sink.");
            var audioFormat = audio is null ? null : Connect(graph, audio, audioSink!);
            if (request.InputRoute is { } confirmed)
            {
                DirectShowCrossbar.Confirm(bar!.Value, confirmed, source.Filter);
                videoFormat = videoFormat with { InputConnector = confirmed.Input };
            }
            onFormats?.Invoke(videoFormat, audioFormat);
            var reason = request.Duration == TimeSpan.Zero ? "negotiated" : "duration";
            var dropped = (int?)null;
            DirectShowCaptureResult Snapshot(string stopReason) => new(device, videoFormat, audioFormat,
                DirectShowStreamStats.From(videoStats.Snapshot()), audioStats == null ? null : DirectShowStreamStats.From(audioStats.Snapshot()),
                dropped, stopReason, Volatile.Read(ref error));
            try
            {
                if (cancellation.IsCancellationRequested)
                {
                    reason = "cancelled";
                }
                else if (request.Duration > TimeSpan.Zero)
                {
                    graph.Start(useSystemClock: true, trace);
                    if (request.InputRoute is { } running) DirectShowCrossbar.Confirm(bar!.Value, running, source.Filter);
                    trace?.Invoke("Receive samples.");
                    Func<DirectShowControlChange?, DirectShowControl[]> accessControls = change => change is null
                        ? DirectShowControls.Read(source.Filter, device.Id) : DirectShowControls.Apply(source.Filter, device.Id, change);
                    var clock = Stopwatch.StartNew();
                    while (clock.Elapsed < request.Duration)
                    {
                        if (cancellation.IsCancellationRequested)
                        {
                            reason = "cancelled";
                            break;
                        }
                        if (Volatile.Read(ref error) is not null)
                            break;
                        if (graph.ReadEvents(ReportFailure) || videoSink.Ended)
                        {
                            reason = "end_of_stream";
                            break;
                        }
                        serviceControls?.Invoke(accessControls);
                        var remaining = request.Duration - clock.Elapsed;
                        if (remaining > TimeSpan.Zero)
                            cancellation.WaitHandle.WaitOne(remaining < TimeSpan.FromMilliseconds(50)
                                ? remaining : TimeSpan.FromMilliseconds(50));
                    }
                    trace?.Invoke("Read driver drop counter.");
                    dropped = source.ReadDroppedFrames();
                }
            }
            finally
            {
                trace?.Invoke("Stop the DirectShow graph.");
                graph.Stop(ReportFailure);
                videoSink.Stop();
                audioSink?.Stop();
            }

            var result = Snapshot(Volatile.Read(ref error) is null ? reason : "error");
            progress(result);
            return result;
        }
        finally
        {
            audioSink?.Dispose();
            videoSink?.Dispose();
        }
    }

    private static DirectShowFormat Connect(DirectShowGraph graph, CaptureSource.FormatEntry entry, DirectShowSink sink)
    {
        var kind = entry.Format.Kind;
        Check(graph.Connect(entry.Pin, entry.MediaType, sink, $"CaptureRack {kind} sink"),
            $"Connect DirectShow {kind} pin without conversion");
        DirectShowMediaType connected = default;
        try
        {
            Check(sink.ConnectionMediaType(&connected), $"Read negotiated DirectShow {kind} format");
            return CaptureMediaType.Describe(in connected, entry.Format.Index, entry.Format.PinId, entry.Format.PinName,
                includeBitmapHeader: kind == "video");
        }
        finally { DirectShowMediaType.Clear(&connected); }
    }

    private static void CheckPlatform()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("DirectShow probing requires a 64-bit Windows process.");
    }

}
