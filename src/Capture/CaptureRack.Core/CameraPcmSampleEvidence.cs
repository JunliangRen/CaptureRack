using CaptureRack.Audio;
using CaptureRack.Core;

namespace CaptureRack.Camera;

public sealed record CameraPcmSampleEvidence(int Bytes, int? Frames, TimeSpan? Start, TimeSpan? End, bool Discontinuity)
{
    public static CameraPcmSampleEvidence From(PcmInputDevice input, CaptureSample sample)
        => FromBlockAlign(input.Channels * (input.Bits / 8), sample);

    public static CameraPcmSampleEvidence FromBlockAlign(int blockAlign, CaptureSample sample)
    {
        int bytes = sample.Bytes.Length;
        int? frames = blockAlign > 0 && bytes > 0 && bytes % blockAlign == 0 ? bytes / blockAlign : null;
        return new(bytes, frames, sample.StartTime, sample.EndTime, sample.Discontinuity);
    }
}
