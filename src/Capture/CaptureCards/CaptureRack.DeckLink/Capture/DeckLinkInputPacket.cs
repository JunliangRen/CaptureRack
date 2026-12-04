namespace CaptureRack.DeckLink.Capture;

// These views borrow the SDK callback buffers. The recorder copies accepted samples before EndRead.
internal interface IInputVideoFrame
{
    uint GetFlags();
    uint GetPixelFormat();
    int GetWidth();
    int GetHeight();
    int GetRowBytes();
    int GetStreamTime(out long time, out long duration, long scale);
    void BeginRead();
    (IntPtr Bytes, ulong Length) GetBuffer();
    void EndRead();
}

internal interface IInputAudioPacket
{
    int GetSampleFrameCount();
    int GetPacketTime(out long time, long scale);
    int GetBytes(out IntPtr bytes);
}
