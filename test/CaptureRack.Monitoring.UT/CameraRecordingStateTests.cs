using CaptureRack.Core;
using CaptureRack.Monitoring.Session;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraRecordingStateTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly CameraRecordingState state = new();
    private readonly Queue<Action> queue = new();
    private int changes;

    public void Dispose() => root.Delete(true);

    private static string Label(string key) => key switch
    {
        "DsRecordActive" => "active {0} ({1})",
        "DsRecordSaved" => "saved {0}",
        "DsRecordPartial" => "partial {0} {1}",
        "DsReportWriteFailed" => "warning {0} {1}",
        "DsRecordError" => "failed {0}",
        "DsTryingContainer" => "trying {0}",
        "DsVerifyingContainer" => "checking {0}",
        _ => key
    };

    private CameraRecordingRequest? Prepare(string backend = "V4L2") => state.Prepare(
        profile => backend == "DirectShow"
            ? CameraClipNaming.Input(backend, "YUY2", null, profile.OutputExtensions)
            : CameraClipNaming.FromPixelFormat(backend, "YUY2", profile.Output),
        queue.Enqueue, Label, () => changes++);

    [Theory]
    [InlineData("DirectShow", RecordingOutput.Native)]
    [InlineData("V4L2", RecordingOutput.Ffv1)]
    [InlineData("AVFoundation", RecordingOutput.Mpeg2)]
    public void ConfigurationIsReadAtOpenAndFrozenForTheClip(string backend, RecordingOutput output)
    {
        var folder = Path.Combine(root.FullName, "nested", "clips");
        var actual = new RecordingEncoding(output);
        var preview = new RecordingEncoding(RecordingOutput.H264);
        string label = "one";
        int reads = 0;
        state.Target = new(() => folder, () => label, () => { reads++; return actual; }, () => preview);
        Assert.Same(preview, state.Target.PreviewEncoding());
        Assert.Null(state.Feedback(true, true, false).HintKey);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(0, reads);

        label = "second";
        var request = Assert.IsType<CameraRecordingRequest>(Prepare(backend));
        Assert.Equal(1, reads);
        Assert.True(Directory.Exists(folder));
        Assert.Equal(folder, Path.GetDirectoryName(request.Path));
        Assert.Contains(label, Path.GetFileName(request.Path));
        Assert.EndsWith($"_{backend}_YUY2.mkv", request.Path);
        Assert.Same(actual, request.Encoding);
        actual = preview;
        state.Started(request, Label);
        Assert.Equal(output, request.Encoding.Output);
        var order = CameraClipNaming.FromPixelFormat(backend, "YUY2", output).ContainerOrder;
        Assert.Equal($"active {Path.ChangeExtension(request.Path, null)} ({order})", state.Detail);
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    public void InvalidDirectoryKeepsLastClipAndDoesNotReadProfile(string folder)
    {
        state.Present(new("clip", "report", null, null, null), Label, null);
        state.Target = new(() => folder, () => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), () => new());
        Assert.Null(Prepare());
        Assert.Equal("DsRecordChooseFolder", state.Detail);
        Assert.Equal("clip", state.SavedPath);
        Assert.Equal(new CameraRecordingFeedback("DsRecordChooseFolder", "report"), state.Feedback(true, true, false));
        Assert.Equal(default, state.Feedback(true, true, true));
    }

    [Fact]
    public void FolderConflictAndWriterOpenFailureAllowRetryWithoutStaleWarningsOrProgress()
    {
        var folder = Path.Combine(root.FullName, "taken");
        File.WriteAllText(folder, "retain");
        state.Target = new(() => folder, () => "", () => new(), () => new());
        state.Present(new("movie", null, null, "denied", null), Label, null);
        var failure = Assert.ThrowsAny<IOException>(() => Prepare());
        state.Failed(failure, Label);
        Assert.Equal("retain", File.ReadAllText(folder));
        Assert.Null(state.ReportError);
        Assert.Equal("failed " + failure.Message, state.Detail);

        folder = root.FullName;
        var first = Assert.IsType<CameraRecordingRequest>(Prepare());
        first.Progress(new("MOV", NativeContainerStatus.Trying));
        state.Failed(new IOException("busy"), Label);
        queue.Dequeue()();
        Assert.Equal("failed busy", state.Detail);
        var retry = Assert.IsType<CameraRecordingRequest>(Prepare());
        Assert.Null(state.SavedPath);
        Assert.Null(state.Detail);
        state.Started(retry, Label);
        Assert.StartsWith("active ", state.Detail);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void SavedClipAndWarningReachQcTogetherAndOnlyTheNextClipCanChangeItsStatus()
    {
        state.Target = new(() => root.FullName, () => "", () => new(), () => new());
        var first = Assert.IsType<CameraRecordingRequest>(Prepare());
        state.Started(first, Label);
        state.Finalizing(Label);
        Assert.Equal("DsRecordFinalizing", state.Detail);
        first.Progress(new("MOV", NativeContainerStatus.Trying));
        queue.Dequeue()();
        Assert.Equal("trying MOV", state.Detail);
        first.Progress(new("MOV", NativeContainerStatus.Verifying));

        int publications = 0;
        state.Present(new("clip.mov", null, null, "occupied", null), Label, (path, log) =>
        {
            publications++;
            Assert.Equal("clip.mov", path);
            Assert.Equal(path, state.SavedPath);
            Assert.Null(log);
            Assert.Null(state.ReportPath);
            Assert.Equal("occupied", state.ReportError);
            Assert.Equal("warning clip.mov occupied", state.Detail);
        });
        queue.Dequeue()();
        Assert.Equal("warning clip.mov occupied", state.Detail);
        state.InputFailed(new IOException("audio unavailable"));
        Assert.Equal("warning clip.mov occupied" + Environment.NewLine + "audio unavailable", state.Detail);
        var second = Assert.IsType<CameraRecordingRequest>(Prepare());
        Assert.Null(state.ReportError);
        Assert.Null(state.SavedPath);
        first.Progress(new("MKV", NativeContainerStatus.Selected));
        second.Progress(new("MP4", NativeContainerStatus.Verifying));
        while (queue.TryDequeue(out var deliver)) deliver();
        Assert.Equal("checking MP4", state.Detail);
        Assert.Equal(2, changes);
        state.Present(new(null, "checkpoint", "partial", null, new IOException("lost")), Label, (_, _) => publications++);
        Assert.Equal(1, publications);
        Assert.Equal("checkpoint", state.ReportPath);
        Assert.Equal("partial partial lost", state.Detail);
        state.InputFailed(new IOException("audio"));
        Assert.Equal("partial partial lost", state.Detail);
        state.Reset();
        Assert.Null(state.Detail);
        Assert.Null(state.ReportPath);
        state.InputFailed(new IOException("microphone"));
        Assert.Equal("microphone", state.Detail);
    }

    [Fact]
    public void FailedPublicationNotificationLeavesTheActualPathAndReportAccessible()
    {
        var result = new CameraClipResult("clip.mov", "report", null, null, null);
        var failure = Assert.Throws<IOException>(() => state.Present(result, Label,
            (_, _) => throw new IOException("cannot queue")));
        Assert.Equal("clip.mov", state.SavedPath);
        Assert.Equal("report", state.ReportPath);
        state.AppendError(failure);
        Assert.Equal("saved clip.mov" + Environment.NewLine + "cannot queue", state.Detail);
        state.InputFailed(failure);
        Assert.Equal("report", state.Feedback(true, true, false).ReportPath);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompletionWaitsForTheWriterAndRetainsTheFirstFailure(bool startedFailed, bool writerFailed)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(root.FullName, "test.mkv");
        var profile = new RecordingEncoding();
        var writer = CameraPacketRecording.StartPackedVideo(path, "V4L2", "fixture", "YUY2", 2, 2, 400000, 0, profile, default);
        var first = startedFailed ? new IOException("start callback") : null;
        var result = CameraClipResult.ObserveAsync(writer, profile, first);
        try
        {
            Assert.False(result.IsCompleted);
            writer.Accept(true, new CaptureSample(new byte[8], false, TimeSpan.Zero));
        }
        finally { writer.Complete(writerFailed ? new IOException("stream error") : null); }
        var completed = await result.WaitAsync(TimeSpan.FromSeconds(10), token);
        if (first != null) Assert.Same(first, completed.Error);
        else if (writerFailed) Assert.Contains("stream error", completed.Error?.Message);
        else Assert.Null(completed.Error);
        Assert.Equal(writerFailed ? null : path, completed.PublishedPath);
        Assert.Equal(writerFailed ? writer.PartialPath : null, completed.PartialPath);
        Assert.Equal(NativeCaptureReport.PathFor(writerFailed ? writer.PartialPath : path), completed.ReportPath);
        Assert.True(File.Exists(completed.ReportPath));
    }
}
