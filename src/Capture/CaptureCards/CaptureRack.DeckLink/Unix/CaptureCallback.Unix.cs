using System.Runtime.InteropServices;

namespace CaptureRack.DeckLink.Capture;

internal sealed partial class CaptureCallback
{
    internal unsafe void AcceptUnixSamples(IntPtr video, IntPtr audio)
    {
        AcceptSamples<UnixVideoFrame, UnixAudioPacket>(
            video == IntPtr.Zero ? null : new UnixVideoFrame(*(VideoRow*)video),
            audio == IntPtr.Zero ? null : new UnixAudioPacket(audio));
    }

    internal static unsafe void ObserveVanc(IntPtr video, VancFrameCollector collector)
    {
        if (video == IntPtr.Zero) return;
        try { collector.Observe(new UnixVideoFrame(*(VideoRow*)video)); }
        catch (Exception ex) { collector.Fail(ex); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct VideoRow
    {
        public readonly IntPtr Frame;
        public readonly int Width, Height, Stride;
        public readonly uint Format, Flags;
    }

    private struct UnixVideoFrame(VideoRow row) : IVancScanFrame
    {
        private IntPtr buffer;
        public readonly bool ReadPacketLines(Action<uint> add)
        {
            if (DeckLinkNative.PacketIterator(row.Frame, out var iterator) != 0 || iterator == 0) return false;
            try
            {
                while (DeckLinkNative.NextVancLine(iterator, out var line) == 0)
                    if (line is > 0 and <= int.MaxValue) add(line);
                return true;
            }
            finally { DeckLinkNative.EndPackets(iterator); }
        }

        public readonly bool ReadRawRows(VancRow inspect)
        {
            if (DeckLinkNative.Ancillary(row.Frame, out var ancillary, out var format) != 0 || ancillary == 0) return false;
            try { return DeckLinkCapture.ReadNtscRows(format, line => DeckLinkNative.VbiRow(ancillary, line), inspect); }
            finally { DeckLinkNative.EndAncillary(ancillary); }
        }
        public readonly uint GetFlags() => row.Flags;
        public readonly uint GetPixelFormat() => row.Format;
        public readonly int GetWidth() => row.Width;
        public readonly int GetHeight() => row.Height;
        public readonly int GetRowBytes() => row.Stride;
        public readonly int GetStreamTime(out long time, out long duration, long scale) =>
            DeckLinkNative.Time(row.Frame, out time, out duration, scale);
        public void BeginRead() => DeckLinkCapture.Check(DeckLinkNative.Read(row.Frame, out buffer), "Video buffer StartAccess");
        public readonly (IntPtr Bytes, ulong Length) GetBuffer()
        {
            DeckLinkCapture.Check(DeckLinkNative.Buffer(buffer, out var data, out var length), "Video buffer read");
            return (data, length);
        }
        public readonly void EndRead() => DeckLinkCapture.Check(DeckLinkNative.EndRead(buffer), "Video buffer EndAccess");
    }

    private readonly struct UnixAudioPacket(IntPtr packet) : IInputAudioPacket
    {
        public int GetSampleFrameCount() => DeckLinkNative.AudioFrames(packet);
        public int GetPacketTime(out long time, long scale) => DeckLinkNative.AudioTime(packet, out time, scale);
        public int GetBytes(out IntPtr bytes) => DeckLinkNative.AudioData(packet, out bytes);
    }
}
