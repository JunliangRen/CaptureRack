using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text.Json;
using CaptureRack.Camera;
using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.DirectShow.Windows.Interop;
using Xunit;
using static CaptureRack.DirectShow.Windows.Interop.DirectShowInterop;

namespace CaptureRack.UT;

public sealed class DirectShowCrossbarTests
{
    [Fact]
    public void ListsOnlyRoutablePhysicalVideoPinsWithTheirDriverIndices()
    {
        var fixture = new TestCrossbar();
        using var bar = fixture.Export();
        var (choices, current) = DirectShowCrossbar.Read(bar.Value);
        Assert.Equal<CameraInput>([new(0, "Composite (#0)"), new(2, "S-Video"), new(4, "Composite (#4)")],
            choices.Select(route => route.Input));
        Assert.All(choices, route => Assert.Equal(1, route.OutputPin));
        Assert.Equal(choices[0], current);
        DirectShowCrossbar.Select(bar.Value, current!);
        Assert.Empty(fixture.Writes);
        DirectShowCrossbar.Select(bar.Value, choices[1]);
        Assert.Equal([(1, 2)], fixture.Writes);
        Assert.Equal(choices[1], DirectShowCrossbar.Read(bar.Value).Current);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void RejectedOrUnconfirmedSwitchCannotStartCapture(int status, bool ignore)
    {
        var fixture = new TestCrossbar { RouteStatus = status, IgnoreSwitch = ignore };
        using var bar = fixture.Export();
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(bar.Value, new(1, new(2, "S-Video"))));
        Assert.Equal(0u, DirectShowCrossbar.Read(bar.Value).Current!.Input.Index);
    }

