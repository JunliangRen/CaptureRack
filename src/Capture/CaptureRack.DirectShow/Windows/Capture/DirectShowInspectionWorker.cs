using System.Text.Json;

namespace CaptureRack.DirectShow.Windows.Capture;

internal static class DirectShowInspectionWorker
{
    internal static int Run(string requestPath, string resultPath)
    {
        try
        {
            var request = JsonSerializer.Deserialize<DirectShowInspectionRequest>(File.ReadAllText(requestPath))
                ?? throw new InvalidDataException("Could not read the DirectShow inspection request.");
            var backend = new DirectShowBackend();
            object result = request.Operation switch
            {
                DirectShowInspectionOperation.List => backend.GetDevices(),
                DirectShowInspectionOperation.Probe => backend.Probe(request.Device!, request.InputRoute),
                DirectShowInspectionOperation.Controls => backend.CameraControls(request.Device!, request.ControlChange),
                DirectShowInspectionOperation.DiagnosticDevice when request.Device is { } device =>
                    backend.DescribeDeviceForDiagnostics(device, request.IncludeControls),
                DirectShowInspectionOperation.DiagnosticCheck when request.Device is { } device && request.Video is { } video =>
                    backend.CheckCaptureForDiagnostics(new(device, video.Index, request.Audio?.Index,
                        request.Sample ? Core.CapturePacketCounter.InspectionDuration : TimeSpan.Zero) { ExpectedVideo = video, ExpectedAudio = request.Audio, InputRoute = request.InputRoute },
                        CancellationToken.None),
                DirectShowInspectionOperation.Negotiate or DirectShowInspectionOperation.Sample when
                    request.Device is { } device && request.Video is { } video =>
                    backend.Run(new DirectShowCaptureRequest(device, video.Index, request.Audio?.Index,
                        request.Operation == DirectShowInspectionOperation.Sample ? Core.CapturePacketCounter.InspectionDuration : TimeSpan.Zero)
                    {
                        ExpectedVideo = video,
                        InputRoute = request.InputRoute,
                        ExpectedAudio = request.Audio
                    }, _ => { }, CancellationToken.None),
                _ => throw new InvalidDataException("Invalid DirectShow inspection operation.")
            };
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
