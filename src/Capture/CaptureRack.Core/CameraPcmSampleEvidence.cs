using CaptureRack.Audio;
using CaptureRack.Core;

namespace CaptureRack.Camera;

public sealed record CameraPcmSampleEvidence(int Bytes, int? Frames, TimeSpan? Start, TimeSpan? End, bool Discontinuity)
{
    public static CameraPcmSampleEvidence From(PcmInputDevice input, CaptureSample sample)
        => FromBlockAlign(input.Channels * (input.Bits / 8), sample);

    public static CameraPcmSampleEvidence FromBlockAlign(int blockAlign, CaptureSample sample) =>
        new(sample.Bytes.Length, FrameCount(blockAlign, sample.Bytes.Length), sample.StartTime, sample.EndTime, sample.Discontinuity);

    public static CameraPcmSampleEvidence FromPacket(CapturePacketInfo packet, int? blockAlign) =>
        new(packet.Bytes, FrameCount(blockAlign, packet.Bytes), packet.Start, packet.End, packet.Discontinuity);

    private static int? FrameCount(int? blockAlign, int bytes) =>
        blockAlign > 0 && bytes > 0 && bytes % blockAlign == 0 ? bytes / blockAlign : null;
}
