using System.Buffers.Binary;
using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfWaveformTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedTraceBeginsAtThePlayheadAndRetainsEachChannelsPolarity(bool iq)
    {
        var stop = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("CaptureRack-Waveform-");
        try
        {
            const int samples = 5000;
            var bytes = new byte[2 * samples];
            for (int i = 0; i < samples; i++)
            {
                if (iq)
                {
                    bytes[2 * i] = (byte)(i % 256);
                    bytes[2 * i + 1] = (byte)(255 - i % 256);
                }
                else
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), (short)((i % 1024 - 512) * 64));
            }
            var path = Path.Combine(directory.FullName, iq ? "ramp.cu8" : "ramp.s16");
            await File.WriteAllBytesAsync(path, bytes, stop);
            var file = RfPlaybackFile.Open(path, null, stop);
            await using var monitor = new RfFileMonitorSession(file, null);
            monitor.RenderSpectrum = false;
            foreach (int start in new[] { 0, 411, samples - 19 })
            {
                await monitor.SeekAsync(start).WaitAsync(stop);
                var state = monitor.Snapshot;
                Assert.Equal(start, state.Position);
                Assert.False(state.IsPlaying);
                var measurement = Assert.IsType<RfMeasurement>(state.Measurement);
                int count = Math.Min(256, samples - start);
                var a = RfWaveform.Project(measurement.A, measurement.FullScale).ToArray();
                Assert.Equal(count, a.Length);
                var b = measurement.B is { } q ? RfWaveform.Project(q, measurement.FullScale).ToArray() : [];
                Assert.Equal(iq ? count : 0, b.Length);
                for (int x = 0; x < count; x++)
                {
                    int i = start + x;
                    double norm = iq ? (i % 256 - 128) / 128d : (i % 1024 - 512) / 512d;
                    Assert.Equal((x, 50 - 49 * norm), a[x]);
                    if (iq) Assert.Equal((x, 50 - 49 * ((127 - i % 256) / 128d)), b[x]);
                }
            }
            await monitor.SeekAsync(samples).WaitAsync(stop);
            Assert.Null(monitor.Snapshot.Measurement);
        }
        finally { directory.Delete(recursive: true); }
    }
}
