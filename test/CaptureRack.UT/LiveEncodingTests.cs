using CaptureRack.Audio;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.Matroska;
using Xunit;

namespace CaptureRack.UT;

public sealed class LiveEncodingTests
{
    [Theory]
    [InlineData(486, false, "yuv422p")]
    [InlineData(486, true, "yuv420p")]
    [InlineData(480, false, "yuv420p")]
    [InlineData(576, false, "yuv420p")]
    public void H264PreservesRasterWithCompatibleChroma(int height, bool deinterlace, string pixelFormat)
    {
        var options = new RecordingEncoding(RecordingOutput.H264, Deinterlace: deinterlace);
        var args = options.Arguments(6, 16, height: height);
        Assert.Equal(pixelFormat, args[Array.IndexOf(args, "-pix_fmt") + 1]);
    }

    [Fact]
    public void NewSettingsUseNativeOutput()
    {
        Assert.Equal(RecordingOutput.Native, new CaptureSettings().RecordingEncoding.Output);
    }

    [Theory]
    [InlineData("{\"DeckLink\":{}}", RecordingOutput.Native)]
    [InlineData("{\"DeckLink\":{},\"RecordingEncoding\":null}", RecordingOutput.Native)]
    [InlineData("{\"DeckLink\":{},\"RecordingEncoding\":{\"Output\":99}}", RecordingOutput.Native)]
    [InlineData("{\"DeckLink\":{},\"RecordingEncoding\":{\"Output\":1}}", RecordingOutput.Ffv1)]
    public void SettingsMigrationOnlyRestoresValidSelectedEncoding(string json, RecordingOutput expected)
    {
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, CaptureSettingsStore.Read(input).RecordingEncoding.Output);
    }

    [Fact]
    public void OldRecordingTypeNamesAndNumericSettingsResolveThroughTheWindowsAssembly()
    {
        foreach (var type in new[] { typeof(RecordingOutput), typeof(RecordingAudioCodec), typeof(RecordingEncoding) })
            Assert.Same(type, Type.GetType($"{type.FullName}, CaptureRack.Recording", throwOnError: true));

        const string settings = """{"DeckLink":{},"RecordingEncoding":{"Output":6,"VideoKbps":null,"Level":null,"Deinterlace":false,"AudioCodec":2}}""";
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(settings));
        var profile = CaptureSettingsStore.Read(input);
        Assert.Equal(new RecordingEncoding(RecordingOutput.ProRes422Lt, AudioCodec: RecordingAudioCodec.Aac320), profile.RecordingEncoding);
        using var document = JsonDocument.Parse(CaptureSettingsStore.Serialize(profile));
        var saved = document.RootElement.GetProperty("RecordingEncoding");
        Assert.Equal(6, saved.GetProperty("Output").GetInt32());
        Assert.Equal(2, saved.GetProperty("AudioCodec").GetInt32());
        Assert.Equal("Encoded_ProRes422LT_AAC320", saved.GetProperty("FileTag").GetString());
    }

    [Theory]
    [InlineData(RecordingAudioCodec.Aac320, 1, 48000)]
    [InlineData(RecordingAudioCodec.Aac320, 9, 48000)]
    [InlineData(RecordingAudioCodec.Mp2384, 8, 48000)]
    [InlineData(RecordingAudioCodec.Mp2384, 2, 96000)]
    public void EncoderRejectsUnsupportedExplicitLossyAudioAndAcceptsTrackFallback(RecordingAudioCodec codec,
        int channels, int sampleRate)
    {
        var requested = new RecordingEncoding(RecordingOutput.ProRes422, AudioCodec: codec);
        Assert.Throws<NotSupportedException>(() => requested.Arguments(1, 32, channels, sampleRate));
        Assert.DoesNotContain("-c:a", requested.Arguments(1, null, channels, sampleRate));

        var (selected, _) = RecordingEncodingRules.ReadSelection(requested.Output, codec, channels, sampleRate, null, null, false);
        Assert.Equal(RecordingAudioCodec.Pcm, selected.AudioCodec);
        Assert.Contains("copy", selected.Arguments(1, 32, channels, sampleRate));
        Assert.Equal(selected.FileTagForAudioChannels(channels), selected.FileTagForAudioChannels(0));
    }

    [Fact]
    public async Task QueuePeakNeverCountsAPacketThatTheConsumerHasRemoved()
    {
        const int packets = 40_000, packetBytes = 17;
        var queue = Channel.CreateBounded<int>(new BoundedChannelOptions(1) { SingleReader = true });
        var diagnostics = new LiveEncodingDiagnostics();
        var accepted = 0;
        var consumer = Task.Run(async () =>
        {
            var read = 0;
            await foreach (var packet in diagnostics.ReadAllAsync(queue.Reader, static bytes => bytes))
            {
                Assert.Equal(packetBytes, packet);
                read++;
            }
            return read;
        });

        try
        {
            for (var i = 0; i < packets; i++)
            {
                if (diagnostics.TryEnqueue(queue.Writer, packetBytes, packetBytes, video: true))
                    accepted++;
                else
                    await Task.Yield();
            }
        }
        finally { diagnostics.Complete(queue.Writer); }

        Assert.Equal(accepted, await consumer);
        var peak = diagnostics.Queue;
        Assert.Equal(1, peak.PeakPackets);
        Assert.Equal(packetBytes, peak.PeakBytes);
        Assert.Equal(packets - accepted, peak.RejectedVideoPackets);
        Assert.Throws<InvalidOperationException>(() =>
            diagnostics.TryEnqueue(queue.Writer, packetBytes, packetBytes, video: true));
        Assert.Equal(peak, diagnostics.Queue);
    }

    [Fact]
    public void LastCompleteClusterTimestampUsesTheSegmentTimestampScale()
    {
        using var media = new MemoryStream();
        var writer = new NativeMatroskaWriter(media, new(new byte[40], 2, 2, 400000, 0, null), null);
        writer.Write(true, 0, 400000, new byte[8]);
        writer.Write(true, 12_345_000, 12_745_000, new byte[8]);
        writer.Finish();

        var recovery = new LiveMatroskaRecovery();
        recovery.Scan(media, media.Length, verifyIntegrity: true, cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(1234.5, recovery.LastCompleteClusterTimestampMilliseconds);
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task Ffv1PreservesFullRangeDecodedMjpegPixels()
    {
        if (QcReports.FindTools() is not (string ffmpeg, string ffprobe))
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-mjpeg-");
        try
        {
            var jpeg = Path.Combine(folder.FullName, "input.jpg");
            await Run(ffmpeg, "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=128x96:rate=25",
                "-frames:v", "1", "-c:v", "mjpeg", "-f", "mjpeg", jpeg);
            var frame = await File.ReadAllBytesAsync(jpeg, TestContext.Current.CancellationToken);
            var bitmap = new byte[40];
            BinaryPrimitives.WriteInt32LittleEndian(bitmap, 40);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), 128);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), 96);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(12), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(14), 24);
            "MJPG"u8.CopyTo(bitmap.AsSpan(16));
            var path = Path.Combine(folder.FullName, "encoded.mkv");
            using (var recording = new LiveEncodedRecording(path, new(RecordingOutput.Ffv1), new(bitmap, 128, 96, 400000, 0, null), null, ffmpeg))
            {
                recording.Write(true, 0, 400000, frame);
                recording.Finish();
                path = recording.PublishedPath!;
            }
            Task<string> Hash(string file) => Run(ffmpeg, "-v", "error", "-i", file,
                "-vf", "scale=in_range=full:out_range=full", "-c:v", "rawvideo", "-pix_fmt", "yuv420p",
                "-f", "hash", "-hash", "sha256", "pipe:1");
            Assert.Equal(await Hash(jpeg), await Hash(path));
            Assert.Empty((await Run(ffprobe, "-v", "error", "-select_streams", "a", "-show_entries",
                "stream=index", "-of", "csv=p=0", path)).Trim());
            Assert.Equal("pc", (await Run(ffprobe, "-v", "error", "-show_entries",
                "stream=color_range", "-of", "csv=p=0", path)).Trim());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("420f", "pc", RecordingOutput.Native)]
    [InlineData("420f", "pc", RecordingOutput.Ffv1)]
    [InlineData("NV12", "tv", RecordingOutput.Native)]
    [InlineData("NV12", "tv", RecordingOutput.Ffv1)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task CameraRecordingPreservesBiPlanarSamplesAndColorRange(string tag, string range, RecordingOutput output)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (string, string), "Requires FFmpeg and FFprobe.");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            const int width = 128, height = 96;
            byte[] pixels = [.. Enumerable.Range(0, width * height * 3 / 2).Select(i => (byte)(i % 256))];
            var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, "camera.mkv"),
                "AVFoundation", "sample", tag, width, height, 400000, 0, new RecordingEncoding(output), tools);
            writer.ReportDriverDrops(0);
            writer.Accept(true, new CaptureRack.Core.CaptureSample(pixels, false, TimeSpan.Zero, TimeSpan.FromTicks(400000)));
            writer.ReportDriverDrops(3); // Drops after the final delivered frame still belong to this clip.
            writer.Complete();
            writer.ReportDriverDrops(4);
            var saved = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Equal(range, (await Run(tools.FfprobePath!, "-v", "error", "-select_streams", "v:0", "-show_entries",
                "stream=color_range", "-of", "csv=p=0", saved)).Trim());
            var actual = (await Run(tools.FfmpegPath!, "-v", "error", "-i", saved, "-pix_fmt", "nv12",
                "-vf", $"scale=in_range={range}:out_range={range}", "-threads:v", "1", "-f", "hash", "-hash", "sha256", "-")).Trim();
            Assert.Equal("SHA256=" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pixels)), actual);
            var report = output == RecordingOutput.Native ? NativeCaptureReport.PathFor(saved) : saved + ".encoding.json";
            using var data = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(report, token));
            Assert.Equal(3, data.RootElement.GetProperty("driverDroppedVideoFrames").GetInt64());
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(RecordingOutput.Mpeg2, 2, 16)]
    [InlineData(RecordingOutput.Mpeg2, 2, 24)]
    [InlineData(RecordingOutput.Mpeg2, 2, 32)]
    [InlineData(RecordingOutput.Native, 1, 16)]
    [InlineData(RecordingOutput.Native, 2, 24)]
    [InlineData(RecordingOutput.Ffv1, 4, 32)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task CameraClipsKeepSelectedPcmBytesAndAvOffset(RecordingOutput output, int channels, int bits)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (string, string), "Requires FFmpeg and FFprobe.");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const int rate = 48000, samples = 1920;
            var audio = new CaptureRack.Core.CaptureAudioInfo("PCM", bits, rate, channels, null);
            byte[] pixels = new byte[128 * 96 * 2];
            for (int clip = 0; clip < 2; clip++)
            {
                byte[] pcm = new byte[samples * channels * (bits / 8)];
                new Random(10 + clip).NextBytes(pcm);
                string expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pcm));
                var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, $"clip-{clip}.mkv"),
                    "camera", "fixture", "UYVY", 128, 96, 400000, 0, new(output, AudioCodec: RecordingAudioCodec.Pcm),
                    tools, audio);
                var start = TimeSpan.FromSeconds(17 + clip);
                var frame = TimeSpan.FromMilliseconds(40);
                var offset = TimeSpan.FromMilliseconds(10);
                writer.Accept(true, new(pixels, false, start, start + frame));
                writer.Accept(false, new(pcm, false, start + offset, start + offset + frame));
                Array.Clear(pcm);
                writer.Complete();
                string file = await writer.Completion.WaitAsync(TestContext.Current.CancellationToken);
                var hash = await Run(tools.FfmpegPath!, "-v", "error", "-i", file, "-map", "0:a:0", "-c:a",
                    $"pcm_s{bits}le", "-f", "hash", "-hash", "sha256", "pipe:1");
                Assert.Equal("SHA256=" + expected, hash.Trim(), ignoreCase: true);
                using var probe = JsonDocument.Parse(await Run(tools.FfprobePath!, "-v", "error", "-show_entries",
                    "stream=index,codec_tag_string,bits_per_sample,sample_rate,channels:packet=stream_index,pts_time", "-of", "json", file));
                var streams = probe.RootElement.GetProperty("streams");
                Assert.Equal(channels, streams[1].GetProperty("channels").GetInt32());
                Assert.Equal("48000", streams[1].GetProperty("sample_rate").GetString());
                if (output == RecordingOutput.Mpeg2)
                {
                    Assert.Equal(".mp4", Path.GetExtension(file));
                    Assert.Equal("mp4v", streams[0].GetProperty("codec_tag_string").GetString());
                    Assert.Equal("ipcm", streams[1].GetProperty("codec_tag_string").GetString());
                    Assert.Equal(bits, streams[1].GetProperty("bits_per_sample").GetInt32());
                }
                double FirstPts(int index) => double.Parse(probe.RootElement.GetProperty("packets").EnumerateArray()
                    .First(p => p.GetProperty("stream_index").GetInt32() == index).GetProperty("pts_time").GetString()!,
                    System.Globalization.CultureInfo.InvariantCulture);
                Assert.InRange(FirstPts(1) - FirstPts(0), 0.009, 0.011);
                if (output == RecordingOutput.Native)
                {
                    using var report = JsonDocument.Parse(await File.ReadAllBytesAsync(NativeCaptureReport.PathFor(file), TestContext.Current.CancellationToken));
                    Assert.Equal(samples, report.RootElement.GetProperty("pcmSampleFrames").GetInt64());
                    Assert.Equal(1, report.RootElement.GetProperty("audioCounts").GetProperty("writtenPackets").GetInt64());
                    Assert.Equal(bits, report.RootElement.GetProperty("audio").GetProperty("bitsPerSample").GetInt32());
                }
            }
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(RecordingOutput.Ffv1, "ffv1", null)]
    [InlineData(RecordingOutput.Ffv1, "ffv1", null, 32)]
    [InlineData(RecordingOutput.H264, "h264", "3.0")]
    [InlineData(RecordingOutput.Ffv1, "ffv1", null, 16, RecordingAudioCodec.Pcm)]
    [InlineData(RecordingOutput.H264, "h264", "3.0", 16, RecordingAudioCodec.Flac8)]
    [InlineData(RecordingOutput.H265, "hevc", "3.0")]
    [InlineData(RecordingOutput.Av1, "av1", "3.0")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 32, RecordingAudioCodec.Pcm, ".mp4")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 24, RecordingAudioCodec.Pcm, ".mp4")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 16, null, ".mp4")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 16, RecordingAudioCodec.Mp2384, ".mp4")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 16, RecordingAudioCodec.Aac320, ".mp4")]
    [InlineData(RecordingOutput.Mpeg2, "mpeg2video", "main", 24, RecordingAudioCodec.Flac8, ".mp4")]
    [InlineData(RecordingOutput.ProRes422Lt, "prores", null, 16, RecordingAudioCodec.Aac320)]
    [InlineData(RecordingOutput.ProRes422, "prores", null)]
    [InlineData(RecordingOutput.ProRes422, "prores", null, 16, RecordingAudioCodec.Pcm, ".mov")]
    [InlineData(RecordingOutput.H264, "h264", null, 16, RecordingAudioCodec.Pcm, ".mp4")]
    [Trait("Category", "FFmpegIntegration")]
    public async Task EncodesLiveAndRecoversCompleteClusters(RecordingOutput output, string expected, string? level, int bits = 16, RecordingAudioCodec? audioCodec = null, string? expectedContainer = null)
    {
        if (QcReports.FindTools() is not (string ffmpeg, string ffprobe))
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-encoding-");
        try
        {
            const int width = 128, height = 96, frameTicks = 400000;
            var bitmap = new byte[40];
            BinaryPrimitives.WriteInt32LittleEndian(bitmap, 40);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), width);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), height);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(12), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(14), 16);
            "UYVY"u8.CopyTo(bitmap.AsSpan(16));
            var video = new NativeVideoTrack(bitmap, width, height, frameTicks, 0, null);
            var audioTrack = new NativePcmTrack(48000, 2, bits, bits / 4);
            var path = Path.Combine(folder.FullName, "encoded.mkv");
            var partial = path + ".partial.mkv";
            var frame = new byte[width * height * 2];
            var audio = new byte[1920 * audioTrack.BlockAlign];
            if (audioCodec == RecordingAudioCodec.Aac320 || output == RecordingOutput.Mpeg2)
                new Random(17).NextBytes(audio);
            // Exercise recovery on the retained Matroska when both preferred destinations already exist.
            if (expectedContainer != ".mov")
                File.WriteAllText(Path.ChangeExtension(path, ".mov"), "existing MOV");
            if (expectedContainer is null)
                File.WriteAllText(Path.ChangeExtension(path, ".mp4"), "existing MP4");
            var injectDiskStall = output == RecordingOutput.Ffv1 && bits == 16;
            var diskWrites = 0;
            using (var recording = new LiveEncodedRecording(path, new(output, 500, level, AudioCodec: audioCodec), video, audioTrack, ffmpeg,
                beforeDiskWrite: injectDiskStall ? () => ++diskWrites == 1 ? Task.Delay(300) : Task.CompletedTask : null))
            {
                for (var i = 0; i < 80; i++)
                {
                    var start = (long)i * frameTicks;
                    recording.Write(true, start, start + frameTicks, frame);
                    recording.Write(false, start, start + frameTicks, audio);
                }

                var end = Stopwatch.StartNew();
                while (new FileInfo(partial).Length == 0 && end.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(50, TestContext.Current.CancellationToken);
                Assert.True(new FileInfo(partial).Length > 0, "Expected encoded bytes before stop.");
                recording.Finish();
                path = recording.PublishedPath!;
            }

            Assert.Equal(expectedContainer ?? ".mkv", Path.GetExtension(path));
            var streams = await Probe(ffprobe, path);
            Assert.Contains(expected, streams);
            bool expectFlac = audioCodec == RecordingAudioCodec.Flac8 || audioCodec == null && output == RecordingOutput.Ffv1;
            if (audioCodec == RecordingAudioCodec.Mp2384 && expectedContainer == ".mp4")
                Assert.Matches(@"(?m)^mp[23],", streams);
            else
                Assert.Contains(audioCodec switch { RecordingAudioCodec.Aac320 => "aac", RecordingAudioCodec.Mp2384 => "mp2", _ => expectFlac ? "flac" : $"pcm_s{bits}le" }, streams);
            if (expected == "prores")
            {
                Assert.Contains("yuv422p10le", streams);
                var profile = await Run(ffprobe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=profile", "-of", "csv=p=0", path);
                Assert.Equal(output == RecordingOutput.ProRes422Lt ? "LT" : "Standard", profile.Trim());
            }
            if (audioCodec == RecordingAudioCodec.Aac320)
            {
                var sizes = await Run(ffprobe, "-v", "error", "-select_streams", "a:0", "-show_entries", "packet=size", "-of", "default=nw=1:nk=1", path);
                var bytesPerFrame = sizes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Average();
                Assert.InRange(bytesPerFrame * 8 * 48000 / 1024, 280000, 355000);
            }
            if (audioCodec == RecordingAudioCodec.Mp2384)
                Assert.Contains("384000", await Run(ffprobe, "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=bit_rate", "-of", "csv=p=0", path));
            if (expectFlac)
                Assert.Contains($"flac,{bits}", streams);
            Assert.True(File.Exists(path + ".encoding.json"));

            if (expectedContainer is not null)
            {
                var qc = await QcReports.RunAsync(path, cancellation: TestContext.Current.CancellationToken);
                Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
                Assert.Equal(80, qc.DecodedVideoFrames);
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var broken = Path.Combine(folder.FullName, "broken.mkv");
            var recovered = Path.Combine(folder.FullName, "recovered.mkv");
            using var evidence = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path + ".encoding.json", TestContext.Current.CancellationToken));
            var report = evidence.RootElement;
            Assert.Equal(80, report.GetProperty("videoFramesToEncoder").GetInt64());
            Assert.Equal(JsonValueKind.Null, report.GetProperty("decodedVideoFrames").ValueKind);
            var lastTimestamp = report.GetProperty("lastCompleteClusterTimestampMilliseconds").GetDouble();
            Assert.InRange(lastTimestamp, 500, 3200);
            if (injectDiskStall)
            {
                ValidationEvidence.Save("write-stall", report);
                var write = report.GetProperty("longestDiskWriteMilliseconds").GetDouble();
                Assert.True(write >= 250, $"Expected the injected disk delay, measured {write} ms.");
                Assert.Equal(Math.Max(write, report.GetProperty("longestDiskFlushMilliseconds").GetDouble()),
                    report.GetProperty("longestDiskStallMilliseconds").GetDouble());
            }
            var truncation = report.GetProperty("completeClusterBytes").GetInt32() - 17;
            using var scan = new MemoryStream(bytes);
            var progress = new LiveMatroskaRecovery();
            progress.Scan(scan, truncation, cancellation: TestContext.Current.CancellationToken);
            Assert.True(progress.LastCompleteClusterTimestampMilliseconds < lastTimestamp);
            progress.Scan(scan, bytes.Length, cancellation: TestContext.Current.CancellationToken);
            Assert.Equal(lastTimestamp, progress.LastCompleteClusterTimestampMilliseconds);
            await File.WriteAllBytesAsync(broken, bytes[..truncation], TestContext.Current.CancellationToken);
            var count = await LiveMatroskaRecovery.RecoverAsync(broken, recovered, TestContext.Current.CancellationToken);
            Assert.True(count > 0);
            Assert.True(count < truncation);
            Assert.Contains(expected, await Probe(ffprobe, recovered));
            Assert.Equal(truncation, new FileInfo(broken).Length);

            if (output == RecordingOutput.Ffv1 && bits == 16)
            {
                // Flip a byte inside the last complete cluster. The outer lengths are unchanged.
                var damaged = Path.Combine(folder.FullName, "bad-crc.mkv");
                var crcRecovery = Path.Combine(folder.FullName, "without-bad-cluster.mkv");
                bytes[truncation + 16] ^= 0x01;
                await File.WriteAllBytesAsync(damaged, bytes, TestContext.Current.CancellationToken);
                Assert.Equal(count, await LiveMatroskaRecovery.RecoverAsync(damaged, crcRecovery, TestContext.Current.CancellationToken));

                var crash = Path.Combine(folder.FullName, "interrupted.mkv");
                var journal = crash + ".partial.mkv.checkpoint.json";
                using (var live = new LiveEncodedRecording(crash, new(output), video, audioTrack, ffmpeg))
                {
                    for (var i = 0; i < 80; i++)
                    {
                        var start = (long)i * frameTicks;
                        live.Write(true, start, start + frameTicks, frame);
                        live.Write(false, start, start + frameTicks, audio);
                    }
                    var deadline = Stopwatch.StartNew();
                    while (!File.Exists(journal) && deadline.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(50, TestContext.Current.CancellationToken);
                    Assert.True(File.Exists(journal));
                    live.AbortEncoder();
                    Assert.Throws<IOException>(() => live.Finish());
                }
                Assert.False(File.Exists(crash));
                using var checkpoint = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(journal, TestContext.Current.CancellationToken));
                Assert.NotNull(checkpoint.RootElement.GetProperty("error").GetString());
                var repaired = Path.Combine(folder.FullName, "repaired.mkv");
                Assert.True(await LiveMatroskaRecovery.RecoverAsync(crash + ".partial.mkv", repaired, TestContext.Current.CancellationToken) > 0);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var qc = await QcReports.RunAsync(repaired, cancellation: timeout.Token);
                Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
                Assert.True(qc.DecodedVideoFrames > 0);
                Assert.True(qc.DecodedAudioSampleFrames > 0);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task OutputWriteFaultCheckpointsTheLastSuccessfullyWrittenCluster()
    {
        if (QcReports.FindTools().FfmpegPath is not { } ffmpeg)
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-output-fault-");
        try
        {
            const int width = 128, height = 96, frameTicks = 400000;
            const string fault = "Injected media write failure";
            var bitmap = new byte[40];
            BinaryPrimitives.WriteInt32LittleEndian(bitmap, 40);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), width);
            BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), height);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(12), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(14), 16);
            "UYVY"u8.CopyTo(bitmap.AsSpan(16));
            var video = new NativeVideoTrack(bitmap, width, height, frameTicks, 0, null);
            var path = Path.Combine(folder.FullName, "encoded.mkv");
            var partial = path + ".partial.mkv";
            var observed = new LiveMatroskaRecovery();
            using (var recorder = new LiveEncodedRecording(path, new(RecordingOutput.Ffv1), video, null, ffmpeg,
                beforeDiskWrite: () =>
                {
                    using var media = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    observed.Scan(media, media.Length);
                    if (observed.LastCompleteClusterTimestampMilliseconds is > 0)
                        throw new IOException(fault);
                    return Task.CompletedTask;
                }))
            {
                var frame = new byte[width * height * 2];
                var failure = Assert.Throws<IOException>(() =>
                {
                    for (var i = 0; i < 150; i++)
                    {
                        var start = (long)i * frameTicks;
                        recorder.Write(true, start, start + frameTicks, frame);
                    }
                    recorder.Finish();
                });
                Assert.Contains(fault, failure.Message, StringComparison.Ordinal);
            }
            Assert.False(File.Exists(path));
            using var checkpoint = JsonDocument.Parse(await File.ReadAllTextAsync(partial + ".checkpoint.json", TestContext.Current.CancellationToken));
            var report = checkpoint.RootElement;
            Assert.Equal(fault, report.GetProperty("error").GetString());
            Assert.Equal(observed.CompletePrefix, report.GetProperty("completeClusterBytes").GetInt64());
            Assert.Equal(observed.LastCompleteClusterTimestampMilliseconds,
                report.GetProperty("lastCompleteClusterTimestampMilliseconds").GetDouble());

            var recovered = Path.Combine(folder.FullName, "recovered.mkv");
            Assert.Equal(observed.CompletePrefix, await LiveMatroskaRecovery.RecoverAsync(partial, recovered, TestContext.Current.CancellationToken));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [Trait("Category", "FFmpegIntegration")]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportConflictKeepsTheActualTestSignalFileAcrossSubsequentRecordings(bool forceMatroska)
    {
        Assert.SkipWhen(QcReports.FindTools() is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var folder = Directory.CreateTempSubdirectory("capturerack-signal-conflict-");
        try
        {
            using var feed = new PreviewFeed();
            var recorder = new PreviewRecorder();
            using var input = new TestSignal.Session(TestSignalScenario.Normal, feed, recorder);
            input.Emit(0);
            DeckLinkClip Open(string label) => DeckLinkClip.Start(recorder, folder.FullName, label, DateTime.Now,
                TestSignal.PixelFormat, TestSignal.AudioFormat, 2, new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Pcm),
                ("Test signal", "Built-in", "Video", "PCM"));

            var clip = Open("conflict");
            if (forceMatroska)
                foreach (var ext in new[] { ".mov", ".mp4" })
                    File.WriteAllText(Path.ChangeExtension(clip.TargetPath, ext), "unrelated");
            string? selected = null;
            clip.Writer.ContainerAttempted += attempt =>
            {
                if (attempt.Status != NativeContainerStatus.Selected) return;
                selected = Path.ChangeExtension(clip.TargetPath, attempt.Container.ToLowerInvariant());
                File.WriteAllText(selected + ".encoding.json", "prior report");
            };
            for (var i = 1; i <= 5; i++) input.Emit(i);
            var failure = Assert.Throws<IOException>(() => clip.Finish(DateTimeOffset.UtcNow));
            Assert.NotNull(selected);
            Assert.Equal(forceMatroska, selected == clip.TargetPath);
            Assert.Equal(selected, clip.RetainedPath);
            Assert.Contains(selected, failure.Message);
            Assert.True(File.Exists(selected));
            Assert.True(File.Exists(clip.TargetPath + ".partial.mkv.checkpoint.json"));
            Assert.Equal("prior report", File.ReadAllText(selected + ".encoding.json"));
            Assert.True(input.Snapshot().CanStartRecording);

            var next = Open("next");
            input.Emit(6);
            var (saved, capture) = next.Finish(DateTimeOffset.UtcNow);
            Assert.Equal(saved, next.RetainedPath);
            Assert.Equal(1, capture.Expected.VideoFrames);
            Assert.True(File.Exists(saved + ".encoding.json"));
            Assert.NotEqual(saved, selected);
            Assert.Equal(selected, clip.RetainedPath);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void TestSignalMoviePublishConflictKeepsTheFinalizedStagingPath()
    {
        var folder = Directory.CreateTempSubdirectory("capturerack-signal-mov-conflict-");
        try
        {
            using var feed = new PreviewFeed();
            var recorder = new PreviewRecorder();
            using var input = new TestSignal.Session(TestSignalScenario.Normal, feed, recorder);
            input.Emit(0);
            var clip = DeckLinkClip.Start(recorder, folder.FullName, "collision", DateTime.Now,
                TestSignal.PixelFormat, TestSignal.AudioFormat, 2, new(), ("Test signal", "Built-in", "Video", "PCM"));
            input.Emit(1);
            File.WriteAllText(clip.TargetPath, "other movie");
            var error = Assert.Throws<IOException>(() => clip.Finish(DateTimeOffset.UtcNow));
            var retained = Assert.Single(folder.GetFiles("*.partial"));
            Assert.True(retained.Length > 0);
            Assert.Contains(retained.FullName, error.Message);
            Assert.Equal(retained.FullName, clip.RetainedPath);
            Assert.Equal("other movie", File.ReadAllText(clip.TargetPath));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public void EmptyTestSignalEncodeOnlyReleasesItsOwnReservationAndAllowsImmediateRetry()
    {
        Assert.SkipWhen(QcReports.FindTools() is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var folder = Directory.CreateTempSubdirectory("capturerack-empty-signal-");
        try
        {
            var path = Path.Combine(folder.FullName, "signal.mkv");
            var recorder = new PreviewRecorder();
            using var feed = new PreviewFeed();
            using var input = new TestSignal.Session(TestSignalScenario.Normal, feed, recorder);
            input.Emit(0);
            void Start() => recorder.Start(path, encoding: new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Pcm));

            Start();
            var checkpoint = path + ".partial.mkv.checkpoint.json";
            File.WriteAllText(checkpoint, "other report");
            Assert.Contains("no video frames", Assert.Throws<IOException>(() => recorder.Finish()).Message);
            Assert.Equal(checkpoint, Assert.Single(folder.GetFiles()).FullName);
            Assert.Equal("other report", File.ReadAllText(checkpoint));
            File.Delete(checkpoint);

            Start();
            input.Emit(1);
            var clip = recorder.Finish().Recording;
            Assert.NotNull(clip);
            Assert.Equal(1, clip.VideoFrames);
            Assert.True(clip.AudioSampleFrames > 0);
            Assert.True(File.Exists(clip.Path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [Trait("Category", "FFmpegIntegration")]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedOrPcmOnlyTestSignalEncodeRetainsThePartial(bool interrupted)
    {
        Assert.SkipWhen(QcReports.FindTools().FfmpegPath is null, "Requires FFmpeg.");
        var folder = Directory.CreateTempSubdirectory("capturerack-preserve-signal-");
        try
        {
            var path = Path.Combine(folder.FullName, "signal.mkv");
            var partial = path + ".partial.mkv";
            var recorder = new PreviewRecorder();
            using var feed = new PreviewFeed();
            using var input = new TestSignal.Session(TestSignalScenario.TimingFaults, feed, recorder);
            input.Emit(29);
            void Start() => recorder.Start(path, encoding: new(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Pcm));
            Start();
            if (!interrupted) input.Emit(30); // No video at this tick, but a complete PCM packet.
            Assert.Throws<IOException>(() => recorder.Finish(interrupted ? "Interrupted before delivery" : null));
            Assert.True(File.Exists(partial));
            Assert.False(File.Exists(path));
            var prior = File.ReadAllBytes(partial);
            Assert.Throws<IOException>(Start);
            Assert.Equal(prior, File.ReadAllBytes(partial));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public void EmptyHardwareEncoderKeepsItsPartial()
    {
        Assert.SkipWhen(QcReports.FindTools().FfmpegPath is null, "Requires FFmpeg.");
        var folder = Directory.CreateTempSubdirectory("capturerack-empty-hardware-");
        try
        {
            var path = Path.Combine(folder.FullName, "hardware.mkv");
            var mode = new VideoMode(0, "Synthetic 25p", 128, 96, 1, 25, 0x70726f67);
            using (var recorder = new MovRecording(path, mode, CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16,
                new(RecordingOutput.Ffv1)))
                Assert.Throws<IOException>(() => recorder.Finish());
            Assert.True(File.Exists(path + ".partial.mkv"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task DeckLinkInterruptedRecordingLeavesAnExplicitlyMarkedPartial()
    {
        if (QcReports.FindTools() is not (string, string ffprobe))
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-overrun-");
        try
        {
            var path = Path.Combine(folder.FullName, "capture.mkv");
            var recorder = new PreviewRecorder();
            using var input = new TestSignal.Session(TestSignalScenario.TimingFaults, new PreviewFeed(), recorder);
            input.Emit(0);
            recorder.Start(path, encoding: new(RecordingOutput.Ffv1));
            for (var frame = 1; frame <= 32; frame++)
            {
                await Task.Delay(34, TestContext.Current.CancellationToken);
                input.Emit(frame);
            }
            const string error = "Simulated encoder overload";
            Assert.Contains(error, Assert.Throws<IOException>(() => recorder.Finish(error)).Message);
            Assert.False(File.Exists(path));
            var partial = path + ".partial.mkv";
            Assert.Contains("ffv1", await Probe(ffprobe, partial));
            using var journal = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(partial + ".checkpoint.json", TestContext.Current.CancellationToken));
            Assert.Equal(error, journal.RootElement.GetProperty("error").GetString());
            Assert.Equal(31, journal.RootElement.GetProperty("captureVideoPackets").GetInt64());
            Assert.Equal(1, journal.RootElement.GetProperty("captureEstimatedMissingVideoFrames").GetInt64());
            Assert.Equal(31, journal.RootElement.GetProperty("videoFramesToEncoder").GetInt64());
            Assert.Equal(0, journal.RootElement.GetProperty("queueRejectedPackets").GetInt64());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task EncoderInputStallFillsTheDeckLinkQueueWithoutACaptureGap()
    {
        if (QcReports.FindTools().FfmpegPath is null)
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-encoder-input-stall-");
        try
        {
            var path = Path.Combine(folder.FullName, "capture.mkv");
            var mode = new VideoMode(0, "Synthetic 25p", 128, 96, 1, 25, 0x70726f67);
            using var entered = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            using var recorder = new MovRecording(path, mode, CapturePixelFormat.Uyvy, CaptureAudioFormat.Pcm16,
                new(RecordingOutput.Ffv1), beforeWrite: () =>
                {
                    if (entered.IsSet)
                        return;
                    entered.Set();
                    if (!resume.Wait(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("Test did not release the encoder.");
                });
            var source = new byte[128 * 96 * 2];
            var pin = GCHandle.Alloc(source, GCHandleType.Pinned);
            try
            {
                void Emit(int index) => recorder.SubmitVideo(pin.AddrOfPinnedObject(), 128, 96, 256, index, 1);
                Emit(0);
                Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                for (var index = 1; index <= 16; index++)
                    Emit(index);
                Assert.Contains("queue filled", Assert.Throws<IOException>(() => Emit(17)).Message);
                await Task.Delay(300, TestContext.Current.CancellationToken);
            }
            finally
            {
                resume.Set();
                pin.Free();
            }

            Assert.Throws<IOException>(() => recorder.Finish());
            Assert.False(File.Exists(path));
            using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(path + ".partial.mkv.checkpoint.json", TestContext.Current.CancellationToken));
            var report = journal.RootElement;
            ValidationEvidence.Save("exhausted-queue", report);
            Assert.Equal(18, report.GetProperty("captureVideoPackets").GetInt64());
            Assert.Equal(0, report.GetProperty("captureEstimatedMissingVideoFrames").GetInt64());
            Assert.Equal(16, report.GetProperty("queuePeakPackets").GetInt32());
            Assert.Equal(16 * source.Length, report.GetProperty("queuePeakBytes").GetInt64());
            Assert.Equal(1, report.GetProperty("queueRejectedVideoPackets").GetInt64());
            Assert.Equal(17, report.GetProperty("videoFramesToEncoder").GetInt64());
            Assert.True(report.GetProperty("longestEncoderWriteMilliseconds").GetDouble() >= 250);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task DetachedTestEncoderKeepsMetersLiveAndReservesTheClip(bool fail)
    {
        if (QcReports.FindTools().FfmpegPath is null) return;
        var folder = Directory.CreateTempSubdirectory("capturerack-detached-encoder-");
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var feed = new PreviewFeed();
            var recorder = new PreviewRecorder { ReadAudioFromUi = true };
            using var session = new TestSignal.Session(TestSignalScenario.Normal, feed, recorder, beforeWrite: () =>
            {
                if (!entered.TrySetResult()) return;
                if (!release.Task.Wait(TimeSpan.FromSeconds(20), token)) throw new TimeoutException();
                if (fail) throw new InvalidOperationException("Injected encoder failure");
            });
            session.Emit(0);
            var path = Path.Combine(folder.FullName, "first.mkv");
            var next = Path.Combine(folder.FullName, "second.mkv");
            var profile = new RecordingEncoding(RecordingOutput.Ffv1, AudioCodec: RecordingAudioCodec.Pcm);
            recorder.Start(path, encoding: profile);
            session.Emit(1);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var finish = Task.Run(() => recorder.Finish(), token);
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                while (!session.Snapshot(readAudio: false).CanStartRecording)
                    await Task.Delay(5, deadline.Token);
                session.Emit(2);
                await Task.Run(() =>
                {
                    Assert.NotNull(recorder.ReadAudioLevels());
                    Assert.Throws<InvalidOperationException>(() => recorder.Start(next, encoding: profile));
                    Assert.Throws<InvalidOperationException>(() => recorder.Finish());
                }, token).WaitAsync(deadline.Token);
                Assert.False(finish.IsCompleted);
                Assert.Equal(3, session.Snapshot(readAudio: false).VideoFrames);
            }
            finally
            {
                release.TrySetResult();
                await ((Task)finish).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            }
            if (fail)
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => finish);
                Assert.Equal("Injected encoder failure", error.Message);
                Assert.False(File.Exists(path));
            }
            else
            {
                var saved = (await finish).Recording!;
                Assert.Equal(1, saved.VideoFrames);
                Assert.Equal(1602, saved.AudioSampleFrames);
                Assert.True(File.Exists(saved.Path));
            }
            recorder.Start(next, encoding: profile);
            session.Emit(3);
            Assert.Equal(1, recorder.Finish().Recording!.VideoFrames);
        }
        finally
        {
            release.TrySetResult();
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(19, false)] // 634 ms at 30000/1001 fps spans the observed 624 ms stall.
    [InlineData(64, false)]
    [InlineData(65, false)]
    [InlineData(65, true)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task TestSignalEncoderStallKeepsCompletePairsAndAllowsAnotherClip(int queued, bool failDrain)
    {
        if (QcReports.FindTools() is not (string ffmpeg, string ffprobe))
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-encoder-pairs-");
        var cancellation = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var path = Path.Combine(folder.FullName, "stalled.mkv");
            var recorder = new PreviewRecorder();
            using var feed = new PreviewFeed();
            int writes = 0;
            using var session = new TestSignal.Session(TestSignalScenario.MultiChannel, feed, recorder, beforeWrite: () =>
            {
                entered.TrySetResult(Thread.CurrentThread.IsThreadPoolThread);
                if (!release.Task.Wait(TimeSpan.FromSeconds(30), cancellation))
                    throw new TimeoutException("The test did not release the encoder.");
                if (failDrain && ++writes == 17)
                    throw new IOException("Injected drain error");
            });
            session.Emit(0);
            recorder.Start(path, encoding: new(RecordingOutput.ProRes422Lt, AudioCodec: RecordingAudioCodec.Aac320));
            const int capacity = 64;
            int accepted = Math.Min(queued, capacity) + 1;
            bool overflow = queued > capacity;
            try
            {
                session.Emit(1);
                Assert.False(await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
                var pause = queued == 19 ? Task.Delay(624, cancellation) : Task.CompletedTask;
                for (int i = 1; i <= queued; i++)
                    session.Emit(i + 1);
                Assert.Equal(accepted - 1, recorder.PendingPackets);
                Assert.Equal(overflow, session.Snapshot().RecordingError is not null);
                await pause;
            }
            finally { release.TrySetResult(); }

            string report;
            string media;
            var written = failDrain ? 8 : accepted;
            if (overflow)
            {
                var reason = $"The recording write queue filled at input frame {accepted + 1}. Recording stopped.";
                Assert.Equal(reason, session.Snapshot().RecordingError);
                var failure = Assert.Throws<IOException>(() => recorder.Finish("Later stop"));
                Assert.StartsWith(reason, failure.Message);
                Assert.DoesNotContain("Later stop", failure.Message);
                if (failDrain) Assert.Contains("Injected drain error", failure.Message);
                Assert.False(File.Exists(path));
                string partial = path + ".partial.mkv";
                report = partial + ".checkpoint.json";
                media = Path.Combine(folder.FullName, "recovered.mkv");
                Assert.True(await LiveMatroskaRecovery.RecoverAsync(partial, media, cancellation) > 0);
                Assert.Equal(await HashDecoded(ffmpeg, partial), await HashDecoded(ffmpeg, media));
            }
            else
            {
                var clip = recorder.Finish().Recording!;
                Assert.Equal(accepted, clip.VideoFrames);
                Assert.Equal((accepted + 1) * 48000L * 1001 / 30000 - 1601, clip.AudioSampleFrames);
                media = clip.Path;
                report = media + ".encoding.json";
            }
            var count = await Run(ffprobe, "-v", "error", "-select_streams", "v:0", "-count_frames",
                "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", media);
            Assert.Equal(written.ToString(System.Globalization.CultureInfo.InvariantCulture), count.Trim().TrimEnd(','));
            using var journal = JsonDocument.Parse(await File.ReadAllBytesAsync(report, cancellation));
            var state = journal.RootElement;
            Assert.Equal(accepted - 1, state.GetProperty("queuePeakPackets").GetInt32());
            Assert.Equal(overflow ? 1 : 0, state.GetProperty("queueRejectedPackets").GetInt32());
            Assert.Equal(overflow ? 1 : 0, state.GetProperty("queueRejectedVideoPackets").GetInt32());
            Assert.Equal(queued + 1, state.GetProperty("captureVideoPackets").GetInt32());
            Assert.Equal(written, state.GetProperty("videoFramesToEncoder").GetInt32());
            Assert.Equal(written, state.GetProperty("audioPacketsToEncoder").GetInt32());
            if (overflow)
            {
                var error = state.GetProperty("error").GetString();
                Assert.StartsWith($"The recording write queue filled at input frame {accepted + 1}.", error);
                if (failDrain) Assert.Contains("Injected drain error", error);
            }
            ValidationEvidence.Save($"signal-encoder-{queued}" + (failDrain ? "-failed" : ""), state);

            var previous = session.Snapshot().VideoFrames;
            session.Emit(queued + 2);
            var current = session.Snapshot();
            Assert.True(current.CanStartRecording && current.VideoFrames > previous);
            Assert.Null(current.RecordingError);
            recorder.Start(Path.Combine(folder.FullName, "next.mkv"), encoding: new(RecordingOutput.Ffv1));
            for (var i = 3; i <= 12; ++i)
                session.Emit(queued + i);
            var next = recorder.Finish();
            Assert.Null(next.Error);
            Assert.Equal(10, next.Recording!.VideoFrames);
            Assert.Equal(10, next.AudioPackets);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    [Trait("Category", "FFmpegIntegration")]
    public async Task ASoftwareEncoderFailureDoesNotStopDeckLinkPreview()
    {
        if (QcReports.FindTools().FfmpegPath is null)
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-failed-encoder-");
        try
        {
            var path = Path.Combine(folder.FullName, "capture.mkv");
            var feed = new PreviewFeed();
            var recorder = new PreviewRecorder();
            using var input = new TestSignal.Session(TestSignalScenario.Normal, feed, recorder);
            input.Emit(0);
            // Syntactically valid, but rejected by x264 when the encoder opens.
            recorder.Start(path, encoding: new(RecordingOutput.H264, 500, "9.9"));
            string? failure = null;
            for (var i = 1; i <= 50 && failure is null; i++)
            {
                await Task.Delay(34, TestContext.Current.CancellationToken);
                input.Emit(i);
                var stats = input.Snapshot();
                Assert.Null(stats.Error);
                failure = stats.RecordingError;
            }
            Assert.NotNull(failure);
            Assert.Throws<IOException>(() => recorder.Finish());
            var before = input.Snapshot().VideoFrames;
            input.Emit(51);
            var current = input.Snapshot();
            Assert.Null(current.Error);
            Assert.True(current.CanStartRecording);
            Assert.True(current.VideoFrames > before);
            Assert.False(File.Exists(path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(RecordingOutput.Ffv1, false, "ffv1,yuv422p10le,bt")]
    [InlineData(RecordingOutput.H265, true, "hevc,yuv420p,progressive")]
    [InlineData(RecordingOutput.ProRes422Lt, false, "prores,yuv422p10le,bt", RecordingAudioCodec.Aac320)]
    [InlineData(RecordingOutput.ProRes422, false, "prores,yuv422p10le,bt", RecordingAudioCodec.Mp2384)]
    [Trait("Category", "FFmpegIntegration")]
    public async Task EncodesTheDeckLinkTestSignalWithExpectedScanAndAudioCount(RecordingOutput output,
        bool deinterlace, string expectedVideo, RecordingAudioCodec? audioCodec = null)
    {
        if (QcReports.FindTools() is not (string ffmpeg, string ffprobe))
            return;
        var folder = Directory.CreateTempSubdirectory("capturerack-live-decklink-");
        try
        {
            var path = Path.Combine(folder.FullName, "encoded.mkv");
            var recorder = new PreviewRecorder();
            using var session = new TestSignal.Session(TestSignalScenario.Normal, new PreviewFeed(), recorder);
            session.Emit(0);
            var started = recorder.Start(path, encoding: new(output, Deinterlace: deinterlace, AudioCodec: audioCodec));
            await EmitClip(session, recorder);
            var stats = recorder.Finish();
            path = stats.Recording!.Path;
            Assert.Equal(45, stats.Recording!.VideoFrames);
            var streams = await Probe(ffprobe, path);
            Assert.Contains(expectedVideo, streams);
            Assert.Contains(audioCodec switch { RecordingAudioCodec.Aac320 => "aac", RecordingAudioCodec.Mp2384 => "mp2", _ => output == RecordingOutput.Ffv1 ? "flac" : "pcm_s16le" }, streams);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var log = CaptureQcLog.Create(stats, started, DateTimeOffset.UtcNow,
                "CaptureRack test signal", "Built-in", "SD interlaced test pattern", "Stereo test tone");
            var qc = await QcReports.RunAsync(path, log, cancellation: timeout.Token, stageChanged: stage =>
            {
                if (stage == QcStage.Analyzing)
                {
                    using var sidecar = JsonDocument.Parse(File.ReadAllText(path + ".encoding.json"));
                    Assert.Equal(45, sidecar.RootElement.GetProperty("decodedVideoFrames").GetInt64());
                }
            });
            Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
            Assert.Equal(45, qc.DecodedVideoFrames);
            Assert.InRange(qc.DecodedAudioSampleFrames!.Value, 72072, 72072 + (audioCodec switch { RecordingAudioCodec.Aac320 => 2047, RecordingAudioCodec.Mp2384 => 1151 + RecordingEncoding.Mp2DelaySamples, _ => 0 }));
            var reportPath = path + ".encoding.json";
            var originalReport = await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken);
            using var encodingReport = JsonDocument.Parse(originalReport);
            var report = encodingReport.RootElement;
            Assert.Equal("completed", report.GetProperty("decodeStatus").GetString());
            Assert.Equal(45, report.GetProperty("decodedVideoFrames").GetInt64());
            Assert.Equal(qc.DecodedAudioSampleFrames, report.GetProperty("decodedAudioSampleFrames").GetInt64());
            Assert.Equal(45, report.GetProperty("videoFramesToEncoder").GetInt64());
            Assert.Equal(45, report.GetProperty("captureVideoPackets").GetInt64());
            Assert.Equal(0, report.GetProperty("captureEstimatedMissingVideoFrames").GetInt64());
            Assert.True(report.GetProperty("queuePeakBytes").GetInt64() > 0);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Equal(QcStatus.Cancelled, (await QcReports.RunAsync(path, cancellation: cancelled.Token)).Status);
            Assert.Equal(originalReport, await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken));
            if (output == RecordingOutput.Ffv1)
            {
                var rerun = await QcReports.RunAsync(path, log, cancellation: timeout.Token);
                Assert.True(rerun.Status == QcStatus.Passed, rerun.Summary);
                Assert.Equal(45, rerun.DecodedVideoFrames);
                Assert.Equal(originalReport, await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken));
            }

            if (output == RecordingOutput.Ffv1)
            {
                var nativePath = Path.Combine(folder.FullName, "device-original.mov");
                var nativeRecorder = new PreviewRecorder();
                using var native = new TestSignal.Session(TestSignalScenario.Normal, new PreviewFeed(), nativeRecorder);
                native.Emit(0);
                nativeRecorder.Start(nativePath);
                await EmitClip(native, nativeRecorder);
                nativeRecorder.Finish();
                Assert.Equal(await HashDecoded(ffmpeg, nativePath), await HashDecoded(ffmpeg, path));

                await File.WriteAllBytesAsync(path, [0, 1, 2, 3], TestContext.Current.CancellationToken);
                var failedRerun = await QcReports.RunAsync(path, cancellation: timeout.Token);
                Assert.Equal(QcStatus.Failed, failedRerun.Status);
                Assert.Null(failedRerun.DecodedVideoFrames);
                Assert.Equal(originalReport, await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task EmitClip(TestSignal.Session session, PreviewRecorder recorder)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        for (int frame = 1; frame <= 45; frame++)
        {
            while (recorder.PendingPackets > 4)
                await Task.Delay(5, deadline.Token);
            session.Emit(frame);
        }
    }

    [Theory]
    [InlineData("mp2")]
    [InlineData("aac")]
    public async Task Mpeg2Mp4KeepsPlayableAudioIncludingEncoderTrim(string codec)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (string, string), "Requires FFmpeg and FFprobe.");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var staging = Path.Combine(folder.FullName, "staging.mkv");
            await Run(tools.FfmpegPath!, "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=128x96:r=25",
                "-f", "lavfi", "-i", "sine=sample_rate=48000", "-t", "1", "-c:v", "mpeg2video", "-c:a", codec, staging);
            Task<string> PlayableAudio(string path) => Run(tools.FfmpegPath!, "-v", "error", "-c:a", codec, "-i", path,
                "-map", "0:a", "-c:a", "pcm_s32le", "-f", "hash", "-");
            var expected = await PlayableAudio(staging);
            var published = await NativeRecordingContainer.FinalizeAsync(staging, Path.Combine(folder.FullName, "clip.mkv"),
                false, tools, mpeg2: true);
            Assert.Equal(".mp4", Path.GetExtension(published));
            Assert.Equal(expected, await PlayableAudio(published));
        }
        finally { folder.Delete(true); }
    }

    private static async Task<string> Probe(string executable, string path)
        => await Run(executable, "-v", "error", "-show_entries",
            "stream=codec_name,field_order,pix_fmt,bits_per_raw_sample", "-of", "csv=p=0", path);

    private static async Task<string> HashDecoded(string ffmpeg, string path)
    {
        var output = await Run(ffmpeg, "-v", "error", "-apply_cropping", "0", "-i", path,
            "-map", "0:v:0", "-map", "0:a:0", "-fps_mode", "passthrough", "-c:v", "rawvideo", "-pix_fmt", "yuv422p10le",
            "-c:a", "pcm_s16le", "-f", "streamhash", "-hash", "sha256", "pipe:1");
        return Assert.IsType<string>(NativeRecordingContainer.ParseStreamHashes(output, 2));
    }

    private static async Task<string> Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var diagnostics = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.ExitCode == 0, await diagnostics);
        return await output;
    }
}
