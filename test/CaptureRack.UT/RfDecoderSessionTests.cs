using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Monitoring.Session;
using VHSDecode.Preview;
using Xunit;

namespace CaptureRack.UT;

public sealed class RfDecoderSessionTests
{
    private static readonly RealtimePreviewOptions Disc = new(PreviewSourceFormat.LaserDisc, PreviewVideoStandard.Ntsc, 20_000_000);

    [Theory]
    [InlineData(PreviewAudioTrack.None, 0)]
    [InlineData(PreviewAudioTrack.VhsHiFi, 48000)]
    [InlineData(PreviewAudioTrack.BetamaxHiFi, 48000)]
    [InlineData(PreviewAudioTrack.LaserDiscAnalog, 48000)]
    [InlineData(PreviewAudioTrack.LaserDiscDigitalPcm, 44100)]
    [InlineData(PreviewAudioTrack.LaserDiscDts, 44100)]
    [InlineData(PreviewAudioTrack.LaserDiscAc3Rf, 48000)]
    public async Task SelectedTrackOpensOneSpeakerAtItsPreviewClock(PreviewAudioTrack track, int rate)
    {
        var session = new RfDecoderSession();
        var output = new Output();
        var clocks = new List<int>();
        var source = track switch
        {
            PreviewAudioTrack.VhsHiFi => PreviewSourceFormat.Vhs,
            PreviewAudioTrack.BetamaxHiFi => PreviewSourceFormat.Betamax,
            _ => PreviewSourceFormat.LaserDisc
        };
        var options = Disc with { SourceFormat = source, AudioTrack = track };
        session.Start(options, null, null, hz => { clocks.Add(hz); return output; }, decoder =>
        {
            Assert.Null(session.Current);
            decoder.FullRaster = true;
        });
        Assert.Same(options, session.Current!.Options);
        Assert.True(session.Current.FullRaster);
        Assert.Equal(rate == 0 ? Array.Empty<int>() : [rate], clocks);
        Assert.Throws<InvalidOperationException>(() => session.Start(options, null, null, _ => throw new InvalidDataException("opened twice")));
        await session.StopCurrent();
        await session.StopCurrent();
        await session.PendingStops;
        Assert.Null(session.Current);
        Assert.Equal(rate == 0 ? 0 : 1, output.Disposals);
    }

    [Theory]
    [InlineData(PreviewSourceFormat.Vhs, PreviewAudioTrack.None, true)]
    [InlineData(PreviewSourceFormat.Betamax, PreviewAudioTrack.BetamaxHiFi, true)]
    [InlineData(PreviewSourceFormat.LaserDisc, PreviewAudioTrack.None, false)]
    [InlineData(PreviewSourceFormat.Cvbs, PreviewAudioTrack.None, false)]
    [InlineData(PreviewSourceFormat.Vhs, PreviewAudioTrack.VhsHiFi, false)]
    public async Task ScopeSelectionAppliesBeforeDeliveryAndToTheSameRunningDecoder(
        PreviewSourceFormat format, PreviewAudioTrack audio, bool tape)
    {
        var session = new RfDecoderSession();
        var options = Disc with { SourceFormat = format, AudioTrack = audio };
        session.SelectScope(false, RfScopeSignal.HeadSwitch);
        try
        {
            session.Start(options, null, null, _ => new Output(), decoder => Assert.Equal(tape, decoder.MeasureSwitch));
            var first = session.Current!;
            foreach (var signal in Enum.GetValues<RfScopeSignal>().Append(RfScopeSignal.HeadSwitch))
            {
                session.SelectScope(false, signal);
                Assert.Same(first, session.Current);
                Assert.Equal(tape && signal == RfScopeSignal.HeadSwitch, first.MeasureSwitch);
            }
            await session.StopCurrent();
            session.SelectScope(true, RfScopeSignal.Input);
            session.Start(options, null, null, _ => new Output(), decoder => Assert.Equal(tape, decoder.MeasureSwitch));
            foreach (var signal in Enum.GetValues<RfScopeSignal>())
            {
                session.SelectScope(true, signal);
                Assert.Equal(tape, session.Current!.MeasureSwitch);
            }
        }
        finally { await session.StopCurrent(); }
    }

