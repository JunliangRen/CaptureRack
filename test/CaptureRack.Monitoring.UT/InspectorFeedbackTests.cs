using System.Globalization;
using CaptureRack.Monitoring.Session;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class InspectorFeedbackTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", true)]
    [InlineData("Write failed", true)]
    public void OrdinaryInspectorShowsOnlyTheSettingsFailure(string? error, bool warning)
    {
        Assert.Equal(new InspectorFeedback(error, warning), InspectorFeedback.Settings(error));
    }

    [Theory]
    [InlineData("Write failed", false, "Studio", true, true, "Write failed", true)]
    [InlineData("Write failed", true, null, true, true, "Write failed", true)]
    [InlineData("", false, "Studio", true, true, null, true)]
    [InlineData(null, false, "Studio", false, false, "Missing: Studio", true)]
    [InlineData(null, false, "Studio", true, true, "Missing: Studio", true)]
    [InlineData(null, true, "Studio", true, true, "Missing selection", true)]
    [InlineData(null, true, null, false, true, "Capture active", false)]
    [InlineData(null, false, null, true, false, null, true)]
    [InlineData(null, true, "Studio", false, false, null, false)]
    public void DeckLinkUsesNativeNoticeOrder(string? error, bool hasDevice, string? savedDevice,
        bool missing, bool capturing, string? text, bool warning)
    {
        static string Localize(string key) => key switch
        {
            "MissingDevice" => "Missing: {0}",
            "MissingSelection" => "Missing selection",
            "ChangeCapture" => "Capture active",
            _ => throw new ArgumentException(key)
        };
        Assert.Equal(new InspectorFeedback(text, warning), InspectorFeedback.DeckLink(
            error, hasDevice, savedDevice, missing, capturing, Localize, CultureInfo.InvariantCulture));
    }
}
