using System.Text.Json;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.Matroska;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class PortableEncodingTests : IDisposable
{
    private const int FrameTicks = 400_000;
    private const int FrameBytes = 128 * 96 * 2;
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("CaptureRack-encoding-");
    private static readonly NativeVideoTrack Video = NativeVideoTrack.FromQuickTime(
        new(128, 96, 1, 25, 0x70726F67, 0x55595659, FrameBytes)); // progressive UYVY
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    public static bool HasTools => QcReports.FindTools() is (not null, not null);

    [Fact]
    public void StreamHashesReadBothFfmpegFormatsAndRequireEveryOrderedSha256()
    {
        string video = new('a', 64), audio = new('b', 64);
        string v1 = $"0,v,SHA256={video}\n1,a,SHA256={audio}\n";
        string v2 = $"#format: stream checksums\r\n#version: 2\r\n#tb 0: 1/1000\r\n#stream#, size, hash\r\n0,   100, {video}\r\n1, 50, {audio}\r\n";
        Assert.Equal(video + "\n" + audio, NativeRecordingContainer.ParseStreamHashes(v1, 2));
        Assert.Equal(video + "\n" + audio, NativeRecordingContainer.ParseStreamHashes(v2, 2));
        Assert.Null(NativeRecordingContainer.ParseStreamHashes($"#extradata 0, 20, {video}\n", 1));
        Assert.Null(NativeRecordingContainer.ParseStreamHashes(v1, 1));
        Assert.Null(NativeRecordingContainer.ParseStreamHashes($"0,10,{video}\n0,20,{audio}", 2));
        Assert.Null(NativeRecordingContainer.ParseStreamHashes("0,10,not-a-hash", 1));
        Assert.NotEqual(NativeRecordingContainer.ParseStreamHashes(v1, 2),
            NativeRecordingContainer.ParseStreamHashes(v2.Replace(video, audio), 2));
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    [Theory(Skip = "Windows file sharing is required.", SkipUnless = nameof(IsWindows))]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacingACheckpointWhileAnotherReaderHoldsIt(bool releaseReader)
    {
        string pending = Path.Combine(folder.FullName, "new.tmp");
        string journal = Path.Combine(folder.FullName, "capture.checkpoint.json");
        await File.WriteAllTextAsync(journal, "previous", Stop);
        await File.WriteAllTextAsync(pending, "next", Stop);
        Task replace;
        await using (File.OpenRead(journal))
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            replace = Task.Run(() =>
            {
                started.SetResult();
                RecordingFile.ReplaceCheckpoint(pending, journal);
            }, Stop);
            await started.Task.WaitAsync(Stop);
            if (!releaseReader)
            {
                var error = await Record.ExceptionAsync(() => replace.WaitAsync(TimeSpan.FromSeconds(5), Stop));
                Assert.True(error is IOException or UnauthorizedAccessException, $"{error}");
                Assert.Equal("previous", await File.ReadAllTextAsync(journal, Stop));
                Assert.Equal("next", await File.ReadAllTextAsync(pending, Stop));
                return;
            }
            await Task.Delay(50, Stop);
        }
        await replace.WaitAsync(TimeSpan.FromSeconds(5), Stop);
        Assert.Equal("next", await File.ReadAllTextAsync(journal, Stop));
        Assert.False(File.Exists(pending));
    }

    [Fact]
    public async Task ConcurrentPublishersKeepTheWinningFileAndEveryUnpublishedSource()
    {
        var target = Path.Combine(folder.FullName, "拍攝.mkv");
        var sources = Enumerable.Range(0, 8).Select(i => Path.Combine(folder.FullName, $"partial-{i}")).ToArray();
        foreach (var source in sources)
            File.WriteAllText(source, Path.GetFileName(source));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishers = sources.Select(async source =>
        {
            await start.Task;
            try
            {
                RecordingFile.Publish(source, target);
                return source;
            }
            catch (IOException) { return null; }
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(publishers);
        var winner = Assert.Single(results, result => result is not null);
        Assert.Equal(Path.GetFileName(winner), File.ReadAllText(target));
        Assert.False(File.Exists(winner));
        foreach (var source in sources.Where(path => path != winner))
            Assert.Equal(Path.GetFileName(source), File.ReadAllText(source));
    }

    [Theory(Skip = "FFmpeg and FFprobe are required for live encoding.", SkipUnless = nameof(HasTools))]
    [InlineData(RecordingOutput.ProRes422, ".mov")]
    [InlineData(RecordingOutput.H264, ".mp4")]
    [InlineData(RecordingOutput.Ffv1, ".mkv")]
    public void FinalReportFollowsTheSelectedContainerWithoutReplacingConflictingMediaOrReports(
        RecordingOutput output, string firstAvailable)
    {
        var path = Path.Combine(folder.FullName, "clip.mkv");
        var mov = Path.ChangeExtension(path, ".mov");
        var mp4Report = Path.ChangeExtension(path, ".mp4") + ".encoding.json";
        using var recording = new LiveEncodedRecording(path, new(output), Video, null);
        if (firstAvailable != ".mov")
            File.WriteAllText(mov, "original video");
        if (firstAvailable == ".mkv")
            File.WriteAllText(mp4Report, "original report");

        var data = new byte[FrameBytes];
        for (int i = 0; i < 20; i++)
            WriteFrame(recording, i, data);
        recording.Finish();
        var published = Assert.IsType<string>(recording.PublishedPath);
        var extension = Path.GetExtension(published);
        Assert.Equal(Path.ChangeExtension(path, extension), published);
        Assert.True(File.Exists(published));
        Assert.False(File.Exists(recording.PartialPath));
        Assert.False(File.Exists(recording.PartialPath + ".checkpoint.json"));
        if (extension != ".mkv")
            Assert.False(File.Exists(path + ".encoding.json"));
        using var report = JsonDocument.Parse(File.ReadAllText(published + ".encoding.json"));
        var attempts = report.RootElement.GetProperty("containerAttempts").EnumerateArray().ToArray();
        Assert.Equal(extension[1..].ToUpperInvariant(), attempts[^1].GetProperty("Container").GetString());
        Assert.Equal("Selected", attempts[^1].GetProperty("Status").GetString());
        // FFmpeg versions can preserve different stream metadata across containers. Every earlier
        // candidate must have a recorded collision or a failed mux/verification before fallback.
        var ordered = new[] { ".mov", ".mp4", ".mkv" };
        Assert.Equal(ordered.Take(Array.IndexOf(ordered, extension) + 1),
            attempts.Select(a => "." + a.GetProperty("Container").GetString()!.ToLowerInvariant()).Distinct());
        foreach (var candidate in ordered.TakeWhile(candidate => candidate != extension))
        {
            var last = attempts.Last(a => string.Equals(a.GetProperty("Container").GetString(), candidate[1..], StringComparison.OrdinalIgnoreCase));
            Assert.True(last.GetProperty("Status").GetString() is "PathExists" or "MuxFailed" or "SignatureMismatch", last.ToString());
        }
        if (firstAvailable != ".mov")
        {
            Assert.Equal("original video", File.ReadAllText(mov));
            Assert.Equal("PathExists", attempts[0].GetProperty("Status").GetString());
        }
        if (firstAvailable == ".mkv")
        {
            Assert.Equal("original report", File.ReadAllText(mp4Report));
            Assert.Equal("PathExists", attempts[1].GetProperty("Status").GetString());
        }
    }

    [Fact(Skip = "FFmpeg is required for live encoding.", SkipUnless = nameof(HasTools))]
    public void ACheckpointCreatedAfterStartCannotBeReplacedByTheFirstFlush()
    {
        var path = Path.Combine(folder.FullName, "clip.mkv");
        using var recording = new LiveEncodedRecording(path, new(RecordingOutput.Ffv1), Video, null);
        var checkpoint = recording.PartialPath + ".checkpoint.json";
        File.WriteAllText(checkpoint, "another recording");
        var frame = new byte[FrameBytes];
        var error = Assert.Throws<IOException>(() =>
        {
            for (int i = 0; i < 20; i++)
                WriteFrame(recording, i, frame);
            recording.Finish();
        });
        Assert.Contains(checkpoint, error.Message);
        Assert.Null(recording.PublishedPath);
        Assert.True(File.Exists(recording.PartialPath));
        Assert.Equal("another recording", File.ReadAllText(checkpoint));
    }

    [Fact(Skip = "FFmpeg is required for live encoding.", SkipUnless = nameof(HasTools))]
    public void AConflictAtEveryMediaDestinationRetainsTheCheckpointAndRecoverablePrefix()
    {
        var path = Path.Combine(folder.FullName, "clip.mkv");
        using var recording = new LiveEncodedRecording(path, new(RecordingOutput.Ffv1), Video, null);
        foreach (var extension in RecordingEncoding.ContainerExtensions)
            File.WriteAllText(Path.ChangeExtension(path, extension), extension);
        var frame = new byte[FrameBytes];
        for (int i = 0; i < 20; i++)
            WriteFrame(recording, i, frame);

        var error = Assert.Throws<IOException>(() => recording.Finish());
        Assert.Contains(recording.PartialPath, error.Message);
        Assert.Null(recording.PublishedPath);
        foreach (var extension in RecordingEncoding.ContainerExtensions)
            Assert.Equal(extension, File.ReadAllText(Path.ChangeExtension(path, extension)));
        Assert.True(File.Exists(recording.PartialPath));
        using var checkpoint = JsonDocument.Parse(File.ReadAllText(recording.PartialPath + ".checkpoint.json"));
        Assert.True(checkpoint.RootElement.GetProperty("completeClusterBytes").GetInt64() > 0);
        Assert.NotNull(checkpoint.RootElement.GetProperty("error").GetString());
    }

    [Fact(Skip = "FFmpeg is required for live encoding.", SkipUnless = nameof(HasTools))]
    public void AReportCreatedDuringPublicationIsPreservedAndFailureIdentifiesTheSavedMedia()
    {
        var path = Path.Combine(folder.FullName, "clip.mkv");
        using var recording = new LiveEncodedRecording(path, new(RecordingOutput.H264), Video, null);
        var frame = new byte[FrameBytes];
        for (int i = 0; i < 20; i++)
            WriteFrame(recording, i, frame);
        string? saved = null;
        var error = Assert.Throws<IOException>(() => recording.Finish(progress: attempt =>
        {
            if (attempt.Status == NativeContainerStatus.Selected)
            {
                saved = Path.ChangeExtension(path, attempt.Container.ToLowerInvariant());
                File.WriteAllText(saved + ".encoding.json", "already allocated");
            }
        }));
        Assert.NotNull(saved);
        Assert.Equal(saved, recording.PublishedPath);
        Assert.True(File.Exists(saved));
        Assert.Contains(saved, error.Message);
        Assert.Equal("already allocated", File.ReadAllText(saved + ".encoding.json"));
        var journal = recording.PartialPath + ".checkpoint.json";
        Assert.Contains(journal, error.Message);
        using var report = JsonDocument.Parse(File.ReadAllText(journal));
        Assert.Equal("Selected", report.RootElement.GetProperty("containerAttempts").EnumerateArray().Last().GetProperty("Status").GetString());
    }

    [Theory(Skip = "FFmpeg and FFprobe are required for recovery of live encoded media.", SkipUnless = nameof(HasTools))]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptionRetainsExactlyTheCompleteClusters(bool diskFailure)
    {
        var path = Path.Combine(folder.FullName, "clip.mkv");
        var partial = path + ".partial.mkv";
        const string writeFailure = "Storage stopped accepting encoded output.";
        var scan = new LiveMatroskaRecovery();
        Task InspectBeforeWrite()
        {
            using var input = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            scan.Scan(input, input.Length);
            if (scan.LastCompleteClusterTimestampMilliseconds is > 0)
                throw new IOException(writeFailure);
            return Task.CompletedTask;
        }

        using (var recording = new LiveEncodedRecording(path, new(RecordingOutput.Ffv1), Video, null,
            beforeDiskWrite: diskFailure ? InspectBeforeWrite : null))
        {
            var frame = new byte[FrameBytes];
            // Enough entropy to flush multiple output buffers before the next on-disk cluster check.
            new Random(27).NextBytes(frame);
            if (diskFailure)
            {
                var error = Assert.Throws<IOException>(() =>
                {
                    for (int i = 0; i < 120; i++)
                        WriteFrame(recording, i, frame);
                    recording.Finish();
                });
                Assert.Contains(writeFailure, error.Message);
            }
            else
            {
                for (int i = 0; i < 100; i++)
                    WriteFrame(recording, i, frame);
                recording.AbortEncoder();
                await recording.OutputEnded.WaitAsync(TimeSpan.FromSeconds(10), Stop);
                Assert.Contains("exited before capture stopped", Assert.Throws<IOException>(recording.CheckHealth).Message);
                Assert.Throws<IOException>(() => recording.Finish());
            }
            Assert.Null(recording.PublishedPath);
        }

        Assert.False(File.Exists(path));
        using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(partial + ".checkpoint.json", Stop));
        var state = journal.RootElement;
        Assert.NotNull(state.GetProperty("error").GetString());
        var prefix = state.GetProperty("completeClusterBytes").GetInt64();
        Assert.True(prefix > 0);
        if (diskFailure)
        {
            Assert.Equal(writeFailure, state.GetProperty("error").GetString());
            Assert.Equal(scan.CompletePrefix, prefix);
        }
        var original = await File.ReadAllBytesAsync(partial, Stop);
        var repaired = Path.Combine(folder.FullName, "recovered.mkv");
        Assert.Equal(prefix, await LiveMatroskaRecovery.RecoverAsync(partial, repaired, Stop));
        var indexed = await File.ReadAllBytesAsync(repaired, Stop);
        Assert.True(indexed.Length > prefix);
        Assert.True(indexed.AsSpan(0, (int)prefix).SequenceEqual(original.AsSpan(0, (int)prefix)));
        Assert.Equal(original, await File.ReadAllBytesAsync(partial, Stop));
        await Assert.ThrowsAsync<IOException>(() => LiveMatroskaRecovery.RecoverAsync(partial, repaired, Stop));
        Assert.Equal(indexed, await File.ReadAllBytesAsync(repaired, Stop));
    }

    [Theory(Skip = "FFmpeg and FFprobe are required.", SkipUnless = nameof(HasTools))]
    [InlineData(27227)] // The last source sample falls inside the MP2 encoder delay.
    [InlineData(27648)] // Exactly 24 Layer II frames; the encoder still needs to flush its delay.
    public async Task Mp2PreservesTheToneAtTheVeryEndOfTheSource(int samples)
    {
        var (ffmpeg, _) = QcReports.FindTools();
        var path = Path.Combine(folder.FullName, "layer2.mkv");
        using var recording = new LiveEncodedRecording(path,
            new(RecordingOutput.Mpeg2, AudioCodec: RecordingAudioCodec.Mp2384), Video, new(48000, 2, 16, 4));
        var frame = new byte[FrameBytes];
        for (int start = 0, video = 0; start < samples; start += 1920, video++)
        {
            WriteFrame(recording, video, frame);
            int count = Math.Min(1920, samples - start);
            var packet = new short[count * 2];
            for (var i = Math.Max(0, samples - 192 - start); i < count; i++)
                packet[i * 2] = (short)(12000 * Math.Sin((start + i) * Math.Tau / 48));
            recording.Write(false, start * 10_000_000L / 48000, (start + count) * 10_000_000L / 48000,
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(packet.AsSpan()));
        }
        recording.Finish();
        var raw = Path.Combine(folder.FullName, "decoded.pcm");
        var startInfo = new System.Diagnostics.ProcessStartInfo(ffmpeg!) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-v", "error", "-i", recording.PublishedPath!, "-map", "0:a", "-f", "s16le", raw })
            startInfo.ArgumentList.Add(arg);
        using var decoder = System.Diagnostics.Process.Start(startInfo)!;
        await decoder.WaitForExitAsync(Stop);
        Assert.Equal(0, decoder.ExitCode);
        var bytes = await File.ReadAllBytesAsync(raw, Stop);
        Assert.InRange(bytes.Length / 4, samples, samples + RecordingEncoding.Mp2DelaySamples + 1151);
        var decoded = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
        var loud = 0;
        for (var n = samples - 192; n < bytes.Length / 4; n++)
            if (Math.Abs((int)decoded[n * 2]) > 5000) loud++;
        Assert.True(loud >= 80, $"Only {loud} loud left-channel samples survived at the tail.");
    }

    private static void WriteFrame(LiveEncodedRecording recording, int index, byte[] data) =>
        recording.Write(true, (long)index * FrameTicks, (long)(index + 1) * FrameTicks, data);

    public void Dispose() => folder.Delete(recursive: true);
}
