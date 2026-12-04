namespace CaptureRack.Camera;

// Byte offsets in a top-down packed RGB pixel. Camera encoding names here follow FFmpeg's pixel formats.
// DirectShow's RGB24/RGB32 DIB conventions are resolved separately by the Windows adapter.
public readonly record struct PackedRgbLayout(int BytesPerPixel, int Red, int Green, int Blue, string MatroskaTag)
{
    public static PackedRgbLayout? FromEncoding(string encoding) => encoding switch
    {
        "rgb24" => new(3, 0, 1, 2, "RGB\u0018"),
        "bgr24" => new(3, 2, 1, 0, "BGR\u0018"),
        "rgba" => new(4, 0, 1, 2, "RGBA"),
        "bgra" => new(4, 2, 1, 0, "BGRA"),
        "argb" => new(4, 1, 2, 3, "ARGB"),
        "abgr" => new(4, 3, 2, 1, "ABGR"),
        "rgb0" => new(4, 0, 1, 2, "RGB\0"),
        "bgr0" => new(4, 2, 1, 0, "BGR\0"),
        "0rgb" => new(4, 1, 2, 3, "\0RGB"),
        "0bgr" => new(4, 3, 2, 1, "\0BGR"),
        _ => null
    };
}
