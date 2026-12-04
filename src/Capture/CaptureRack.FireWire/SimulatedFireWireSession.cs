using CaptureRack.Core;
using CaptureRack.QualityControl;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;

namespace CaptureRack.FireWire;

public sealed class SimulatedFireWireSession : FireWireReceiveSession
{
    public static IReadOnlyList<FireWireDevice> Devices => FireWireSimulation.All.Select(source => source.Device).ToArray();

    protected override void ReadSource(string deviceId, CaptureSampleHandler receive, Action<string> failure,
        string? simulationFfmpeg, CancellationToken stop)
    {
        var source = FireWireSimulation.All.FirstOrDefault(item => item.Id == deviceId)
            ?? throw new FireWireException(3, $"Simulated tape device not found: {deviceId}.");
        var ffmpeg = simulationFfmpeg ?? QcReports.FindTools().FfmpegPath
            ?? throw new IOException("FFmpeg is required to generate the simulated i.LINK source.");
        var fixture = source.MakeFixtureAsync(ffmpeg, stop).GetAwaiter().GetResult();
        SetFormat(source.Format);
        SetTransportSupported(false);
        source.Replay(fixture, receive, stop);
    }
}
