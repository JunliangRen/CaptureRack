using CaptureRack.QualityControl;

namespace CaptureRack.DirectShow.Windows.FireWire.MsTape;

public readonly record struct FireWireMediaFormat(TsLayout? Transport, DvEncoding Encoding = DvEncoding.Consumer)
{
    public static FireWireMediaFormat Dv => new(null);
    public bool IsDv => Transport is null;
    public string Id => Transport?.Format ?? (Encoding switch
    {
        DvEncoding.Dvcpro25 => "dv25",
        DvEncoding.Dvcpro50 => "dv50",
        DvEncoding.DvcproHd => "dvh1",
        _ => "dv"
    });
    public string FilePrefix => Transport is { } layout ? $"iLINK{layout.Stride}" : (Encoding switch
    {
        DvEncoding.Dvcpro25 => "iLINK_DVCPRO25",
        DvEncoding.Dvcpro50 => "iLINK_DVCPRO50",
        DvEncoding.DvcproHd => "iLINK_DVCPROHD",
        _ => "iLINK_DV"
    });
    public string BuildFileName(string? label, DateTime? localTime) =>
        CaptureRack.Recording.RecordingPaths.BuildPrefix(label, localTime, $"CaptureRack_{FilePrefix}") + Extension;

    public string Extension => IsDv ? ".dv" : ".ts";
}

public sealed record FireWireDevice(string Id, string Name, string Vendor, string Model, string DevicePath)
{
    public bool IsDv { get; init; }
    public bool DetectFormatFromStream { get; init; }
    public FireWireMediaFormat? SimulatedFormat { get; init; }
}

public enum FireWireReadState { Read, Unsupported, Unavailable }

public sealed record FireWireStatusField(string Key, string? Value, FireWireReadState State, string Raw);

public sealed record FireWireTransportInfo(DateTimeOffset ReadAt, string? ModeKey, string? Counter,
    IReadOnlyList<FireWireStatusField> Fields)
{
    public static string? FormatSummary(FireWireTransportInfo? transport, string? dvTimecode, Func<string, string> label)
    {
        if (transport == null) return dvTimecode == null ? null : $"DV · TC {dvTimecode}";
        var mode = label(transport.ModeKey ?? "FwInfoUnavailable");
        return transport.Counter is { } counter ? $"i.LINK · {mode} · {label("FwInfoCounter")} {counter}" : $"i.LINK · {mode}";
    }
}

public sealed class FireWireException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}
