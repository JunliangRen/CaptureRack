using System.Buffers;
using System.Buffers.Binary;

namespace CaptureRack.Audio;

public static class PackedPcm
{
    // Deliver signed, left-aligned samples from the first monitorable channels. Skip per-frame padding.
    public static void ProcessInterleaved(int sourceChannels, int bits, int block, ReadOnlySpan<byte> data,
        Action<ReadOnlySpan<int>> onFrame)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceChannels);
        if (bits is not (8 or 16 or 24 or 32)) throw new ArgumentOutOfRangeException(nameof(bits));
        int bytesPerSample = bits / 8;
        int channels = Math.Min(sourceChannels, AudioMonitorRoute.MaxSupportedChannels);
        ArgumentOutOfRangeException.ThrowIfLessThan(block, checked(sourceChannels * bytesPerSample));
        Span<int> frame = stackalloc int[channels];
        for (int offset = 0; offset <= data.Length - block; offset += block)
        {
            for (int ch = 0; ch < channels; ch++)
                frame[ch] = ReadSample(data[(offset + ch * bytesPerSample)..], bytesPerSample);
            onFrame(frame);
        }
    }

    public static void Monitor(int channels, int bits, int block, ReadOnlySpan<byte> data,
        StereoMonitor meter, IPreviewSpeaker? speaker, TimeSpan? mediaEnd = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(block);
        short[]? playback = speaker is { Enabled: true }
            ? ArrayPool<short>.Shared.Rent(checked(data.Length / block * 2)) : null;
        try
        {
            int index = 0;
            ProcessInterleaved(channels, bits, block, data, frame =>
            {
                var (l, r) = meter.AddFrame(frame);
                if (playback == null) return;
                playback[index++] = (short)Math.Clamp((int)Math.Round(l * 32767.0), short.MinValue, short.MaxValue);
                playback[index++] = (short)Math.Clamp((int)Math.Round(r * 32767.0), short.MinValue, short.MaxValue);
            });
            if (playback != null) speaker!.SubmitPcm16(playback.AsSpan(0, index), mediaEnd);
        }
        finally { if (playback != null) ArrayPool<short>.Shared.Return(playback); }
    }

    public static int ReadSample(ReadOnlySpan<byte> data, int count) => count switch
    {
        1 => (data[0] - 128) << 24,
        2 => BinaryPrimitives.ReadInt16LittleEndian(data) << 16,
        3 => data[0] << 8 | data[1] << 16 | data[2] << 24,
        4 => BinaryPrimitives.ReadInt32LittleEndian(data),
        _ => throw new ArgumentOutOfRangeException(nameof(count))
    };
}
