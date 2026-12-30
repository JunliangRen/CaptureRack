using System.Globalization;
using CaptureRack.App;
using CaptureRack.Core.Settings;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Video;
using CaptureRack.Monitoring.Rf;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class StudioPresentationTests
{
    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, "USB error", null, true)]
    [InlineData(null, null, "FIFO", true)]
    [InlineData(true, "  ", " ", false)]
    [InlineData(true, "No receiver", "", true)]
    [InlineData(false, null, null, true)]
    [InlineData(false, "", "FIFO", true)]
    [InlineData(false, "USB warning", null, true)]
    public void RfCopyCommandTracksPhysicalSelectionAndEvidence(bool? file, string? discovery, string? telemetry, bool visible)
    {
        var choice = file.HasValue ? new RfDeviceChoice("id", file.Value ? "Playback" : "RTL", null, null, false, file.Value) : null;
        Assert.Equal(visible, RfDeviceCatalog.CanCopyDiagnostics(choice, discovery, telemetry));
        if (visible) Assert.NotEmpty(RfDeviceCatalog.DescribeDiagnostics(choice?.Label, discovery, telemetry));
    }

    [Fact]
    public void RfCopyNeedsNonEmptySourceOrMeasuredEvidence()
    {
        var unnamed = new RfDeviceChoice("id", " ", null, null, false);
        Assert.False(RfDeviceCatalog.CanCopyDiagnostics(unnamed, "", null));
        Assert.True(RfDeviceCatalog.CanCopyDiagnostics(unnamed, "", "FIFO"));
        Assert.Equal("FIFO", RfDeviceCatalog.DescribeDiagnostics(unnamed.Label, "", "FIFO"));
    }

    [Theory]
    [InlineData(null, " ", null, "")]
    [InlineData("RF", null, "", "Source: RF")]
    [InlineData(null, "USB", "FIFO", "USB|FIFO")]
    [InlineData("RF", "  ", "FIFO", "Source: RF|FIFO")]
    [InlineData("RF", "USB\nFX3", "FIFO", "Source: RF|USB\nFX3|FIFO")]
    public void RfDiagnosticCopyPreservesNativeText(string? source, string? discovery, string? fifo, string expected) =>
        Assert.Equal(expected.Replace("|", Environment.NewLine), RfDeviceCatalog.DescribeDiagnostics(source, discovery, fifo));

    [Theory]
    [InlineData(false, VideoSignal.Unknown, "StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush")]
    [InlineData(false, VideoSignal.NoInput, "StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush")]
    [InlineData(false, VideoSignal.Present, "StudioTextMutedBrush", "Idle", "StudioNeutralPillBrush")]
    [InlineData(true, VideoSignal.Unknown, "StudioInfoBrush", "WaitingFrames", "StudioNeutralPillBrush")]
    [InlineData(true, VideoSignal.NoInput, "StudioCautionBrush", "VideoUnlocked", "StudioCautionSoftBrush")]
    [InlineData(true, VideoSignal.Present, "StudioSignalLockBrush", "VideoLocked", "StudioSignalLockSoftBrush")]
    public void VideoBadgePreservesNativeLabelsAndColors(bool active, VideoSignal signal, string dot, string label, string background) =>
        Assert.Equal((dot, label, background), VideoTelemetry.StageBadge(active, signal));

    [Theory]
    [InlineData(false, false, VideoSignal.Unknown, "StudioTextMutedBrush")]
    [InlineData(false, false, VideoSignal.Present, "StudioTextMutedBrush")]
    [InlineData(true, false, VideoSignal.NoInput, "StudioInfoBrush")]
    [InlineData(true, true, VideoSignal.Unknown, "StudioInfoBrush")]
    [InlineData(false, true, VideoSignal.Unknown, "StudioTextMutedBrush")]
    [InlineData(false, true, VideoSignal.Present, "StudioSignalLockBrush")]
    [InlineData(true, true, VideoSignal.Present, "StudioSignalLockBrush")]
    [InlineData(false, true, VideoSignal.NoInput, "StudioCautionBrush")]
    [InlineData(true, true, VideoSignal.NoInput, "StudioCautionBrush")]
    public void SourcePickerUsesReadinessUntilSignalIsKnown(bool ready, bool running, VideoSignal signal, string expected) =>
        Assert.Equal(expected, VideoTelemetry.SourceDot(ready, running, signal));

    [Theory]
    [InlineData(false, false, false, false, "StudioTextMutedBrush")]
    [InlineData(true, false, false, true, "StudioInfoBrush")]
    [InlineData(false, true, false, false, "StudioSignalLockBrush")]
    [InlineData(true, true, false, true, "StudioCautionBrush")]
    [InlineData(true, true, true, false, "StudioRecBrush")]
    [InlineData(true, true, true, true, "StudioRecBrush")]
    [InlineData(false, false, true, false, "StudioRecBrush")]
    public void RfSourcePickerShowsTheCurrentClipOrMostRecentLevelWindow(bool ready, bool running, bool writing, bool clipped, string expected) =>
        Assert.Equal(expected, RfMeterMetrics.SourceDot(ready, running, writing, clipped));

    [Theory]
    [InlineData(false, false, VideoSignal.Unknown)]
    [InlineData(false, true, VideoSignal.Unknown)]
    [InlineData(true, true, VideoSignal.Unknown)]
    [InlineData(true, false, VideoSignal.Present)]
    public void IncomingTransportCanPrecedeTheFirstDecodedPicture(bool input, bool waiting, VideoSignal expected) =>
        Assert.Equal(expected, VideoTelemetry.MediaSignal(input, waiting));

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, null)]
    [InlineData(null, true)]
    [InlineData(null, null)]
    public void ProgressivePicturesTemporarilyLockTheDeinterlacer(bool? initial, bool? next)
    {
        var scan = new PreviewScanState();
        var changes = new List<bool>();
        scan.Changed += () => changes.Add(scan.DeinterlaceLocked);
        scan.Observe(initial);
        Assert.False(scan.DeinterlaceLocked);
        Assert.Empty(changes);

        scan.Observe(false);
        scan.Observe(false);
        Assert.True(scan.DeinterlaceLocked);
        Assert.True(Assert.Single(changes));

        scan.Observe(next);
        scan.Observe(next);
        Assert.False(scan.DeinterlaceLocked);
        Assert.Equal(2, changes.Count);
        Assert.False(changes[1]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(999, false)]
    [InlineData(1000, false)]
    [InlineData(1001, true)]
    [InlineData(3000, true)]
    public void RunningRfPictureExpiresOnlyAfterAFullSecondWithoutAField(long elapsed, bool expected)
    {
        const long lastField = (long)int.MaxValue - 100;
        var continuity = new RfPictureContinuity();
        continuity.Presented(lastField);
        Assert.Equal(expected, continuity.ShouldClear(true, lastField + elapsed));
        Assert.False(continuity.ShouldClear(false, lastField + elapsed));
    }

    [Theory]
    [InlineData(true, RfPreviewType.VideoOnly, true, true)]
    [InlineData(true, RfPreviewType.LaserDisc, true, true)]
    [InlineData(true, RfPreviewType.BetamaxHifi, true, true)]
    [InlineData(true, RfPreviewType.VhsHifi, true, false)]
    [InlineData(true, RfPreviewType.RfOnly, true, false)]
    [InlineData(true, RfPreviewType.Vhs, false, false)]
    [InlineData(false, RfPreviewType.Vhs, true, false)]
    public void DecoderChangeOnlyRetainsAnExistingPictureForAnotherVideoDecoder(
        bool switching, RfPreviewType mode, bool picture, bool retained)
    {
        var continuity = new RfPictureContinuity();
        continuity.Presented(10);
        Assert.Equal(retained, continuity.BeginDecoder(switching, mode, picture, 900));
        Assert.Equal(retained, continuity.AwaitingReplacement);
        Assert.Equal(retained, continuity.ShouldClear(false, 901));
        Assert.False(continuity.ShouldClear(true, 1900));
        Assert.True(continuity.ShouldClear(true, 1901));
        continuity.Presented(2000);
        Assert.False(continuity.AwaitingReplacement);
        Assert.False(continuity.ShouldClear(false, 3100));
        Assert.False(continuity.ShouldClear(true, 3000));
    }

    private sealed record Settings : DesktopPreferences;
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(true, true, false, false, "RfStatusRecording")]
    [InlineData(false, true, false, false, "RfStatusPreviewing")]
    [InlineData(false, true, true, true, "RfStatusPlaying")]
    [InlineData(false, false, true, true, "RfStatusPaused")]
    [InlineData(false, false, true, false, "Idle")]
    [InlineData(false, false, false, true, "Idle")]
    public void ReceiverAndFileUseTheSameStageStatus(bool recording, bool running, bool file, bool loaded, string expected) =>
        Assert.Equal(expected, RfMeterMetrics.StageBadge(recording, running, file, loaded).LabelKey);

    [Theory]
    [InlineData(null, null, null, null, "", TelemetrySeverity.Normal)]
    [InlineData(true, true, false, null, "H ✓  V ✓  C ×", TelemetrySeverity.Normal)]
    [InlineData(false, true, null, true, "H ×  V ✓  A ✓", TelemetrySeverity.Caution)]
    [InlineData(null, false, null, false, "V ×  A ×", TelemetrySeverity.Caution)]
    public void DecoderLockDisplaysOnlyReportedChannels(bool? h, bool? v, bool? c, bool? a, string value, TelemetrySeverity severity)
    {
        var metric = RfMeterMetrics.DecoderLock(h, v, c, a, key => key);
        Assert.Equal(value, metric.Value);
        Assert.Equal(severity, metric.Severity);
        Assert.Equal("RfDecoderLockTooltip", metric.Tooltip);
    }

    [Theory]
    [InlineData("BobWeave", "Auto", "Auto", PreviewDeinterlaceMode.BobWeave, PreviewAspectMode.Auto, PreviewColorMatrix.Auto)]
    [InlineData("Off", "Ratio4x3", "Bt601", PreviewDeinterlaceMode.Off, PreviewAspectMode.Ratio4x3, PreviewColorMatrix.Bt601)]
    [InlineData("bobweave2x", "Ratio16x9", "bt709", PreviewDeinterlaceMode.BobWeave2x, PreviewAspectMode.Ratio16x9, PreviewColorMatrix.Bt709)]
    [InlineData("unknown", "Square1x1", "invalid", PreviewDeinterlaceMode.BobWeave, PreviewAspectMode.Square1x1, PreviewColorMatrix.Auto)]
    [InlineData("999", "", "999", PreviewDeinterlaceMode.BobWeave, PreviewAspectMode.Auto, PreviewColorMatrix.Auto)]
    public void PreviewUsesPersistedTags(string mode, string ratio, string color, PreviewDeinterlaceMode filter, PreviewAspectMode aspect, PreviewColorMatrix matrix)
    {
        var display = StudioPreviewDisplay.From(new Settings { PreviewDeinterlace = mode, PreviewAspectRatio = ratio, PreviewColorMatrix = color });
        Assert.Equal(new StudioPreviewDisplay(filter, aspect, matrix), display);
    }

    [Theory]
    [InlineData(0, 0, -1, "0", TelemetrySeverity.Normal)]
    [InlineData(2, 1, 5, "5", TelemetrySeverity.Caution)]
    public void CountsRetainNativeOrderAndSeverity(int absent, int missing, int skipped, string skips, TelemetrySeverity skipSeverity)
    {
        string Label(string key) => key == "CaptureCounts" ? "{0}/{1}/{2}/{3}/{4}" : key;
        var metrics = VideoTelemetry.Format(1234, absent, missing, skipped, 2000, Label, Culture);
        Assert.Equal(new[] { "valid", "noinput", "missing", "skipped" }, metrics.Select(m => m.Id));
        Assert.Equal("1,234", metrics[0].Value);
        Assert.Equal(absent > 0 ? TelemetrySeverity.Caution : TelemetrySeverity.Normal, metrics[1].Severity);
        Assert.Equal(missing > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal, metrics[2].Severity);
        Assert.Equal((skips, skipSeverity), (metrics[3].Value, metrics[3].Severity));
        Assert.All(metrics, m => Assert.Equal($"1234/{absent}/2000/{missing}/{skips}", m.Tooltip));
        Assert.All(VideoTelemetry.IdleMetrics(Label), m => Assert.Equal("—", m.Value));
    }

    [Theory]
    [InlineData(false, false, "")]
    [InlineData(true, false, "≥")]
    [InlineData(false, true, "≥")]
    public void FifoRetainsLastReadingAndCoverage(bool limited, bool disabled, string lowerBound)
    {
        var fifo = new FifoReading(default, 0, 0, 8, 9, 11, 0, 0, 0, 0, 32, 2, 28, 16, 3, limited);
        var m = new RfMeasurement(10, 512, new(0, 0, 0, 0, []), null, fifo, disabled, "Locked");
        string Label(string key) => key == "RfFifoLevels" ? "{0}/{1} peak {2} ({3}%) {4}{5}" : key;
        var result = RfFifoPresentation.From(m, Label, Culture);
        Assert.Equal(25d, result.Percent);
        var lines = result.Reading.Split(Environment.NewLine);
        Assert.Equal($"8/32 peak 16 (50%) {lowerBound}768", lines[0]);
        Assert.Equal("RfMarkerLocked", lines[1]);
        Assert.Equal(disabled, lines.Contains("RfFifoStopped"));
        Assert.Null(RfFifoPresentation.From(m with { Fifo = null }, Label, Culture).Percent);
        Assert.Null(RfFifoPresentation.From(m with { Fifo = fifo with { DepthWords = 0 } }, Label, Culture).Percent);
    }

    [Theory]
    [InlineData(0x1d50, "Legacy")]
    [InlineData(0x1209, "3.2.0")]
    public void DeviceMenuListsActualReceiversWithFirmwareThenFile(int vendor, string version)
    {
        var usb = new RfUsbDevice("port", "Domesday Duplicator", (ushort)vendor, 0x2347, "WinUSB");
        var rtl = new RtlSdrDevice(0, "USB receiver", null, null, null);
        var (choices, messages) = RfDeviceCatalog.Discover(key => key,
            () => [usb], d => new(d, RfUsbFirmware.ProtocolV1, "", "", new(0, 0, 0x81, 1024), 1, 2) { Fx3Commit = "bb2e11a" },
            () => [rtl], _ => new(rtl, RtlSdrTuner.R828D, [], true, true));

        Assert.Empty(messages);
        Assert.Equal(["Domesday Duplicator " + version, rtl.Name, "RfPlayback"], choices.Select(d => d.Label));
        Assert.Same(usb, choices[0].Probe!.Device);
        Assert.True(choices[1].Vga);
        Assert.True(choices[2].File);
    }

    [Fact]
    public void UnavailableReceiverLibrariesKeepLocalizedPlaybackChoiceAndDiagnostics()
    {
        string language = "en";
        var (choices, messages) = RfDeviceCatalog.Discover(key => language + key,
            () => throw new IOException("USB"), _ => throw new NotSupportedException(),
            () => throw new DllNotFoundException("RTL"), _ => throw new NotSupportedException());
        Assert.Equal("enRfPlayback", Assert.Single(choices).Label);
        language = "zh";
        Assert.Equal(["zhRfNoDevice", "USB", "RTL"], messages.Select(message => message()));
    }
    [Theory]
    [InlineData(true, 1_600_000, false, 1_600_000)]
    [InlineData(true, 1_600_000, true, 0)]
    [InlineData(true, 1_550_001, false, 0)]
    [InlineData(true, 0, false, 1_500_000)]
    [InlineData(false, 2_400_000, false, 2_400_000)]
    [InlineData(false, 1_024_000, true, 0)]
    [InlineData(false, 1_001_001, false, 0)]
    [InlineData(false, -1, false, 1_024_000)]
    public void SavedRtlChoiceRestoresPresetOrCustomEditor(bool frequency, int hertz, bool custom, int expected)
    {
        var presets = frequency ? RtlTuning.Frequencies("Custom") : RtlTuning.Rates("{0} (default)", "Custom");
        uint fallback = frequency ? presets[0].Hertz : RfRecording.DefaultRtlSampleRate;
        Assert.Equal((uint)expected, RtlTuning.RestorePreset(presets, hertz, custom, fallback).Hertz);
    }

    [Theory]
    [InlineData(null, null, 0)]
    [InlineData("RTL:0:SDR", "ddd:b", 1)]
    [InlineData("ddd:gone", "RF:PLAYBACK", 2)]
    [InlineData(null, "ddd:gone", 0)]
    public void RefreshPrefersActiveThenSavedThenAvailable(string? active, string? saved, int expected)
    {
        string[] keys = ["ddd:b", "rtl:0:sdr", "rf:playback"];
        Assert.Equal(expected, RfDeviceCatalog.ResolveSelectionIndex(keys, active, saved));
        Assert.Equal(-1, RfDeviceCatalog.ResolveSelectionIndex([], active, saved));
    }

    [Theory]
    [InlineData(null, null, false, "—", "—", TelemetrySeverity.Normal)]
    [InlineData(1024000, 0L, false, "1.024 MSPS", "0", TelemetrySeverity.Normal)]
    [InlineData(40000000, 1024L, true, "40 MSPS", "1,024", TelemetrySeverity.Caution)]
    [InlineData(40000000, 1024L, false, "40 MSPS", "1,024", TelemetrySeverity.Normal)]
    public void RfStatusRetainsUnavailableAndCumulativeCounts(int? rate, long? clips, bool recent, string rateText,
        string clipsText, TelemetrySeverity severity)
    {
        var metrics = RfMeterMetrics.Format(rate, clips, recent, label => label, Culture);
        Assert.Equal(["rf-rate", "rf-clips"], metrics.Select(m => m.Id));
        Assert.Equal([rateText, clipsText], metrics.Select(m => m.Value));
        Assert.Equal(severity, metrics[1].Severity);
    }
}
