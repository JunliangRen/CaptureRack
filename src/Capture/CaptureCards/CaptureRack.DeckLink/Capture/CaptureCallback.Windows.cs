using System.Runtime.InteropServices;

namespace CaptureRack.DeckLink.Capture;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed partial class CaptureCallback : IDeckLinkInputCallback
{
    public int VideoInputFormatChanged(uint events, IntPtr mode, uint flags)
    {
        lock (gate)
        {
            try
            {
                if (mode != IntPtr.Zero)
                {
                    var displayMode = (IDeckLinkDisplayMode)Marshal.GetObjectForIUnknown(mode);
                    try
                    {
                        ObserveDetectedMode(displayMode.GetDisplayMode());
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(displayMode);
                    }
                }
            }
            catch (Exception ex)
            {
                stats.Error ??= ex.Message;
            }
        }

        return 0;
    }

    public int VideoInputFrameArrived(IntPtr video, IntPtr audio)
    {
        lock (gate)
        {
            // Keep the clip in its original mode. The UI finishes it before the worker switches inputs.
            if (IgnoreInput)
                return 0;

            try
            {
                if (video != IntPtr.Zero)
                {
                    var videoFrame = (IDeckLinkVideoInputFrame)Marshal.GetObjectForIUnknown(video);
                    try
                    {
                        CountVideo(videoFrame);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(videoFrame);
                    }
                }

                if (audio != IntPtr.Zero)
                {
                    var audioPacket = (IDeckLinkAudioInputPacket)Marshal.GetObjectForIUnknown(audio);
                    try
                    {
                        CountAudio(audioPacket);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(audioPacket);
                    }
                }
            }
            catch (Exception ex)
            {
                stats.Error = ex.Message;
            }
        }

        return 0;
    }

    internal void AcceptManagedSamples(IDeckLinkVideoInputFrame? video, IDeckLinkAudioInputPacket audio)
    {
        lock (gate)
        {
            // Offer the whole tick before counting either stream. The UI may take several
            // more preview ticks to detach a full writer.
            if (testSignal is not null && recording is { PairsTestSignal: true } active && recordingError is null)
            {
                try
                {
                    active.SubmitTestSignal(testSignal, testSignal.NoInput ? VideoSignal.NoInput : VideoSignal.Present);
                }
                catch (Exception error) when (IsRecordingIoError(error))
                {
                    recordingError = error.Message;
                    if (!active.IsSoftware)
                    {
                        interruptedMovie = RecordingStats();
                        interruptedMovie.RecordingError = recordingError;
                        interruptedMovie.RecordingInterruptedUtc = DateTimeOffset.UtcNow;
                        recordingTimeline = null;
                    }
                }
            }
            if (video is not null)
                CountVideo(video);
            CountAudio(audio);
            GC.KeepAlive(video);
            GC.KeepAlive(audio);
        }
    }

    internal void CountVideo(IDeckLinkVideoInputFrame video) => CountVideo(new ComVideoFrame(video));

    internal void CountAudio(IDeckLinkAudioInputPacket audio) => CountAudio(new ComAudioPacket(audio));

    internal struct ComVideoFrame(IDeckLinkVideoInputFrame frame, bool mappedScan = false) : IVancScanFrame
    {
        public readonly bool ReadPacketLines(Action<uint> add) => DeckLinkCapture.ReadComPackets(frame, add);
        public readonly bool ReadRawRows(VancRow inspect) => DeckLinkCapture.ReadComRows(frame, inspect);
        private IDeckLinkVideoBuffer? buffer;
        public readonly int GetWidth() => frame.GetWidth();
        public readonly int GetHeight() => frame.GetHeight();
        public readonly int GetRowBytes() => frame.GetRowBytes();
        public readonly uint GetPixelFormat() => frame.GetPixelFormat();
        public readonly uint GetFlags() => frame.GetFlags();
        public readonly int GetStreamTime(out long time, out long duration, long scale) =>
            frame.GetStreamTime(out time, out duration, scale);

        public void BeginRead()
        {
            buffer = (IDeckLinkVideoBuffer)frame;
            DeckLinkCapture.Check(buffer.StartAccess(1), mappedScan ? "Access the mapped video frame" : "Video buffer StartAccess");
        }

        public readonly (IntPtr Bytes, ulong Length) GetBuffer()
        {
            DeckLinkCapture.Check(buffer!.GetBytes(out var bytes), mappedScan ? "Get the mapped video frame" : "Video buffer GetBytes");
            DeckLinkCapture.Check(buffer.GetSize(out var length), mappedScan ? "Get the mapped video frame size" : "Video buffer GetSize");
            return (bytes, length);
        }

        public readonly void EndRead() => DeckLinkCapture.Check(buffer!.EndAccess(1), mappedScan ? "Release the mapped video buffer" : "Video buffer EndAccess");
    }

    private readonly struct ComAudioPacket(IDeckLinkAudioInputPacket packet) : IInputAudioPacket
    {
        public int GetSampleFrameCount() => packet.GetSampleFrameCount();
        public int GetPacketTime(out long time, long scale) => packet.GetPacketTime(out time, scale);
        public int GetBytes(out IntPtr bytes) => packet.GetBytes(out bytes);
    }
}
