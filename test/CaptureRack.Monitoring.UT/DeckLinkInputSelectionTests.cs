using CaptureRack.App;
using CaptureRack.App.Views;
using CaptureRack.DeckLink;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkInputSelectionTests
{
    private static readonly CaptureDevice First = new(0, "Duo", "HDMI", "Embedded", [], true, true,
        [new(1, "SDI", [], []), new(2, "HDMI", [], [])], [new(1, "Embedded"), new(16, "XLR")], false)
    { PersistentId = 41 };
    private static readonly CaptureDevice Second = First with { Index = 1, PersistentId = 42 };
    private static readonly DeckLinkSettings Saved = new()
    {
        DeviceId = 41,
        DeviceName = "Duo",
        VideoSource = 1,
        AudioSource = 16,
        ModeSelected = true,
        ModeId = 77,
        AudioChannels = 8,
        AnalogAudioGainLeftDb = 1.5
    };

    [Fact]
    public void NoPreferenceTakesFirstDeviceButAnEmptyCatalogHasNone()
    {
        Assert.Same(Second, DeckLinkInputSelection.FindDevice([Second, First], null, null));
        Assert.Null(DeckLinkInputSelection.FindDevice([], null, null));
    }

    [Fact]
    public void PersistentIdWinsOverDisplayNameAndCatalogOrder()
    {
        Assert.Same(First, DeckLinkInputSelection.FindDevice([Second, First], 41, "Old name"));
        Assert.Null(DeckLinkInputSelection.FindDevice([Second], 41, "Duo"));
        Assert.Null(DeckLinkInputSelection.FindDevice([First, First with { Name = "Other" }], 41, "Duo"));
    }

    [Fact]
    public void OnlyUnambiguousLegacyNamesUpgradeToPersistentIds()
    {
        Assert.Null(DeckLinkInputSelection.FindDevice([First, Second], null, "Duo"));
        Assert.Null(DeckLinkInputSelection.FindDevice([First], null, "duo"));
        var device = DeckLinkInputSelection.FindDevice([First], null, "Duo");
        var selection = new DeckLinkInputSelection(device, null, null, null);
        Assert.Equal(Saved, selection.Save(Saved with { DeviceId = null }));
    }

    [Fact]
    public void InitialRoutingUsesReportedConnectorsAndPreservesOtherPreferences()
    {
        var preferences = new DeckLinkSettings { ModeSelected = true, ModeId = 33, AudioChannels = 8 };
        Assert.Equal(preferences with { VideoSource = 2, AudioSource = 1 },
            DeckLinkInputSelection.InitialRouting([First, Second], preferences));
        Assert.Equal(preferences with { VideoSource = 1, AudioSource = 16 },
            DeckLinkInputSelection.InitialRouting([First], preferences with { VideoSource = 1, AudioSource = 16 }));
        Assert.Equal(preferences, DeckLinkInputSelection.InitialRouting([First with { VideoInput = "?", AudioInput = "?" }], preferences));
        Assert.Equal(preferences, DeckLinkInputSelection.InitialRouting([], preferences));
    }

    [Theory]
    [InlineData(41L, null)]
    [InlineData(0x100000029L, null)]
    [InlineData(null, "Duo")]
    [InlineData(42L, "Duo")]
    public void IdentifiedDeviceNeverBorrowsAnotherRoute(long? id, string? name)
    {
        var saved = new DeckLinkSettings { DeviceId = id, DeviceName = name };
        Assert.Same(saved, DeckLinkInputSelection.InitialRouting([First], saved));
    }

    [Fact]
    public void DisconnectedCardAndUnavailableRoutesSurviveUnrelatedSettingsSaves()
    {
        Assert.Same(Saved, default(DeckLinkInputSelection).Save(Saved));
        var selection = new DeckLinkInputSelection(First with { Name = "New" }, null, null, null);
        Assert.Equal(Saved with { DeviceName = "New" }, selection.Save(Saved));
        Assert.Equal(Saved with { AudioSource = 1 }, new DeckLinkInputSelection(First, 1, 1, null).Save(Saved));
    }

    [Fact]
    public void SwitchingCardsNeverInheritsRoutesFromSameNamedDevice()
    {
        var selection = new DeckLinkInputSelection(Second, null, null, null);
        Assert.Equal(Saved with { DeviceId = 42, VideoSource = null, AudioSource = null, ModeId = null, ModeSelected = false },
            selection.Save(Saved));
    }

    [Fact]
    public void SwitchingVideoRouteDropsOldModeButPreservesMissingAudio()
    {
        var selection = new DeckLinkInputSelection(First, 2, null, null);
        Assert.Equal(Saved with { VideoSource = 2, ModeSelected = false, ModeId = null }, selection.Save(Saved));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(55u)]
    public void ExplicitModeIncludingAutomaticReplacesPreviousMode(uint? id)
    {
        var selection = new DeckLinkInputSelection(First, 1, 16, new("Selected", id));
        Assert.Equal(Saved with { ModeId = id }, selection.Save(Saved));
    }
}