    [Fact]
    public void MissingAndAmbiguousDecodersDoNotExposeOrWriteRoutes()
    {
        Assert.Empty(DirectShowCrossbar.Read(0).Choices);
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(0, new(1, new(0, "Composite"))));
        var fixture = new TestCrossbar { MultipleDecoders = true };
        using var bar = fixture.Export();
        Assert.Empty(DirectShowCrossbar.Read(bar.Value).Choices);
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(bar.Value, new(1, new(2, "S-Video"))));
        Assert.Empty(fixture.Writes);
    }

    [Fact]
    public void MissingOutputTypeDoesNotFallBackToTheOtherDecoder()
    {
        var fixture = new TestCrossbar { UnreadableOutput = 0 };
        using var bar = fixture.Export();
        Assert.Empty(DirectShowCrossbar.Read(bar.Value).Choices);
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(bar.Value, new(1, new(2, "S-Video"))));
        Assert.Empty(fixture.Writes);
    }

    [Fact]
    public unsafe void MultipleOutputsFollowThePinConnectedToTheSelectedCaptureFilter()
    {
        using var apartment = new ComApartment();
        var media = new DirectShowMediaType { Major = Guid.NewGuid(), Subtype = Guid.NewGuid() };
        using var capture = new DirectShowSink(&media, _ => true, _ => { });
        using var other = new DirectShowSink(&media, _ => true, _ => { });
        using var first = new FireWireReplayFilter(other);
        using var second = new FireWireReplayFilter(capture);
        using var capturePin = new ComReference(DirectShowInterop.Export(capture, Pin));
        using var otherPin = new ComReference(DirectShowInterop.Export(other, Pin));
        using var filter = new ComReference(DirectShowInterop.Export(capture, BaseFilter));
        Assert.Equal(Ok, first.Connect(otherPin.Value, &media));
        var fixture = new TestCrossbar { MultipleDecoders = true, FilterPins = [capture, first, second] };
        using var bar = fixture.Export();
        Assert.Empty(DirectShowCrossbar.Read(bar.Value, filter.Value).Choices);
        Assert.Equal(Ok, second.Connect(capturePin.Value, &media));
        var (choices, current) = DirectShowCrossbar.Read(bar.Value, filter.Value);
        Assert.Equal(3, choices.Length);
        Assert.All(choices, choice => Assert.Equal(1, choice.OutputPin));
        Assert.Equal(choices[0], current);
        DirectShowCrossbar.Select(bar.Value, choices[1], filter.Value);
        Assert.Equal([(1, 2)], fixture.Writes);

        fixture.FilterPins = [second, second]; // Two paths to the same capture filter are ambiguous.
        Assert.Empty(DirectShowCrossbar.Read(bar.Value, filter.Value).Choices);
        Assert.Throws<IOException>(() => DirectShowCrossbar.Confirm(bar.Value, choices[1], filter.Value));
        fixture.FilterPins = [second]; // Pin enumeration no longer matches the driver's output count.
        Assert.Empty(DirectShowCrossbar.Read(bar.Value, filter.Value).Choices);
        Assert.Single(fixture.Writes);
    }

    [Theory]
    [InlineData(0, "Composite (#0)", 48)]
    [InlineData(2, "S-Video", 192)]
    public async Task ConfirmedPortSuppliesThePreviewAndRecordedPixels(int index, string name, byte luma)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "input.mkv");
            var requested = new DirectShowInputRoute(1, new((uint)index, name));
            path = await RecordConnectedInput(path, requested, luma)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            using var report = JsonDocument.Parse(await File.ReadAllBytesAsync(
                CaptureRack.QualityControl.NativeCaptureReport.PathFor(path), TestContext.Current.CancellationToken));
            var connector = report.RootElement.GetProperty("video").GetProperty("inputConnector");
            Assert.Equal(index, connector.GetProperty("index").GetInt32());
            Assert.Equal(name, connector.GetProperty("name").GetString());
            if (Environment.GetEnvironmentVariable("CAPTURERACK_TEST_SIGNAL_QC") == "1")
                await DirectShowRecordingTests.AssertDecodedPixelsAsync(path, [luma, 128, luma, 128, luma, 128, luma, 128]);
        }
        finally { folder.Delete(true); }
    }

    private static unsafe Task<string> RecordConnectedInput(string path, DirectShowInputRoute requested, byte expected)
    {
        using var apartment = new ComApartment();
        var session = new DirectShowSampleSession();
        var media = new DirectShowMediaType { Major = Guid.NewGuid(), Subtype = Guid.NewGuid() };
        using var sink = new DirectShowSink(&media, session.ReceiveVideo, message => throw new IOException(message));
        using var unused = new FireWireReplayFilter(sink);
        using var source = new FireWireReplayFilter(sink);
        using var input = new ComReference(DirectShowInterop.Export(sink, Pin));
        using var filter = new ComReference(DirectShowInterop.Export(sink, BaseFilter));
        Assert.Equal(Ok, source.Connect(input.Value, &media));
        var fixture = new TestCrossbar { MultipleDecoders = true, FilterPins = [unused, sink, source] };
        using var bar = fixture.Export();
        DirectShowCrossbar.Select(bar.Value, requested, filter.Value);
        var current = DirectShowCrossbar.Read(bar.Value, filter.Value).Current;
        Assert.NotNull(current);
        session.SetFormats(DirectShowRecordingTests.Video() with { InputConnector = current.Input }, null);
        var writer = session.StartRecording(path);
        try
        {
            Assert.Equal(Ok, sink.Run(0));
            // The two physical signals are distinct and the simulated switch drives the output.
            byte level = fixture.Current switch { 0 => 48, 2 => 192, _ => 16 };
            Assert.Equal(Ok, source.Send([level, 128, level, 128, level, 128, level, 128], false, 0, 333333));
            Assert.True(session.Frames.TryRead(out var frame));
            using (frame) Assert.Equal(expected, frame.Buffer[0]);
        }
        finally
        {
            session.FinishRecording(writer);
            session.End(null);
        }
        return writer.Completion;
    }

    [Fact]
    public void UnknownRouteAndChangedPinsAreNeverLabelledAsTheRequestedInput()
    {
        var fixture = new TestCrossbar { Current = -1 };
        using var bar = fixture.Export();
        var (choices, current) = DirectShowCrossbar.Read(bar.Value);
        Assert.Null(current);
        var route = choices[1];
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(bar.Value, route with { Input = new(2, "RGB") }));
        Assert.Throws<IOException>(() => DirectShowCrossbar.Select(bar.Value, route with { OutputPin = 0 }));
        Assert.Empty(fixture.Writes);
        var request = new DirectShowInspectionRequest(DirectShowInspectionOperation.Probe) { InputRoute = route };
        DirectShowCrossbar.Select(bar.Value, JsonSerializer.Deserialize<DirectShowInspectionRequest>(JsonSerializer.Serialize(request))!.InputRoute!);
        fixture.Current = 4;
        Assert.Throws<IOException>(() => DirectShowCrossbar.Confirm(bar.Value, route));
    }
}

