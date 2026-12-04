namespace CaptureRack.Camera;

// Byte offsets for the 8-bit RGB preview of a packed pixel. For monochrome all three select the same byte.
// The Matroska tag describes the original sample, including all bits and its byte order.
// DirectShow's RGB24/RGB32 DIB conventions are resolved separately by the Windows adapter.
public readonly record struct PackedRgbLayout(int BytesPerPixel, int Red, int Green, int Blue, string MatroskaTag)
{
    public static PackedRgbLayout? FromEncoding(string encoding) => encoding switch
    {
        "gray" => new(1, 0, 0, 0, "Y800"),
        "gray16le" => new(2, 1, 1, 1, "Y1\0\u0010"),
        "gray16be" => new(2, 0, 0, 0, "\u0010\u00001Y"),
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
