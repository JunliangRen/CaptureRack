namespace CaptureRack.Camera;

public static class CameraPacked422
{
    // The v210 media layout rounds each row to a complete 128-byte block.
    public static long? RowBytes(string encoding, uint width) => encoding switch
    {
        "YUY2" or "UYVY" or "YVYU" => ((long)width + 1) / 2 * 4,
        "v210" when width % 2 == 0 => ((long)width + 47) / 48 * 128,
        _ => null
    };
}
