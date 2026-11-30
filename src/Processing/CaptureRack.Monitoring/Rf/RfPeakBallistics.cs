namespace CaptureRack.App;

public sealed class RfPeakBallistics
{
    private const double DecayPerFrame = 0.022;
    private const double PeakHoldDecayPerFrame = 0.012;
    private const int PeakHoldFrames = 54; // ~0.9 s at 60 fps

    private double targetHigh;
    private double targetLow;
    private double displayedHigh;
    private double displayedLow;
    private double holdHigh;
    private double holdLow;
    private int holdHighCounter;
    private int holdLowCounter;

    private long rawPositiveClips;
    private long rawNegativeClips;
    private long positiveClipBaseline;
    private long negativeClipBaseline;

    public double PositiveNormalized => displayedHigh;
    public double NegativeNormalized => displayedLow;
    public double PositivePeakHold => holdHigh;
    public double NegativePeakHold => holdLow;
    public long VisiblePositiveClips => Math.Max(0, rawPositiveClips - positiveClipBaseline);
    public long VisibleNegativeClips => Math.Max(0, rawNegativeClips - negativeClipBaseline);

    public void Reset()
    {
        targetHigh = targetLow = displayedHigh = displayedLow = holdHigh = holdLow = 0;
        holdHighCounter = holdLowCounter = 0;
        rawPositiveClips = rawNegativeClips = positiveClipBaseline = negativeClipBaseline = 0;
    }

    public (bool NewPositiveClip, bool NewNegativeClip) UpdateInput(
        int minCode, int maxCode, int fullScale, long totalPositiveClips, long totalNegativeClips,
        double positiveShortPeak, double negativeShortPeak)
    {
        var safeScale = Math.Max(2, fullScale);
        var peakHigh = Math.Clamp((double)Math.Max(0, maxCode) / (safeScale - 1), 0.0, 1.0);
        var peakLow = Math.Clamp((double)Math.Max(0, -minCode) / safeScale, 0.0, 1.0);

        targetHigh = Math.Clamp(positiveShortPeak / (safeScale - 1), 0, peakHigh);
        targetLow = Math.Clamp(negativeShortPeak / safeScale, 0, peakLow);

        if (totalPositiveClips < rawPositiveClips)
            positiveClipBaseline = 0;
        if (totalNegativeClips < rawNegativeClips)
            negativeClipBaseline = 0;

        var newPos = totalPositiveClips > rawPositiveClips;
        var newNeg = totalNegativeClips > rawNegativeClips;
        rawPositiveClips = totalPositiveClips;
        rawNegativeClips = totalNegativeClips;

        displayedHigh = Math.Max(displayedHigh, targetHigh);
        displayedLow = Math.Max(displayedLow, targetLow);
        if (peakHigh >= holdHigh)
        {
            holdHigh = peakHigh;
            holdHighCounter = PeakHoldFrames;
        }
        if (peakLow >= holdLow)
        {
            holdLow = peakLow;
            holdLowCounter = PeakHoldFrames;
        }

        return (newPos, newNeg);
    }

    public void StepFrame()
    {
        StepRail(targetHigh, ref displayedHigh, ref holdHigh, ref holdHighCounter);
        StepRail(targetLow, ref displayedLow, ref holdLow, ref holdLowCounter);
    }

    public void ResetPositiveClipLatch() => positiveClipBaseline = rawPositiveClips;
    public void ResetNegativeClipLatch() => negativeClipBaseline = rawNegativeClips;

    private static void StepRail(double target, ref double displayed, ref double peakHold, ref int holdCounter)
    {
        displayed = target >= displayed
            ? target
            : Math.Max(target, displayed - DecayPerFrame);

        if (displayed >= peakHold)
        {
            peakHold = displayed;
            holdCounter = PeakHoldFrames;
        }
        else if (holdCounter > 0)
        {
            holdCounter--;
        }
        else
        {
            peakHold = Math.Max(displayed, peakHold - PeakHoldDecayPerFrame);
        }
    }
}
