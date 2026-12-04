using CaptureRack.Camera;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public class CameraPropertyTests
{
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, true, false)]
    public void AutomaticSelectionFollowsReportedModes(bool auto, bool manual, bool current, bool expected)
    {
        CameraProperty property = new("Focus", 0, 10, 1, 0, 5, auto, manual, current);
        Assert.Equal(expected, property.IsAutomatic);
        Assert.Equal(manual, property.AcceptsManualValue(5));
    }

    [Theory]
    [InlineData(-7, true)]
    [InlineData(-2, true)]
    [InlineData(8, true)]
    [InlineData(6, false)]
    [InlineData(-8, false)]
    [InlineData(9, false)]
    public void ManualValidationUsesDriverOriginAndStep(int value, bool accepted)
    {
        CameraProperty property = new("Focus", -7, 8, 5, null, -2, false, true, false);
        Assert.Equal(accepted, property.AcceptsManualValue(value));
        Assert.False(property.HasSelectableDefault);
    }

    [Fact]
    public void ListedChoicesAndToggleDefaultsUseOnlySelectableEntries()
    {
        CameraProperty menu = new("FieldOfView", 65, 90, 1, 78, 90, false, true, false)
        {
            Choices = [new(65, "65°"), new(78, "78°"), new(90, "90°")]
        };
        Assert.True(menu.IsDiscrete);
        Assert.True(menu.HasSelectableDefault);
        Assert.False((menu with { DefaultValue = 66 }).HasSelectableDefault);
        Assert.False(menu.AcceptsManualValue(70));
        Assert.True(menu.AcceptsManualValue(78));
        CameraProperty toggle = new("ColorEnable", 0, 1, 1, 0, 1, false, true, false) { IsToggle = true };
        Assert.True(toggle.IsDiscrete);
        Assert.True(toggle.HasSelectableDefault);
        Assert.False((toggle with { DefaultValue = 2 }).HasSelectableDefault);
    }

    [Fact]
    public void AppleReportsOnlySupportedModesAndNoInventedDefault()
    {
        const string json = """[{"id":"Focus","current":2,"modes":[0,2]},{"id":"Exposure","current":0,"modes":[]}]""";
        var focus = Assert.Single(Camera.MacOS.AvCamera.ParseProperties(json));
        Assert.Equal("Focus", focus.Id);
        Assert.Equal(2, focus.Value);
        Assert.False(focus.HasSelectableDefault);
        Assert.False(focus.AcceptsManualValue(1));
        Assert.True(focus.AcceptsManualValue(0));
        Assert.Equal(new[] { "CameraLockedMode", "CameraContinuousMode" }, focus.Choices!.Select(c => c.Label));
        Assert.All(focus.Choices!, c => Assert.True(c.Localize));
    }
}
