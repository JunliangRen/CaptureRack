namespace CaptureRack.App;

public sealed class BroadcastMeterBallistics
{
    private const double FloorDb = -60.0;
    private const double DecayPerFrame = 0.42;
    private const double PeakHoldDecayPerFrame = 0.22;
    private const int PeakHoldFrames = 72;

    private double leftTargetDb = FloorDb;
    private double rightTargetDb = FloorDb;
    private double leftDisplayedDb = FloorDb;
    private double rightDisplayedDb = FloorDb;
    private double leftPeakHoldDb = FloorDb;
    private double rightPeakHoldDb = FloorDb;
    private int leftHoldCounter;
    private int rightHoldCounter;

    private long leftRawClips;
    private long rightRawClips;
    private long leftClipBaseline;
    private long rightClipBaseline;

    public double LeftNormalized => Normalize(leftDisplayedDb);
    public double RightNormalized => Normalize(rightDisplayedDb);
    public double LeftPeakNormalized => Normalize(leftPeakHoldDb);
    public double RightPeakNormalized => Normalize(rightPeakHoldDb);
    public long VisibleLeftClips => Math.Max(0, leftRawClips - leftClipBaseline);
    public long VisibleRightClips => Math.Max(0, rightRawClips - rightClipBaseline);

    public void Reset()
    {
        leftTargetDb = rightTargetDb = FloorDb;
        leftDisplayedDb = rightDisplayedDb = FloorDb;
        leftPeakHoldDb = rightPeakHoldDb = FloorDb;
        leftHoldCounter = rightHoldCounter = 0;
        leftRawClips = rightRawClips = 0;
        leftClipBaseline = rightClipBaseline = 0;
    }

    public void UpdateInput(double leftPeakLinear, double rightPeakLinear, long totalLeftClips, long totalRightClips)
    {
        leftTargetDb = leftPeakLinear > 0 ? Math.Clamp(20 * Math.Log10(leftPeakLinear), FloorDb, 0) : FloorDb;
        rightTargetDb = rightPeakLinear > 0 ? Math.Clamp(20 * Math.Log10(rightPeakLinear), FloorDb, 0) : FloorDb;
        if (totalLeftClips < leftClipBaseline)
            leftClipBaseline = 0;
        if (totalRightClips < rightClipBaseline)
            rightClipBaseline = 0;
        leftRawClips = totalLeftClips;
        rightRawClips = totalRightClips;
    }

    public void ResetLeftClipLatch() => leftClipBaseline = leftRawClips;

    public void ResetRightClipLatch() => rightClipBaseline = rightRawClips;

    public void StepFrame()
    {
        StepChannel(leftTargetDb, ref leftDisplayedDb, ref leftPeakHoldDb, ref leftHoldCounter);
        StepChannel(rightTargetDb, ref rightDisplayedDb, ref rightPeakHoldDb, ref rightHoldCounter);
    }

    private static void StepChannel(double targetDb, ref double displayedDb, ref double peakHoldDb, ref int holdCounter)
    {
        displayedDb = targetDb >= displayedDb
            ? targetDb
            : Math.Max(targetDb, displayedDb - DecayPerFrame);

        if (displayedDb >= peakHoldDb)
        {
            peakHoldDb = displayedDb;
            holdCounter = PeakHoldFrames;
        }
        else if (holdCounter > 0)
        {
            holdCounter--;
        }
        else
        {
            peakHoldDb = Math.Max(displayedDb, peakHoldDb - PeakHoldDecayPerFrame);
        }
    }

    private static double Normalize(double db) => Math.Clamp((60.0 + db) / 60.0, 0.0, 1.0);
}
