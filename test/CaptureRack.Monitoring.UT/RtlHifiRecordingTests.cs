using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.App;
using CaptureRack.QualityControl;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RtlHifiRecordingTests : IDisposable
{
    private readonly DirectoryInfo output = Directory.CreateTempSubdirectory("CaptureRack-RtlHifi-");
    private static readonly RtlSdrDevice Device = new(0, "Fixture", null, null, null);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    public static bool HasTools => QcReports.FindTools() is (not null, not null);
    public void Dispose() => output.Delete(true);

    [Fact]
    public void PresetsExposeTheActualInputClockAndKeepCustomValuesSeparate()
    {
        var rates = RtlTuning.Rates("{0} (default)", "custom");
        Assert.Equal(new uint[] { 250000, 1024000, 1200000, 1536000, 2000000, 2048000, 2400000, 0 }, rates.Select(r => r.Hertz));
        Assert.Equal(1024000u, Assert.Single(rates, r => r.Label.Contains("(default)")).Hertz);
        var frequencies = RtlTuning.Frequencies("custom");
        Assert.Equal(new uint[] { 1500000, 1600000, 100000000, 1090000000, 0 }, frequencies.Select(r => r.Hertz));
        Assert.Equal(1500000u, RtlTuning.Hertz(frequencies[0], double.NaN));
        Assert.Equal(1550001u, RtlTuning.Hertz(frequencies[^1], 1550001));
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, 0, -1, 2.5, uint.MaxValue + 1d })
            Assert.Equal(0u, RtlTuning.Hertz(frequencies[^1], invalid));
    }

    [Theory]
    [InlineData(225000, false)]
    [InlineData(225001, true)]
    [InlineData(300000, true)]
    [InlineData(300001, false)]
    [InlineData(900000, false)]
    [InlineData(900001, true)]
    [InlineData(3200000, true)]
    [InlineData(3200001, false)]
    public void HardwareRateBoundariesApplyToBothModes(int rate, bool valid)
    {
        foreach (bool real in new[] { true, false })
            Assert.Equal(valid, RtlTuning.ValidationError(2000000, rate, real) == null);
    }

    [Fact]
    public void IqMayTuneOutsideTheRealOutputBandAndStorageUsesTheSavedRate()
    {
        foreach (uint center in new uint[] { 512000, 3488000, 100000000 })
        {
            Assert.Equal("RtlUseIq", RtlTuning.ValidationError(center, 1024000, true));
            Assert.Null(RtlTuning.ValidationError(center, 1024000, false));
        }
        Assert.Null(RtlTuning.ValidationError(512001, 1024000, true));
        Assert.Null(RtlTuning.ValidationError(3487999, 1024000, true));
        Assert.Equal("RtlInvalidTuning", RtlTuning.ValidationError(0, 1024000, false));
        Assert.Equal(1, Request(false, RfFileFormat.Raw).EstimatedSecondsRemaining(2048000));
        Assert.Equal(1, Request(true, RfFileFormat.Raw).EstimatedSecondsRemaining(16000000));
        Assert.Equal(1, Request(true, RfFileFormat.Flac).EstimatedSecondsRemaining(8000000));
    }

    private static RfRecording Request(bool real, RfFileFormat format) =>
        RtlTuning.Recording(Device, 1500000, 1024000, real, format);

    private string Save(bool real, RfFileFormat format, byte[] iq, int blockSize, string? ffmpeg = null, int sampleRate = 1_024_000)
    {
        var request = Request(real, format) with { RtlSampleRate = sampleRate };
        string prefix = Path.Combine(output.FullName, "clip");
        request.RecordSamples(prefix, ffmpeg, _ => { }, Stop, (enqueue, _) =>
        {
            for (int pos = 0; pos < iq.Length; pos += blockSize)
            {
                byte[] block = iq.AsSpan(pos, Math.Min(blockSize, iq.Length - pos)).ToArray();
                enqueue(block, block.Length);
                Array.Clear(block);
            }
        });
        return prefix + request.Suffix;
    }

    [Theory(Skip = "Requires FFmpeg and FFprobe.", SkipUnless = nameof(HasTools))]
    [InlineData(250_000)]
    [InlineData(1_024_000)]
    [InlineData(1_150_501)]
    [InlineData(2_400_000)]
    public void IqFlacRestoresBothUnsignedChannelsExactlyWithoutItsOriginalFilename(int sampleRate)
    {
        var (ffmpeg, probe) = QcReports.FindTools();
        byte[] iq = [.. Enumerable.Range(0, 8197).SelectMany(i => new[] { (byte)(i % 256), (byte)(255 - i % 251) })];
        string path = Save(false, RfFileFormat.Flac, iq, 302, ffmpeg, sampleRate);
        // STREAMINFO bytes 10..12 hold the 20-bit file clock, distinct from the RF rate tag.
        byte[] header = File.ReadAllBytes(path);
        int headerRate = (header[18] << 12) | (header[19] << 4) | (header[20] >> 4);
        Assert.Equal((sampleRate + 500) / 1000, headerRate);
        var report = JsonSerializer.Deserialize<RtlIqReport>(File.ReadAllText(path + ".json"))!;
        Assert.Equal(((long)iq.Length / 2, iq.Length / 2L, iq.Length / 2L),
            (report.ReceivedIqPairs, report.AcceptedIqPairs, report.WrittenIqPairs));
        Assert.Null(report.DeviceDroppedIqPairs);
        Assert.Null(report.Error);
        string renamed = Path.Combine(output.FullName, "receiver.flac");
        File.Move(path, renamed);
        var file = RfPlaybackFile.Open(renamed, probe, Stop);
        Assert.True(file.IsIq);
        Assert.False(file.IsHifiRecording);
        Assert.Equal((sampleRate, 1_500_000u, iq.Length / 2L), (file.Rate, file.CenterFrequency, file.Samples));
        using var decoded = new MemoryStream();
        file.ReadBlocks(0, file.Samples, ffmpeg, (block, size, _) => decoded.Write(block, 0, size), Stop);
        Assert.Equal(iq, decoded.ToArray());
    }

    [Fact(Skip = "Requires FFmpeg and FFprobe.", SkipUnless = nameof(HasTools))]
    public void IqFlacFailureRecordsOnlyConfirmedCountsAndPreservesTheFirstError()
    {
        var request = Request(false, RfFileFormat.Flac);
        string prefix = Path.Combine(output.FullName, "interrupted");
        var (ffmpeg, _) = QcReports.FindTools();
        var error = Assert.Throws<IOException>(() => request.RecordSamples(prefix, ffmpeg, _ => { }, Stop,
            (enqueue, _) =>
            {
                enqueue(new byte[256], 256);
                throw new IOException("receiver disconnected");
            }));
        Assert.Equal("receiver disconnected", error.Message);
        string path = prefix + request.Suffix;
        Assert.False(File.Exists(path));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path + ".json"));
        var data = doc.RootElement;
        Assert.Equal(128, data.GetProperty("ReceivedIqPairs").GetInt64());
        Assert.Equal(128, data.GetProperty("AcceptedIqPairs").GetInt64());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("WrittenIqPairs").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("DeviceDroppedIqPairs").ValueKind);
        Assert.Equal(0, data.GetProperty("QueueOverflows").GetInt32());
        Assert.Equal(error.Message, data.GetProperty("Error").GetString());
        Assert.True(File.Exists(path + ".partial"));
    }

    [Fact]
    public void OccupiedIqFlacReportProtectsEarlierMediaBeforeAcquisition()
    {
        var request = Request(false, RfFileFormat.Flac);
        string prefix = Path.Combine(output.FullName, "occupied");
        string path = prefix + request.Suffix;
        File.WriteAllText(path + ".json", "old report");
        Assert.Throws<IOException>(() => request.RecordSamples(prefix, null, _ => { }, Stop,
            (_, _) => throw new InvalidOperationException("Receiver was opened.")));
        Assert.Equal("old report", File.ReadAllText(path + ".json"));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".partial"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(4103)]
    public void RawCountsIncludeTheFirTailAndNeverTreatOutputSamplesAsIqPairs(int pairs)
    {
        var iq = Enumerable.Repeat((byte)128, pairs * 2).ToArray();
        string path = Save(true, RfFileFormat.Raw, iq, 202);
        long expected = (pairs * 8000000L + 1023999) / 1024000;
        Assert.Equal(new byte[expected * 2], File.ReadAllBytes(path));
        CheckReport(path, pairs, expected);
    }

    private static void CheckReport(string path, int pairs, long expected)
    {
        var r = JsonSerializer.Deserialize<RtlHifiReport>(File.ReadAllText(path + ".json"))!;
        Assert.Equal(((long)pairs, (long)pairs, expected, (long?)expected),
            (r.ReceivedIqPairs, r.AcceptedIqPairs, r.ConvertedRfSamples, r.WrittenRfSamples));
        Assert.Equal((1500000u, 1024000, 8000000), (r.CenterFrequencyHz, r.SampleRateHz, r.OutputRateHz));
        Assert.Equal(0, r.QueueOverflows);
        Assert.Null(r.DeviceDroppedIqPairs);
        Assert.Null(r.Error);
    }

    [Fact(Skip = "Requires FFmpeg and FFprobe.", SkipUnless = nameof(HasTools))]
    public void OneKnownIqToneReopensAsByteExactCu8AndIdenticalRawAndFlacCarriers()
    {
        var (ffmpeg, probe) = QcReports.FindTools();
        byte[] cycle = [192, 128, 128, 192, 64, 128, 128, 64];
        byte[] iq = [.. Enumerable.Range(0, 8198).Select(i => cycle[i % cycle.Length])];
        Assert.Equal(iq, File.ReadAllBytes(Save(false, RfFileFormat.Raw, iq, 202)));
        byte[] raw = File.ReadAllBytes(Save(true, RfFileFormat.Raw, iq, 258));
        string flac = Save(true, RfFileFormat.Flac, iq, 610, ffmpeg);
        var file = RfPlaybackFile.Open(flac, probe, Stop);
        Assert.True(file.IsHifiRecording);
        Assert.False(file.IsIq);
        Assert.Equal((8000000, 1500000u, raw.Length / 2L), (file.Rate, file.CenterFrequency, file.Samples));
        using var decoded = new MemoryStream();
        file.ReadBlocks(0, file.Samples, ffmpeg, (bytes, length, _) => decoded.Write(bytes, 0, length), Stop);
        Assert.Equal(raw, decoded.ToArray());
        CheckReport(flac, iq.Length / 2, file.Samples);
        var samples = MemoryMarshal.Cast<byte, short>(raw);
        // 1.5 MHz center plus the positive 256 kHz quadrature tone.
        int rising = 0;
        for (int i = 1001; i <= 9000; i++)
            if (samples[i - 1] <= 0 && samples[i] > 0) rising++;
        Assert.InRange(rising, 1755, 1757);
    }

    [Theory(Skip = "Requires FFmpeg and FFprobe.", SkipUnless = nameof(HasTools))]
    [InlineData(false, RfFileFormat.Raw)]
    [InlineData(true, RfFileFormat.Flac)]
    public void ConvertedDualCarrierRecordingDeliversTheCorrectStereoThroughLossAndRecovery(bool pal, RfFileFormat format)
    {
        var (ffmpeg, probe) = QcReports.FindTools();
        const int rate = 1024000;
        byte[] tone = new byte[2 * rate / 100];
        for (int n = 0; n < tone.Length / 2; n++)
        {
            double t = 2 * Math.PI * n / rate;
            var (lq, li) = Math.SinCos(-200000 * t + 30 * Math.Sin(400 * t));
            var (rq, ri) = Math.SinCos(200000 * t + 25 * Math.Sin(600 * t));
            tone[n * 2] = (byte)Math.Round(128 + 42 * (li + ri));
            tone[n * 2 + 1] = (byte)Math.Round(128 + 42 * (lq + rq));
        }
        byte[] gap = new byte[tone.Length];
        Array.Fill(gap, (byte)128);
        uint center = pal ? 1600000u : 1500000u;
        var request = RtlTuning.Recording(Device, center, rate, true, format);
        string prefix = Path.Combine(output.FullName, "stereo");
        request.RecordSamples(prefix, ffmpeg, _ => { }, Stop, (enqueue, _) =>
        {
            foreach (var part in new[] { tone, gap, tone })
                for (int block = 0; block < 32; block++) enqueue(part, part.Length);
        });
        string path = prefix + request.Suffix;
        if (format == RfFileFormat.Flac)
        {
            string renamed = Path.Combine(output.FullName, "from-tags.flac");
            File.Move(path, renamed);
            path = renamed;
        }
        var file = RfPlaybackFile.Open(path, probe, Stop);
        Assert.True(file.IsHifiRecording);
        Assert.Equal(center, file.CenterFrequency);
        var mode = Assert.Single(RfDecoderMode.Available(file.Rate, file.IsIq),
            m => m.Options.AudioTrack == PreviewAudioTrack.VhsHiFi && m.Standard == (pal ? "PAL" : "NTSC"));
        var pcm = new List<float>();
        using var decoder = new RealtimePreviewSession(mode.Options, null, block =>
        {
            if (!block.IsLocked) return;
            Assert.Equal(48000, block.SampleRateHz);
            Assert.Equal(2, block.Channels);
            pcm.AddRange(block.InterleavedSamples.Span);
        });
        long segment = file.Samples / 3;
        for (int part = 0; part < 3; part++)
        {
            pcm.Clear();
            file.ReadBlocks(part * segment, (part + 1) * segment, ffmpeg, (buffer, length, first) =>
                decoder.Process(MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, length)), first, Stop), Stop);
            Assert.Equal(part != 1, decoder.LockStatus.AudioLocked);
            if (part == 1) continue;
            Assert.True(pcm.Count >= 9600);
            double Power(int channel, int frequency)
            {
                double x = 0, y = 0;
                for (int n = 0; n < 4800; n++)
                {
                    var (sin, cos) = Math.SinCos(2 * Math.PI * frequency * n / 48000);
                    float value = pcm[pcm.Count - 9600 + n * 2 + channel];
                    x += cos * value;
                    y += sin * value;
                }
                return x * x + y * y;
            }
            Assert.True(Power(0, 400) > 10 * Power(0, 600));
            Assert.True(Power(1, 600) > 10 * Power(1, 400));
        }
    }

    [Fact]
    public void MalformedTransferPreservesAcceptedRawPrefixAndReportsFailure()
    {
        var request = Request(true, RfFileFormat.Raw);
        string prefix = Path.Combine(output.FullName, "failed");
        Assert.Throws<InvalidDataException>(() => request.RecordSamples(prefix, null, _ => { }, Stop,
            (enqueue, _) => { enqueue(new byte[128], 128); enqueue([0], 1); }));
        string path = prefix + request.Suffix;
        var report = JsonSerializer.Deserialize<RtlHifiReport>(File.ReadAllText(path + ".json"))!;
        Assert.Equal(64, report.AcceptedIqPairs);
        Assert.Contains("Incomplete", report.Error);
        Assert.False(File.Exists(path));
        Assert.Equal(new FileInfo(path + ".partial").Length / 2, report.WrittenRfSamples);
        Assert.Null(report.DeviceDroppedIqPairs);
    }
}
