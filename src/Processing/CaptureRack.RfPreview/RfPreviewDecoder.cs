using CaptureRack.Monitoring.Video;
using CaptureRack.Audio;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using VHSDecode.Preview;

namespace CaptureRack.App;

// Only the acquisition callback produces blocks. The decoder owns each copy until Process returns.
internal sealed class RfPreviewDecoder
{
    private readonly record struct Block(byte[] Bytes, int Length, long FirstSample);
    private readonly Channel<Block> input = Channel.CreateBounded<Block>(new BoundedChannelOptions(128)
    {
        SingleReader = true,
        SingleWriter = true
    });
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private readonly IPreviewSpeaker? speaker;
    internal sealed record FieldPair(PreviewField First, PreviewField Second, short[]? SwitchTrace)
    {
        public bool FullRaster { get; init; }
        public int FieldMode { get; init; }
        public PreviewRaster? Geometry { get; init; }
        public PreviewField Top => First.IsTopField ? First : Second;
        public PreviewField Bottom => First.IsTopField ? Second : First;
        public PreviewField SelectField(int fieldMode, bool firstField) =>
            fieldMode switch { 2 => Top, 3 => Bottom, _ => firstField ? First : Second };
    }
    private PreviewField? previous;
    private readonly Queue<FieldPair> waiting = new();
    private readonly RfSwitchTrigger trigger = new();
    private readonly bool useTrigger;
    public volatile bool MeasureSwitch;
    public int FieldMode { get => renderer.FieldMode; set => renderer.FieldMode = value; }
    public bool FullRaster { get => renderer.FullRaster; set => renderer.FullRaster = value; }
    private string? error;
    private int ended;
    private RealtimePreviewSession? session;

    public PreviewLockStatus? Locks => Volatile.Read(ref session)?.LockStatus;
    public CaptureRack.DeckLink.PreviewFeed ScopeFeed => renderer.ScopeFeed;
    private readonly RfFieldRenderer renderer = new();
    public string? Error => Volatile.Read(ref error);
    private void SubmitField(PreviewField field)
    {
        var first = previous;
        previous = field;
        if (first is null || first.IsTopField == field.IsTopField ||
            first.Width != field.Width || Math.Abs(first.Height - field.Height) > 1 ||
            Math.Abs((field.Timestamp - first.Timestamp).TotalSeconds * field.FieldsPerSecond - 1) > 0.45)
            return;
        previous = null;
        var pair = new FieldPair(first, field, MeasureSwitch && useTrigger ? trigger.Find(first.Timestamp, sourceRate) : null);
        if (speaker is { Enabled: true, PlayedMediaTime: { } clock } && synchronize)
        {
            waiting.Enqueue(pair);
            while (waiting.Count > 8) waiting.Dequeue();
            FieldPair? due = null;
            while (waiting.TryPeek(out var candidate) && candidate.First.Timestamp <= clock)
                due = waiting.Dequeue();
            if (due is null) return;
            pair = due;
        }
        else waiting.Clear();
        renderer.RenderPair(pair, streaming: true);
    }

    internal RealtimePreviewOptions Options { get; }
    private readonly int sourceRate;
    private readonly bool synchronize;

    internal static bool TopStartsDisplayedRaster(int topHeight, int bottomHeight, int topCrop, int bottomCrop)
    {
        int topStart = 2 * topCrop + (topHeight < bottomHeight ? 1 : 0);
        int bottomStart = 2 * bottomCrop + (topHeight < bottomHeight ? 0 : 1);
        return topStart < bottomStart;
    }


    public RfPreviewDecoder(RealtimePreviewOptions options, RfPreviewAudio? audio, string? trackLabel = null, IPreviewSpeaker? speaker = null)
    {
        Options = options;
        this.speaker = speaker;
        sourceRate = options.InputSampleRateHz;
        synchronize = options.SourceFormat == PreviewSourceFormat.LaserDisc || options.AudioTrack == PreviewAudioTrack.BetamaxHiFi;
        useTrigger = options.SourceFormat is not (PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc) && options.AudioTrack != PreviewAudioTrack.VhsHiFi;
        worker = Task.Run(async () =>
        {
            long? trackToken = null;

            short[] pcm = [];
            void Audio(PreviewAudioBlock block)
            {
                if (audio is null) return;
                if (!block.IsLocked)
                {
                    if (trackToken.HasValue) audio.LoseLock(trackToken.Value);
                    trackToken = null;
                    return;
                }

                trackToken ??= audio.SelectTrack(trackLabel ?? options.AudioTrack.ToString(), block.Channels, (uint)block.SampleRateHz);
                var samples = block.InterleavedSamples.Span;
                if (pcm.Length < samples.Length) pcm = new short[samples.Length];
                for (int i = 0; i < samples.Length; i++)
                    pcm[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
                speaker?.SubmitPcm16(pcm.AsSpan(0, samples.Length), block.PresentationEndTimestamp);
                audio.SubmitPcm(trackToken.Value, pcm.AsSpan(0, samples.Length));
            }
            try
            {
                using var decoder = new RealtimePreviewSession(options, options.AudioTrack == PreviewAudioTrack.VhsHiFi ? null : SubmitField,
                    options.AudioTrack == PreviewAudioTrack.None ? null : Audio);
                Volatile.Write(ref session, decoder);
                long? next = null;
                await foreach (var block in input.Reader.ReadAllAsync(stop.Token))
                {
                    try
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        var samples = MemoryMarshal.Cast<byte, short>(block.Bytes.AsSpan(0, block.Length));
                        if (next != block.FirstSample)
                        {
                            if (trackToken.HasValue) audio!.LoseLock(trackToken.Value);
                            trackToken = null;
                            previous = null;
                            ScopeFeed.ResetFilter();
                            waiting.Clear();
                        }
                        if (MeasureSwitch && useTrigger) trigger.Add(samples, block.FirstSample);
                        decoder.Process(samples, block.FirstSample, stop.Token);
                        next = block.FirstSample + block.Length / 2;
                        if (trackToken.HasValue && decoder.LockStatus.AudioLocked == false)
                        {
                            audio!.LoseLock(trackToken.Value);
                            trackToken = null;
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(block.Bytes); }
                }
                if (!stop.IsCancellationRequested)
                {
                    decoder.Finish();
                    ScopeFeed.FlushFilter();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { Volatile.Write(ref error, ex.Message); }
            finally
            {
                ScopeFeed.Dispose();
                Volatile.Write(ref session, null);
                Interlocked.Exchange(ref ended, 1);
                input.Writer.TryComplete();
                while (input.Reader.TryRead(out var block)) ArrayPool<byte>.Shared.Return(block.Bytes);
                if (trackToken.HasValue) audio!.LoseLock(trackToken.Value);
            }
        });
    }

    public void Offer(byte[] bytes, int length, long firstSample)
    {
        if (Volatile.Read(ref ended) != 0) return;
        var copy = ArrayPool<byte>.Shared.Rent(length);
        bytes.AsSpan(0, length).CopyTo(copy);
        if (!input.Writer.TryWrite(new(copy, length, firstSample))) ArrayPool<byte>.Shared.Return(copy);
    }

    public async Task StopAsync(bool drain = false)
    {
        if (!drain) stop.Cancel();
        input.Writer.TryComplete();
        try
        {
            // Closing the speaker can wait for its rendering thread even if decoding has already finished.
            await worker.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            try { speaker?.Dispose(); }
            finally { stop.Dispose(); }
        }
    }
}
