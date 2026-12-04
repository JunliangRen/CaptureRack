using CaptureRack.Core;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using CaptureRack.QualityControl;

namespace CaptureRack.FireWire;

/// <summary>Extracts the tape stream from tagged IEEE 1394 isochronous packets.</summary>
internal sealed class Iec61883Receiver(Action<FireWireMediaFormat> negotiated, CaptureSampleHandler receive)
{
    private readonly byte[] partialTs = new byte[192];
    private int partialBytes;
    private int? nextBlock;
    private bool aligned;
    private int? format;

    public void Feed(ReadOnlySpan<byte> packet, uint dropped)
    {
        if (dropped != 0)
            throw new IOException($"FireWire receiver reported {dropped} dropped isochronous packets.");
        if (packet.Length < 8)
            throw new InvalidDataException("Incomplete FireWire CIP header.");
        var data = packet[8..];
        if (data.IsEmpty)
            return;
        int fmt = packet[4] & 0x3f;
        int blockBytes = packet[1] * 4;
        bool dv = fmt == 0 && blockBytes == 480 && (packet[2] & 0xfc) == 0 && (packet[5] & 0x7f) == 0;
        bool ts = fmt == 0x20 && blockBytes == 24 && (packet[2] & 0xfc) == 0xc4;
        if ((!dv && !ts) || data.Length % blockBytes != 0)
            throw new InvalidDataException("Unsupported or malformed IEC 61883 tape packet.");
        if (format != fmt)
        {
            if (format.HasValue)
                throw new IOException("FireWire tape format changed during reception.");
            format = fmt;
            negotiated(dv ? FireWireMediaFormat.Dv : new(TsLayout.Ts192));
        }
        int dbc = packet[3];
        if (nextBlock is int expected && dbc != expected)
            throw new IOException($"FireWire data-block discontinuity: expected {expected}, received {dbc}.");
        nextBlock = (dbc + data.Length / blockBytes) & 255;

        if (dv)
        {
            Deliver(data);
            return;
        }

        // A source packet contains eight 24-byte blocks. Join only at its start
        // and retain its four-byte source timestamp exactly as it arrived.
        if (!aligned)
        {
            int skip = ((8 - (dbc & 7)) & 7) * blockBytes;
            if (data.Length <= skip)
                return;
            data = data[skip..];
            aligned = true;
        }
        if (partialBytes != 0)
        {
            int count = Math.Min(partialTs.Length - partialBytes, data.Length);
            data[..count].CopyTo(partialTs.AsSpan(partialBytes));
            partialBytes += count;
            if (partialBytes < partialTs.Length)
                return;
            DeliverTs(partialTs);
            partialBytes = 0;
            data = data[count..];
        }
        int whole = data.Length / 192 * 192;
        if (whole != 0)
            DeliverTs(data[..whole]);
        data[whole..].CopyTo(partialTs);
        partialBytes = data.Length - whole;
    }

    private void DeliverTs(ReadOnlySpan<byte> packets)
    {
        for (int offset = 4; offset < packets.Length; offset += 192)
            if (packets[offset] != 0x47)
                throw new InvalidDataException("FireWire MPEG-TS sync byte is missing.");
        Deliver(packets);
    }

    private void Deliver(ReadOnlySpan<byte> bytes)
    {
        if (!receive(new CaptureSample(bytes, false)))
            throw new IOException("FireWire sample delivery was rejected.");
    }
}
