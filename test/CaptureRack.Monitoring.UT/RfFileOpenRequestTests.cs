using CaptureRack.Monitoring.Rf;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfFileOpenRequestTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedOpenCannotReplacePickerOrActiveLoad(bool duringSelection)
    {
        var request = new RfFileOpenRequest();
        var selection = new TaskCompletionSource<string?>();
        var enteredLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = new TaskCompletionSource();
        List<string> loaded = [];
        List<(bool Opening, string? Candidate)> refreshes = [];
        var operation = request.RunAsync(() => selection.Task, path =>
        {
            loaded.Add(path);
            enteredLoad.SetResult();
            return loading.Task;
        }, () => refreshes.Add((request.IsOpening, request.CandidatePath)), UnexpectedError);
        Assert.True(request.IsOpening);
        Assert.Null(request.CandidatePath);
        if (!duringSelection)
        {
            selection.SetResult("first.raw");
            await enteredLoad.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal("first.raw", request.CandidatePath);
        }
        bool secondPickerOpened = false;
        await request.RunAsync(() =>
        {
            secondPickerOpened = true;
            return Task.FromResult<string?>("second.raw");
        }, path => { loaded.Add(path); return Task.CompletedTask; }, () => Assert.Fail("Second admission"), UnexpectedError);
        Assert.False(secondPickerOpened);
        if (duringSelection) selection.SetResult("first.raw");
        loading.SetResult();
        await operation;
        Assert.Equal(["first.raw"], loaded);
        Assert.Equal([(true, null), (false, null)], refreshes);
    }

    [Fact]
    public async Task CancellingPickerKeepsCommittedFileAndRestoresCommands()
    {
        var request = new RfFileOpenRequest();
        string committed = "previous.s16";
        List<bool> opening = [];
        await request.RunAsync(() => Task.FromResult<string?>(null),
            path => { committed = path; return Task.CompletedTask; },
            () => opening.Add(request.IsOpening), UnexpectedError);
        Assert.Equal("previous.s16", committed);
        Assert.Equal([true, false], opening);
        Assert.Null(request.CandidatePath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureKeepsOriginalErrorAndReleasesNextRequest(bool pickerFailed)
    {
        var request = new RfFileOpenRequest();
        var error = new IOException();
        string? committed = null;
        List<(Exception Error, bool Opening, string? Candidate)> reports = [];
        await request.RunAsync(
            () => pickerFailed ? Task.FromException<string?>(error) : Task.FromResult<string?>("invalid.ldf"),
            _ => Task.FromException(error), () => { },
            ex => reports.Add((ex, request.IsOpening, request.CandidatePath)));
        var (reportedError, opening, candidate) = Assert.Single(reports);
        Assert.Same(error, reportedError);
        Assert.True(opening);
        Assert.Equal(pickerFailed ? null : "invalid.ldf", candidate);
        Assert.False(request.IsOpening);
        Assert.Null(request.CandidatePath);
        await request.RunAsync(() => Task.FromResult<string?>("retry.flac"),
            path => { committed = path; return Task.CompletedTask; }, () => { }, UnexpectedError);
        Assert.Equal("retry.flac", committed);
    }

    [Fact]
    public async Task ReportingAnErrorCannotLeaveRequestBusy()
    {
        var request = new RfFileOpenRequest();
        var error = new InvalidOperationException();
        List<bool> opening = [];
        var reported = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            request.RunAsync(() => Task.FromResult<string?>("failed.raw"), _ => Task.FromException(new IOException()),
                () => opening.Add(request.IsOpening), _ => throw error));
        Assert.Same(error, reported);
        Assert.Equal([true, false], opening);
        Assert.Null(request.CandidatePath);
    }

    private static void UnexpectedError(Exception error) => Assert.Fail(error.ToString());
}
