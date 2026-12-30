using CaptureRack.Monitoring.Video;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class MonitorOptionsStateTests
{
    private static readonly MonitorOptionsState Default = new("BobWeave", false, "Auto", "Auto", false, false, true, .8);

    [Theory]
    [InlineData("Off", true)]
    [InlineData("BobWeave", false)]
    [InlineData("BobWeave2x", true)]
    [InlineData("bobweave", false)]
    public void ProgressiveLockOnlyMasksThePreferredFilter(string filter, bool custom)
    {
        var initial = Default with { Deinterlace = filter };
        var scan = new PreviewScanState();
        var current = initial;
        scan.Changed += () => current = initial with { DeinterlaceLocked = scan.DeinterlaceLocked };
        foreach (bool? signal in new bool?[] { true, false, false, null, false, true })
        {
            scan.Observe(signal);
            Assert.Equal(signal == false ? "Off" : filter, current.EffectiveDeinterlace);
            Assert.Equal(filter, current.Deinterlace);
            Assert.Equal(signal != false && custom, current.HasOverrides);
        }
    }

    [Fact]
    public void DisplayOverridesFollowTheNativeToolbarForEveryGuideAndScanCombination()
    {
        foreach (var aspect in new[] { "auto", "Ratio4x3", "Ratio16x9", "Square1x1", "legacy" })
            foreach (var matrix in new[] { "AUTO", "Bt601", "Bt709" })
                for (int flags = 0; flags < 16; flags++)
                {
                    var state = Default with
                    {
                        Aspect = aspect,
                        Matrix = matrix,
                        SafeArea = (flags & 1) != 0,
                        Ntsc480Guide = (flags & 2) != 0,
                        DeinterlaceLocked = (flags & 4) != 0,
                        Listening = (flags & 8) != 0,
                        Volume = 0
                    };
                    Assert.Equal(aspect != "auto" || matrix != "AUTO" || (flags & 3) != 0, state.HasOverrides);
                }
    }

    [Theory]
    [InlineData(-.25, 0, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(.005, .005, 0)]
    [InlineData(.015, .015, 2)]
    [InlineData(.375, .375, 38)]
    [InlineData(.8, .8, 80)]
    [InlineData(1, 1, 100)]
    [InlineData(2, 1, 100)]
    public void MuteRetainsGainAndOnlyTheSliderRounds(double volume, double gain, int percent)
    {
        foreach (var listening in new[] { false, true })
        {
            var state = Default with { Listening = listening, Volume = volume };
            Assert.Equal(gain, state.Gain);
            Assert.Equal(percent, state.VolumePercent);
            Assert.False(state.HasOverrides);
        }
    }
}
