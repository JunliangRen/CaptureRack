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
    [InlineData(0x34363248u, 0x61766331u, "H264")]
    [InlineData(0x43564548u, 0x68766331u, "HEVC")]
    [InlineData(0x3247504du, 0x6d703276u, "MPEG2")]
    public void BothProvidersInspectPacketsIndependentlyOfPreviewAndRecording(uint linux, uint apple, string encoding)
    {
        Assert.Equal(encoding, CameraFormatCheck.PacketEncoding(linux, false));
        Assert.Equal(encoding, CameraFormatCheck.PacketEncoding(apple, true));
        Assert.Null(CameraFormatCheck.PacketEncoding(linux, true));
        Assert.Null(CameraFormatCheck.PacketEncoding(apple, false));
        Assert.Null(CameraVideoStream.AppleEncoding(apple));
        Assert.Null(CameraVideoStream.LinuxEncoding(linux));
        var format = Returned with { Stride = 0, Encoding = encoding };
        Assert.False(format.CanRecord);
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
        var check = CameraFormatCheck.Inspect((format, video, pcm, _, stop) =>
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
            Assert.True(stop.IsCancellationRequested);
            pcm(new([], false));
        }, Microphone, sample, Timeout, TestContext.Current.CancellationToken);
        Assert.Null(check.Failure);
        Assert.Null(check.AudioFailure);
        Assert.Equal(Returned, check.Negotiated);
        Assert.Equal(Microphone.Format, check.NegotiatedAudio);
        Assert.Equal(sample, check.Sample != null);
        Assert.Equal(sample ? new CameraPcmSampleEvidence(12, 2, TimeSpan.Zero, TimeSpan.FromTicks(417), true) : null, check.AudioSample);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    public void IncompletePcmDoesNotHideTheVideoOrClaimAConfirmedAudioFormat(int count)
    {
        var check = CameraFormatCheck.Inspect((format, video, pcm, _, _) =>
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
        var check = CameraFormatCheck.Inspect((format, _, _, fail, stop) =>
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
        var check = CameraFormatCheck.Inspect((format, video, pcm, fail, stop) =>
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
        var check = CameraFormatCheck.Inspect((_, _, pcm, _, _) =>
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
