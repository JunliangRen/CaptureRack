using System.Buffers;
using System.Threading.Channels;

namespace CaptureRack.Monitoring.Video;

/// <summary>Owns a copy of the borrowed camera sample until the preview consumer releases it.</summary>
public abstract class CameraPreviewPacket : IDisposable
{
    private byte[]? buffer;

    protected CameraPreviewPacket(ReadOnlySpan<byte> source)
    {
        buffer = ArrayPool<byte>.Shared.Rent(source.Length);
        source.CopyTo(buffer);
        Length = source.Length;
    }

    public byte[] Buffer => buffer ?? throw new ObjectDisposedException(GetType().Name);
    public int Length { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref buffer, null) is { } owned) ArrayPool<byte>.Shared.Return(owned);
        GC.SuppressFinalize(this);
    }
}

/// <summary>The writer receives samples upstream. Only an unread preview packet can be replaced.</summary>
public sealed class CameraPreviewQueue<T> where T : CameraPreviewPacket
{
    private readonly Channel<T> frames;
    private long skipped, decoded, failures;

    public CameraPreviewQueue()
    {
        frames = Channel.CreateBounded<T>(
            new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
            packet =>
            {
                Interlocked.Increment(ref skipped);
                packet.Dispose();
            });
    }

    public long Skipped => Interlocked.Read(ref skipped);
    public long Decoded => Interlocked.Read(ref decoded);
    public long DecodeFailures => Interlocked.Read(ref failures);
    public ChannelReader<T> Reader => frames.Reader;

    // Takes ownership even when the source races shutdown.
    public void Offer(T packet)
    {
        if (!frames.Writer.TryWrite(packet)) packet.Dispose();
    }

    public void Complete() => frames.Writer.TryComplete();

    // Run on the preview worker. A corrupt frame must not retire the only consumer.
    public async Task DecodeAsync(Func<T, ValueTask<bool>> decode, CancellationToken stop)
    {
        try
        {
            await foreach (var packet in Reader.ReadAllAsync(stop).ConfigureAwait(false))
            {
                using (packet)
                {
                    if (stop.IsCancellationRequested) break;
                    bool success;
                    try { success = await decode(packet).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
                    {
                        success = false;
                    }
                    if (success) Interlocked.Increment(ref decoded);
                    else Interlocked.Increment(ref failures);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { DiscardPending(); }
    }

    // Only the consumer or its owner after joining the consumer may drain the slot.
    public void DiscardPending()
    {
        while (Reader.TryRead(out var packet)) packet.Dispose();
    }
}