    [Fact]
    public async Task ANewDecoderCannotBeReplacedByAnEarlierQueuedChoice()
    {
        var session = new RfDecoderSession();
        var endpoint = new Output();
        Action? queued = null;
        session.QueueSwitch(action => { queued = action; return true; },
            () => session.Start(Disc, null, null, _ => throw new InvalidOperationException()));
        session.Start(Disc with { AudioTrack = PreviewAudioTrack.LaserDiscDigitalPcm }, null, null, _ => endpoint);
        try
        {
            var active = session.Current;
            Assert.NotNull(queued);
            queued();
            Assert.Same(active, session.Current);
            Assert.Equal(0, endpoint.Disposals);
        }
        finally { await session.StopCurrent(); }
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public async Task FailedSetupUnpublishesTheDecoderAndDisposesItsSpeaker()
    {
        var session = new RfDecoderSession();
        var output = new Output();
        var options = Disc with { AudioTrack = PreviewAudioTrack.LaserDiscDigitalPcm };
        Assert.Throws<IOException>(() => session.Start(options, null, null, _ => throw new IOException("endpoint")));
        Assert.Throws<ArgumentException>(() => session.Start(options, null, null, _ => output, _ => throw new ArgumentException("display")));
        Assert.Null(session.Current);
        await session.PendingStops;
        Assert.Equal(1, output.Disposals);
        session.Start(Disc, null, null, _ => throw new InvalidOperationException());
        await session.StopCurrent();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ChangingSelectionDuringSlowStopDiscardsTheOldPicture(bool drain, bool startAnotherDecoder)
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new Output(() =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Old speaker was not released.");
        });
        var next = new Output();
        var session = new RfDecoderSession();
        var options = Disc with { AudioTrack = PreviewAudioTrack.LaserDiscDigitalPcm };
        session.Start(options, null, null, _ => old);
        bool presented = false;
        var stopping = session.FinishCurrentAsync(drain, _ => presented = true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Null(session.Current);
            // A paused switch to RF-only has no new decoder. Its selection still invalidates the pending picture.
            await session.StopCurrent();
            if (startAnotherDecoder)
            {
                session.Start(options, null, null, _ => next);
                await session.StopCurrent();
                Assert.Equal(1, next.Disposals);
            }
            Assert.False(stopping.IsCompleted);
            Assert.False(session.PendingStops.IsCompleted);
        }
        finally
        {
            release.Set();
            await session.PendingStops;
        }
        await stopping;
        Assert.False(presented);
        Assert.Equal(1, old.Disposals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CurrentSelectionPresentsItsLastDecoderExactlyOnce(bool drain)
    {
        var session = new RfDecoderSession();
        session.Start(Disc, null, null, _ => throw new InvalidOperationException());
        var expected = session.Current;
        var presented = new List<RfPreviewDecoder>();
        await session.FinishCurrentAsync(drain, presented.Add);
        await session.FinishCurrentAsync(drain, presented.Add);
        Assert.Same(expected, Assert.Single(presented));
    }

    [Fact]
    public async Task EndpointCloseFailureSurvivesAFlushOfTheNextTrack()
    {
        var session = new RfDecoderSession();
        var broken = new Output(() => throw new IOException("old endpoint"));
        session.Start(Disc with { AudioTrack = PreviewAudioTrack.LaserDiscDts }, null, null, _ => broken);
        await Assert.ThrowsAsync<IOException>(() => session.StopCurrent());
        session.Start(Disc, null, null, _ => throw new InvalidOperationException());
        await session.StopCurrent(drain: true);
        var error = await Assert.ThrowsAsync<IOException>(() => session.PendingStops);
        Assert.Equal("old endpoint", error.Message);
        Assert.Equal(1, broken.Disposals);
    }

    private sealed class Output(Action? close = null) : IPreviewSpeaker
    {
        public bool Enabled => false;
        public TimeSpan? PlayedMediaTime => null;
        public int Disposals { get; private set; }
        public void SubmitPcm16(ReadOnlySpan<short> samples, TimeSpan? mediaEnd = null) { }
        public void Dispose() { Disposals++; close?.Invoke(); }
    }
}
