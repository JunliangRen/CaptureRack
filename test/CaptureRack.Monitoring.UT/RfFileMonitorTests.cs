using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Core;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfFileMonitorTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CaptureRack-Rf-");
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    public static bool HasMediaTools => FfmpegTools.FindTool("ffmpeg") is not null && FfmpegTools.FindTool("ffprobe") is not null;

    [Theory]
    [InlineData(".RAW", false)]
    [InlineData(".S16", false)]
    [InlineData(".CU8", true)]
    public async Task ProbeRetriesFailedFilesAndOpensRawWithoutMediaTools(string extension, bool iq)
    {
        var probe = new RfFileProbe(name => throw new InvalidOperationException(name));
        string path = Path.Combine(directory.FullName, "signal_1.024msps" + extension);
        try
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => probe.OpenAsync(path));
            File.WriteAllBytes(path, [0]);
            await Assert.ThrowsAsync<InvalidDataException>(() => probe.OpenAsync(path));
            File.WriteAllBytes(path, [0, 1, 2, 3]);
            var (file, decoder) = await probe.OpenAsync(path);
            Assert.Equal((path, 2L, 1_024_000, iq), (file.Path, file.Samples, file.Rate, file.IsIq));
            Assert.Null(decoder);
        }
        finally { await probe.CloseAsync(); }
    }

    [Theory(Skip = "Requires FFmpeg and FFprobe.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(".FLAC")]
    [InlineData(".LDF")]
    public async Task ProbeReadsCompressedMetadataAndResolvesDecoderAfterValidation(string extension)
    {
        string path = Path.Combine(directory.FullName, "capture" + extension);
        var tools = new List<string>();
        var probe = new RfFileProbe(name => { tools.Add(name); return FfmpegTools.FindTool(name); });
        try
        {
            File.WriteAllBytes(path, [0, 1]);
            var error = await Record.ExceptionAsync(() => probe.OpenAsync(path));
            Assert.NotNull(error);
            Assert.True(error is IOException or InvalidDataException, error.ToString());
            Assert.Equal(["ffprobe"], tools);
            tools.Clear();
            var encode = new ProcessStartInfo(FfmpegTools.FindTool("ffmpeg")!) { UseShellExecute = false };
            foreach (var arg in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "anullsrc=r=40000:cl=mono",
                "-t", "0.1", "-metadata", "RF_SAMPLE_RATE_HZ=20000000", "-f", "flac", path })
                encode.ArgumentList.Add(arg);
            using var process = Process.Start(encode)!;
            await process.WaitForExitAsync(Stop);
            Assert.Equal(0, process.ExitCode);
            var (file, decoder) = await probe.OpenAsync(path);
            Assert.Equal(["ffprobe", "ffmpeg"], tools);
            Assert.Equal((4000L, 20_000_000, 40_000), (file.Samples, file.Rate, file.ContainerRate));
            Assert.Equal(FfmpegTools.FindTool("ffmpeg"), decoder);
        }
        finally { await probe.CloseAsync(); }
    }

    [Fact]
    public async Task CloseCancelsTheProbeAndDrainsTheWorkerWithoutTheWorkspaceDispatcher()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new RfFileProbe(_ =>
        {
            started.SetResult();
            release.Task.Wait(Stop);
            return null;
        });
        var opening = probe.OpenAsync("held.ldf");
        try
        {
            await started.Task.WaitAsync(Stop);
            Assert.Throws<InvalidOperationException>(() => { _ = probe.OpenAsync("overlap.raw"); });
            var closing = probe.CloseAsync();
            Assert.Same(closing, probe.CloseAsync());
            Assert.False(closing.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => { _ = probe.OpenAsync("late.raw"); });
        }
        finally { release.SetResult(); }
        await probe.CloseAsync().WaitAsync(Stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
    }

    [Theory]
    [InlineData(1, 13, 12)]
    [InlineData(1_024_000, 1_024_007, 1_024_006)]
    [InlineData(20_000_000, 131072, 1)]
    [InlineData(125_123_456, 45_044_444_167, 45_044_444_165)]
    public void TimelineRoundTripsSamplePositionsAndTheExactFileEnd(int rate, long samples, long position)
    {
        var file = new RfPlaybackFile("capture.s16", samples, rate, false);
        Assert.Equal(position / (double)rate, file.SecondsAt(position));
        Assert.Equal(position, file.SampleAt(file.SecondsAt(position)));
        Assert.Equal(samples / (double)rate, file.DurationSeconds);
        Assert.Equal(samples, file.SampleAt(file.DurationSeconds));
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(.25, 0)]
    [InlineData(.75, 2)]
    [InlineData(1.25, 2)]
    [InlineData(10, 9)]
    [InlineData(double.PositiveInfinity, 9)]
    public void TimelineClampsAndUsesNativeNearestEvenRounding(double seconds, long sample)
    {
        var file = new RfPlaybackFile("capture.s16", 9, 2, false);
        Assert.Equal(sample, file.SampleAt(seconds));
    }

    [Fact]
    public void TimelineReachesTheLastSampleEvenWhenTheDoubleEndpointRoundsUp()
    {
        var file = new RfPlaybackFile("capture.s16", long.MaxValue, 1, false);
        Assert.Equal(long.MaxValue, file.SampleAt(file.DurationSeconds));
        Assert.True(file.SampleAt(Math.BitDecrement(file.DurationSeconds)) < file.Samples);
    }

    [Theory]
    [InlineData("0.000001", 1)]
    [InlineData("0.000999", 999)]
    [InlineData("1.024", 1_024_000)]
    [InlineData("125.123456", 125_123_456)]
    [InlineData("2147.483647", int.MaxValue)]
    public void FileRatesRoundTripThroughTheEditorAtOneHertzPrecision(string msps, int hz)
    {
        var file = WriteSamples([0, 1], $"capture_{msps}msps.s16");
        Assert.Equal(hz, file.Rate);
        Assert.InRange(file.RateMsps, RfPlaybackFile.MinimumRateMsps, RfPlaybackFile.MaximumRateMsps);
        Assert.Same(file, file.WithRateMsps(file.RateMsps));
        var compressed = new RfPlaybackFile("capture.ldf", 8192, 40_000_000, true, 40_000, 1_500_000);
        Assert.Equal(compressed with { Rate = hz }, compressed.WithRateMsps(file.RateMsps));
    }

    [Theory]
    [InlineData(0.0000009)]
    [InlineData(2147.483648)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.MaxValue)]
    public void InvalidEditorInputRetainsTheEffectiveSampleRate(double value)
    {
        var file = new RfPlaybackFile("capture.raw", 10, 125_000_000, false);
        Assert.Same(file, file.WithRateMsps(value));
    }

    [Fact]
    public void FractionalHertzEditsReflectTheRoundedPlaybackRate()
    {
        var file = new RfPlaybackFile("capture.raw", 10, 125_000_000, false);
        Assert.Same(file, file.WithRateMsps(125.0000001));
        var edited = file.WithRateMsps(125.0000009);
        Assert.Equal(125_000_001, edited.Rate);
        Assert.Equal(125.000001, edited.RateMsps);
    }

    [Theory]
    [InlineData(137)]
    [InlineData(8193)]
    public async Task PausedSampleRateEditPreservesTheSampleWindowAndRecalibratesTheSpectrum(int cursor)
    {
        var tone = Enumerable.Range(0, 16384).Select(i =>
            (short)Math.Round(16_384 * Math.Sin(Math.Tau * i / (i < 8192 ? 8 : 16)))).ToArray();
        var file = WriteSamples(tone, "rate_0.128msps.s16");
        var edited = file.WithRateMsps(.0640004);
        await using var original = new RfFileMonitorSession(file, null);
        await using var replacement = new RfFileMonitorSession(edited, null);
        foreach (var reader in new[] { original, replacement })
        {
            await reader.SeekAsync(cursor).WaitAsync(Stop);
            await reader.WaitForSpectrumAsync().WaitAsync(Stop);
            Assert.Equal(cursor, reader.Snapshot.Position);
            Assert.False(reader.Snapshot.IsPlaying);
            Assert.Null(reader.Snapshot.Error);
        }
        Assert.Equal(original.Snapshot.Measurement!.A.Trace, replacement.Snapshot.Measurement!.A.Trace);
        var before = Assert.IsType<RfFftFrame>(original.Spectrum);
        var after = Assert.IsType<RfFftFrame>(replacement.Spectrum);
        Assert.Equal(before.Levels, after.Levels);
        Assert.Equal(before.EndHz / 2, after.EndHz);
        Assert.Equal(file.SecondsAt(cursor) * 2, edited.SecondsAt(cursor));
    }

    [Theory]
    [InlineData(0d, "00:00:00.0")]
    [InlineData(3604.75, "01:00:04.7")]
    [InlineData(2_147_483_648.5d, "596523:14:08.5")]
    [InlineData(1_000_000_000_000d, "277777777:46:40.0")]
    public void PlaybackClockAcceptsLongFilesAtLowSampleRates(double seconds, string expected) =>
        Assert.Equal(expected, RfPlaybackFile.FormatPlaybackTime(seconds));

    [Theory]
    [InlineData(0d, null, "--:--:--.- / --:--:--.-")]
    [InlineData(0d, 0d, "00:00:00.0 / 00:00:00.0")]
    [InlineData(0.099, 0.19, "00:00:00.0 / 00:00:00.1")]
    [InlineData(3599.99, 3600.25, "00:59:59.9 / 01:00:00.2")]
    [InlineData(2147483648.5, 2147483648.5, "596523:14:08.5 / 596523:14:08.5")]
    public void TimelineUsesNativeClockForBothEndpoints(double position, double? duration, string expected) =>
        Assert.Equal(expected, RfPlaybackFile.FormatPlaybackRange(position, duration));

    [Theory]
    [InlineData(false, "RfPlaybackSamples")]
    [InlineData(true, "RfPlaybackIqPairs")]
    public void SampleTipKeepsTheExactCursorWhenTheClockAndRateChange(bool iq, string key)
    {
        const long total = 9_007_199_254_740_993;
        var file = new RfPlaybackFile("input.raw", total, 20_000_000, iq);
        var numbers = new System.Globalization.NumberFormatInfo { NumberGroupSeparator = "_" };
        string Format(string label)
        {
            Assert.Equal(key, label);
            return "{0:N0} / {1:N0}";
        }

        Assert.Equal("1 / 9_007_199_254_740_993", file.FormatSampleRange(1, Format, numbers));
        Assert.Equal("2 / 9_007_199_254_740_993", file.FormatSampleRange(2, Format, numbers));
        Assert.Equal("9_007_199_254_740_993 / 9_007_199_254_740_993",
            file.WithRateMsps(40).FormatSampleRange(total, Format, numbers));
    }

    [Theory]
    [InlineData("tape_5msps_DdD_20.000MSPS.s16", 20_000_000, false)]
    [InlineData("capture.raw", 40_000_000, false)]
    [InlineData("capture.cu8", 1_024_000, true)]
    public void ReadsExistingRecorderFormatsAndSeeksBySamplePairs(string name, int rate, bool iq)
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, [128, 127, 0, 128, 192, 127]);
        var file = RfPlaybackFile.Open(path, null, Stop);
        Assert.Equal((3L, rate, iq), (file.Samples, file.Rate, file.IsIq));
        RfMeasurement? last = null;
        file.Play(1, null, m => last = m, (bytes, count, first) =>
        {
            Assert.Equal(1L, first);
            Assert.Equal(new byte[] { 0, 128, 192, 127 }, bytes[..count]);
        }, Stop);
        Assert.NotNull(last);
        Assert.Equal(3, last.Frames);
        Assert.Equal(iq ? new[] { -128, 64 } : [-512, 511], last.A.Trace);
        if (iq)
        {
            Assert.Equal(new[] { 0, -1 }, Assert.IsType<RfLevels>(last.B).Trace);
            Assert.Equal((0L, 1L), (last.A.PositiveClips, last.A.NegativeClips));
        }
        else
        {
            Assert.Null(last.B);
            Assert.Equal((1L, 1L), (last.A.PositiveClips, last.A.NegativeClips));
        }
    }

    [Theory]
    [InlineData(0, 127, -32, 1, 0)]
    [InlineData(1, 16, -128, 0, 1)]
    public void PausedIqMeterSeparatesWindowPeaksFromRailHits(int channel, int max, int min,
        int positiveHits, int negativeHits)
    {
        // One excursion to each extreme in the first of four 1024-pair windows.
        // The other channel has different extrema and clips on the opposite rail.
        var bytes = Enumerable.Repeat((byte)128, 4096 * 2).ToArray();
        bytes[0] = 255;
        bytes[1] = 144;
        bytes[2] = 96;
        bytes[3] = 0;
        string path = Path.Combine(directory.FullName, "rails.cu8");
        File.WriteAllBytes(path, bytes);
        var file = RfPlaybackFile.Open(path, null, Stop);
        var reading = Assert.IsType<RfMeasurement>(file.ReadWindow(0, null, Stop));
        var levels = channel == 0 ? reading.A : Assert.IsType<RfLevels>(reading.B);

        Assert.Equal(128, reading.FullScale);
        Assert.Equal((min, max), (levels.Min, levels.Max));
        Assert.Equal(((long)positiveHits, (long)negativeHits), (levels.PositiveClips, levels.NegativeClips));
        Assert.Equal(max / 4d, levels.PositiveShortPeak);
        Assert.Equal(-min / 4d, levels.NegativeShortPeak);
    }

    [Theory]
    [InlineData("bad.raw", 1)]
    [InlineData("empty.s16", 0)]
    [InlineData("partial.cu8", 3)]
    [InlineData("other.wav", 4)]
    public void RejectsIncompleteAndUnsupportedFiles(string name, int bytes)
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, new byte[bytes]);
        Assert.Throws<InvalidDataException>(() => RfPlaybackFile.Open(path, null, Stop));
    }

    [Fact]
    public void ReadingANativePausedWindowKeepsExactOffsetsPartialTailAndCancellation()
    {
        var file = WriteSamples([short.MinValue, 0, 64, 32704], "20msps.s16");
        var window = Assert.IsType<RfMeasurement>(file.ReadWindow(1, null, Stop));
        Assert.Equal(4, window.Frames);
        Assert.Equal(new[] { 0, 1, 511 }, window.A.Trace);
        Assert.Equal((1L, 0L), (window.A.PositiveClips, window.A.NegativeClips));
        Assert.Null(file.ReadWindow(file.Samples, null, Stop));
        Assert.Throws<ArgumentOutOfRangeException>(() => file.ReadWindow(-1, null, Stop));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => file.ReadWindow(0, null, canceled.Token));
        Assert.Throws<OperationCanceledException>(() => RfPlaybackFile.Open("unopened.ldf", null, canceled.Token));
    }

    [Theory(Skip = "FFmpeg and FFprobe are required for compressed RF fixtures.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(".flac", "flac", false)]
    [InlineData(".ldf", "ogg", false)]
    [InlineData(".flac", "flac", true)]
    public async Task CompressedPlaybackAndPausedInspectionRecoverExactNativeSamples(string ext, string muxer, bool iq)
    {
        // Non-periodic sample data makes even a one-sample seek error visible. The RF
        // sample rate deliberately differs from both the filename and STREAMINFO rate.
        const int samples = 18_043, seek = 5719;
        var raw = new byte[samples * 2];
        new Random(144).NextBytes(raw);
        string source = Path.Combine(directory.FullName, "source.bin");
        string path = Path.Combine(directory.FullName, "capture_40msps" + ext);
        File.WriteAllBytes(source, raw);
        string ffmpeg = FfmpegTools.FindTool("ffmpeg")!;
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-f", iq ? "u8" : "s16le", "-ar", "20000", "-ac",
            iq ? "2" : "1", "-i", source, "-c:a", "flac", "-metadata", "RF_SAMPLE_RATE_HZ=20000000",
            "-metadata", "SOURCE_CENTER_FREQUENCY=1500000", "-f", muxer, path })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync(Stop);
        await process.WaitForExitAsync(Stop);
        Assert.True(process.ExitCode == 0, await stderr);

        var file = RfPlaybackFile.Open(path, FfmpegTools.FindTool("ffprobe"), Stop);
        Assert.Equal((samples, 20_000_000, 20_000, iq, 1_500_000u),
            (file.Samples, file.Rate, file.ContainerRate, file.IsIq, file.CenterFrequency));
        using var decoded = new MemoryStream();
        file.Play(seek, ffmpeg, _ => { }, (block, count, first) =>
        {
            Assert.Equal(seek + decoded.Length / 2, first);
            decoded.Write(block, 0, count);
        }, Stop);
        Assert.Equal(raw[(seek * 2)..], decoded.ToArray());
        decoded.SetLength(0);
        const int end = seek + 313;
        file.ReadBlocks(seek, end, ffmpeg, (block, count, first) =>
        {
            Assert.Equal(seek + decoded.Length / 2, first);
            decoded.Write(block, 0, count);
        }, Stop);
        Assert.Equal(raw[(seek * 2)..(end * 2)], decoded.ToArray());
        await using var session = new RfFileMonitorSession(file, ffmpeg);
        await session.SeekAsync(seek).WaitAsync(Stop);
        Assert.Null(session.Snapshot.Error);
        var expected = iq ? raw[seek * 2] - 128 : BitConverter.ToInt16(raw, seek * 2) >> 6;
        Assert.Equal(expected, Assert.IsType<RfMeasurement>(session.Snapshot.Measurement).A.Trace[0]);
        Assert.Equal(seek, session.Snapshot.Position);
        Assert.False(session.Snapshot.IsPlaying);
    }

    [Theory]
    [InlineData(false, 20_000_000, 5)]
    [InlineData(false, 40_000_000, 42)]
    [InlineData(true, 1_024_000, 17)]
    [InlineData(true, 2_400_000, 34)]
    public async Task PausedInstrumentsUseTheSameFilePositionAndSignalCalibration(bool iq, int rate, int offset)
    {
        int[] cosine = [1, 0, -1, 0];
        int[] sine = [0, 1, 0, -1];
        string path = Path.Combine(directory.FullName, iq ? "tone.cu8" : "tone.s16");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            for (int i = 0; i < 8192; i++)
            {
                if (iq)
                {
                    writer.Write((byte)(128 + 64 * cosine[i % 4]));
                    writer.Write((byte)(128 + 64 * sine[i % 4]));
                }
                else
                    writer.Write((short)(16384 * cosine[i % 4]));
            }
        }
        var file = RfPlaybackFile.Open(path, null, Stop) with { Rate = rate };
        await using var session = new RfFileMonitorSession(file, null);
        await session.SeekAsync(offset).WaitAsync(Stop);
        var state = session.Snapshot;
        Assert.Equal(offset, state.Position);
        Assert.False(state.IsPlaying);
        var reading = Assert.IsType<RfMeasurement>(session.TakeMeterReading());
        void AssertTrace(RfLevels levels, int[] phase)
        {
            var expected = Enumerable.Range(0, 256).Select(i => (i, 50 - 24.5 * phase[(offset + i) % 4]));
            Assert.Equal(expected, RfWaveform.Project(levels, reading.FullScale));
            Assert.Equal((-reading.FullScale / 2, reading.FullScale / 2, 0L), (levels.Min, levels.Max, levels.Clips));
        }
        AssertTrace(reading.A, cosine);
        if (iq)
            AssertTrace(Assert.IsType<RfLevels>(reading.B), sine);
        else
            Assert.Null(reading.B);

        await UntilAsync(() => session.Spectrum is not null);
        var fft = session.Spectrum!;
        double peak = fft.Levels.Max();
        int bin = Array.IndexOf(fft.Levels, (float)peak);
        Assert.Equal(rate / 4d, fft.StartHz + bin * (fft.EndHz - fft.StartHz) / (fft.Levels.Length - 1));
        Assert.InRange(peak, -6.03, -6.01);
        Assert.Equal(offset, session.Snapshot.Position);
    }

    [Fact]
    public async Task PausedSeekClearsOldPeaksAndSpectrumAndShowsTheNewWindow()
    {
        var samples = new short[12_288];
        for (int i = 0; i < 4096; ++i)
        {
            samples[i] = (short)Math.Round(16384 * Math.Sin(Math.Tau * i / 8));
            samples[i + 4096] = short.MinValue;
        }
        var file = WriteSamples(samples, "40msps.s16");
        await using var session = new RfFileMonitorSession(file, null);
        await session.SeekAsync(-1).WaitAsync(Stop);
        await UntilAsync(() => session.Spectrum is not null);
        var tone = session.Spectrum!;
        int peak = Array.IndexOf(tone.Levels, tone.Levels.Max());
        Assert.Equal(5_000_000d, peak * tone.EndHz / (tone.Levels.Length - 1));
        Assert.InRange(tone.Levels[peak], -6.10f, -5.95f);
        Assert.Equal(0, session.Snapshot.Position);

        session.RenderSpectrum = false;
        Assert.Null(session.Spectrum);
        await session.SeekAsync(4096).WaitAsync(Stop);
        Assert.Equal(4096L, Assert.IsType<RfMeasurement>(session.TakeMeterReading()).A.NegativeClips);
        Assert.Null(session.TakeMeterReading());
        Assert.Null(session.Spectrum);
        session.RenderSpectrum = true;
        await UntilAsync(() => session.Spectrum is not null);
        Assert.Equal(0f, session.Spectrum!.Levels[0], precision: 3);

        await session.SeekAsync(8192).WaitAsync(Stop);
        var silent = Assert.IsType<RfMeasurement>(session.TakeMeterReading());
        Assert.Equal((0, 0, 0L), (silent.A.Min, silent.A.Max, silent.A.Clips));
        await UntilAsync(() => session.Spectrum is not null);
        Assert.All(session.Spectrum!.Levels, level => Assert.Equal(-120, level));
        await session.SeekAsync(long.MaxValue).WaitAsync(Stop);
        Assert.Null(session.Snapshot.Measurement);
        Assert.Null(session.Spectrum);
        Assert.Equal(file.Samples, session.Snapshot.Position);
    }

    [Fact]
    public async Task PauseResumeAndReplayKeepExactCountsAndDoNotCountInspectedSamples()
    {
        var file = WriteSamples(Enumerable.Repeat(short.MinValue, 48_000).ToArray(), "0.048msps.raw");
        await using var session = new RfFileMonitorSession(file, null);
        await session.SeekAsync(0).WaitAsync(Stop);
        session.Play();
        await UntilAsync(() => session.Snapshot.Position > 0);
        await session.PauseAsync().WaitAsync(Stop);
        var paused = session.Snapshot;
        Assert.False(paused.IsPlaying);
        Assert.InRange(paused.Position, 1, file.Samples - 1);
        Assert.Equal(paused.Position, paused.Measurement!.A.NegativeClips);
        await Task.Delay(30, Stop);
        Assert.Equal(paused, session.Snapshot);
        session.Play();
        await UntilAsync(() => !session.Snapshot.IsPlaying);
        Assert.Equal((file.Samples, file.Samples), (session.Snapshot.Position, session.Snapshot.Measurement!.A.NegativeClips));
        long previousEpoch = session.Snapshot.Epoch;
        session.Play();
        Assert.True(session.Snapshot.Epoch > previousEpoch);
        await UntilAsync(() => session.Snapshot.Position > 0);
        await session.PauseAsync().WaitAsync(Stop);
        Assert.Equal(session.Snapshot.Position, session.Snapshot.Measurement!.A.NegativeClips);
    }

    [Fact]
    public async Task OptionalDecoderReceivesThePlayedBytesAtTheSharedPlayhead()
    {
        short[] samples = [.. Enumerable.Range(0, 10_240).Select(i => (short)(i * 31))];
        var file = WriteSamples(samples, "0.128msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null);
        await monitor.SeekAsync(113).WaitAsync(Stop);
        foreach (var (start, seek) in new (int, long?)[] { (113, null), (8_451, 8_451) })
        {
            byte[] decoded = new byte[(samples.Length - start) * 2];
            int written = 0;
            await monitor.PlayAsync(seek, (bytes, count, first) =>
            {
                Assert.Equal(start + written / 2, first);
                bytes.AsSpan(0, count).CopyTo(decoded.AsSpan(written));
                written += count;
            }, Stop).WaitAsync(Stop);
            Assert.Null(monitor.Snapshot.Error);
            Assert.Equal(decoded.Length, written);
            Assert.Equal(MemoryMarshal.AsBytes(samples.AsSpan(start)).ToArray(), decoded);
            Assert.Equal((file.Samples, file.Samples), (monitor.Snapshot.Position, monitor.Snapshot.Measurement!.Frames));
        }
        await monitor.WaitForSpectrumAsync().WaitAsync(Stop);
        Assert.NotNull(monitor.Spectrum);
        await monitor.PlayAsync(file.Samples, null, Stop).WaitAsync(Stop);
        Assert.Equal(file.Samples, monitor.Snapshot.Position);
        Assert.Null(monitor.Snapshot.Measurement);
        Assert.Null(monitor.Spectrum);
    }

    [Fact]
    public async Task PlayAfterExplicitEndSeekStartsAtSampleZeroWithFreshClipCounts()
    {
        var file = WriteSamples([short.MinValue, 0, 64, short.MaxValue], "1msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null);
        await monitor.PlayAsync(2, null, Stop);
        var tail = Assert.IsType<RfMeasurement>(monitor.TakeMeterReading());
        Assert.Equal((1L, 0L), (tail.A.PositiveClips, tail.A.NegativeClips));
        await monitor.PlayAsync(file.Samples, null, Stop);
        var end = monitor.Snapshot;
        Assert.Equal(file.Samples, end.Position);
        Assert.Null(end.Measurement);
        Assert.Null(monitor.TakeMeterReading());

        var blocks = new List<(long First, int Samples)>();
        await monitor.PlayAsync(null, (_, count, first) => blocks.Add((first, count / 2)), Stop);
        Assert.Equal((0L, 4), Assert.Single(blocks));
        Assert.Equal(end.Epoch + 1, monitor.Snapshot.Epoch);
        var replay = Assert.IsType<RfMeasurement>(monitor.TakeMeterReading());
        Assert.Equal((1L, 1L), (replay.A.PositiveClips, replay.A.NegativeClips));
    }

    [Fact]
    public async Task ThrottledFileSpectrumUsesTheLastReportedWindowOnPauseAndAtEof()
    {
        const int section = 12_800;
        var samples = new short[section * 3];
        for (int i = 0; i < samples.Length; i++)
        {
            int period = i < section ? 8 : i < section * 2 ? 16 : 4;
            samples[i] = (short)Math.Round(16_384 * Math.Sin(Math.Tau * i / period));
        }
        var file = WriteSamples(samples, "tone_0.128msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null) { MinimumSpectrumInterval = TimeSpan.FromMinutes(1) };
        async Task<long> VerifyPeakAsync(int expectedHz)
        {
            await monitor.WaitForSpectrumAsync().WaitAsync(Stop);
            var frame = Assert.IsType<RfFftFrame>(monitor.Spectrum);
            int peak = Array.IndexOf(frame.Levels, frame.Levels.Max());
            Assert.Equal(expectedHz, peak * frame.EndHz / (frame.Levels.Length - 1));
            return frame.Sequence;
        }

        await monitor.SeekAsync(0).WaitAsync(Stop);
        long first = await VerifyPeakAsync(16_000);
        long sequenceBeforePause = 0;
        await monitor.PlayAsync(null, (_, _, position) =>
        {
            // The meter reports on wall time. A delayed reader can otherwise deliver the
            // entire second tone while catching up, before its next report is due.
            int block = RfPlaybackFile.ReadBlockFrames(file.Rate);
            if (position == section - block || position == section * 2 - block)
                Thread.Sleep(TimeSpan.FromSeconds(2d / RfMeterClock.ReportsPerSecond));
            if (position != section * 2) return;
            sequenceBeforePause = monitor.Spectrum!.Sequence;
            _ = monitor.PauseAsync();
        }, Stop).WaitAsync(Stop);
        Assert.InRange(monitor.Snapshot.Position, section, section * 2);
        Assert.Equal(first, sequenceBeforePause);
        Assert.Equal(first + 1, await VerifyPeakAsync(8_000));
        await monitor.PlayAsync(null, null, Stop).WaitAsync(Stop);
        Assert.Equal(first + 2, await VerifyPeakAsync(32_000));
        Assert.Equal(file.Samples, monitor.Snapshot.Position);

        monitor.RenderSpectrum = false;
        await monitor.SeekAsync(123).WaitAsync(Stop);
        Assert.Null(monitor.Spectrum);
        monitor.RenderSpectrum = true;
        await VerifyPeakAsync(16_000);
        Assert.Equal(123, monitor.Snapshot.Position);
    }

    [Fact]
    public void ResumedSegmentUsesLastReportedPositionAndOneFixedOffsetPerIqChannel()
    {
        static RfLevels Rails(long hi, long lo) => new(-128, 127, 1, hi + lo, [0, 1, 2, 3], hi, lo);
        const int rate = 1_024_000;
        var first = new RfFilePlaybackSegment(0, rate);
        first.Report(new(4096, 128, Rails(2, 3), Rails(4, 5)));
        var continuation = new RfFilePlaybackSegment(first.Position, rate, first);
        continuation.Report(new(4304, 128, Rails(1, 0), Rails(2, 1)));
        var latest = continuation.Report(new(5173, 128, Rails(2, 1), Rails(3, 2)));
        Assert.Equal((4L, 4L, 8L), (latest.A.PositiveClips, latest.A.NegativeClips, latest.A.Clips));
        Assert.Equal((7L, 7L, 14L), (latest.B!.PositiveClips, latest.B.NegativeClips, latest.B.Clips));
        var immediatePause = new RfFilePlaybackSegment(continuation.Position, rate, continuation);
        Assert.Equal(5173, immediatePause.Position);
        Assert.Same(latest, immediatePause.LastReport);
        var resumed = new RfFilePlaybackSegment(immediatePause.Position, rate, immediatePause);
        Assert.Equal(9, resumed.Report(new(5190, 128, Rails(1, 0), Rails(0, 0))).A.Clips);
        foreach (var start in new[] { new RfFilePlaybackSegment(5173, rate), new RfFilePlaybackSegment(0, rate, first) })
        {
            Assert.Null(start.LastReport);
            Assert.Equal(1, start.Report(new(start.Position + 1, 128, Rails(0, 1), Rails(0, 1))).B!.Clips);
        }
    }

    [Fact]
    public async Task ShortCarrierEndsWithItsOwnCalibratedSpectrumAndTinyTailKeepsLastUsableWindow()
    {
        const int rate = 40_000_000;
        short[] tone = Enumerable.Range(0, 128).Select(i => (short)Math.Round(16384 * Math.Sin(Math.Tau * i / 8))).ToArray();
        var file = WriteSamples(tone, "40msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null);
        monitor.Play();
        await UntilAsync(() => !monitor.Snapshot.IsPlaying && !monitor.ReadSpectrum().Pending);
        Assert.Equal(128, monitor.Snapshot.Position);
        var segment = new RfFilePlaybackSegment(0, rate);
        segment.Report(monitor.Snapshot.Measurement!);
        segment.Report(new(130, 512, new(-10, 10, 10, 0, [-10, 10]), null));
        var final = Assert.IsType<RfFftFrame>(segment.ComputeFinalSpectrum());
        Assert.Equal(monitor.Spectrum!.Levels, final.Levels);
        Assert.Equal(16, Array.IndexOf(final.Levels, final.Levels.Max()));
        Assert.InRange(final.Levels[16], -6.10f, -5.95f);
        Assert.Null(new RfFilePlaybackSegment(130, rate).ComputeFinalSpectrum());
    }

    [Fact]
    public async Task SlowPlaybackCombinesShortReadsIntoACalibratedCarrierAndClearsItOnSeek()
    {
        short[] samples = Enumerable.Range(0, 24).Select(i => (short)Math.Round(16384 * Math.Sin(Math.Tau * i / 4))).ToArray();
        var file = WriteSamples(samples, "0.000100msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null);
        monitor.Play();
        await UntilAsync(() => !monitor.Snapshot.IsPlaying && !monitor.ReadSpectrum().Pending);
        var peak = Assert.IsType<RfFftFrame>(monitor.Spectrum);
        Assert.Equal(24, monitor.Snapshot.Position);
        Assert.Equal(9, peak.Levels.Length);
        Assert.Equal(25d, Array.IndexOf(peak.Levels, peak.Levels.Max()) * peak.EndHz / (peak.Levels.Length - 1));
        Assert.InRange(peak.Levels.Max(), -6.12f, -5.92f);

        await monitor.SeekAsync(22).WaitAsync(Stop);
        Assert.Null(monitor.Spectrum);
        monitor.Play();
        await UntilAsync(() => !monitor.Snapshot.IsPlaying);
        Assert.Null(monitor.Spectrum);
    }

    [Fact]
    public void LowRateIqRollsBothContiguousSpectrumTracesWithoutChangingTheMeterWindow()
    {
        const int rate = 1;
        var segment = new RfFilePlaybackSegment(0, rate);
        for (int i = 0; i < 20; ++i)
        {
            if (i == 2) segment = new RfFilePlaybackSegment(i, rate, segment);
            var reading = new RfMeasurement(i + 1, 128, new(i, i, i, 0, [i]), new(-i, -i, i, 0, [-i]));
            Assert.Same(reading, segment.Report(reading));
            if (i == 3) Assert.Equal(new[] { 0, 1, 2, 3 }, segment.SpectrumWindow!.A.Trace);
        }
        var window = Assert.IsType<RfMeasurement>(segment.SpectrumWindow);
        Assert.Equal(Enumerable.Range(4, 16), window.A.Trace);
        Assert.Equal(Enumerable.Range(4, 16).Select(i => -i), window.B!.Trace);
        Assert.Equal(new[] { 19 }, segment.LastReport!.A.Trace);
        Assert.Null(new RfFilePlaybackSegment(20, 100, segment).SpectrumWindow);
    }

    [Theory]
    [InlineData(9001)]
    [InlineData(10000)]
    public async Task LastExplicitPlaybackSeekOwnsDecoderAndMeasurementsWhileOldCallbackRetires(int destination)
    {
        short[] samples = [.. Enumerable.Range(0, 10_000).Select(i => (short)(i * 3))];
        var file = WriteSamples(samples, "1msps.s16");
        await using var monitor = new RfFileMonitorSession(file, null);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task old = monitor.PlayAsync(0, (_, _, _) =>
        {
            entered.TrySetResult();
            if (!release.Task.Wait(TimeSpan.FromSeconds(10), Stop)) throw new TimeoutException();
        }, Stop);
        int discardedBytes = 0;
        var accepted = new List<byte>();
        var offsets = new List<long>();
        Task skipped;
        Task latest;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Stop);
            long epoch = monitor.Snapshot.Epoch;
            skipped = monitor.PlayAsync(2000, (_, count, _) => discardedBytes += count, Stop);
            latest = monitor.PlayAsync(destination, (bytes, count, first) =>
            {
                offsets.Add(first - accepted.Count / 2);
                accepted.AddRange(bytes.AsSpan(0, count));
            }, Stop);
            Assert.Equal(new RfFileMonitorSnapshot(destination, destination < file.Samples, epoch + 2, null, null),
                monitor.Snapshot);
            Assert.Null(monitor.TakeMeterReading());
            Assert.Null(monitor.Spectrum);
        }
        finally { release.TrySetResult(); }

        await Task.WhenAll(old, skipped, latest).WaitAsync(TimeSpan.FromSeconds(5), Stop);
        Assert.Equal(0, discardedBytes);
        Assert.All(offsets, origin => Assert.Equal(destination, origin));
        Assert.Equal(MemoryMarshal.AsBytes(samples.AsSpan(destination)).ToArray(), accepted);
        Assert.Equal(file.Samples, monitor.Snapshot.Position);
        Assert.False(monitor.Snapshot.IsPlaying);
        Assert.Null(monitor.Snapshot.Error);
        if (destination == file.Samples) Assert.Null(monitor.TakeMeterReading());
        else Assert.Equal(samples[destination] >> 6, Assert.IsType<RfMeasurement>(monitor.TakeMeterReading()).A.Min);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReaderOwnerPreservesSelectionsAndReopensNewDescriptorsAtTheSamePath(bool editRate)
    {
        var file = WriteSamples([0, 128, 256, 384], "0.048msps.raw");
        var readers = new RfFileMonitorOwner();
        try
        {
            var first = Assert.IsType<RfFileMonitorSession>(await readers.OpenAsync(file, null, renderSpectrum: false));
            await first.SeekAsync(2);
            var snapshot = first.Snapshot;
            Assert.NotNull(snapshot.Measurement);
            Assert.Same(first, await readers.OpenAsync(file, null, renderSpectrum: true));
            Assert.Same(snapshot, first.Snapshot);
            Assert.False(first.RenderSpectrum);
            var selected = editRate ? file.WithRateMsps(.096) : RfPlaybackFile.Open(file.Path, null, Stop);
            var second = Assert.IsType<RfFileMonitorSession>(await readers.OpenAsync(selected, null, renderSpectrum: true));
            Assert.Same(selected, second.File);
            Assert.NotSame(first, second);
            Assert.Throws<ObjectDisposedException>(first.Play);
            Assert.Null(first.TakeMeterReading());
            Assert.Null(first.Snapshot.Measurement);
            Assert.Equal(new RfFileMonitorSnapshot(0, false, 0, null, null), second.Snapshot);
            Assert.Equal(RfFftAnalyzer.DisplayInterval, second.MinimumSpectrumInterval);
            Assert.True(second.RenderSpectrum);
            await second.SeekAsync(2);
            Assert.Equal(snapshot.Measurement.A.Trace, second.Snapshot.Measurement!.A.Trace);
        }
        finally { await readers.ReleaseAsync(); }
        Assert.Null(readers.Current);
        using var exclusive = File.Open(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedPausedSeekPreservesItsPublishedSnapshotAcrossReaderCleanup(bool spectrum)
    {
        var file = WriteSamples(new short[256], "0.048msps.raw");
        await using var reader = new RfFileMonitorSession(file, null);
        reader.RenderSpectrum = spectrum;
        for (int position = 0; position < 64; position++)
        {
            await reader.SeekAsync(position);
            var published = reader.Snapshot;
            Assert.False(published.IsPlaying);
            Assert.Equal(position, published.Position);
            Assert.NotNull(published.Measurement);
            await reader.PauseAsync(); // Join the worker even if the window was reported before cleanup.
            Assert.Same(published, reader.Snapshot);
            Assert.Same(published.Measurement, reader.TakeMeterReading());
            Assert.Null(reader.TakeMeterReading());
            await reader.WaitForSpectrumAsync();
            Assert.Equal(spectrum, reader.Spectrum != null);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingOrReplacingWhileAnOldCallbackDrainsCannotReviveASupersededFile(bool close)
    {
        var file = WriteSamples(new short[8192], "0.048msps.raw");
        var readers = new RfFileMonitorOwner();
        var first = Assert.IsType<RfFileMonitorSession>(await readers.OpenAsync(file, null, false));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playing = first.PlayAsync(null, (_, _, _) =>
        {
            entered.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        }, Stop);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
            var skipped = readers.OpenAsync(file.WithRateMsps(.2), null, false);
            var selected = file.WithRateMsps(.3);
            var latest = readers.OpenAsync(selected, null, true);
            Assert.Null(readers.Current);
            Assert.False(readers.PendingRelease.IsCompleted);
            Assert.False(latest.IsCompleted);
            if (close)
            {
                Assert.Same(readers.PendingRelease, readers.CloseAsync());
                Assert.Null(await readers.OpenAsync(file, null, false));
            }
            release.TrySetResult();
            Assert.Null(await skipped);
            var result = await latest;
            if (close)
            {
                Assert.Null(result);
                Assert.Null(readers.Current);
                Assert.Null(await readers.OpenAsync(file, null, true));
            }
            else
            {
                Assert.Same(selected, result!.File);
                Assert.Same(result, readers.Current);
            }
            Assert.Throws<ObjectDisposedException>(first.Play);
        }
        finally
        {
            release.TrySetResult();
            await playing;
            await readers.ReleaseAsync();
        }
    }

    [Fact]
    public async Task RapidPlayingSeeksRetirePreviousReadersAndCloseReleasesFile()
    {
        short[] samples = new short[96_000];
        Array.Fill(samples, short.MaxValue, 0, 48_000);
        var file = WriteSamples(samples, "0.048msps.raw");
        var session = new RfFileMonitorSession(file, null);
        await using (session)
        {
            session.Play();
            await UntilAsync(() => session.Snapshot.Position > 0);
            Task first = session.SeekAsync(128);
            Task second = session.SeekAsync(72_000);
            await Task.WhenAll(first, second).WaitAsync(Stop);
            Assert.InRange(session.Snapshot.Position, 72_000, file.Samples);
            Assert.Equal(0, Assert.IsType<RfMeasurement>(session.TakeMeterReading()).A.Clips);
            Assert.Null(session.Snapshot.Error);
        }
        Assert.False(session.Snapshot.IsPlaying);
        Assert.Null(session.Spectrum);
        Assert.Throws<ObjectDisposedException>(session.Play);
        using var exclusive = File.Open(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiddenMonitorRetainsFinalReadoutThroughReplayAndSpectrumRestore(bool iq)
    {
        var file = WriteSamples(new short[8192], iq ? "page_0.048msps.cu8" : "page_0.048msps.s16");
        await using var reader = new RfFileMonitorSession(file, null);
        for (int pass = 0; pass < 2; pass++)
        {
            var playback = reader.PlayAsync(null, null, Stop);
            reader.RenderSpectrum = false;
            await playback.WaitAsync(Stop);
            var end = reader.Snapshot;
            Assert.Equal(file.Samples, end.Position);
            Assert.False(end.IsPlaying);
            Assert.Null(end.Error);
            Assert.Equal(file.Samples, Assert.IsType<RfMeasurement>(end.Measurement).Frames);
            Assert.Equal("StudioRfFileEnd", RfPlaybackStatus.From(file, end, null, null).TitleKey);
            Assert.Null(reader.Spectrum);

            reader.RenderSpectrum = true;
            await reader.WaitForSpectrumAsync().WaitAsync(Stop);
            Assert.NotNull(reader.Spectrum);
            Assert.Equal(end, reader.Snapshot);
        }
    }

    [Fact]
    public async Task AReadFailureStopsPlaybackAndReportsTheError()
    {
        var file = WriteSamples(new short[512], "0.048msps.raw");
        File.Delete(file.Path);
        await using var session = new RfFileMonitorSession(file, null);
        session.Play();
        await UntilAsync(() => !session.Snapshot.IsPlaying);
        Assert.False(string.IsNullOrWhiteSpace(session.Snapshot.Error));
        Assert.Equal(0, session.Snapshot.Position);
        Assert.Null(session.Snapshot.Measurement);
    }

    [Fact]
    public void MeterRetainsBothIqExtremaButUsesTheLatestClipCountsFillAndTrace()
    {
        var first = new RfMeasurement(4, 128, new(-128, 18, 31, 1, [1], NegativeClips: 1),
            new(-20, 127, 32, 1, [2], PositiveClips: 1));
        var current = new RfMeasurement(8, 128, new(-5, 27, 14, 2, [3], NegativeClips: 2) { PositiveShortPeak = 21 },
            new(-29, 10, 13, 1, [4], PositiveClips: 1) { NegativeShortPeak = 18 });
        var merged = current.IncludePeaksSince(first);
        Assert.Equal(current.A with { Min = -128 }, merged.A);
        Assert.Equal(current.B! with { Max = 127 }, merged.B);
        Assert.Equal(8, merged.Frames);
        Assert.Same(current, current.IncludePeaksSince(null));
    }

    private RfPlaybackFile WriteSamples(short[] samples, string name)
    {
        string path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, MemoryMarshal.AsBytes(samples.AsSpan()));
        return RfPlaybackFile.Open(path, null, Stop);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    public void Dispose() => directory.Delete(recursive: true);
}
