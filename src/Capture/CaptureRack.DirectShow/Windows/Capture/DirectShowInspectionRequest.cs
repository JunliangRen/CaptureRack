using System.Text.Json.Serialization;
using CaptureRack.Camera;
using CaptureRack.Core;

namespace CaptureRack.DirectShow.Windows.Capture;

public enum DirectShowInspectionOperation { List, Probe, Negotiate, Sample, Controls, DiagnosticDevice, DiagnosticCheck }

public sealed record DirectShowInspectionRequest(DirectShowInspectionOperation Operation, string? Device = null,
    DirectShowFormat? Video = null, DirectShowFormat? Audio = null, DirectShowControlChange? ControlChange = null,
    bool IncludeControls = true, bool Sample = false)
{
    public DirectShowInputRoute? InputRoute { get; init; }
}

public sealed record DirectShowDiagnosticDevice(string? HardwareId, string? DriverVersion,
    DirectShowControl[]? CameraControls, DirectShowDiagnosticFailure? ControlFailure);

public sealed record DirectShowDiagnosticFailure(string Stage, string? HResult, string Message)
{
    public static DirectShowDiagnosticFailure FromException(string stage, Exception error) => new(stage,
        error switch
        {
            Interop.DirectShowException { NativeStatus: int native } => $"0x{native:X8}",
            System.Runtime.InteropServices.COMException com => $"0x{com.HResult:X8}",
            _ => ReadHResult(error.Message)
        }, error.Message);

    public static DirectShowDiagnosticFailure FromResult(string stage, string error) => new(stage, ReadHResult(error), error);

    public static DirectShowDiagnosticFailure FromCaptureError(string error) => FromResult(
        error.StartsWith("Stop DirectShow graph", StringComparison.Ordinal) ? "Stop the DirectShow graph." : "Receive samples.", error);

    private static string? ReadHResult(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(message, @"\(0x([0-9a-fA-F]{8})\)");
        return match.Success ? "0x" + match.Groups[1].Value.ToUpperInvariant() : null;
    }
}

public sealed record DirectShowDiagnosticCheck(DirectShowFormat? NegotiatedVideo, DirectShowFormat? NegotiatedAudio,
    DirectShowCaptureResult? Result, DirectShowDiagnosticFailure? Failure)
{
    public CapturePacketInfo? FirstVideoPacket { get; init; }
    public CapturePacketInfo? FirstAudioPacket { get; init; }

    [JsonIgnore]
    internal CameraPcmSampleEvidence? AudioPacketDetails => FirstAudioPacket is { } first
        ? CameraPcmSampleEvidence.FromPacket(first, Result?.AudioFormat is { IsPcm: true } audio ? audio.BlockAlign : null) : null;

    internal DirectShowCheckReport ToReport(DirectShowDiagnosticFailure? failure)
    {
        var sampled = Result is { StopReason: not "negotiated" };
        return new(NegotiatedVideo, NegotiatedAudio, Result?.StopReason, sampled ? Result?.Video : null,
            sampled ? Result?.Audio : null, Result?.DriverDroppedFrames, failure)
        {
            FirstVideoPacket = sampled ? FirstVideoPacket : null,
            FirstAudioPacket = sampled ? AudioPacketDetails : null
        };
    }
}

internal sealed record DirectShowCheckReport(DirectShowFormat? NegotiatedVideo, DirectShowFormat? NegotiatedAudio,
    string? StopReason, DirectShowStreamStats? VideoSamples, DirectShowStreamStats? AudioSamples,
    int? DriverDroppedFrames, DirectShowDiagnosticFailure? Failure)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CapturePacketInfo? FirstVideoPacket { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPcmSampleEvidence? FirstAudioPacket { get; init; }
}
