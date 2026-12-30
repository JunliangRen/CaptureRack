using System.Text.Json;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.TestSignals;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalEncodedSessionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("capturerack-encoded-session-");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    public static bool HasMediaTools => QcReports.FindTools() is (not null, not null);

    public void Dispose() => directory.Delete(recursive: true);

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodedAndRawClipsSharePreviewAndUseTheirOwnMediaAndReports()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.MultiChannel);
        var firstFrame = await NextPicture(session);
        var requested = Path.Combine(directory.FullName, "八声道.mkv");
        var earlierMedia = Path.ChangeExtension(requested, ".mov");
        var earlierLog = Path.ChangeExtension(requested, ".capture.json");
        await File.WriteAllTextAsync(earlierMedia, "earlier clip", Cancellation);
        await File.WriteAllTextAsync(earlierLog, "earlier QC", Cancellation);
        var encoded = session.StartRecording(requested, RecordingOutput.Ffv1);
        Assert.False(session.CanStartRecording);
        Assert.Throws<InvalidOperationException>(() => session.StartRecording(Path.Combine(directory.FullName, "busy.mov")));
        await Until(() => encoded.VideoFrames >= 6);
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.True(File.Exists(clip.Path));
        Assert.Equal(clip.Path, encoded.RetainedPath);
        Assert.Equal(Path.GetFileNameWithoutExtension(requested), Path.GetFileNameWithoutExtension(clip.Path));
        Assert.Equal(8, clip.Capture.Expected.AudioChannels);
        Assert.Equal(16, clip.Capture.Expected.AudioBits);
        Assert.Equal(clip.Capture.Expected.VideoFrames, clip.Capture.AudioPackets);
        Assert.Equal(0, clip.Capture.MissingVideoFrames);
        Assert.Null(clip.Capture.CaptureError);

        // QC follows the selected container while the next segment receives its own samples.
        var checking = clip.RunQcAsync(Cancellation);
        var raw = session.StartRecording(Path.Combine(directory.FullName, "raw.mov"));
        await Until(() => raw.VideoFrames >= 3);
        var next = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        var report = await checking;
        Assert.True(report.Status == QcStatus.Passed, report.Summary);
        Assert.Equal(clip.Capture.Expected.VideoFrames, report.DecodedVideoFrames);
        Assert.Equal(clip.Capture.Expected.AudioSampleFrames, report.DecodedAudioSampleFrames);
        Assert.True(File.Exists(report.CaptureLog));
        Assert.Equal(Path.Combine(directory.FullName, "八声道-qc2.capture.json"), report.CaptureLog);
        Assert.Equal("earlier clip", await File.ReadAllTextAsync(earlierMedia, Cancellation));
        Assert.Equal("earlier QC", await File.ReadAllTextAsync(earlierLog, Cancellation));
        using var encoding = JsonDocument.Parse(await File.ReadAllBytesAsync(clip.Path + ".encoding.json", Cancellation));
        Assert.Equal("Ffv1", encoding.RootElement.GetProperty("codec").GetString());
        Assert.Equal("pcm", encoding.RootElement.GetProperty("audioCodec").GetString());
        Assert.Equal(report.DecodedVideoFrames, encoding.RootElement.GetProperty("decodedVideoFrames").GetInt64());
        Assert.True(await NextPicture(session) > firstFrame);
        Assert.True(session.AudioLevels!.LeftPeak > 0);

        Assert.Equal(raw.Path, next.Path);
        Assert.Equal(next.Capture.Expected.VideoFrames, next.Capture.AudioPackets);
        Assert.Null(next.Capture.CaptureError);
        Assert.False(File.Exists(next.Path + ".encoding.json"));
        Assert.True(session.CanStartRecording);
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodedQueueOverflowRetainsOnlyItsPrefixAndPreviewCanRecordAgain()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var requested = Path.Combine(directory.FullName, "overflow.mkv");
        using var release = new ManualResetEventSlim();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = session.StartRecording(1, () => TestSignalRecording.OpenEncoded(requested, TestSignalScenario.Normal, () =>
        {
            writing.TrySetResult();
            if (!release.Wait(Timeout, Cancellation))
                throw new TimeoutException("The encoder test gate timed out.");
        }));
        try
        {
            await writing.Task.WaitAsync(Timeout, Cancellation);
            var blockedAt = await NextPicture(session);
            PreviewFrame? picture = null;
            await Until(() => session.TryTakeLatest(ref picture) && picture!.SourceTag is long at && at > blockedAt + 4);
            Assert.False(handle.Completion.IsCompleted);
            Assert.True(session.AudioLevels!.LeftPeak > 0);
        }
        finally
        {
            release.Set();
            try { await session.StopRecordingAsync().WaitAsync(Timeout, CancellationToken.None); }
            catch (IOException) { } // The overflow is asserted below, after the worker releases the gate.
        }

        var error = await Assert.ThrowsAsync<IOException>(() => handle.Completion.WaitAsync(Timeout, Cancellation));
        var prefix = requested + ".partial.mkv";
        Assert.Contains("queue filled", error.Message);
        Assert.Equal(prefix, handle.RetainedPath);
        Assert.Contains(prefix, error.Message);
        Assert.True(new FileInfo(prefix).Length > 0);
        Assert.False(File.Exists(requested));
        using var checkpoint = JsonDocument.Parse(await File.ReadAllBytesAsync(prefix + ".checkpoint.json", Cancellation));
        var state = checkpoint.RootElement;
        Assert.Equal(1, state.GetProperty("queueRejectedPackets").GetInt32());
        Assert.Equal(1, state.GetProperty("queueRejectedVideoPackets").GetInt32());
        Assert.Equal(handle.VideoFrames, state.GetProperty("videoFramesToEncoder").GetInt64());
        Assert.InRange(handle.VideoFrames, 1, 2);
        Assert.True(state.GetProperty("completeClusterBytes").GetInt64() > 0);

        var next = session.StartRecording(Path.Combine(directory.FullName, "next.mkv"), RecordingOutput.Ffv1);
        await Until(() => next.VideoFrames >= 3);
        var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Null(saved.Capture.CaptureError);
        Assert.True(File.Exists(saved.Path + ".encoding.json"));
        Assert.True(session.CanStartRecording);
    }

    [Theory(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedFramePrecedesALaterEncoderFailureInTheErrorAndCheckpoint(bool pcmFailure)
    {
        const TestSignalScenario scenario = TestSignalScenario.Normal;
        var source = new TestSignalGenerator(scenario);
        var path = Path.Combine(directory.FullName, "two-errors.mkv");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var destination = TestSignalRecording.OpenEncoded(path, scenario, () =>
        {
            entered.TrySetResult();
            if (!release.Task.Wait(Timeout, Cancellation)) throw new TimeoutException();
            if (++calls == (pcmFailure ? 4 : 3)) throw new IOException("Second write failed");
        });
        var clip = new TestSignalRecording(destination, scenario, TimeSpan.Zero, false, 1);
        try
        {
            source.Render(1);
            clip.Offer(source);
            await entered.Task.WaitAsync(Timeout, Cancellation);
            for (var i = 2; i <= 5; ++i)
            {
                source.Render(i);
                clip.Offer(source);
            }
        }
        finally { release.TrySetResult(); }

        var failure = await Assert.ThrowsAsync<IOException>(() => clip.Complete("Later stop").WaitAsync(Timeout, Cancellation));
        Assert.StartsWith("The recording write queue filled at input frame 3.", failure.Message);
        Assert.Contains("Second write failed", failure.Message);
        Assert.Contains(destination.Staging, failure.Message);
        Assert.DoesNotContain("Later stop", failure.Message);
        Assert.Null(clip.PublishedPath);
        Assert.Equal(1, clip.VideoFrames);
        Assert.Equal(1602, clip.AudioSampleFrames);
        using var report = JsonDocument.Parse(await File.ReadAllBytesAsync(destination.Staging + ".checkpoint.json", Cancellation));
        var checkpoint = report.RootElement;
        Assert.Equal(failure.Message, checkpoint.GetProperty("error").GetString());
        Assert.Equal(1, checkpoint.GetProperty("queueRejectedPackets").GetInt32());
        Assert.Equal(pcmFailure ? 2 : 1, checkpoint.GetProperty("videoFramesToEncoder").GetInt32());
        Assert.Equal(1, checkpoint.GetProperty("audioPacketsToEncoder").GetInt32());
    }

    [Theory(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(19, false)] // 634 ms of incoming signal covers the observed 602 ms encoder stall.
    [InlineData(33, false)] // First rejected pair in the Apple Silicon concurrent-QC capture.
    [InlineData(TestSignalMonitorSession.EncodedQueueCapacity, false)]
    [InlineData(TestSignalMonitorSession.EncodedQueueCapacity + 1, true)]
    public async Task ProResStallPreservesTheAcceptedVideoAndAudioPackets(int queuedFrames, bool overflow)
    {
        const TestSignalScenario scenario = TestSignalScenario.MultiChannel;
        var profile = new RecordingEncoding(RecordingOutput.ProRes422Lt, AudioCodec: RecordingAudioCodec.Aac320);
        var source = new TestSignalGenerator(scenario);
        source.Render(0);
        var path = Path.Combine(directory.FullName, "stalled.mkv");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destination = TestSignalRecording.OpenEncoded(path, scenario, () =>
        {
            entered.TrySetResult(Thread.CurrentThread.IsThreadPoolThread);
            if (!release.Task.Wait(Timeout, Cancellation))
                throw new TimeoutException("The simulated encoder stall was not released.");
        }, profile);
        var recording = new TestSignalRecording(destination, scenario, source.Elapsed, source.NoInput,
            TestSignalMonitorSession.EncodedQueueCapacity);
        try
        {
            source.Render(1);
            recording.Offer(source);
            Assert.False(await entered.Task.WaitAsync(Timeout, Cancellation));
            // Advance the source clock deterministically while the first packet is in flight.
            for (int i = 2; i <= queuedFrames + 1; ++i)
            {
                source.Render(i);
                recording.Offer(source);
            }
        }
        finally
        {
            release.TrySetResult();
            try { await recording.Complete().WaitAsync(Timeout, CancellationToken.None); }
            catch (IOException) when (overflow) { } // Assert the exact failure and prefix below.
        }

        int accepted = 1 + Math.Min(queuedFrames, TestSignalMonitorSession.EncodedQueueCapacity);
        string media;
        string report;
        if (overflow)
        {
            var error = await Assert.ThrowsAsync<IOException>(() => recording.Completion);
            Assert.Contains($"queue filled at input frame {accepted + 1}", error.Message);
            media = destination.Staging;
            report = media + ".checkpoint.json";
            Assert.Null(recording.PublishedPath);
        }
        else
        {
            var clip = await recording.Completion;
            var qc = await clip.RunQcAsync(Cancellation);
            Assert.True(qc.Status == QcStatus.Passed, qc.Summary);
            Assert.Equal(accepted, qc.DecodedVideoFrames);
            media = clip.Path;
            report = media + ".encoding.json";
        }
        Assert.Equal(accepted, recording.VideoFrames);
        Assert.Equal((accepted + 1) * 48000L * 1001 / 30000 - 48000L * 1001 / 30000, recording.AudioSampleFrames);
        using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(report, Cancellation));
        Assert.Equal(accepted - 1, data.RootElement.GetProperty("queuePeakPackets").GetInt32());
        Assert.Equal(overflow ? 1 : 0, data.RootElement.GetProperty("queueRejectedPackets").GetInt32());

        // Build a reference from the same generator indices, pacing input by the actual writer.
        var baseline = TestSignalRecording.OpenEncoded(Path.Combine(directory.FullName, "reference.mkv"), scenario, encoding: profile);
        var reference = new TestSignalRecording(baseline, scenario, TimeSpan.Zero, false, 1);
        try
        {
            for (int i = 1; i <= accepted; ++i)
            {
                source.Render(i);
                reference.Offer(source);
                await Until(() => reference.VideoFrames == i || reference.Completion.IsCompleted);
                if (reference.Completion.IsCompleted) await reference.Completion;
            }
        }
        finally { await reference.Complete().WaitAsync(Timeout, CancellationToken.None); }
        // The recoverable prefix is Matroska, while the reference may be remuxed to MOV.
        // Compare ordered elementary packet hashes per stream across container time bases.
        foreach (var stream in new[] { "v:0", "a:0" })
            Assert.Equal(await PacketHashes((await reference.Completion).Path, stream), await PacketHashes(media, stream));
    }

    private static async Task<string[]> PacketHashes(string path, string stream)
    {
        var start = new System.Diagnostics.ProcessStartInfo(QcReports.FindTools().FfprobePath!)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-v", "error", "-select_streams", stream, "-show_packets", "-show_data_hash",
                 "sha256", "-show_entries", "packet=data_hash", "-of", "json", path })
            start.ArgumentList.Add(arg);
        using var probe = System.Diagnostics.Process.Start(start)!;
        using var json = await JsonDocument.ParseAsync(probe.StandardOutput.BaseStream, cancellationToken: Cancellation);
        await probe.WaitForExitAsync(Cancellation);
        Assert.Equal(0, probe.ExitCode);
        var packets = json.RootElement.GetProperty("packets").EnumerateArray().Select(p => p.GetProperty("data_hash").GetString()!).ToArray();
        Assert.NotEmpty(packets);
        return packets;
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EncodingReportFailureStillIdentifiesThePublishedMedia()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "report-failure.mkv");
        var encoded = session.StartRecording(path, RecordingOutput.Ffv1);
        encoded.ContainerAttempted += attempt =>
        {
            if (attempt.Status == NativeContainerStatus.Selected)
                File.WriteAllText(Path.ChangeExtension(path, attempt.Container.ToLowerInvariant()) + ".encoding.json", "earlier report");
        };
        await Until(() => encoded.VideoFrames >= 3);
        var error = await Assert.ThrowsAsync<IOException>(() => session.StopRecordingAsync().WaitAsync(Timeout, Cancellation));
        var saved = Assert.IsType<string>(encoded.PublishedPath);
        Assert.Equal(saved, encoded.RetainedPath);
        Assert.True(File.Exists(saved));
        Assert.Contains(saved, error.Message);
        Assert.Equal("earlier report", await File.ReadAllTextAsync(saved + ".encoding.json", Cancellation));
        Assert.True(File.Exists(path + ".partial.mkv.checkpoint.json"));
        Assert.True(session.CanStartRecording);
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task UnexpectedEncoderExitAllowsANewClipOnTheSameReceiver()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        var before = await NextPicture(session);
        var path = Path.Combine(directory.FullName, "encoder-exit.mkv");
        var destination = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
        var encoded = session.StartRecording(16, () => destination);
        await Until(() => encoded.VideoFrames >= 3);
        destination.Encoder!.AbortEncoder();
        var error = await Assert.ThrowsAsync<IOException>(() => encoded.Completion.WaitAsync(Timeout, Cancellation));
        Assert.Contains(destination.Staging, error.Message);
        Assert.False(File.Exists(path));
        Assert.True(session.CanStartRecording);
        Assert.True(await NextPicture(session) > before);

        var next = session.StartRecording(Path.Combine(directory.FullName, "after-exit.mov"));
        await Until(() => next.VideoFrames >= 3);
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Null(clip.Capture.CaptureError);
        Assert.True(File.Exists(clip.Path));
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task LosingAnEncodedStartReleasesItsPartialAndPreservesTheWinningClip()
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var path = Path.Combine(directory.FullName, "lost.mkv");
        var partial = path + ".partial.mkv";
        using var release = new ManualResetEventSlim();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var competing = Task.Run(() => session.StartRecording(16, () =>
        {
            var file = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
            opened.TrySetResult();
            if (!release.Wait(Timeout))
            {
                file.DiscardUnstarted();
                throw new TimeoutException("Opening the competing clip timed out.");
            }
            return file;
        }), Cancellation);
        try
        {
            await opened.Task.WaitAsync(Timeout, Cancellation);
            var winner = session.StartRecording(Path.Combine(directory.FullName, "winner.mov"));
            await Until(() => winner.VideoFrames >= 2);
            // A never-started encoder has no checkpoint. Preserve a file created separately during the race.
            var checkpoint = partial + ".checkpoint.json";
            await File.WriteAllTextAsync(checkpoint, "keep", Cancellation);
            release.Set();
            await Assert.ThrowsAsync<InvalidOperationException>(() => competing.WaitAsync(Timeout, Cancellation));
            Assert.False(File.Exists(partial));
            Assert.Equal("keep", await File.ReadAllTextAsync(checkpoint, Cancellation));
            var saved = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
            Assert.Equal(winner.Path, saved.Path);
            Assert.True(File.Exists(saved.Path));
            Assert.Null(saved.Capture.CaptureError);
        }
        finally
        {
            release.Set();
            try { await competing.WaitAsync(Timeout, CancellationToken.None); }
            catch (InvalidOperationException) { } // Stop accessing the gate before leaving this test.
        }
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EmptyEncodedSegmentReleasesItsReservedFilename()
    {
        var path = Path.Combine(directory.FullName, "empty.mkv");
        // Exercise both immediate stop and a stop after the child has begun reading its pipe.
        for (int retry = 0; retry < 8; retry++)
        {
            var destination = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
            var recording = new TestSignalRecording(destination, TestSignalScenario.Normal, TimeSpan.Zero, false, 16);
            if (retry % 2 != 0) await Task.Delay(40, Cancellation);
            await Assert.ThrowsAsync<InvalidOperationException>(() => recording.Complete().WaitAsync(Timeout, Cancellation));
            Assert.Empty(directory.GetFiles());
            Assert.Null(recording.RetainedPath);
        }
    }

    [Fact(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    public async Task EarlyEncoderExitIsNotAnEmptyStop()
    {
        var path = Path.Combine(directory.FullName, "exit.mkv");
        var file = TestSignalRecording.OpenEncoded(path, TestSignalScenario.Normal);
        var encoder = file.Encoder!;
        var recording = new TestSignalRecording(file, TestSignalScenario.Normal, TimeSpan.Zero, false, 16);
        try
        {
            encoder.AbortEncoder();
            await encoder.OutputEnded.WaitAsync(Timeout, Cancellation);
        }
        finally
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                recording.Complete().WaitAsync(Timeout, CancellationToken.None));
            Assert.Contains(file.Staging, error.Message);
            Assert.True(File.Exists(file.Staging));
            Assert.Null(recording.PublishedPath);
        }
    }

    [Theory(Skip = "The live encoder requires FFmpeg.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedOrPcmOnlyEncodeKeepsThePartial(bool interrupted)
    {
        const TestSignalScenario scenario = TestSignalScenario.TimingFaults;
        var path = Path.Combine(directory.FullName, "interrupted.mkv");
        var destination = TestSignalRecording.OpenEncoded(path, scenario);
        var recording = new TestSignalRecording(destination, scenario, TimeSpan.Zero, false, 16);
        if (!interrupted)
        {
            var source = new TestSignalGenerator(scenario);
            source.Render(30);
            Assert.False(source.HasVideo);
            recording.Offer(source);
        }
        await Assert.ThrowsAsync<IOException>(() =>
            recording.Complete(interrupted ? "Interrupted before delivery" : null).WaitAsync(Timeout, Cancellation));
        Assert.Equal(0, recording.VideoFrames);
        Assert.Equal(!interrupted, recording.AudioSampleFrames > 0);
        Assert.Null(recording.PublishedPath);
        Assert.True(File.Exists(destination.Staging));
        Assert.Throws<IOException>(() => TestSignalRecording.OpenEncoded(path, scenario));
    }

    [Theory(Skip = "FFmpeg and FFprobe are required.", SkipUnless = nameof(HasMediaTools))]
    [InlineData(RecordingOutput.Ffv1, RecordingAudioCodec.Flac8, "ffv1", "flac", false)]
    [InlineData(RecordingOutput.ProRes422Lt, RecordingAudioCodec.Aac320, "prores", "aac", false)]
    [InlineData(RecordingOutput.ProRes422, RecordingAudioCodec.Pcm, "prores", "pcm_s16le", false)]
    [InlineData(RecordingOutput.Mpeg2, RecordingAudioCodec.Mp2384, "mpeg2video", "mp2", false)]
    [InlineData(RecordingOutput.H264, RecordingAudioCodec.Pcm, "h264", "pcm_s16le", false)]
    [InlineData(RecordingOutput.H265, RecordingAudioCodec.Pcm, "hevc", "pcm_s16le", true)]
    [InlineData(RecordingOutput.Av1, RecordingAudioCodec.Pcm, "av1", "pcm_s16le", true)]
    public async Task SelectedProfileIsUsedForPublishedTracksAndQc(RecordingOutput output, RecordingAudioCodec audio,
        string videoName, string audioName, bool filter)
    {
        await using var session = TestSignalMonitorSession.Start(TestSignalScenario.Normal);
        await NextPicture(session);
        var config = new RecordingEncoding(output, RecordingEncoding.HasVideoBitrate(output) ? 5000 : null,
            Deinterlace: filter, AudioCodec: audio);
        var path = Path.Combine(directory.FullName, config.FileTag + ".mkv");
        TestSignalRecording recording;
        try { recording = session.StartRecording(path, config); }
        catch (NotSupportedException ex) when (ex.Message.StartsWith("This FFmpeg installation does not provide", StringComparison.Ordinal))
        {
            // Minimal distributions can omit optional encoders. Refuse before opening the destination.
            Assert.Empty(directory.GetFiles());
            Assert.True(session.CanStartRecording);
            // Verify the same tool independently before accepting the capability-specific outcome.
            var list = await NativeRecordingContainer.ReadEncoderListAsync(QcReports.FindTools().FfmpegPath!);
            string expected = output switch
            {
                RecordingOutput.H264 => "libx264",
                RecordingOutput.H265 => "libx265",
                RecordingOutput.Av1 => "libsvtav1",
                _ => throw new InvalidOperationException(ex.Message, ex)
            };
            Assert.Contains($" {expected} encoder", ex.Message);
            Assert.DoesNotContain($" {expected} ", list);
            return;
        }
        await Until(() => recording.VideoFrames >= 16 || recording.Completion.IsCompleted);
        if (recording.Completion.IsCompleted) await recording.Completion;
        var clip = await session.StopRecordingAsync().WaitAsync(Timeout, Cancellation);
        Assert.Null(clip.Capture.CaptureError);
        Assert.Equal(filter ? "progressive" : "bt", clip.Capture.Expected.FieldOrder);
        var result = await clip.RunQcAsync(Cancellation);
        Assert.True(result.Status == QcStatus.Passed, result.Summary);
        Assert.Equal(clip.Capture.Expected.VideoFrames, result.DecodedVideoFrames);

        using var encoding = JsonDocument.Parse(await File.ReadAllBytesAsync(clip.Path + ".encoding.json", Cancellation));
        Assert.Equal(output.ToString(), encoding.RootElement.GetProperty("codec").GetString());
        Assert.Equal(filter, encoding.RootElement.GetProperty("deinterlaced").GetBoolean());
        Assert.Equal(config.VideoKbps, encoding.RootElement.GetProperty("VideoKbps").Deserialize<int?>());
        var start = new System.Diagnostics.ProcessStartInfo(QcReports.FindTools().FfprobePath!)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-of", "json", clip.Path })
            start.ArgumentList.Add(arg);
        using var probe = System.Diagnostics.Process.Start(start)!;
        using var media = await JsonDocument.ParseAsync(probe.StandardOutput.BaseStream, cancellationToken: Cancellation);
        await probe.WaitForExitAsync(Cancellation);
        Assert.Equal(0, probe.ExitCode);
        var tracks = media.RootElement.GetProperty("streams");
        if (output == RecordingOutput.Mpeg2)
            Assert.True(Path.GetExtension(clip.Path) == ".mp4",
                $"Expected MPEG-2 in MP4. Container attempts: {encoding.RootElement.GetProperty("containerAttempts")}");
        Assert.Equal(videoName, tracks[0].GetProperty("codec_name").GetString());
        var audioCodecName = tracks[1].GetProperty("codec_name").GetString();
        if (output == RecordingOutput.Mpeg2 && audio == RecordingAudioCodec.Mp2384)
            Assert.Contains(audioCodecName, new[] { "mp2", "mp3" }); // FFprobe labels either layer as MPEG audio in MP4.
        else
            Assert.Equal(audioName, audioCodecName);
        Assert.Equal(2, tracks[1].GetProperty("channels").GetInt32());
        if (output == RecordingOutput.H264) Assert.Equal("yuv422p", tracks[0].GetProperty("pix_fmt").GetString());
        if (audio == RecordingAudioCodec.Mp2384)
            Assert.Equal("384000", tracks[1].GetProperty("bit_rate").GetString());
        if (output is RecordingOutput.ProRes422 or RecordingOutput.ProRes422Lt)
            Assert.Equal(output == RecordingOutput.ProRes422 ? "Standard" : "LT", tracks[0].GetProperty("profile").GetString());
    }

    [Fact]
    public void PreflightRequiresExactEncoderNamesAndAcceptsPcmCopy()
    {
        const string listing = " V....D ffv1 FFV1 encoder\n A....D aac AAC encoder\n V....D libx264rgb RGB encoder";
        LiveEncodedRecording.VerifyEncoders(["-c:v", "ffv1", "-c:a", "copy"], listing);
        LiveEncodedRecording.VerifyEncoders(["-c:v", "ffv1", "-c:a", "aac"], listing);
        Assert.Contains("libx264", Assert.Throws<NotSupportedException>(() =>
            LiveEncodedRecording.VerifyEncoders(["-c:v", "libx264"], listing)).Message);
        Assert.Contains("mp2", Assert.Throws<NotSupportedException>(() =>
            LiveEncodedRecording.VerifyEncoders(["-c:a", "mp2"], listing)).Message);
    }

    private static async Task<long> NextPicture(TestSignalMonitorSession session)
    {
        PreviewFrame? frame = null;
        await Until(() => session.TryTakeLatest(ref frame));
        return Assert.IsType<long>(frame!.SourceTag);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(Timeout);
        while (!condition())
            await Task.Delay(5, timeout.Token);
    }
}
