using System.Buffers;
using System.Runtime.InteropServices;
using CaptureRack.Audio;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.Monitoring.TestSignals;

internal static class TestSignalWriter
{
    internal const int MovieQueueCapacity = 16;

    // Wake independently of the thread pool even when background QC is busy.
    internal static Task<T> Start<T>(Func<T> drain) =>
        Task.Factory.StartNew(drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // One rental per generator tick. A simulated video gap still carries a full PCM packet.
    internal static byte[] RentSamples(TestSignalGenerator source, CaptureAudioFormat format)
    {
        var video = source.VideoBytes;
        var pcm = source.AudioSamples;
        var audioBytes = format switch
        {
            CaptureAudioFormat.Pcm16 => pcm.Length * sizeof(short),
            CaptureAudioFormat.Pcm32 => pcm.Length * sizeof(int),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        var bytes = ArrayPool<byte>.Shared.Rent(video.Length + audioBytes);
        try
        {
            video.CopyTo(bytes);
            var audio = bytes.AsSpan(video.Length, audioBytes);
            if (format == CaptureAudioFormat.Pcm16)
                QuickTimeMovie.CopyPcm16(pcm, audio);
            else
                MemoryMarshal.AsBytes(pcm).CopyTo(audio);
            return bytes;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(bytes);
            throw;
        }
    }
}
