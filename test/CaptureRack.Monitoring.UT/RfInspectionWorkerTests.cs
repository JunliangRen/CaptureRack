using System.Runtime.InteropServices;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Video;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfInspectionWorkerTests
{
    private static RealtimePreviewOptions Options(bool pal) =>
        RfDecoderOptions.Create(RfPreviewType.VideoOnly, 20_000_000, pal, false, 0, 2);

    private static RfPlaybackFile WriteComposite(bool pal, int repeats = 1)
    {
        var samples = CompositeFixture.Generate(pal);
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_20msps.s16");
        using var stream = File.Create(path);
        for (int i = 0; i < repeats; i++) stream.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        return new(path, samples.Length * repeats, 20_000_000, false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForwardAndBackKeepTheNativeFieldOrderAndExactPlayhead(bool pal)
    {
        var file = WriteComposite(pal, repeats: 2);
        try
        {
            var options = Options(pal);
            using var request = new RfInspectionRequests().Begin(TestContext.Current.CancellationToken);
            long target = file.Samples / 2;
            var baseline = Assert.IsType<RfFieldInspection>(RfFieldInspection.Locate(file, options, target, null, request.Token));
            var (found, moved) = await request.ResolveAsync(file, options, target, 0);
            Assert.False(moved);
            var first = Assert.IsType<RfFieldInspection>(found);
            Assert.Equal(baseline.Position(file), first.Position(file));
            // A missing path proves that the second field is taken from the displayed pair.
            var missing = file with { Path = file.Path + ".missing" };
            var local = request.ResolveAsync(missing, options, target, 0, first, true);
            Assert.True(local.IsCompletedSuccessfully);
            var (second, advanced) = await local;
            Assert.True(advanced);
            Assert.NotNull(second);
            Assert.Same(first.Pair.Second, second.Field);
            var (third, crossed) = await request.ResolveAsync(file, options, target, second.Mode, second, true);
            Assert.True(crossed);
            Assert.NotNull(third);
            Assert.True(third.Position(file) > second.Position(file));
            Assert.Equal(5 - second.Mode, third.Mode);
            var (returned, reversed) = await request.ResolveAsync(file, options, target, third.Mode, third, false);
            Assert.True(reversed);
            Assert.NotNull(returned);
            Assert.Equal(second.Mode, returned.Mode);
            Assert.Equal(second.Position(file), returned.Position(file));
            Assert.True(second.Field.Bgra.Span.SequenceEqual(returned.Field.Bgra.Span));
        }
        finally { File.Delete(file.Path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortTailWithoutAnotherCompletePairRetainsTheLastSelection(bool pal)
    {
        var file = WriteComposite(pal);
        try
        {
            var options = Options(pal);
            using var request = new RfInspectionRequests().Begin(TestContext.Current.CancellationToken);
            var cursor = Assert.IsType<RfFieldInspection>(
                RfFieldInspection.Locate(file, options, file.Samples / 2, null, request.Token));
            var second = Assert.IsType<RfFieldInspection>(cursor.WithinPair(true));
            Assert.Null(second.Step(file, options, true, null, request.Token));
            var (retained, moved) = await request.ResolveAsync(file, options, second.Position(file), second.Mode, second, true);
            Assert.False(moved);
            Assert.Same(second, retained);
        }
        finally { File.Delete(file.Path); }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    public async Task PausedWorkerMatchesNativeRendererForFramesFieldsAndScopes(bool pal, int mode)
    {
        var file = WriteComposite(pal);
        try
        {
            using var request = new RfInspectionRequests().Begin(TestContext.Current.CancellationToken);
            var options = Options(pal);
            var (cursor, moved) = await request.ResolveAsync(file, options, file.Samples / 2, mode);
            Assert.NotNull(cursor);
            Assert.Equal(mode, cursor.Mode);
            Assert.False(moved);
            foreach (bool full in new[] { false, true })
            {
                var scope = new VideoScopeSelection(full ? VideoScopeWaveformMode.RgbParade : VideoScopeWaveformMode.Luma, !full);
                var native = new RfFieldRenderer();
                using var expected = native.ScopeFeed;
                native.RenderInspection(cursor, full, PreviewDeinterlaceMode.Off, true, scope.Mode, scope.Ire);
                using var actual = await request.RenderAsync(cursor, full, PreviewDeinterlaceMode.Off, scope);
                PreviewFrame? before = null, after = null;
                Assert.True(expected.TryTakeLatest(ref before));
                Assert.True(actual.TryTakeLatest(ref after));
                Assert.NotNull(before);
                Assert.NotNull(after);
                Assert.Equal((before.Width, before.Height, before.Stride, before.SignalScanMode),
                    (after.Width, after.Height, after.Stride, after.SignalScanMode));
                Assert.Equal(before.SourceTag, after.SourceTag);
                Assert.Equal(expected.PresentedSequence, actual.PresentedSequence);
                Assert.True(before.Pixels.AsSpan().SequenceEqual(after.Pixels));
                var referenceScopes = Assert.IsType<VideoScopes>(expected.Scopes);
                var rendered = Assert.IsType<VideoScopes>(actual.Scopes);
                Assert.True(referenceScopes.LumaWaveform.AsSpan().SequenceEqual(rendered.LumaWaveform));
                Assert.True(referenceScopes.Vectorscope.AsSpan().SequenceEqual(rendered.Vectorscope));
            }
        }
        finally { File.Delete(file.Path); }
    }

    [Fact]
    public async Task NoScopesAndCancelledRequestsCannotReopenTheFileOrPublishAnotherFrame()
    {
        var file = WriteComposite(true);
        var requests = new RfInspectionRequests();
        using var request = requests.Begin(TestContext.Current.CancellationToken);
        RfFieldInspection? cursor;
        try { (cursor, _) = await request.ResolveAsync(file, Options(true), file.Samples / 2, 2); }
        finally { File.Delete(file.Path); }
        Assert.NotNull(cursor);
        var repaint = request.ResolveAsync(file, Options(true), 0, 0, cursor);
        Assert.True(repaint.IsCompletedSuccessfully);
        var (retained, moved) = await repaint;
        Assert.Same(cursor, retained);
        Assert.False(moved);
        using var feed = await request.RenderAsync(cursor, false, PreviewDeinterlaceMode.BobWeave2x, null);
        Assert.Null(feed.Scopes);
        Assert.Equal(PreviewDeinterlaceMode.BobWeave2x, feed.DeinterlaceMode);
        using var newer = requests.Begin(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await request.ResolveAsync(file, Options(true), 0, 2, cursor, true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            request.RenderAsync(cursor, false, PreviewDeinterlaceMode.Off, null));
        Assert.True(newer.IsCurrent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnavailableNeighbourKeepsTheHeldFieldWithoutClaimingMovement(bool forward)
    {
        var file = WriteComposite(false);
        try
        {
            using var request = new RfInspectionRequests().Begin(TestContext.Current.CancellationToken);
            var options = Options(false);
            var (cursor, _) = await request.ResolveAsync(file, options, file.Samples / 2, 0);
            Assert.NotNull(cursor);
            if (forward) cursor = Assert.IsType<RfFieldInspection>(cursor.WithinPair(true));
            var unavailable = file with { IsIq = true };
            var (retained, moved) = await request.ResolveAsync(unavailable, options, 0, cursor.Mode, cursor, forward);
            Assert.False(moved);
            Assert.Same(cursor, retained);
            var (missing, advanced) = await request.ResolveAsync(unavailable, options, 0, 0, forward: forward);
            Assert.False(advanced);
            Assert.Null(missing);
        }
        finally { File.Delete(file.Path); }
    }
}
