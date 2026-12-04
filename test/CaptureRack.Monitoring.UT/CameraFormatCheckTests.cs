using CaptureRack.Camera;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraFormatCheckTests
{
    private static readonly CameraVideoFormat Returned = new(new(2, 1), "YUY2", new(1, 25), 4, CameraScan.Unknown);
    private static TimeSpan Timeout => TimeSpan.FromSeconds(3);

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
