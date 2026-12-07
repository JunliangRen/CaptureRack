using CaptureRack.Monitoring.Rf;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class RfFileDropRequestTests
{
    [Theory]
    [InlineData("clip.FLAC")]
    [InlineData("clip.LdF")]
    [InlineData("clip.s16")]
    [InlineData("clip.RAW")]
    [InlineData("clip.cU8")]
    public async Task OpensFirstSupportedPathInProviderOrder(string path)
    {
        List<string> opened = [];
        var request = new RfFileDropRequest(() => true, p => { opened.Add(p); return Task.CompletedTask; }, UnexpectedError);
        await request.ReadAsync(() => Task.FromResult<IEnumerable<string>>(["not-rf.mov", path, "second.raw"]));
        Assert.Equal([path], opened);
    }

    [Fact]
    public async Task EmptyAndUnsupportedDropsLeavePlaybackAlone()
    {
        var request = new RfFileDropRequest(() => true, UnexpectedOpen, UnexpectedError);
        await request.ReadAsync(() => Task.FromResult(Enumerable.Empty<string>()));
        await request.ReadAsync(() => Task.FromResult<IEnumerable<string>>(["no-extension", "clip.raw.txt"]));
    }

    [Fact]
    public async Task InactiveWorkspaceDoesNotReadProvider()
    {
        var request = new RfFileDropRequest(() => false, UnexpectedOpen, UnexpectedError);
        bool read = false;
        await request.ReadAsync(() => { read = true; return Task.FromResult<IEnumerable<string>>(["clip.raw"]); });
        Assert.False(read);
        Assert.False(request.CanAccept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedProviderCannotPublishAfterNavigationOrRecording(bool error)
    {
        bool active = true;
        var provider = new TaskCompletionSource<IEnumerable<string>>();
        var opened = new List<string>();
        var errors = new List<Exception>();
        var request = new RfFileDropRequest(() => active, path => { opened.Add(path); return Task.CompletedTask; }, errors.Add);
        var operation = request.ReadAsync(() => provider.Task);
        active = false;
        if (error) provider.SetException(new IOException());
        else provider.SetResult(["clip.raw"]);
        await operation;
        Assert.Empty(opened);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewerDropSupersedesEarlierProvider(bool error)
    {
        List<string> opened = [];
        var provider = new TaskCompletionSource<IEnumerable<string>>();
        var request = new RfFileDropRequest(() => true, path => { opened.Add(path); return Task.CompletedTask; }, UnexpectedError);
        var first = request.ReadAsync(() => provider.Task);
        await request.ReadAsync(() => Task.FromResult<IEnumerable<string>>(["second.raw"]));
        if (error) provider.SetException(new IOException());
        else provider.SetResult(["first.raw"]);
        await first;
        Assert.Equal(["second.raw"], opened);
    }

    [Fact]
    public async Task CurrentProviderFailureReportsOriginalErrorAndAllowsRetry()
    {
        var failure = new IOException();
        Exception? reported = null;
        string? opened = null;
        var request = new RfFileDropRequest(() => true, path => { opened = path; return Task.CompletedTask; }, ex => reported = ex);
        await request.ReadAsync(() => Task.FromException<IEnumerable<string>>(failure));
        Assert.Same(failure, reported);
        await request.ReadAsync(() => Task.FromResult<IEnumerable<string>>(["retry.raw"]));
        Assert.Equal("retry.raw", opened);
    }

    private static Task UnexpectedOpen(string path) => throw new Xunit.Sdk.XunitException($"Unexpected open: {path}");
    private static void UnexpectedError(Exception error) => Assert.Fail(error.ToString());
}
