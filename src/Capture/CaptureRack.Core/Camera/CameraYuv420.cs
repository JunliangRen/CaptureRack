namespace CaptureRack.Camera;

public readonly record struct CameraYuv420(string FourCc, bool FullRange)
{
    public bool BiPlanar => FourCc == "NV12";
    public bool VFirst => FourCc == "YV12";

    public static CameraYuv420? FromEncoding(string encoding) => encoding switch
    {
        "NV12" => new("NV12", false),
        "420f" => new("NV12", true),
        "I420" or "IYUV" => new("I420", false),
        "f420" => new("I420", true),
        "YV12" => new("YV12", false),
        "YV12 (full)" => new("YV12", true),
        _ => null
    };
}
