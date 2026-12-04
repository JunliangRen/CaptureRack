using System.Diagnostics;
using CaptureRack.Core;
using CaptureRack.DirectShow.Windows.Interop;
using CaptureRack.QualityControl;
using CaptureRack.FireWire;
using static CaptureRack.DirectShow.Windows.Interop.DirectShowInterop;

namespace CaptureRack.DirectShow.Windows.FireWire.MsTape;

public sealed class FireWireLiveSession : FireWireReceiveSession
{
    public override void Run(string deviceId, CaptureSampleHandler? preview, CancellationToken stop, Action? streamChanged = null,
        string? simulationFfmpeg = null)
    {
        FireWireCapture.CheckPlatform();
        base.Run(deviceId, preview, stop, streamChanged, simulationFfmpeg);
    }

    protected override unsafe void ReadSource(string deviceId, CaptureSampleHandler receive, Action<string> failure,
        string? simulationFfmpeg, CancellationToken stop)
    {
        using var apartment = new ComApartment();
        if (FireWireSimulation.All.FirstOrDefault(candidate => candidate.Id == deviceId) is { } simulation)
        {
            var executable = simulationFfmpeg ?? QcReports.FindTools().FfmpegPath ??
                throw new IOException("FFmpeg is required to generate the simulated i.LINK source.");
            var fixture = simulation.MakeFixtureAsync(executable, stop).GetAwaiter().GetResult();
            RunSimulation(simulation, fixture, receive, failure, stop);
        }
        else
        {
            using var devices = MsTapeDevices.Scan();
            var device = devices.Find(deviceId) ?? throw new FireWireException(3, $"Tape device not found: {deviceId}.");
            using var source = devices.Bind(deviceId);
            using var selected = MsTapeDevices.SelectOutput(source.Value, device.IsDv);
            try { RunGraph(source.Value, selected, receive, failure, stop); }
            catch (FireWireException ex) when (ex.ExitCode == 4 && Format is null && selected.Format.Transport == TsLayout.Ts192)
            {
                using var fallback = MsTapeDevices.SelectOutput(source.Value, requested: new(TsLayout.Ts188));
                RunGraph(source.Value, fallback, receive, failure, stop);
            }
        }
    }

    private unsafe void RunGraph(nint source, MsTapeOutput selected, CaptureSampleHandler receive,
        Action<string> failure, CancellationToken stop, DirectShowSink? simulatedSink = null,
        Action? replay = null)
    {
        int failed = 0;
        void DeviceFailure(string message)
        {
            Volatile.Write(ref failed, 1);
            failure(message);
        }
        using var nativeSink = simulatedSink is null ? FireWireGraph.CreateSink(selected, receive, DeviceFailure) : null;
        var sink = simulatedSink ?? nativeSink!;
        using var graph = new FireWireGraph();
        try
        {
            graph.Connect(source, selected, sink);
            stop.ThrowIfCancellationRequested();
            SetFormat(selected.Format);
            using var transport = replay is null ? FireWireTransportReader.Open(source) : null;
            SetTransportSupported(transport is not null);
            graph.Start();
            if (replay is not null)
            {
                replay();
                return;
            }

            var lastPoll = 0L;
            while (!stop.IsCancellationRequested && Volatile.Read(ref failed) == 0 && !graph.ReadEvents(DeviceFailure) && !sink.Ended)
            {
                var now = Stopwatch.GetTimestamp();
                if (transport is not null && (lastPoll == 0 || Stopwatch.GetElapsedTime(lastPoll, now).TotalSeconds >= 1))
                {
                    SetTransportInfo(transport.Read());
                    lastPoll = now;
                }
                stop.WaitHandle.WaitOne(50);
            }
        }
        finally { graph.Stop(sink, failure); }
    }

    private unsafe void RunSimulation(FireWireSimulation simulation, byte[] fixture, CaptureSampleHandler receive,
        Action<string> failure, CancellationToken stop)
    {
        uint* block = stackalloc uint[8];
        new Span<uint>(block, 8).Clear();
        var media = new DirectShowMediaType { FixedSizeSamples = 1, SampleSize = (uint)(simulation.UnitBytes * simulation.SampleUnits) };
        if (simulation.Format.Transport is { } layout)
        {
            media.Major = MsTapeMediaTypes.StreamType;
            media.Subtype = MsTapeMediaTypes.Mpeg2TransportStride;
            if (layout == TsLayout.Ts192)
            {
                block[0] = 4;
                block[1] = 188;
                block[2] = 192;
                media.Format = (byte*)block;
                media.FormatSize = 12;
            }
        }
        else
        {
            media.Major = MsTapeMediaTypes.Interleaved;
            media.Subtype = MsTapeMediaTypes.DvSubtype(simulation.Format.Encoding);
            media.FormatType = MsTapeMediaTypes.DvInfo;
            media.Format = (byte*)block;
            media.FormatSize = 32;
        }
        var sampleSize = (int)media.SampleSize;
        using var sink = new DirectShowSink(&media, receive, failure);
        using var replayFilter = new FireWireReplayFilter(sink, sampleSize);
        using var source = new ComReference(Export(replayFilter, BaseFilter));
        using var selected = MsTapeDevices.SelectOutput(source.Value, simulation.Format.IsDv);
        RunGraph(source.Value, selected, receive, failure, stop, sink, Replay);

        void Replay() => simulation.Replay(fixture, sample =>
        {
            int status = replayFilter.Send(sample.Bytes, sample.Discontinuity, sample.StartTime!.Value.Ticks, sample.EndTime!.Value.Ticks);
            if (status != Ok)
                throw new FireWireException(6, $"The simulated i.LINK sample was rejected (0x{status:X8}).");
            return true;
        }, stop);
    }
}
