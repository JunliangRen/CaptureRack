using System.Runtime.InteropServices;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;
using CaptureRack.FireWire;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.Monitoring.UT;

[Trait("Category", "PlatformIntegration")]
public sealed class LinuxFireWireTests
{
    // Redirect only this managed receiver. FFmpeg child processes use the system libraries.
    private static readonly Lazy<nint> FixtureLibrary = new(() =>
    {
        var library = NativeLibrary.Load("libcapturerack_firewire_fixture.so");
        NativeLibrary.SetDllImportResolver(typeof(LinuxFireWireSession).Assembly, (name, _, _) =>
            name is "libraw1394.so.11" or "librom1394.so.0" or "libavc1394.so.0" or "libiec61883.so.0" ? library : 0);
        return library;
    });

    [Theory]
    [InlineData(0, null, 1, 1)]
    [InlineData(1, "2 dropped", 1, 1)]
    [InlineData(2, "bus was reset", 0, 1)]
    [InlineData(3, "interrupted", 1, 1)]
    [InlineData(4, "connect", 0, 0)]
    [InlineData(5, "initialize", 1, 0)]
    [InlineData(6, "start", 1, 1)]
    [InlineData(7, "disconnect", 1, 1)]
    [InlineData(8, "2 dropped", 1, 1)]
    public async Task ReceiveAndUnwindUsingNativeAbi(int scenario, string? expectedError, int disconnects, int shutdowns)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CAPTURERACK_TEST_FIREWIRE_ABI") == "1",
            "Requires the isolated libraw1394 ABI fixture.");
        _ = FixtureLibrary.Value;
        fixture_reset(scenario);
        var deck = Assert.Single(LinuxFireWireSession.ListAttachedDevices());
        Assert.Equal("ieee1394:0123456789abcdef", deck.Id);
        Assert.True(deck.DetectFormatFromStream);
        Assert.Equal(0, fixture_handles());
        var session = new LinuxFireWireSession();
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            stop.CancelAfter(TimeSpan.FromSeconds(5));
            FireWireClipWriter? writer = null;
            int packets = 0;
            var path = Path.Combine(folder.FullName, "tape.ts");
            void Run() => session.Run(deck.Id, _ =>
            {
                if (++packets == 1) writer = session.StartRecording(path);
                if (scenario is 0 or 7 && packets == 4)
                {
                    session.StopRecording(writer!);
                    stop.Cancel();
                }
                return true;
            }, stop.Token);
            if (expectedError is null) Run();
            else if (scenario == 7) Assert.Contains(expectedError, Assert.Throws<FireWireException>(Run).Message);
            else Assert.Contains(expectedError, Assert.Throws<IOException>(Run).Message);
            Assert.False(session.CanRecord);
            Assert.Equal(0, fixture_handles());
            Assert.Equal(disconnects, fixture_disconnects());
            Assert.Equal(shutdowns, fixture_shutdowns());
            if (scenario is >= 4 and <= 6)
            {
                Assert.True(session.NegotiatedDv.IsCanceled);
                Assert.Null(writer);
                Assert.Equal(0, packets);
                return;
            }
            Assert.False(await session.NegotiatedDv.WaitAsync(TestContext.Current.CancellationToken));
            Assert.Equal(4, packets);
            var clip = await writer!.Completion.WaitAsync(TestContext.Current.CancellationToken);
            if (expectedError is null || scenario == 7)
            {
                Assert.Null(clip.Error);
                Assert.Equal(path, clip.Path);
            }
            else
            {
                Assert.Contains(expectedError, clip.Error);
                Assert.False(File.Exists(path));
            }
            var saved = await File.ReadAllBytesAsync(clip.Path, TestContext.Current.CancellationToken);
            byte[] expected = new byte[192 * 3];
            for (int i = 0; i < 3; i++)
            {
                byte[] header = [0xf1, 0x23, 0x45, (byte)(i + 1), 0x47, 0x1f, 0xff, (byte)(0x11 + i)];
                header.CopyTo(expected, i * 192);
            }
            Assert.Equal(expected, saved);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("simulate:dv-ntsc")]
    [InlineData("simulate:dv-pal")]
    public async Task JoinsRunningDvStreamAndWritesTwoAlignedFrames(string profile)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CAPTURERACK_TEST_FIREWIRE_ABI") == "1",
            "Requires the isolated libraw1394 ABI fixture.");
        var token = TestContext.Current.CancellationToken;
        var source = FireWireSimulation.All.Single(item => item.Id == profile);
        var ffmpeg = QcReports.FindTools().FfmpegPath;
        Assert.NotNull(ffmpeg);
        var movie = await source.MakeFixtureAsync(ffmpeg, token);
        var frame = movie[..source.UnitBytes];
        _ = FixtureLibrary.Value;
        fixture_reset(9);
        fixture_dv(frame, frame.Length);
        var session = new LinuxFireWireSession();
        var writers = new List<FireWireClipWriter>();
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            FireWireClipWriter? current = null;
            int targetFrame = 0;
            session.Run(Assert.Single(LinuxFireWireSession.ListAttachedDevices()).Id, _ =>
            {
                // Each join begins one DIF packet into a frame. Skip the remainder.
                long position = (session.ReceivedBytes + 480) % frame.Length;
                if (current is not null && position == 0 && session.ReceivedUnits == targetFrame)
                {
                    session.StopRecording(current);
                    current = null;
                    if (writers.Count == 2) stop.Cancel();
                }
                else if (current is null && position == 480 && session.CanRecord)
                {
                    targetFrame = checked((int)session.ReceivedUnits + 2);
                    current = session.StartRecording(Path.Combine(directory.FullName, $"{writers.Count}.dv"));
                    writers.Add(current);
                }
                return true;
            }, stop.Token);
            Assert.True(await session.NegotiatedDv.WaitAsync(token));
            Assert.Equal(2, writers.Count);
            foreach (var writer in writers)
            {
                var clip = await writer.Completion.WaitAsync(token);
                Assert.Null(clip.Error);
                Assert.Equal(1, clip.DvAnalysis?.Frames);
                Assert.Equal(frame, await File.ReadAllBytesAsync(clip.Path, token));
            }
            Assert.Equal(0, fixture_handles());
        }
        finally { directory.Delete(true); }
    }

    [DllImport("capturerack_firewire_fixture")] private static extern void fixture_dv(byte[] bytes, int size);
    [DllImport("capturerack_firewire_fixture")] private static extern void fixture_reset(int scenario);
    [DllImport("capturerack_firewire_fixture")] private static extern int fixture_handles();
    [DllImport("capturerack_firewire_fixture")] private static extern int fixture_shutdowns();
    [DllImport("capturerack_firewire_fixture")] private static extern int fixture_disconnects();
}
