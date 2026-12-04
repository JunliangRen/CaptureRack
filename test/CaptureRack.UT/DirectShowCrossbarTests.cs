using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text.Json;
using CaptureRack.Camera;
using CaptureRack.DirectShow.Windows.Capture;
using CaptureRack.DirectShow.Windows.Interop;
using Xunit;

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
internal sealed partial class TestCrossbar : ITestCrossbar
{
    internal bool MultipleDecoders { get; init; }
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
        return 0;
    }
}
