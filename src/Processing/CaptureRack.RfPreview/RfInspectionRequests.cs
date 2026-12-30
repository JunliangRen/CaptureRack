using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;

namespace CaptureRack.App;

// Begin, cancel and dispose on the owning workspace dispatcher. Workers only observe Token.
internal sealed class RfInspectionRequests
{
    private Request? current;
    internal bool IsPending => current?.IsCurrent == true;

    internal Request Begin(CancellationToken lifetime = default)
    {
        var previous = current;
        var next = new Request(this, lifetime);
        current = next;
        previous?.Cancel();
        return next;
    }

    internal void Cancel()
    {
        var previous = current;
        current = null;
        previous?.Cancel();
    }

    internal sealed class Request(RfInspectionRequests owner, CancellationToken lifetime) : IDisposable
    {
        private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal CancellationToken Token => stop.Token;
        internal bool IsCurrent => owner.current == this && !stop.IsCancellationRequested;
        internal void Cancel() => stop.Cancel();

        // Repainting a held field and stepping inside the pair need neither file I/O nor a decoder.
        internal ValueTask<(RfFieldInspection? Cursor, bool Moved)> ResolveAsync(RfPlaybackFile file,
            RealtimePreviewOptions options, long position, int mode, RfFieldInspection? held = null, bool? forward = null)
        {
            var token = Token;
            token.ThrowIfCancellationRequested();
            if (held != null)
            {
                if (!forward.HasValue) return new((held, false));
                if (held.WithinPair(forward.Value) is { } local) return new((local, true));
            }

            return new(Task.Run<(RfFieldInspection?, bool)>(() =>
            {
                string? ffmpeg = file.ContainerRate > 0 ? FfmpegTools.FindTool("ffmpeg") : null;
                var cursor = held ?? RfFieldInspection.Locate(file, options, position, ffmpeg, token);
                if (cursor == null) return (null, false);
                if (held == null && mode != cursor.Mode) cursor = cursor with { Mode = mode };
                if (forward is bool direction && cursor.Step(file, options, direction, ffmpeg, token) is { } adjacent)
                    return (adjacent, true);
                return (cursor, false);
            }, token));
        }

        // The caller owns the returned feed, including when the UI has moved on during rendering.
        internal Task<PreviewFeed> RenderAsync(RfFieldInspection cursor, bool fullRaster,
            PreviewDeinterlaceMode deinterlace, VideoScopeSelection? scopes)
        {
            var token = Token;
            return Task.Run(() =>
            {
                var renderer = new RfFieldRenderer();
                var scope = scopes.GetValueOrDefault();
                try
                {
                    renderer.RenderInspection(cursor, fullRaster, deinterlace, scopes.HasValue, scope.Mode, scope.Ire);
                    token.ThrowIfCancellationRequested();
                    return renderer.ScopeFeed;
                }
                catch
                {
                    renderer.ScopeFeed.Dispose();
                    throw;
                }
            }, token);
        }

        public void Dispose()
        {
            if (owner.current == this) owner.current = null;
            stop.Dispose();
        }
    }
}
