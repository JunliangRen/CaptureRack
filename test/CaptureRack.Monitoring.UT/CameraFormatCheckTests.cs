using CaptureRack.Audio;
using CaptureRack.Camera;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraFormatCheckTests
{
    private static readonly CameraVideoFormat Returned = new(new(2, 1), "YUY2", new(1, 25), 4, CameraScan.Unknown);
    private static TimeSpan Timeout => TimeSpan.FromSeconds(3);

    private static readonly PcmInputDevice Microphone = new("input", "Stereo", 48000, 2, 24);

    [Theory]
    [InlineData(true, false, 2, 0, null)]
    [InlineData(true, true, 2, 0, 0L)]
    [InlineData(true, true, 0, 2, 2L)]
    [InlineData(true, true, 0, 0, null)]
    [InlineData(false, true, 2, 1, null)]
    public void OutputDropCountRequiresObservationAndBackendSupport(bool sample, bool reportsDrops,
        int videos, int drops, long? expected)
    {
        var check = CameraFormatCheck.Inspect((format, video, _, _, dropped, _) =>
        {
            format(Returned);
            for (int i = 0; i < drops; i++) dropped();
            for (int i = 0; i < videos; i++) video(new(new byte[4], true), CameraScan.Unknown, false);
        }, null, sample, Timeout, TestContext.Current.CancellationToken, reportsDrops);
        Assert.Equal(expected, check.VideoOutputDrops);
        Assert.Null(check.InputVideoSequence);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(check);
        Assert.Equal(expected.HasValue, json.TryGetProperty("VideoOutputDrops", out _));
        Assert.False(json.TryGetProperty("InputVideoSequence", out _));
    }

    [Fact]
    public void InspectionCountsSequenceGapsOnlyBetweenComparableDeliveredFrames()
    {
        var check = CameraFormatCheck.Inspect((format, video, _) =>
        {
            format(Returned);
            foreach (uint? number in new uint?[] { uint.MaxValue, 1, 1, null, 20, 22, 19, 3 })
                video(new(new byte[4], false) { FrameSequence = number }, CameraScan.Unknown, false);
        }, true, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(new CaptureRack.Core.VideoSequenceStats(7, 2, 2, 1, 1), check.InputVideoSequence);
        Assert.Null(check.VideoOutputDrops);
        Assert.Equal(8, check.VideoPackets!.Samples);
    }

    [Theory]
    [InlineData(12, 2)]
    [InlineData(11, null)]
    public void AudioErrorBeforeDeliveryPreservesTheFirstErrorAndFirstObservedPacket(int bytes, int? frames)
    {
        var result = CameraFormatCheck.Inspect((fmt, video, pcm, error, _, _) =>
        {
            fmt(Returned);
            video(new(new byte[4], false), CameraScan.Unknown, false);
            error(new IOException("microphone interrupted"));
            pcm(new(new byte[bytes], true, TimeSpan.Zero, null));
            pcm(new(new byte[18], false));
        }, Microphone, true, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("microphone interrupted", result.AudioFailure);
        Assert.Equal(2, result.AudioPackets!.Samples);
        Assert.Equal(bytes, result.AudioPackets.First!.Bytes);
        Assert.Equal(new CameraPcmSampleEvidence(bytes, frames, TimeSpan.Zero, null, true), result.FirstAudioPacket);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ReportsExposeFirstDeliveryEvenWhenReadingOlderSampleChecks(bool video, bool audio)
    {
        // The first version of these checks stored Sample and AudioSample without packet counters.
        var previous = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            Negotiated = Returned,
            Sample = video ? CameraSampleEvidence.From(Returned, new(new byte[4], true), CameraScan.TopFirst, false) : null,
            AudioSample = audio ? new CameraPcmSampleEvidence(6, 1, TimeSpan.FromTicks(34), null, true) : null,
            Failure = (string?)null
        });
        var check = System.Text.Json.JsonSerializer.Deserialize<CameraFormatCheck>(previous)!;
        var doc = System.Text.Json.JsonSerializer.SerializeToElement(check);
        Assert.Equal(video, doc.TryGetProperty("FirstVideoPacket", out var first));
        if (video)
        {
            Assert.Equal(4, first.GetProperty("Bytes").GetInt32());
            Assert.True(first.GetProperty("Discontinuity").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, first.GetProperty("Start").ValueKind);
        }
        Assert.Equal(audio, doc.TryGetProperty("FirstAudioPacket", out first));
        if (audio) Assert.True(System.Text.Json.JsonElement.DeepEquals(previous.GetProperty("AudioSample"), first));
        Assert.True(System.Text.Json.JsonElement.DeepEquals(previous.GetProperty("Sample"), doc.GetProperty("Sample")));
        Assert.False(doc.TryGetProperty("VideoPackets", out _));
    }

    [Fact]
    public void SampleCheckObservesTwoSecondsOfBothTracksAndExcludesTeardownDelivery()
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var result = CameraFormatCheck.Inspect((format, video, pcm, _, dropped, stop) =>
        {
            format(Returned);
            video(new([], true, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)), CameraScan.TopFirst, false, 4);
            pcm(new(new byte[12], true));
            video(new([], false), CameraScan.BottomFirst, false, 9);
            pcm(new(new byte[18], false));
            Assert.True(stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(6)));
            dropped();
            video(new([], false), CameraScan.Unknown, false, 1536);
            pcm(new(new byte[48], false));
        }, Microphone, true, TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken, reportsVideoOutputDrops: true);
        Assert.Equal(0L, result.VideoOutputDrops);
        Assert.True(elapsed.Elapsed >= TimeSpan.FromMilliseconds(1900));
        Assert.Equal(2, result.VideoPackets!.Samples);
        Assert.Equal(13, result.VideoPackets.Bytes);
        Assert.Equal(4, result.Sample!.Bytes);
        Assert.Equal(result.Sample.Start, result.VideoPackets.First!.Start);
        Assert.Equal(CameraScan.TopFirst, result.Sample.Scan);
        Assert.Equal(2, result.AudioPackets!.Samples);
        Assert.Equal(30, result.AudioPackets.Bytes);
        Assert.Equal(12, result.AudioPackets.First!.Bytes);
        Assert.Equal(2, result.AudioSample!.Frames);
        Assert.Null(result.Failure);
        Assert.Null(result.AudioFailure);
    }

    [Fact]
    public void SilentVideoAndNoMicrophoneReportZeroAndOmitUnselectedTrack()
    {
        var result = CameraFormatCheck.Inspect((format, _, stop) =>
        {
            format(Returned);
            stop.WaitHandle.WaitOne();
        }, true, TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(0, result.VideoPackets!.Samples);
        Assert.Null(result.VideoPackets.First);
        Assert.Null(result.AudioPackets);
        Assert.Null(result.AudioFailure);
        Assert.NotNull(result.Failure);
    }

    [Theory]
    [InlineData(13, false, null)]
    [InlineData(13, true, false)]
    [InlineData(0, false, false)]
    public void UnknownLayoutPreservesDeliveryWithoutClaimingACompletePicture(int bytes, bool corrupt, bool? complete)
    {
        var opaque = Returned with { UnknownLayout = true, Encoding = "MJPG" };
        var check = CameraFormatCheck.Inspect((format, video, _) =>
        {
            format(opaque);
            video(new([], true, TimeSpan.Zero, TimeSpan.FromTicks(11)), CameraScan.BottomFirst, corrupt, bytes);
        }, true, Timeout, TestContext.Current.CancellationToken);
        Assert.False(opaque.CanRecord);
        Assert.False(opaque.IsComplete(bytes));
        Assert.Equal(complete == false, check.Failure != null);
        Assert.Equal(bytes, check.Sample!.Bytes);
        Assert.Equal(complete, check.Sample.PictureComplete);
        Assert.True(check.Sample.Discontinuity);
        Assert.Equal(TimeSpan.FromTicks(11), check.Sample.End);
        string json = System.Text.Json.JsonSerializer.Serialize(check);
        Assert.Equal(check, System.Text.Json.JsonSerializer.Deserialize<CameraFormatCheck>(json));
    }

    [Fact]
    public void NegotiatedMpeg2CannotRecordWithInvalidGeometryOrAnUnknownClock()
    {
        var format = Returned with { Encoding = "MPEG2", Stride = 0 };
        Assert.True(format.CanRecord);
        Assert.False((format with { Interval = null }).CanRecord);
        Assert.False((format with { Size = new(0, 480) }).CanRecord);
        Assert.False((format with { Size = new(720, 8193) }).CanRecord);
    }

    [Theory]
    [InlineData(false, 0x3247504du, true)]
    [InlineData(true, 0x6d703276u, true)]
    [InlineData(false, 0x6d703276u, false)]
    [InlineData(true, 0x61766331u, false)]
    [InlineData(false, 0x43564548u, false)]
    public void RecordOnlyModeRequiresAUsableClockAndDimensions(bool apple, uint code, bool supported)
    {
        var mode = new CameraInspectorMode(1, 0, code, "", new(720, 480), new(1001, 30000));
        Assert.Equal(supported, CameraVideoStream.SupportsRecordOnly(mode, apple));
        Assert.False(CameraVideoStream.SupportsRecordOnly(mode with { Interval = null }, apple));
        Assert.False(CameraVideoStream.SupportsRecordOnly(mode with { Size = new(8193, 480) }, apple));
        Assert.False(CameraVideoStream.SupportsRecordOnly(mode with { Size = null }, apple));
    }

    [Theory]
    [InlineData(0x34363248u, 0x61766331u, "H264")]
    [InlineData(0x43564548u, 0x68766331u, "HEVC")]
    [InlineData(0x3247504du, 0x6d703276u, "MPEG2")]
    public void BothProvidersInspectPacketsIndependentlyOfPreview(uint linux, uint apple, string encoding)
    {
        Assert.Equal(encoding, CameraVideoStream.PacketEncoding(linux, false, inspectPackets: true));
        Assert.Equal(encoding, CameraVideoStream.PacketEncoding(apple, true, inspectPackets: true));
        Assert.Null(CameraVideoStream.PacketEncoding(linux, true, inspectPackets: true));
        Assert.Null(CameraVideoStream.PacketEncoding(apple, false, inspectPackets: true));
        Assert.Null(CameraVideoStream.AppleEncoding(apple));
        Assert.Null(CameraVideoStream.LinuxEncoding(linux));
        var format = Returned with { Stride = 0, Encoding = encoding };
        Assert.Equal(encoding == "MPEG2", format.CanRecord);
        Assert.False(CameraSampleEvidence.From(format, new([], false), CameraScan.Progressive, false).Complete);
        Assert.False(CameraSampleEvidence.From(format, new(new byte[7], false), CameraScan.TopFirst, true).Complete);
        Assert.True(CameraSampleEvidence.From(format, new(new byte[7], false), CameraScan.TopFirst, false).Complete);
    }

    [Theory]
    [InlineData(16, 1, 8, 4)]
    [InlineData(24, 2, 12, 2)]
    [InlineData(32, 8, 32, 1)]
    [InlineData(32, 8, 31, null)]
    [InlineData(16, 2, 0, null)]
    public void PcmEvidenceCountsCompleteInterleavedFramesAndRetainsMissingTimes(int bits, int channels, int size, int? frames)
    {
        var evidence = CameraPcmSampleEvidence.From(new("mic", "Microphone", 48000, channels, bits),
            new(new byte[size], true, null, TimeSpan.FromMilliseconds(40)));
        Assert.Equal(new CameraPcmSampleEvidence(size, frames, null, TimeSpan.FromMilliseconds(40), true), evidence);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SelectedInputsMustBothDeliverBeforeTheCheckCompletes(bool sample, bool audioFirst)
    {
        var check = CameraFormatCheck.Inspect((format, video, pcm, _, _, stop) =>
        {
            void Audio() => pcm(new(new byte[12], true, TimeSpan.Zero, TimeSpan.FromTicks(417)));
            void Video()
            {
                format(Returned);
                video(new(new byte[4], false), CameraScan.TopFirst, false);
            }
            if (audioFirst) Audio(); else Video();
            Assert.False(stop.IsCancellationRequested);
            if (audioFirst) Video(); else Audio();
            Assert.Equal(!sample, stop.IsCancellationRequested);
            pcm(new([], false));
        }, Microphone, sample, Timeout, TestContext.Current.CancellationToken);
        Assert.Null(check.Failure);
        Assert.Null(check.AudioFailure);
        Assert.Equal(Returned, check.Negotiated);
        Assert.Equal(Microphone.Format, check.NegotiatedAudio);
        Assert.Equal(sample, check.Sample != null);
        Assert.Equal(sample ? 1L : (long?)null, check.VideoPackets?.Samples);
        Assert.Equal(sample ? 2L : (long?)null, check.AudioPackets?.Samples);
        Assert.Equal(sample ? new CameraPcmSampleEvidence(12, 2, TimeSpan.Zero, TimeSpan.FromTicks(417), true) : null, check.AudioSample);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    public void IncompletePcmDoesNotHideTheVideoOrClaimAConfirmedAudioFormat(int count)
    {
        var check = CameraFormatCheck.Inspect((format, video, pcm, _, _, _) =>
        {
            pcm(new(new byte[count], false));
            format(Returned);
            video(new(new byte[4], false), CameraScan.TopFirst, false);
        }, Microphone, true, Timeout, TestContext.Current.CancellationToken);
        Assert.Null(check.Failure);
        Assert.True(check.Sample?.Complete);
        Assert.Null(check.NegotiatedAudio);
        Assert.Equal(new CameraPcmSampleEvidence(count, null, null, null, false), check.AudioSample);
        Assert.NotNull(check.AudioFailure);
    }

    [Fact]
    public void MicrophoneFailureBeforeVideoPreservesTheFirstErrorAndFinishesOnVideo()
    {
        var check = CameraFormatCheck.Inspect((format, _, _, fail, _, stop) =>
        {
            fail(new IOException("unplugged"));
            fail(new IOException("cleanup"));
            Assert.False(stop.IsCancellationRequested);
            format(Returned);
            Assert.True(stop.IsCancellationRequested);
        }, Microphone, false, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("unplugged", check.AudioFailure);
        Assert.Null(check.Failure);
        Assert.Equal(Returned, check.Negotiated);
    }

    [Fact]
    public void MissingPcmTimesOutWithoutErasingVideoOrAcceptingALatePacket()
    {
        var check = CameraFormatCheck.Inspect((format, video, pcm, fail, dropped, stop) =>
        {
            format(Returned);
            video(new(new byte[4], false), CameraScan.TopFirst, false);
            stop.WaitHandle.WaitOne();
            pcm(new(new byte[12], false));
            fail(new IOException("microphone closed during timeout cleanup"));
        }, Microphone, true, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        Assert.Equal("Camera inspection timed out.", check.AudioFailure);
        Assert.Null(check.Failure);
        Assert.Null(check.NegotiatedAudio);
        Assert.True(check.Sample?.Complete);
    }

    [Fact]
    public void FailedVideoStillReportsDeliveredStereo()
    {
        var check = CameraFormatCheck.Inspect((_, _, pcm, _, _, _) =>
        {
            pcm(new(new byte[18], false));
            throw new IOException("camera disconnected");
        }, Microphone, true, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("camera disconnected", check.Failure);
        Assert.Null(check.AudioFailure);
        Assert.Equal(3, check.AudioSample?.Frames);
    }

    [Fact]
    public void LinuxInspectionJoinsThePcmReaderOnVideoFailure()
    {
        using var opened = new ManualResetEventSlim();
        bool released = false;
        Assert.Throws<IOException>(() => CameraFormatCheck.RunLinuxInputs(stop =>
        {
            Assert.True(opened.Wait(Timeout, stop));
            throw new IOException("read");
        }, token =>
        {
            opened.Set();
            token.WaitHandle.WaitOne();
            released = true;
        }, error => throw error, TestContext.Current.CancellationToken));
        Assert.True(released);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StopsOnRequestedBoundaryAndPreservesDriverEvidence(bool sample)
    {
        bool closed = false;
        var check = CameraFormatCheck.Inspect((negotiated, receive, stop) =>
        {
            try
            {
                negotiated(Returned);
                Assert.Equal(!sample, stop.IsCancellationRequested);
                if (sample)
                {
                    byte[] bytes = [1, 2, 3, 4];
                    receive(new(bytes, true, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)), CameraScan.TopFirst, false);
                    receive(new([], false), CameraScan.Unknown, true);
                }
                stop.ThrowIfCancellationRequested();
            }
            finally { closed = true; }
        }, sample, Timeout, TestContext.Current.CancellationToken);
        Assert.True(closed);
        Assert.Null(check.Failure);
        Assert.Equal(Returned, check.Negotiated);
        Assert.Equal(sample ? new CameraSampleEvidence(4, CameraScan.TopFirst, TimeSpan.Zero, TimeSpan.FromMilliseconds(40), true, true) : null, check.Sample);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void IncompleteOrFlaggedSamplesRetainTheirActualByteCount(bool corrupt, int bytes)
    {
        var check = CameraFormatCheck.Inspect((fmt, receive, _) =>
        {
            fmt(Returned);
            receive(new(new byte[bytes], false), CameraScan.Unknown, corrupt);
        }, true, Timeout, TestContext.Current.CancellationToken);
        Assert.NotNull(check.Failure);
        Assert.Equal(new CameraSampleEvidence(bytes, CameraScan.Unknown, null, null, false, false), check.Sample);
    }

    [Fact]
    public void ReleaseFailureSurvivesSuccessfulNegotiation()
    {
        var check = CameraFormatCheck.Inspect((fmt, _, _) =>
        {
            fmt(Returned);
            throw new IOException("STREAMOFF");
        }, false, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(Returned, check.Negotiated);
        Assert.Equal("STREAMOFF", check.Failure);
    }

    [Fact]
    public void LateDriverCallbacksCannotTurnTimeoutIntoNegotiationSuccess()
    {
        var check = CameraFormatCheck.Inspect((fmt, receive, stop) =>
        {
            stop.WaitHandle.WaitOne();
            fmt(Returned);
            receive(new(new byte[4], false), CameraScan.Progressive, false);
        }, false, TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        Assert.Null(check.Negotiated);
        Assert.Null(check.Sample);
        Assert.Equal("Camera inspection timed out.", check.Failure);
    }

    [Fact]
    public void MissingSampleAndExpiredDeadlineAreDistinctFromUserCancellation()
    {
        CameraFormatCheck Inspect(bool wait) => CameraFormatCheck.Inspect((fmt, _, stop) =>
        {
            fmt(Returned);
            if (wait) stop.WaitHandle.WaitOne();
        }, true, TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        Assert.Equal("Camera inspection ended before delivery.", Inspect(false).Failure);
        Assert.Equal("Camera inspection timed out.", Inspect(true).Failure);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => CameraFormatCheck.Inspect((_, _, _) => cancellation.Cancel(),
            true, Timeout, cancellation.Token));
    }
}
