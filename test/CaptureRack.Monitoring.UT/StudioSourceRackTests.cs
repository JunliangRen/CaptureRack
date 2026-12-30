using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class StudioSourceRackTests
{
    private static string Label(string key) => $"[{key}]";

    [Theory]
    [InlineData("blackmagic.decklink")]
    [InlineData("builtin.test-signal")]
    [InlineData("windows.directshow")]
    [InlineData("windows.firewire")]
    [InlineData("windows.signalcapture")]
    public void NativeHeaderAndBadgesFollowOnlyTheFileWriter(string id)
    {
        var sources = StudioSourceCatalog.All;
        var expected = sources.Single(s => s.Id == id);
        foreach (bool writing in new[] { false, true, false, true, false })
        {
            var rack = StudioSourceRack.Create(sources, id, writing, Label);
            Assert.Equal(sources, rack.Items.Select(item => item.Source));
            Assert.Same(rack.Current, Assert.Single(rack.Items, item => item.Selected));
            Assert.Same(expected, rack.Current.Source);
            Assert.Equal($"[Capture] \u00B7 [{expected.Name}]", rack.AccessibleName);
            foreach (var item in rack.Items)
            {
                Assert.Equal(Label(item.Source.Name), item.Name);
                Assert.Equal(Label(item.Source.Description), item.Subtitle);
                bool recording = writing && item.Source == expected;
                Assert.Equal(recording, item.Writing);
                Assert.Equal(recording ? "[RecordingClock]" :
                    item.Source == StudioSourceCatalog.Audio ? "[SourceStatusPlanned]" : null, item.Badge);
            }
        }
    }

    [Theory]
    [InlineData("linux.v4l2", "V4l2CameraName", "V4l2CameraDescription")]
    [InlineData("macos.avfoundation", "AvCameraName", "AvCameraDescription")]
    public void PlatformCameraKeepsItsIdentityAndDoesNotUnlockOtherNativeInputs(string id, string name, string description)
    {
        var camera = StudioSourceCatalog.DirectShow with { Id = id, Name = name, Description = description };
        var sources = StudioSourceCatalog.All.Select(s => s == StudioSourceCatalog.DirectShow ? camera : s).ToArray();
        var rack = StudioSourceRack.Create(sources, id, false, Label, s => s == camera);
        Assert.Equal(Label(name), rack.Current.Name);
        Assert.Equal(Label(description), rack.Current.Subtitle);
        Assert.Null(rack.Current.Badge);
        Assert.Equal<string>(["blackmagic.decklink", "windows.firewire"],
            rack.Items.Where(item => item.Badge == "[StudioNativeSource]").Select(item => item.Source.Id));
        Assert.Null(rack.Items.Single(item => item.Source == StudioSourceCatalog.Rf).Badge);
        var recording = StudioSourceRack.Create(sources, id, true, Label, _ => true);
        Assert.Equal("[RecordingClock]", recording.Current.Badge);
        Assert.DoesNotContain(recording.Items, item => item.Badge == "[StudioNativeSource]");
    }

    [Theory]
    [InlineData("windows.audio", "[SourceStatusPlanned]")]
    [InlineData("windows.directshow", "[StudioNativeSource]")]
    [InlineData("builtin.test-signal", null)]
    public void SelectingAWorkspaceDoesNotHideItsAvailability(string id, string? expected)
    {
        var rack = StudioSourceRack.Create(StudioSourceCatalog.All, id, false, Label, _ => false);
        Assert.Equal(expected, rack.Current.Badge);
        Assert.DoesNotContain(rack.Items, item => item.Writing);
    }
}
