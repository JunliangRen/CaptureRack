namespace CaptureRack.App;

internal sealed record RfSettings
{
    public string? DeviceKey { get; init; }
    public int FormatIndex { get; init; }
    public int DddRateMsps { get; init; } = 40;
    public string? Sw401 { get; init; }
    public bool TestRamp { get; init; }
    public int RtlModeIndex { get; init; }
    public uint RtlFrequencyHz { get; init; } = 1_500_000;
    public bool RtlCustomFrequency { get; init; }
    public int RtlSampleRateHz { get; init; } = 1_024_000;
    public bool RtlCustomRate { get; init; }
    public int RtlVgaIndex { get; init; } = 8;
    public int PreviewTypeIndex { get; init; }
    public bool PalPreview { get; init; }
    public int? VhsStandardIndex { get; init; }
    public int VhsProfileIndex { get; init; }
    public int BetaProfileIndex { get; init; }
    public int PreviewDecodeThreads { get; init; } = Math.Min(4, Environment.ProcessorCount);
    public int Ac3DelayMs { get; init; } = 128;
    public bool BetaMonitorAudio { get; init; } = true;
    public int LdTrackIndex { get; init; }
    public int FieldViewIndex { get; init; }
    public bool FullRaster { get; init; }
    public bool CvbsRestore { get; init; }
}
