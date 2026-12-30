using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraRecordingProgressTests
{
    [Theory]
    [InlineData(NativeContainerStatus.Trying, "MOV", "DsTryingContainer MOV")]
    [InlineData(NativeContainerStatus.Trying, "TS", "DsTryingContainer TS")]
    [InlineData(NativeContainerStatus.Verifying, "MP4", "DsVerifyingContainer MP4")]
    [InlineData(NativeContainerStatus.Selected, "MKV", "DsKeepingMkv")]
    [InlineData(NativeContainerStatus.Selected, "MOV", null)]
    [InlineData(NativeContainerStatus.Selected, "MP4", null)]
    [InlineData(NativeContainerStatus.MuxFailed, "MOV", null)]
    [InlineData(NativeContainerStatus.ToolsUnavailable, "MKV", null)]
    [InlineData(NativeContainerStatus.SourceUnverifiable, "MOV", null)]
    [InlineData(NativeContainerStatus.CandidateUnverifiable, "MP4", null)]
    [InlineData(NativeContainerStatus.IoFailed, "TS", null)]
    [InlineData(NativeContainerStatus.PathExists, "MOV", null)]
    [InlineData(NativeContainerStatus.SignatureMismatch, "MOV", null)]
    public void OnlyNativeVisibleStagesArePosted(NativeContainerStatus status, string container, string? expected)
    {
        var progress = new CameraRecordingProgress();
        var queue = new Queue<Action>();
        string? text = null;
        var report = progress.Begin(queue.Enqueue, key => key == "DsKeepingMkv" ? key : key + " {0}", value => text = value);
        report(new(container, status, "internal diagnostic"));
        Assert.Null(text);
        Assert.Equal(expected == null ? 0 : 1, queue.Count);
        if (queue.TryDequeue(out var apply)) apply();
        Assert.Equal(expected, text);
    }

    [Fact]
    public void OldCallbacksCannotReplaceTheSavedPathOrFollowingClip()
    {
        var progress = new CameraRecordingProgress();
        var queue = new Queue<Action>();
        var shown = new List<string>();
        string language = "A";
        Action<NativeContainerAttempt> Start() =>
            progress.Begin(queue.Enqueue, key => language + key + " {0}", shown.Add);

        var first = Start();
        first(new("MOV", NativeContainerStatus.Trying));
        language = "B";
        queue.Dequeue()();
        first(new("MOV", NativeContainerStatus.Verifying));
        progress.End();
        queue.Dequeue()();
        var second = Start();
        first(new("MKV", NativeContainerStatus.Selected));
        second(new("MP4", NativeContainerStatus.Trying));
        second(new("MP4", NativeContainerStatus.Verifying));
        while (queue.TryDequeue(out var deliver)) deliver();
        Assert.Equal(["BDsTryingContainer MOV", "BDsTryingContainer MP4", "BDsVerifyingContainer MP4"], shown);
    }

    [Fact]
    public void ReplacingAWriterInvalidatesEvenAnAlreadyQueuedUpdate()
    {
        var progress = new CameraRecordingProgress();
        var queue = new Queue<Action>();
        var first = progress.Begin(queue.Enqueue, _ => throw new InvalidOperationException(), _ => Assert.Fail());
        first(new("MOV", NativeContainerStatus.Trying));
        var second = progress.Begin(queue.Enqueue, key => key, _ => Assert.Fail());
        queue.Dequeue()();
        second(new("MOV", NativeContainerStatus.Trying));
        progress.End();
        queue.Dequeue()();
    }
}
