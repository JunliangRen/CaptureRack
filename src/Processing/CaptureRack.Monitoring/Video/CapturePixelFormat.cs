namespace CaptureRack.DeckLink;

public enum CapturePixelFormat : uint { V210 = 0x76323130, Uyvy = 0x32767579, Bgra = 0x42475241 }

internal static class CaptureFourCc
{
    internal static string Format(uint value) =>
        System.Text.Encoding.ASCII.GetString([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