[GeneratedComInterface, Guid("C6E13380-30AC-11D0-A18C-00A0C9118956")]
internal partial interface ITestCrossbar
{
    [PreserveSig] int GetPinCounts(out int outputs, out int inputs);
    [PreserveSig] int CanRoute(int output, int input);
    [PreserveSig] int Route(int output, int input);
    [PreserveSig] int IsRoutedTo(int output, out int input);
    [PreserveSig] int GetPinInfo(int isInput, int index, out int related, out int type);
}

[GeneratedComClass]
internal sealed unsafe partial class TestCrossbar : ITestCrossbar, IDirectShowFilter
{
    internal object[] FilterPins { get; set; } = [];
    public int EnumPins(nint* pins)
    {
        *pins = DirectShowInterop.Export(new CrossbarTestPins(FilterPins), DirectShowInterop.EnumPins);
        return Ok;
    }

    public int GetClassID(Guid* id) => NotImplemented;
    public int Stop() => NotImplemented;
    public int Pause() => NotImplemented;
    public int Run(long start) => NotImplemented;
    public int GetState(uint timeout, int* result) => NotImplemented;
    public int SetSyncSource(nint clock) => NotImplemented;
    public int GetSyncSource(nint* clock) => NotImplemented;
    public int FindPin(char* id, nint* pin) => NotImplemented;
    public int QueryFilterInfo(DirectShowFilterInfo* info) => NotImplemented;
    public int JoinFilterGraph(nint graph, char* name) => NotImplemented;
    public int QueryVendorInfo(nint* vendor) => NotImplemented;

    internal bool MultipleDecoders { get; init; }
    internal int UnreadableOutput { get; init; } = -1;
    internal int Current { get; set; }
    internal bool IgnoreSwitch { get; init; }
    internal int RouteStatus { get; init; }
    internal List<(int Output, int Input)> Writes { get; } = [];
    internal ComReference Export() => new(DirectShowInterop.Export(this, DirectShowCrossbar.InterfaceId));
    public int GetPinCounts(out int outputs, out int inputs) { outputs = 2; inputs = 5; return 0; }
    public int CanRoute(int output, int input) => output == 1 && input != 3 ? 0 : 1;
    public int Route(int output, int input)
    {
        Writes.Add((output, input));
        if (RouteStatus == 0 && !IgnoreSwitch) Current = input;
        return RouteStatus;
    }

    public int IsRoutedTo(int output, out int input) { input = Current; return output == 1 ? 0 : -1; }
    public int GetPinInfo(int isInput, int index, out int related, out int type)
    {
        related = -1;
        type = isInput == 0 ? (index == 1 || MultipleDecoders ? 12 : 0x1009)
            : index switch { 0 or 4 => 2, 1 => 0x1001, 2 => 3, _ => 5 };
        return isInput == 0 && index == UnreadableOutput ? Fail : Ok;
    }
}

[GeneratedComClass]
internal sealed unsafe partial class CrossbarTestPins(object[] pins) : IDirectShowEnumPins
{
    private int index;
    public int Next(uint count, nint* output, uint* fetched)
    {
        if (count != 1) return InvalidArgument;
        bool more = index < pins.Length;
        *output = more ? DirectShowInterop.Export(pins[index++], Pin) : 0;
        *fetched = more ? 1u : 0u;
        return more ? Ok : False;
    }

    public int Skip(uint count) => NotImplemented;
    public int Reset() { index = 0; return Ok; }
    public int Clone(nint* result) => NotImplemented;
}
