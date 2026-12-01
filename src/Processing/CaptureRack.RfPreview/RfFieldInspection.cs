using System.Runtime.InteropServices;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;

namespace CaptureRack.App;

internal sealed record RfFieldInspection(RfPreviewDecoder.FieldPair Pair, int Mode)
{
    internal PreviewField Field => Mode switch { 2 => Pair.Top, 3 => Pair.Bottom, _ => Pair.First };
    internal long Position(RfPlaybackFile file) =>
        Math.Clamp((long)Math.Round(Field.Timestamp.TotalSeconds * file.Rate), 0, file.Samples);

    internal RfFieldInspection? WithinPair(bool forward)
    {
        if (forward && ReferenceEquals(Field, Pair.First)) return Select(Pair, Pair.Second);
        if (!forward && ReferenceEquals(Field, Pair.Second)) return Select(Pair, Pair.First);
        return null;
    }

    private static RfFieldInspection Select(RfPreviewDecoder.FieldPair pair, PreviewField field) =>
        new(pair, field.IsTopField ? 2 : 3);

    internal RfFieldInspection? Step(RfPlaybackFile file, RealtimePreviewOptions options, bool forward,
        string? ffmpeg, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (WithinPair(forward) is { } local) return local;
        var pair = FindAdjacentPair(file, options, Field, forward, ffmpeg, token);
        return pair == null ? null : Select(pair, forward ? pair.First : pair.Second);
    }

    internal static RfPreviewDecoder.FieldPair? FindAdjacentPair(RfPlaybackFile file, RealtimePreviewOptions options,
        PreviewField current, bool forward, string? ffmpeg, CancellationToken token)
    {
        double time = current.Timestamp.TotalSeconds, halfPeriod = .5 / current.FieldsPerSecond;
        RfPreviewDecoder.FieldPair? best = null;
        Scan(file, options, time, ffmpeg, (first, second, trigger) =>
        {
            if (forward ? first.Timestamp.TotalSeconds > time + halfPeriod : second.Timestamp.TotalSeconds < time - halfPeriod)
                best = new(first, second, trigger?.Find(first.Timestamp, file.Rate));
            return forward ? best != null : second.Timestamp.TotalSeconds >= time;
        }, flush: false, token);
        return best;
    }

    internal static RfFieldInspection? Locate(RfPlaybackFile file, RealtimePreviewOptions options,
        long position, string? ffmpeg, CancellationToken token)
    {
        double time = (double)Math.Clamp(position, 0, file.Samples) / file.Rate;
        RfPreviewDecoder.FieldPair? nearest = null;
        double distance = double.MaxValue;
        Scan(file, options, time, ffmpeg, (first, second, trigger) =>
        {
            double delta = Math.Max(0, Math.Max(first.Timestamp.TotalSeconds - time, time - second.Timestamp.TotalSeconds));
            // Allow sync acquisition at the file edges. Never substitute a distant frame across signal loss.
            if (delta < distance && delta <= 3 / first.FieldsPerSecond)
            {
                nearest = new(first, second, trigger?.Find(first.Timestamp, file.Rate));
                distance = delta;
            }
            return second.Timestamp.TotalSeconds >= time;
        }, flush: true, token);
        return nearest == null ? null : new(nearest, 0);
    }

    private static void Scan(RfPlaybackFile file, RealtimePreviewOptions options, double time, string? ffmpeg,
        Func<PreviewField, PreviewField, RfSwitchTrigger?, bool> visit, bool flush, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file.IsIq || options.AudioTrack == PreviewAudioTrack.VhsHiFi) return;
        // Recover RF sync and the colour PLL independently of the playback reader.
        long start = Math.Clamp((long)((time - .6) * file.Rate), 0, file.Samples);
        long end = Math.Clamp((long)Math.Ceiling((time + .6) * file.Rate), start, file.Samples);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var trigger = options.SourceFormat is PreviewSourceFormat.Cvbs or PreviewSourceFormat.LaserDisc ? null : new RfSwitchTrigger();
        PreviewField? previous = null;
        var videoOnly = options with { AudioTrack = PreviewAudioTrack.None };
        var scanOptions = RealtimePreviewCapabilities.IsSupported(videoOnly) ? videoOnly : options;
        using var decoder = new RealtimePreviewSession(scanOptions, field =>
        {
            if (stop.IsCancellationRequested) return;
            if (previous is { } first && first.IsTopField != field.IsTopField &&
                Math.Abs((field.Timestamp - first.Timestamp).TotalSeconds * first.FieldsPerSecond - 1) < .45 &&
                visit(first, field, trigger)) stop.Cancel();
            previous = field;
        }, scanOptions.AudioTrack == PreviewAudioTrack.None ? null : _ => { });
        try
        {
            file.ReadBlocks(start, end, ffmpeg, (bytes, length, index) =>
            {
                var samples = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, length));
                trigger?.Add(samples, index);
                decoder.Process(samples, index, stop.Token);
            }, stop.Token);
            if (flush && !stop.IsCancellationRequested) decoder.Finish();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
    }
}
