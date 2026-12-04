using System.Runtime.InteropServices;
using System.Threading.Channels;
using CaptureRack.Audio;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class SpeakerMonitorTests
{
    [Theory]
    [InlineData(false, 1, SpeakerPlaybackState.Off, "SpeakerMuted")]
    [InlineData(false, 1, SpeakerPlaybackState.Playing, "SpeakerMuted")]
    [InlineData(true, 0, SpeakerPlaybackState.Playing, "SpeakerMuted")]
    [InlineData(true, .0001, SpeakerPlaybackState.Connecting, "SpeakerMuted")]
    [InlineData(true, double.NaN, SpeakerPlaybackState.Playing, "SpeakerMuted")]
    [InlineData(true, 1, SpeakerPlaybackState.Off, "WaitingPreview")]
    [InlineData(true, .00011, SpeakerPlaybackState.Connecting, "SpeakerConnecting")]
    [InlineData(true, 1, SpeakerPlaybackState.Unavailable, "SpeakerUnavailable")]
    [InlineData(true, 1, SpeakerPlaybackState.Playing, "SpeakerPlaying")]
    public void MeterStatusReflectsTheEndpointAndTheListeningGain(bool enabled, double gain, SpeakerPlaybackState state, string expected) =>
        Assert.Equal(expected, SpeakerMonitor.StatusLabel(enabled, gain, state));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RfMuteSurvivesSourceChangesAndOnlyTheCaptureChoiceIsRestored(bool saved)
    {
        var listening = new SpeakerListening { CaptureEnabled = saved };
        Assert.True(listening.EnabledFor(true));
        listening.Toggle(true);
        Assert.Equal(saved, listening.EnabledFor(false));
        listening.Toggle(false);
        Assert.False(listening.EnabledFor(true));
        Assert.Equal(!saved, listening.EnabledFor(false));
        var reopened = new SpeakerListening { CaptureEnabled = listening.CaptureEnabled };
        Assert.True(reopened.EnabledFor(true));
        Assert.Equal(!saved, reopened.EnabledFor(false));
    }

    [Theory]
    [InlineData(false, 1, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, .005, false)]
    [InlineData(true, .0051, true)]
    public void ToolbarAndFullscreenUseTheNativeMuteThreshold(bool enabled, double gain, bool active) =>
        Assert.Equal(active, SpeakerListening.ShowActiveIcon(enabled, gain));

    private sealed record Endpoint(SpeakerPlaybackSession Session, string Id, int Rate, CancellationToken Stop)
    {
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public short[] Read(int capacity = 32)
        {
            Assert.True(Session.Take(capacity, out var bytes, out _, out _));
            return MemoryMarshal.Cast<byte, short>(bytes.AsSpan()).ToArray();
        }
    }

    private sealed class Backend : ISpeakerBackend
    {
        private readonly Channel<Endpoint> attempts = Channel.CreateUnbounded<Endpoint>();
        public IReadOnlyList<PlaybackDevice> ListDevices() => [];
        public void Render(SpeakerPlaybackSession session, string deviceId, int sampleRate, CancellationToken cancellation)
        {
            var endpoint = new Endpoint(session, deviceId, sampleRate, cancellation);
            attempts.Writer.TryWrite(endpoint);
            endpoint.Finish.Task.WaitAsync(cancellation).GetAwaiter().GetResult();
        }
        public async Task<Endpoint> NextAsync() => await attempts.Reader.ReadAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public async Task SpeakerPcmOwnsBorrowedSamplesAndUsesTheNativeGainAndRouting(int bits)
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend, 44100) { Enabled = true, Volume = .5 };
        var endpoint = await backend.NextAsync();
        Assert.Equal(44100, endpoint.Rate);
        Assert.Equal("", endpoint.Id);
        Assert.Equal(SpeakerPlaybackState.Connecting, monitor.State);
        endpoint.Session.MarkPlaying();
        Assert.Equal(SpeakerPlaybackState.Playing, monitor.State);
        void Submit(short[] source, int channels, AudioMonitorRoute route, AudioChannelLayout layout = AudioChannelLayout.Unknown)
        {
            if (bits == 16)
                monitor.SubmitInterleavedPcm16(source, channels, route, layout);
            else
            {
                var pcm = source.Select(s => (s << 16) | 1).ToArray();
                monitor.SubmitInterleavedPcm32(pcm, channels, route, layout);
                Array.Clear(pcm);
            }
            Array.Clear(source);
        }

        Submit([short.MinValue, short.MaxValue, 3, 5], 2, AudioMonitorRoute.Default);
        Assert.Equal(new short[] { -16384, 16384, 2, 2 }, endpoint.Read());
        Submit([-8000, 4000], 1, AudioMonitorRoute.Default);
        Assert.Equal(new short[] { -4000, -4000, 2000, 2000 }, endpoint.Read());
        Submit([0, 0, -8000, 4000, 0, 0, 6000, -2000, 9], 4, AudioMonitorRoute.Pair(1));
        Assert.Equal(new short[] { -4000, 2000, 3000, -1000 }, endpoint.Read());
        Submit([0, 0, 8192, 30000, 0, -8192], 6, AudioMonitorRoute.Downmix, AudioChannelLayout.Surround51);
        Assert.Equal(new short[] { 2896, 0 }, endpoint.Read());
        monitor.Volume = 0;
        Submit([1, 2], 2, AudioMonitorRoute.Default);
        Assert.False(endpoint.Session.Take(2, out _, out _, out _));
    }

    [Fact]
    public async Task OpeningAnotherEndpointOrChangingRouteDiscardsOnlyTheOldOutput()
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend) { Enabled = true, Volume = 1 };
        var system = await backend.NextAsync();
        system.Session.MarkPlaying();
        monitor.SubmitPcm16([10, 20], TimeSpan.FromSeconds(1));
        Volatile.Write(ref system.Session.PlayedTicks, 1000);
        monitor.DeviceId = "usb";
        var explicitDevice = await backend.NextAsync();
        Assert.True(system.Stop.IsCancellationRequested);
        Assert.Equal("usb", explicitDevice.Id);
        Assert.Null(monitor.PlayedMediaTime);
        Assert.False(explicitDevice.Session.Take(8, out _, out _, out _));
        monitor.DeviceId = "usb";
        Assert.False(explicitDevice.Stop.IsCancellationRequested);
        monitor.SubmitPcm16([30, 40]);
        monitor.Reset();
        var rerouted = await backend.NextAsync();
        Assert.True(explicitDevice.Stop.IsCancellationRequested);
        Assert.Equal("usb", rerouted.Id);
        Assert.False(rerouted.Session.Take(8, out _, out _, out _));
        monitor.DeviceId = "";
        Assert.Equal("", (await backend.NextAsync()).Id);
        monitor.Enabled = false;
        Assert.Equal(SpeakerPlaybackState.Off, monitor.State);
        monitor.SubmitPcm16([50, 60]);
        monitor.Enabled = true;
        Assert.False((await backend.NextAsync()).Session.Take(8, out _, out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndpointFailureDropsDisconnectedAudioAndRecoversTheSameSelection(bool timeout)
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend) { DeviceId = "usb", Enabled = true, Volume = 1 };
        var first = await backend.NextAsync();
        first.Session.MarkPlaying();
        monitor.SubmitPcm16([3, 4]);
        first.Finish.SetException(timeout ? new TimeoutException("Endpoint stalled") : new IOException("Endpoint disconnected"));
        var recovered = await backend.NextAsync();
        Assert.Equal(SpeakerPlaybackState.Unavailable, monitor.State);
        Assert.True(monitor.Enabled);
        Assert.Equal("usb", recovered.Id);
        monitor.SubmitPcm16([5, 6]);
        recovered.Session.MarkPlaying();
        Assert.False(recovered.Session.Take(2, out _, out _, out _));
        monitor.SubmitPcm16([7, 8]);
        Assert.Equal(new short[] { 7, 8 }, recovered.Read());
    }

    [Fact]
    public async Task MutingFencesQueuedPcmAndRestoringGainPlaysOnlyFreshSamples()
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend) { Enabled = true, Volume = 1 };
        var before = await backend.NextAsync();
        monitor.SubmitPcm16([3, 4]);
        monitor.Volume = 0;
        var silent = await backend.NextAsync();
        Assert.True(before.Stop.IsCancellationRequested);
        monitor.SubmitPcm16([5, 6]);
        monitor.Volume = 1;
        monitor.SubmitPcm16([7, 8]);
        Assert.Equal(new short[] { 7, 8 }, silent.Read());
        Assert.False(silent.Session.Take(1, out _, out _, out _));
    }

    [Fact]
    public async Task CancellationHookCannotBlockDeviceSelectionOrBreakTheNextAttempt()
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend) { Enabled = true, Volume = 1 };
        var before = await backend.NextAsync();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hook = before.Stop.Register(() =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            throw new IOException("Failed to interrupt retired endpoint.");
        });
        var cancellation = TestContext.Current.CancellationToken;
        try
        {
            await Task.Run(() => monitor.DeviceId = "next", cancellation).WaitAsync(TimeSpan.FromSeconds(3), cancellation);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellation);
            monitor.SubmitPcm16([1, 2]);
        }
        finally { release.Set(); }
        var next = await backend.NextAsync();
        Assert.Equal("next", next.Id);
        Assert.Equal(new short[] { 1, 2 }, next.Read());
    }

    [Fact]
    public async Task BlockedRendererRetainsPartialStereoFramePacketAndNewestEightPackets()
    {
        var backend = new Backend();
        using var monitor = new SpeakerMonitor(backend) { Enabled = true, Volume = 1 };
        var endpoint = await backend.NextAsync();
        var end = TimeSpan.FromSeconds(1);
        monitor.SubmitPcm16([1, 2, 3, 4, 5, 6], end);
        Assert.True(endpoint.Session.Take(1, out _, out var timestamp, out var trailing));
        Assert.Equal(end, timestamp);
        Assert.Equal(2, trailing);
        for (short i = 0; i < 1000; i++)
            monitor.SubmitPcm16([i, i]);
        Assert.True(endpoint.Session.Take(4, out var tail, out timestamp, out trailing));
        Assert.Equal(end, timestamp);
        Assert.Equal(0, trailing);
        Assert.Equal(new short[] { 3, 4, 5, 6 }, MemoryMarshal.Cast<byte, short>(tail.AsSpan()).ToArray());
        for (short i = 992; i < 1000; i++) Assert.Equal(new[] { i, i }, endpoint.Read());
        Assert.False(endpoint.Session.Take(1, out _, out _, out _));
    }
}
