using CaptureRack.Audio;

namespace CaptureRack.App;

public enum AudioMeterDisplayMode
{
    Auto = 0,
    All = 1,
    MonitoredPair = 2
}

public static class MultiChannelMeterPolicy
{
    public const double ActivityThresholdLinear = 0.000251188643150958; // -72 dBFS
    public const int DefaultAttackFrames = 9;    // ~150 ms at 60 fps
    public const int DefaultHoldFrames = 600;    // ~10 s at 60 fps

    public static int[] ComputeVisibleChannels(
        int totalChannels,
        AudioMeterDisplayMode displayMode,
        AudioMonitorRoute route,
        ReadOnlySpan<bool> activePairs,
        ReadOnlySpan<bool> clippedPairs)
    {
        var safeChannels = Math.Clamp(totalChannels, 1, AudioMonitorRoute.MaxSupportedChannels);
        if (safeChannels == 1)
            return [0];
        if (safeChannels == 2)
            return [0, 1];

        var pairCount = (safeChannels + 1) / 2;
        var clampedRoute = route.ClampForChannels(safeChannels);

        if (displayMode == AudioMeterDisplayMode.All)
        {
            var all = new int[safeChannels];
            for (var i = 0; i < safeChannels; i++)
                all[i] = i;
            return all;
        }

        var visible = new List<int>(safeChannels);
        if (displayMode == AudioMeterDisplayMode.MonitoredPair && clampedRoute.Mode == AudioMonitorMode.Pair)
        {
            AppendPair(visible, clampedRoute.PairIndex, safeChannels);
            return [.. visible];
        }

        // Auto mode (and MonitoredPair fallback when route is Downmix):
        // Always include Ch 1-2, the monitored pair (if Pair mode), and every active or clipped pair.
        for (var pair = 0; pair < pairCount; pair++)
        {
            var isPrimary = pair == 0;
            var isMonitored = clampedRoute.Mode == AudioMonitorMode.Pair && clampedRoute.PairIndex == pair;
            var isActive = pair < activePairs.Length && activePairs[pair];
            var isClipped = pair < clippedPairs.Length && clippedPairs[pair];
            if (isPrimary || isMonitored || isActive || isClipped)
                AppendPair(visible, pair, safeChannels);
        }

        return [.. visible];
    }

    public static double ComputePanelWidth(int visibleChannelCount, bool multiChannel = false) => visibleChannelCount switch
    {
        <= 2 => multiChannel ? 104 : 86,
        <= 4 => 124,
        <= 6 => 152,
        <= 8 => 184,
        <= 12 => 248,
        _ => 312
    };

    private static void AppendPair(List<int> list, int pairIndex, int totalChannels)
    {
        var left = pairIndex * 2;
        if (left < totalChannels)
            list.Add(left);
        var right = left + 1;
        if (right < totalChannels)
            list.Add(right);
    }
}

public sealed class MultiChannelActivityTracker(
    int attackFrames = MultiChannelMeterPolicy.DefaultAttackFrames,
    int holdFrames = MultiChannelMeterPolicy.DefaultHoldFrames)
{
    private readonly int attack = Math.Max(1, attackFrames);
    private readonly int hold = Math.Max(1, holdFrames);
    private readonly int[] aboveCount = new int[AudioMonitorRoute.MaxSupportedPairs];
    private readonly int[] holdRemaining = new int[AudioMonitorRoute.MaxSupportedPairs];
    private readonly bool[] pairActive = new bool[AudioMonitorRoute.MaxSupportedPairs];

    public void Reset()
    {
        Array.Clear(aboveCount);
        Array.Clear(holdRemaining);
        Array.Clear(pairActive);
    }

    public void Observe(StereoLevels levels)
    {
        var channels = Math.Clamp(levels.ChannelCount, 1, AudioMonitorRoute.MaxSupportedChannels);
        var pairs = (channels + 1) / 2;
        for (var p = 0; p < pairs; p++)
        {
            var left = levels.PeakForChannel(p * 2);
            var right = p * 2 + 1 < channels ? levels.PeakForChannel(p * 2 + 1) : 0;
            var peak = Math.Max(left, right);
            if (peak > MultiChannelMeterPolicy.ActivityThresholdLinear)
            {
                aboveCount[p]++;
                if (aboveCount[p] >= attack)
                {
                    pairActive[p] = true;
                    holdRemaining[p] = hold;
                }
            }
            else
            {
                aboveCount[p] = 0;
                if (pairActive[p])
                {
                    if (holdRemaining[p] > 0)
                        holdRemaining[p]--;
                    if (holdRemaining[p] == 0)
                        pairActive[p] = false;
                }
            }
        }
        for (var p = pairs; p < pairActive.Length; p++)
        {
            aboveCount[p] = 0;
            holdRemaining[p] = 0;
            pairActive[p] = false;
        }
    }

    public int ActivePairMask(int totalChannels)
    {
        var pairs = (Math.Clamp(totalChannels, 1, AudioMonitorRoute.MaxSupportedChannels) + 1) / 2;
        var mask = 1;
        for (var p = 0; p < pairs; p++)
        {
            if (pairActive[p])
                mask |= 1 << p;
        }
        return mask;
    }

    public ReadOnlySpan<bool> ActivePairs => pairActive;
}
