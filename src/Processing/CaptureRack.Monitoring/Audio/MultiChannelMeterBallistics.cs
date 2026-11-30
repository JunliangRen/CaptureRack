using CaptureRack.Audio;

namespace CaptureRack.App;

public sealed class MultiChannelMeterBallistics
{
    private const double FloorDb = -60.0;
    private const double DecayPerFrame = 0.42;
    private const double PeakHoldDecayPerFrame = 0.22;
    private const int PeakHoldFrames = 72;

    private readonly double[] targetDb = new double[AudioMonitorRoute.MaxSupportedChannels];
    private readonly double[] displayedDb = new double[AudioMonitorRoute.MaxSupportedChannels];
    private readonly double[] peakHoldDb = new double[AudioMonitorRoute.MaxSupportedChannels];
    private readonly int[] holdCounter = new int[AudioMonitorRoute.MaxSupportedChannels];
    private readonly long[] rawClips = new long[AudioMonitorRoute.MaxSupportedChannels];
    private readonly long[] clipBaseline = new long[AudioMonitorRoute.MaxSupportedChannels];

    public int ChannelCount { get; private set; } = 2;

    public MultiChannelMeterBallistics() => Reset();

    public void Reset()
    {
        ChannelCount = 2;
        Array.Fill(targetDb, FloorDb);
        Array.Fill(displayedDb, FloorDb);
        Array.Fill(peakHoldDb, FloorDb);
        Array.Clear(holdCounter);
        Array.Clear(rawClips);
        Array.Clear(clipBaseline);
    }

    public void UpdateInput(StereoLevels audio)
    {
        var count = Math.Clamp(audio.ChannelCount, 1, AudioMonitorRoute.MaxSupportedChannels);
        ChannelCount = count;
        for (var ch = 0; ch < count; ch++)
        {
            var peak = audio.PeakForChannel(ch);
            var clips = audio.ClipsForChannel(ch);
            targetDb[ch] = peak > 0 ? Math.Clamp(20 * Math.Log10(peak), FloorDb, 0) : FloorDb;
            if (clips < clipBaseline[ch])
                clipBaseline[ch] = 0;
            rawClips[ch] = clips;
        }
        for (var ch = count; ch < AudioMonitorRoute.MaxSupportedChannels; ch++)
        {
            targetDb[ch] = FloorDb;
            rawClips[ch] = 0;
            clipBaseline[ch] = 0;
        }
    }

    public void StepFrame()
    {
        for (var ch = 0; ch < ChannelCount; ch++)
        {
            displayedDb[ch] = targetDb[ch] >= displayedDb[ch]
                ? targetDb[ch]
                : Math.Max(targetDb[ch], displayedDb[ch] - DecayPerFrame);

            if (displayedDb[ch] >= peakHoldDb[ch])
            {
                peakHoldDb[ch] = displayedDb[ch];
                holdCounter[ch] = PeakHoldFrames;
            }
            else if (holdCounter[ch] > 0)
            {
                holdCounter[ch]--;
            }
            else
            {
                peakHoldDb[ch] = Math.Max(displayedDb[ch], peakHoldDb[ch] - PeakHoldDecayPerFrame);
            }
        }
    }

    public double NormalizedLevel(int channel) =>
        channel >= 0 && channel < AudioMonitorRoute.MaxSupportedChannels ? Normalize(displayedDb[channel]) : 0;

    public double NormalizedPeakHold(int channel) =>
        channel >= 0 && channel < AudioMonitorRoute.MaxSupportedChannels ? Normalize(peakHoldDb[channel]) : 0;

    public long VisibleClips(int channel) =>
        channel >= 0 && channel < AudioMonitorRoute.MaxSupportedChannels ? Math.Max(0, rawClips[channel] - clipBaseline[channel]) : 0;

    public void ResetClipLatch(int channel)
    {
        if (channel >= 0 && channel < AudioMonitorRoute.MaxSupportedChannels)
            clipBaseline[channel] = rawClips[channel];
    }

    public void FillClippedPairs(Span<bool> clippedPairs)
    {
        var pairs = Math.Min(clippedPairs.Length, (ChannelCount + 1) / 2);
        clippedPairs.Clear();
        for (var p = 0; p < pairs; p++)
        {
            var left = VisibleClips(p * 2) > 0;
            var right = p * 2 + 1 < ChannelCount && VisibleClips(p * 2 + 1) > 0;
            clippedPairs[p] = left || right;
        }
    }

    private static double Normalize(double db) => Math.Clamp((60.0 + db) / 60.0, 0.0, 1.0);
}
