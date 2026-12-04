using System.Runtime.InteropServices;
using CaptureRack.DeckLink.Capture;

namespace CaptureRack.DeckLink;

public static partial class DeckLinkCapture
{
    private const uint DeviceBusyStatus = 0x62757379; // busy

    public static VancScanResult ScanVanc(CaptureDevice selected, CaptureRouting routing, uint? requestedMode,
        AnalogInputOptions analogOptions, IProgress<VancScanProgress> progress, CancellationToken stop)
    {
        if (!IsVancScanInput(routing.Video))
            throw new ArgumentException("VANC/VBI scanning is unavailable on this input.", nameof(routing));

        VancScanResult? result = null;
        VisitDevices((index, device) =>
        {
            if (index != selected.Index)
                return true;

            stop.ThrowIfCancellationRequested();
            if (selected.PersistentId is { } id && (device is not IDeckLinkProfileAttributes attributes ||
                attributes.GetInt(0x70656964, out var actualId) != 0 || actualId != id))
                return false;
            if (device is not IDeckLinkInput input || device is not IDeckLinkConfiguration configuration)
                throw new InvalidOperationException("This DeckLink device does not expose video input.");

            var status = device as IDeckLinkStatus;
            if (status is not null && status.GetInt(DeviceBusyStatus, out var busy) == 0 && busy != 0)
                throw new InvalidOperationException("The DeckLink is already in use. Stop capture or playback before scanning.");

            var config = new ComConfiguration(configuration);
            result = new InputRoutingScope(config, routing with { VancInput = null }, analogOptions).Run(() =>
            {
                var modes = ReadModes(input, routing.Video, CapturePixelFormat.V210);
                return ScanVancInput(new ComInput(input, status), config, routing.Video,
                    modes, requestedMode, status != null, progress, stop);
            });
            return false;
        });
        return result ?? throw new InvalidOperationException("The selected DeckLink device is no longer available.");
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ComVancCallback(VancFrameCollector collector) : IDeckLinkInputCallback
    {
        public int VideoInputFormatChanged(uint events, IntPtr mode, uint flags) => 0;
        public int VideoInputFrameArrived(IntPtr video, IntPtr audio)
        {
            if (video == IntPtr.Zero) return 0;
            try
            {
                var frame = (IDeckLinkVideoInputFrame)Marshal.GetObjectForIUnknown(video);
                try { collector.Observe(new CaptureCallback.ComVideoFrame(frame, mappedScan: true)); }
                finally { Marshal.ReleaseComObject(frame); }
            }
            catch (Exception ex) { collector.Fail(ex); }
            return 0;
        }
    }

    internal static bool ReadComPackets(IDeckLinkVideoInputFrame frame, Action<uint> add)
    {
        if (frame is not IDeckLinkScanAncillaryPackets packets ||
            packets.GetPacketIterator(out var iterator) != 0 || iterator is null)
            return false;

        try
        {
            while (iterator.Next(out var packet) == 0 && packet is not null)
            {
                try
                {
                    const uint verticalDataSpace = 0;
                    var line = packet.GetLineNumber();
                    if (packet.GetDataSpace() == verticalDataSpace && line is > 0 and <= int.MaxValue)
                        add(line);
                }
                finally
                {
                    Marshal.ReleaseComObject(packet);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(iterator);
        }
        return true;
    }

    internal static bool ReadComRows(IDeckLinkVideoInputFrame frame, VancRow inspect)
    {
        if (frame.GetAncillaryData(out var pointer) != 0 || pointer == 0) return false;
        try
        {
            var ancillary = (IDeckLinkScanAncillary)Marshal.GetObjectForIUnknown(pointer);
            try
            {
                return ReadNtscRows((CapturePixelFormat)ancillary.GetPixelFormat(),
                    line => ancillary.GetBufferForVerticalBlankingLine(line, out var pixels) == 0 ? pixels : 0, inspect);
            }
            finally { Marshal.ReleaseComObject(ancillary); }
        }
        finally { Marshal.Release(pointer); }
    }
}
