using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

[CollectionDefinition("RTL-SDR native driver", DisableParallelization = true)]
public sealed class RtlDriverCollection;

[Collection("RTL-SDR native driver")]
public sealed class RtlIqTests : IDisposable
{
    private readonly DirectoryInfo output = Directory.CreateTempSubdirectory("CaptureRack-IQ-");
    private static readonly RtlSdrDevice Device = new(0, "Fixture", null, null, null);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly RfRecording Input = new(null, Device, false, 1_500_000, false, RfFileFormat.Raw);
    public static bool HasFixture => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAPTURERACK_RTL_FIXTURE"));
    public static bool TestSystemLibrary => Environment.GetEnvironmentVariable("CAPTURERACK_TEST_RTL_LIBRARY") == "1";
    public void Dispose() => output.Delete(true);

    [Fact]
    public async Task OneReceiverRecordsIndependentByteExactClipsWhileTheFirstWriterIsStillDraining()
    {
        using var blocks = new BlockingCollection<(byte[] Data, TaskCompletionSource Returned)>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var preview = new RfPreviewSession(Input);
        var reader = Task.Run(() => preview.Run((consume, token) =>
        {
            try
            {
                foreach (var block in blocks.GetConsumingEnumerable(token))
                {
                    consume(block.Data, block.Data.Length);
                    Array.Fill(block.Data, (byte)0);
                    block.Returned.SetResult();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }, _ => { }, stop.Token), Stop);
        async Task Push(byte[] data)
        {
            var returned = Signal();
            blocks.Add((data.ToArray(), returned), Stop);
            await returned.Task.WaitAsync(Timeout, Stop);
        }
        using var releaseWriter = new ManualResetEventSlim();
        try
        {
            var first = Path.Combine(output.FullName, "first");
            var second = Path.Combine(output.FullName, "second");
            using var stopFirst = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            using var stopSecond = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var attached = Signal();
            var detached = Signal();
            var clip1 = Task.Run(() => preview.Record(first, null, stopFirst.Token,
                _ => { if (!releaseWriter.Wait(Timeout, Stop)) throw new TimeoutException(); },
                () => attached.TrySetResult(), () => detached.TrySetResult()), Stop);
            await attached.Task.WaitAsync(Timeout, Stop);
            await Push([0, 255, 40, 128, 22, 11]);
            stopFirst.Cancel();
            await detached.Task.WaitAsync(Timeout, Stop);
            Assert.False(clip1.IsCompleted);
            var attached2 = Signal();
            var clip2 = Task.Run(() => preview.Record(second, null, stopSecond.Token, null,
                () => attached2.TrySetResult(), null), Stop);
            await attached2.Task.WaitAsync(Timeout, Stop);
            await Push([132, 70, 255, 0]);
            stopSecond.Cancel();
            await clip2.WaitAsync(Timeout, Stop);
            await Push([1, 2]);
            releaseWriter.Set();
            await clip1.WaitAsync(Timeout, Stop);
            CheckClip(first, [0, 255, 40, 128, 22, 11]);
            CheckClip(second, [132, 70, 255, 0]);
        }
        finally { releaseWriter.Set(); stop.Cancel(); await reader.WaitAsync(Timeout, Stop); }
    }

    private static void CheckClip(string prefix, byte[] expected)
    {
        string path = prefix + Input.Suffix;
        Assert.Equal(expected, File.ReadAllBytes(path));
        var report = Report(path);
        Assert.Equal((expected.Length / 2L, expected.Length / 2L, expected.Length / 2L, 0),
            (report.ReceivedIqPairs, report.AcceptedIqPairs, report.WrittenIqPairs, report.QueueOverflows));
        Assert.Equal((Device, 1_500_000u, 1_024_000), (report.Device, report.CenterFrequencyHz, report.SampleRateHz));
        Assert.Null(report.Error);
        Assert.Null(report.DeviceDroppedIqPairs);
    }

    [Fact]
    public void OverrunRetainsTheAcceptedPrefixAndDistinguishesHostLossFromUnavailableDeviceTelemetry()
    {
        using var stalled = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string prefix = Path.Combine(output.FullName, "overrun");
        byte[] pair = [0, 255];
        var error = Assert.Throws<IOException>(() => Input.RecordSamples(prefix, null, _ =>
        {
            stalled.Set();
            if (!release.Wait(Timeout, Stop)) throw new TimeoutException();
        }, Stop, (enqueue, _) =>
        {
            Thread.Sleep(25);
            enqueue(pair, 2);
            Assert.True(stalled.Wait(Timeout, Stop));
            try { for (int i = 0; i < 129; i++) enqueue(pair, 2); }
            finally { release.Set(); }
        }));
        Assert.Contains("overflow", error.Message);
        var path = prefix + Input.Suffix;
        var report = Report(path);
        Assert.Equal((130L, 129L, 129L, 1), (report.ReceivedIqPairs, report.AcceptedIqPairs, report.WrittenIqPairs, report.QueueOverflows));
        Assert.Null(report.DeviceDroppedIqPairs);
        Assert.Contains("overflow", report.Error);
        Assert.False(File.Exists(path));
        Assert.Equal(258, new FileInfo(path + ".partial").Length);
    }

    [Fact]
    public void HalfAnIqPairFailsAndAnExistingReportIsPreservedOnRetry()
    {
        string prefix = Path.Combine(output.FullName, "odd");
        Assert.Throws<InvalidDataException>(() => Input.RecordSamples(prefix, null, _ => { }, Stop,
            (accept, _) => accept([1], 1)));
        string path = prefix + Input.Suffix;
        var original = File.ReadAllText(path + ".json");
        Assert.Contains("Incomplete", Report(path).Error);
        Assert.Throws<IOException>(() => Input.RecordSamples(prefix, null, _ => { }, Stop, (_, _) => Assert.Fail()));
        Assert.Equal(original, File.ReadAllText(path + ".json"));
    }

    [Theory]
    [InlineData(".json")]
    [InlineData(".partial")]
    [InlineData("")]
    public async Task DirectCaptureDoesNotClaimExistingOutputs(string suffix)
    {
        string prefix = Path.Combine(output.FullName, "existing");
        string path = prefix + Input.Suffix + suffix;
        await File.WriteAllTextAsync(path, "preserve", Stop);
        var clip = RfReceiverClip.StartDirect(Input, prefix, null, () => null, new(Input.HardwareRate));
        var history = new RfClipHistory();
        await history.ObserveAsync(clip, iq: true).WaitAsync(Timeout, Stop);
        Assert.Equal(RfClipStage.Failed, history.Latest?.Stage);
        Assert.Null(history.Latest?.Report);
        Assert.False(clip.OwnsMedia);
        Assert.Equal("preserve", await File.ReadAllTextAsync(path, Stop));
        await clip.StopAsync().WaitAsync(Timeout, Stop);
    }

    [Fact(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    public async Task SilentReceiverCanStopWithoutEverReportingRecording()
    {
        using var driver = new DriverFixture();
        driver.Mode(3);
        var input = Input with { Rtl = Assert.Single(RtlSdrProbe.List()) };
        var clip = RfReceiverClip.StartDirect(input, Path.Combine(output.FullName, "silent"), null, () => null, new(input.HardwareRate));
        var history = new RfClipHistory();
        var stages = new List<RfClipStage>();
        history.Changed += row => stages.Add(row.Stage);
        var observed = history.ObserveAsync(clip, iq: true);
        try
        {
            await Until(() => driver.Value(3) == 1);
            Assert.False(clip.Ready.IsCompleted);
        }
        finally { await clip.StopAsync().WaitAsync(Timeout, Stop); }
        await observed.WaitAsync(Timeout, Stop);
        Assert.Equal([RfClipStage.Opening, RfClipStage.Failed], stages);
        Assert.Equal(0, clip.InputSamples);
        Assert.False(File.Exists(clip.Path));
        Assert.Equal(driver.Value(0), driver.Value(1));
    }

    [Fact(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    public async Task IdleRecordingsReleaseTheDeviceAndReportOnlyTheirOwnIqPairs()
    {
        using var driver = new DriverFixture();
        driver.Mode(0);
        var input = Input with { Rtl = Assert.Single(RtlSdrProbe.List()) };
        int opens = driver.Value(0);
        var history = new RfClipHistory();
        for (int i = 0; i < 2; i++)
        {
            var levels = new RfReceiverReadings(Input.HardwareRate);
            var clip = RfReceiverClip.StartDirect(input, Path.Combine(output.FullName, $"{i}", "direct"), null, () => 4, levels);
            var observed = history.ObserveAsync(clip, iq: true);
            try
            {
                await clip.Ready.WaitAsync(Timeout, Stop);
                await Until(() => clip.Completion.IsCompleted || levels.Latest?.Frames >= 65536);
                if (clip.Completion.IsCompleted) await clip.Completion;
                Assert.Equal(4, driver.Value(4));
            }
            finally { await clip.StopAsync().WaitAsync(Timeout, Stop); }
            await observed.WaitAsync(Timeout, Stop);
            Assert.Equal(opens + i + 1, driver.Value(0));
            Assert.Equal(driver.Value(0), driver.Value(1));
            Assert.Equal(RfClipStage.Saved, history.Latest?.Stage);
            var report = Report(clip.Path);
            Assert.Equal(report.ReceivedIqPairs, clip.InputSamples);
            Assert.Equal(clip.InputSamples, levels.Latest!.Frames);
            Assert.Equal(report.ReceivedIqPairs, report.WrittenIqPairs);
            Assert.Equal(clip.InputSamples * 2, new FileInfo(clip.Path).Length);
        }
    }

    [Theory(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task NativeDirectCaptureOwnsOnlyItsClipAndReleasesOnStopOrDisconnect(int mode)
    {
        using var driver = new DriverFixture();
        driver.Mode(mode == 3 ? 3 : 0);
        var input = Input with { Rtl = Assert.Single(RtlSdrProbe.List()) };
        var session = new RfCaptureSession();
        var stages = new ConcurrentQueue<RfClipStage>();
        session.ClipHistory.Changed += entry => stages.Enqueue(entry.Stage);
        var levels = new RfReceiverReadings(input.HardwareRate);
        string prefix = Path.Combine(output.FullName, "new", "child", "native");
        var recording = session.RecordAsync(false, input, prefix, null, () => 4, levels.Report);
        try
        {
            if (mode == 3)
            {
                await Until(() => driver.Value(3) == 1);
                Assert.Null(levels.Latest);
                Assert.Equal([RfClipStage.Opening], stages);
            }
            else
            {
                await Until(() => levels.Latest?.Frames >= 65536 && stages.Contains(RfClipStage.Recording));
                Assert.Equal(4, driver.Value(4));
            }
            if (mode == 4) driver.Mode(4);
            else session.StopRecording();
            if (mode == 0) await recording.WaitAsync(Timeout, Stop);
            else await Assert.ThrowsAsync<IOException>(() => recording.WaitAsync(Timeout, Stop));
        }
        finally { await session.StopForCloseAsync().WaitAsync(Timeout, CancellationToken.None); }

        Assert.Equal(driver.Value(0), driver.Value(1));
        Assert.False(session.RecordingActive);
        var entry = session.ClipHistory.Latest!;
        Assert.Equal(mode == 0 ? RfClipStage.Saved : RfClipStage.Failed, entry.Stage);
        Assert.Equal(mode != 3, stages.Contains(RfClipStage.Recording));
        var report = Report(prefix + input.Suffix);
        Assert.Equal(report.ReceivedIqPairs, entry.InputSamples);
        Assert.Equal(report.WrittenIqPairs, entry.Report?.WrittenSamples);
        Assert.Equal(mode == 0, File.Exists(prefix + input.Suffix));
        if (mode == 0) Assert.Equal(levels.Latest?.Frames, report.WrittenIqPairs);
        if (mode == 4) Assert.Contains("librtlsdr -4", entry.Error);
    }

    [Fact]
    public void RelativeDriverOverrideHasAnActionableError()
    {
        using var env = new DriverOverride("relative-driver");
        Assert.Contains("full path", Assert.Throws<IOException>(() => RtlSdrProbe.List()).Message);
    }

    [Fact]
    public void MissingExplicitLibraryCannotFallBackToAnotherDriver()
    {
        using var env = new DriverOverride(Path.Combine(output.FullName, "missing"));
        Assert.Contains("Cannot load RTL-SDR driver", Assert.Throws<IOException>(() => RtlSdrProbe.List()).Message);
    }

    [Fact(Skip = "Requires the installed platform driver.", SkipUnless = nameof(TestSystemLibrary))]
    public void InstalledNativeLibraryCanEnumerateWithoutOpeningAnyReceiver() =>
        Assert.NotNull(RtlSdrProbe.List());

    [Theory(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void EnumerationBusyReceiverAndOptionalVga(int mode)
    {
        using var driver = new DriverFixture();
        driver.Mode(mode);
        if (mode == 1) { Assert.Empty(RtlSdrProbe.List()); return; }
        var device = Assert.Single(RtlSdrProbe.List());
        if (mode == 2) Assert.Contains("Open RTL-SDR", Assert.Throws<IOException>(() => RtlSdrProbe.Probe(device.Index)).Message);
        else
        {
            var actual = RtlSdrProbe.Configure(device.Index, new(1_500_000, 1_024_000, 0));
            Assert.False(actual.Capabilities.SupportsManualVga);
            Assert.Null(actual.AppliedVgaIndex);
        }
    }

    [Theory(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task CancelSilentReadOrRecoverFromUnplugAndShortTransfers(int mode)
    {
        using var driver = new DriverFixture();
        driver.Mode(mode);
        var device = Assert.Single(RtlSdrProbe.List());
        var monitor = new RtlIqMonitor(device);
        if (mode == 3)
        {
            await Until(() => driver.Value(3) == 1);
            await monitor.DisposeAsync().AsTask().WaitAsync(Timeout, Stop);
            Assert.True(driver.Value(2) > 0);
        }
        else
        {
            var ex = await Assert.ThrowsAsync<IOException>(() => monitor.Completion.WaitAsync(Timeout, Stop));
            Assert.Contains(mode == 4 ? "librtlsdr -4" : "Short RTL-SDR", ex.Message);
            await Assert.ThrowsAsync<IOException>(() => monitor.DisposeAsync().AsTask());
        }
        Assert.Equal(driver.Value(0), driver.Value(1));
        driver.Mode(0);
        await using var reopened = new RtlIqMonitor(device);
        await Until(() => reopened.Latest?.Frames > 0);
        Assert.Equal((8, 1, 0, 0), (driver.Value(4), driver.Value(5), driver.Value(6), driver.Value(7)));
        reopened.SetVga(4);
        await Until(() => driver.Value(4) == 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => reopened.SetVga(9));
    }

    [Fact(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    public async Task NativeReceiverCarriesTheKnownToneThroughBothInstrumentsAndConsecutiveFiles()
    {
        using var driver = new DriverFixture();
        var device = Assert.Single(RtlSdrProbe.List());
        int opens = driver.Value(0);
        await using var receiver = new RtlIqMonitor(device);
        await Until(() => receiver.Latest != null);
        var m = receiver.Latest!;
        Assert.Equal((-64, 64, -64, 64), (m.A.Min, m.A.Max, m.B!.Min, m.B.Max));
        receiver.ReadSpectrum(m);
        await Until(() => receiver.ReadSpectrum(null) != null);
        var fft = receiver.ReadSpectrum(null)!;
        var peak = fft.Levels.Max();
        int bin = Array.IndexOf(fft.Levels, peak);
        Assert.Equal(256_000, fft.StartHz + (fft.EndHz - fft.StartHz) * bin / (fft.Levels.Length - 1));
        Assert.InRange(peak, -6.03f, -6.01f);
        byte[] tone = [192, 128, 128, 192, 64, 128, 128, 64];
        for (int i = 0; i < 2; i++)
        {
            var clip = receiver.StartClip(Path.Combine(output.FullName, $"clip-{i}"));
            await clip.Ready.WaitAsync(Timeout, Stop);
            Assert.Throws<InvalidOperationException>(() => receiver.StartClip("busy"));
            var start = receiver.Latest!.Frames;
            await Until(() => receiver.Latest!.Frames > start + 65536);
            await clip.StopAsync().WaitAsync(Timeout, Stop);
            await clip.Completion.WaitAsync(Timeout, Stop);
            var bytes = File.ReadAllBytes(clip.Path);
            Assert.NotEmpty(bytes);
            Assert.Equal(0, bytes.Length % tone.Length);
            Assert.True(Enumerable.Range(0, bytes.Length).All(n => bytes[n] == tone[n % tone.Length]));
            var report = Report(clip.Path);
            Assert.Null(report.Error);
            Assert.Null(report.DeviceDroppedIqPairs);
            Assert.Equal((bytes.Length / 2L, bytes.Length / 2L, bytes.Length / 2L),
                (report.ReceivedIqPairs, report.AcceptedIqPairs, report.WrittenIqPairs));
            long stopped = receiver.Latest.Frames;
            await Until(() => receiver.Latest.Frames > stopped);
        }
        Assert.Equal(opens + 1, driver.Value(0));
    }

    [Theory(Skip = "Requires the native RTL-SDR ABI fixture.", SkipUnless = nameof(HasFixture))]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnplugAndWindowCloseDuringRecordingReleaseTheHandleAndAccountForTheFile(bool unplug)
    {
        using var driver = new DriverFixture();
        var device = Assert.Single(RtlSdrProbe.List());
        int closedBefore = driver.Value(1);
        var monitor = new RtlIqMonitor(device);
        try
        {
            await Until(() => monitor.Latest != null);
            var clip = monitor.StartClip(Path.Combine(output.FullName, "active"));
            await clip.Ready.WaitAsync(Timeout, Stop);
            long first = monitor.Latest!.Frames;
            await Until(() => monitor.Latest.Frames > first + 32768);
            if (unplug)
            {
                driver.Mode(4);
                var error = await Assert.ThrowsAsync<IOException>(() => clip.Completion.WaitAsync(Timeout, Stop));
                Assert.Contains("librtlsdr -4", error.Message);
            }
            else
            {
                await monitor.DisposeAsync().AsTask().WaitAsync(Timeout, Stop);
                await clip.Completion.WaitAsync(Timeout, Stop);
            }
            string media = unplug ? clip.Path + ".partial" : clip.Path;
            var report = Report(clip.Path);
            Assert.Equal(report.ReceivedIqPairs, report.WrittenIqPairs);
            Assert.Equal(report.AcceptedIqPairs * 2, new FileInfo(media).Length);
            Assert.True(report.WrittenIqPairs > 0);
            Assert.Equal(unplug, report.Error != null);
            Assert.Null(report.DeviceDroppedIqPairs);
            Assert.Equal(closedBefore + 1, driver.Value(1));
        }
        finally
        {
            if (unplug) await Assert.ThrowsAsync<IOException>(() => monitor.DisposeAsync().AsTask().WaitAsync(Timeout, Stop));
            else await monitor.DisposeAsync();
        }
    }

    private static RtlIqReport Report(string path) => JsonSerializer.Deserialize<RtlIqReport>(File.ReadAllText(path + ".json"))!;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Until(Func<bool> predicate)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        timeout.CancelAfter(Timeout);
        while (!predicate()) await Task.Delay(5, timeout.Token);
    }

    private sealed class DriverOverride : IDisposable
    {
        private const string Variable = "CAPTURERACK_RTLSDR_LIBRARY";
        private readonly string? original = Environment.GetEnvironmentVariable(Variable);
        public DriverOverride(string value) => Environment.SetEnvironmentVariable(Variable, value);
        public void Dispose() => Environment.SetEnvironmentVariable(Variable, original);
    }

    private sealed class DriverFixture : IDisposable
    {
        private readonly nint library;
        private readonly DriverOverride env;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Read(int key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Write(int key);
        private readonly Read value;
        private readonly Write mode;
        public DriverFixture()
        {
            var path = Environment.GetEnvironmentVariable("CAPTURERACK_RTL_FIXTURE")!;
            library = NativeLibrary.Load(path);
            env = new(path);
            value = Marshal.GetDelegateForFunctionPointer<Read>(NativeLibrary.GetExport(library, "fixture_value"));
            mode = Marshal.GetDelegateForFunctionPointer<Write>(NativeLibrary.GetExport(library, "fixture_mode"));
            Mode(0);
        }
        public int Value(int key) => value(key);
        public void Mode(int key) => mode(key);
        public void Dispose() { env.Dispose(); NativeLibrary.Free(library); }
    }
}
