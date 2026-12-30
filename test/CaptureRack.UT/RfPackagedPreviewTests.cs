#if REALTIME_RF
using System.Runtime.CompilerServices;
using CaptureRack.Monitoring.Rf;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using CaptureRack.App;
using CaptureRack.DeckLink;
using CaptureRack.SignalCapture;
using VHSDecode.Preview;
using Xunit;

namespace CaptureRack.UT;

public sealed class RfPackagedPreviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(20_000_000, 40_000_000)]
    [InlineData(40_000_000, 20_000_000)]
    public void RestoringDiscTracksChecksRequestedRateWithoutReplacingTheActiveClock(int active, int requested)
    {
        var input = RfDecoderCatalog.ForSource(RfSourceKind.Domesday, null, active);
        var profiles = RfDecoderCatalog.ForRate(requested, false, input);
        Assert.NotSame(input, profiles);
        Assert.Same(profiles, RfDecoderCatalog.ForRate(requested, false, profiles));
        for (int track = 0; track < 5; track++)
        {
            var options = RfDecoderOptions.Create(RfPreviewType.LaserDisc, requested, false, false, 0, track);
            Assert.Equal(RealtimePreviewCapabilities.IsSupported(options), profiles.Supports(options));
            Assert.False(input.Supports(options));
        }
    }

    [Theory]
    [InlineData(1_024_000)]
    [InlineData(5_000_000)]
    [InlineData(8_000_000)]
    [InlineData(8_192_000)]
    [InlineData(10_000_000)]
    [InlineData(16_000_000)]
    [InlineData(20_000_000)]
    [InlineData(40_000_000)]
    public void FileCatalogMatchesNativeChoicesAndNeverReusesMonoModesForIq(int rate)
    {
        var file = new RfPlaybackFile("signal.raw", 123, rate, false);
        var mono = RfDecoderCatalog.ForSource(RfSourceKind.File, file, 40_000_000);
        Assert.Equal(rate, mono.SampleRate);
        Assert.Equal(file.SupportsHifi || file.SupportsVideo, mono.HasModes);
        Assert.Equal(file.SupportsHifi, mono.AudioOnly);
        Assert.Same(mono, RfDecoderCatalog.ForSource(RfSourceKind.File, file with { Path = "other.raw" }, 0, mono));
        var iq = RfDecoderCatalog.ForSource(RfSourceKind.File, file with { IsIq = true }, 0, mono);
        Assert.False(iq.HasModes);
        Assert.False(iq.AudioOnly);
        Assert.NotSame(mono, iq);
        var restored = RfDecoderCatalog.ForSource(RfSourceKind.File, file, 0, iq);
        Assert.Equal(mono.HasModes, restored.HasModes);
        Assert.Equal(mono.AudioOnly, restored.AudioOnly);
    }

    [Theory]
    [InlineData(20_000_000)]
    [InlineData(40_000_000)]
    public void ReceiverCatalogUsesHardwareClockAndIgnoresHeldFile(int rate)
    {
        var file = new RfPlaybackFile("audio.flac", 123, 10_000_000, false);
        var held = RfDecoderCatalog.ForSource(RfSourceKind.File, file, 0);
        var adc = RfDecoderCatalog.ForSource(RfSourceKind.Domesday, file, rate, held);
        Assert.Equal(rate, adc.SampleRate);
        Assert.True(adc.HasModes);
        Assert.False(adc.AudioOnly);
        Assert.Same(adc, RfDecoderCatalog.ForSource(RfSourceKind.Domesday, null, rate, adc));
        Assert.False(RfDecoderCatalog.ForSource(RfSourceKind.Rtl, file, rate, adc).HasModes);
        Assert.False(RfDecoderCatalog.ForSource(RfSourceKind.Rtl, file, file.Rate, held).HasModes);
        Assert.False(RfDecoderCatalog.ForSource(RfSourceKind.None, file, rate, adc).HasModes);
        Assert.False(RfDecoderCatalog.ForSource(RfSourceKind.File, null, rate, adc).HasModes);
        Assert.True(RfDecoderCatalog.ForSource(RfSourceKind.File, file, rate, adc).AudioOnly);
    }

    [Theory]
    [InlineData(-1, 0, 0, 0, true, false, RfPreviewType.RfOnly)]
    [InlineData(0, 0, 0, 0, true, false, RfPreviewType.RfOnly)]
    [InlineData(1, 1, 0, 0, true, false, RfPreviewType.VideoOnly)]
    [InlineData(1, 1, 0, 0, true, true, RfPreviewType.VhsHifi)]
    [InlineData(2, 1, 0, 0, true, false, RfPreviewType.Betamax)]
    [InlineData(2, 1, 0, 1, true, false, RfPreviewType.BetamaxHifi)]
    [InlineData(2, 0, 0, 2, true, false, RfPreviewType.Betamax)]
    [InlineData(2, 0, 0, 3, false, false, RfPreviewType.Betamax)]
    [InlineData(2, 0, 0, 3, true, false, RfPreviewType.BetamaxHifi)]
    [InlineData(2, 0, 0, 4, true, false, RfPreviewType.BetamaxHifi)]
    [InlineData(3, 0, 0, 0, false, false, RfPreviewType.LaserDisc)]
    [InlineData(4, 0, 0, 0, false, false, RfPreviewType.Vhs)]
    [InlineData(4, 1, 1, 0, false, false, RfPreviewType.SVhs)]
    [InlineData(4, 1, 2, 0, false, false, RfPreviewType.VhsHifi)]
    [InlineData(4, 2, 1, 0, false, false, RfPreviewType.SecamVhs)]
    [InlineData(4, 3, 2, 0, false, false, RfPreviewType.MesecamVhs)]
    public void ToolbarDispatchMatchesNativeSelection(int family, int standard, int vhs, int beta, bool audio,
        bool hifiFile, RfPreviewType expected)
    {
        var selection = new RfDecoderSelection(family, standard, vhs, beta, 0, audio, hifiFile);
        Assert.Equal(expected, selection.Type);
        if (expected == RfPreviewType.RfOnly) return;
        Assert.Equal(RfDecoderOptions.Create(expected, 20_000_000, standard == 1, true, beta, 0, 3, 221),
            selection.Options(selection.Type, 20_000_000, true, 3, 221));
    }

    [Theory]
    [InlineData(0, PreviewAudioTrack.LaserDiscAnalog)]
    [InlineData(1, PreviewAudioTrack.LaserDiscDigitalPcm)]
    [InlineData(2, PreviewAudioTrack.LaserDiscDts)]
    [InlineData(3, PreviewAudioTrack.LaserDiscAc3Rf)]
    [InlineData(4, PreviewAudioTrack.None)]
    public void LaserDiscSelectionFindsTheNegotiatedTrackAfterTuning(int track, PreviewAudioTrack expected)
    {
        var selection = new RfDecoderSelection(3, 0, 0, 0, track, false, false);
        var options = selection.Options(selection.Type, 20_000_000, false, 2, 240);
        Assert.Equal(expected, options.AudioTrack);
        Assert.Equal(expected, new RfDecoderCatalog(20_000_000, false).Find(options)?.Options.AudioTrack);
        Assert.Null(new RfDecoderCatalog(20_000_000, true).Find(options));
    }

    [Fact]
    public void SwitchingInputsRetainsTheVideoFamilyAcrossRefreshIqAndHifiPlayback()
    {
        const int preferred = 4;
        int family = RfDecoderSelection.ResolveFamily(4, preferred, 5, false, false, false);
        Assert.Equal(4, family);
        family = RfDecoderSelection.ResolveFamily(family, preferred, 5, true, false, false);
        Assert.Equal(0, family);
        Assert.Equal(0, RfDecoderSelection.ResolveFamily(family, preferred, 2, true, true, true));
        Assert.Equal(1, RfDecoderSelection.ResolveFamily(1, preferred, 2, true, true, true));
        Assert.Equal(4, RfDecoderSelection.ResolveFamily(family, preferred, 5, true, true, false));
        Assert.Equal(-1, RfDecoderSelection.ResolveFamily(-1, preferred, 0, true, true, false));
        Assert.Equal(0, RfDecoderSelection.ResolveFamily(0, 0, 5, true, true, false));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1_024_000, true)]
    [InlineData(8_000_000, false)]
    [InlineData(20_000_000, false)]
    [InlineData(40_000_000, false)]
    public void CatalogOffersReachableSelectionsAndHonorsNativeProfileAvailability(int rate, bool iq)
    {
        var catalog = new RfDecoderCatalog(rate, iq);
        var modes = RfDecoderMode.Available(rate, iq).ToArray();
        Assert.Equal(modes.Length > 0, catalog.HasModes);
        Assert.Equal(modes.Length > 0 && modes.All(m => m.Options.AudioTrack == PreviewAudioTrack.VhsHiFi), catalog.AudioOnly);
        foreach (var mode in modes)
            Assert.Equal(mode, catalog.Find(mode.Options with { DecodeThreads = 2 }));
        foreach (bool pal in new[] { false, true })
        {
            foreach (var type in new[] { RfPreviewType.Betamax, RfPreviewType.LaserDisc })
            {
                for (int index = 0; index < 5; index++)
                {
                    var options = RfDecoderOptions.Create(type, rate, pal, false, index, index);
                    Assert.Equal(!iq && RealtimePreviewCapabilities.IsSupported(options), catalog.Supports(options));
                }
            }
        }
    }

    [Theory]
    [InlineData(5, true, null, 0, 4, 1, 1)]
    [InlineData(6, false, null, 2, 4, 2, 0)]
    [InlineData(7, false, null, 1, 4, 3, 0)]
    [InlineData(4, false, 1, 1, 4, 1, 2)]
    [InlineData(4, true, 0, 2, 4, 0, 1)]
    [InlineData(-1, true, 9, -4, 0, 3, 0)]
    public void StoredVhsSettingsRestoreTheSameVisibleSelection(int family, bool pal, int? standard,
        int profile, int expectedFamily, int expectedStandard, int expectedProfile)
    {
        Assert.Equal((expectedFamily, expectedStandard, expectedProfile), RfDecoderCatalog.RestoreVhs(family, pal, standard, profile));
        if (family == 4) Assert.Equal(profile, RfDecoderCatalog.VhsProfileIndex(expectedProfile));
    }

    [Theory]
    [InlineData((int)RfPreviewType.VideoOnly, 0, 0, PreviewSourceFormat.Cvbs, PreviewAudioTrack.None, true)]
    [InlineData((int)RfPreviewType.BetamaxHifi, 3, 0, PreviewSourceFormat.Betamax, PreviewAudioTrack.BetamaxHiFi, false)]
    [InlineData((int)RfPreviewType.Betamax, 3, 0, PreviewSourceFormat.Betamax, PreviewAudioTrack.None, false)]
    [InlineData((int)RfPreviewType.LaserDisc, 0, 3, PreviewSourceFormat.LaserDisc, PreviewAudioTrack.LaserDiscAc3Rf, false)]
    [InlineData((int)RfPreviewType.VhsHifi, 0, 0, PreviewSourceFormat.Vhs, PreviewAudioTrack.VhsHiFi, false)]
    public void WindowsDecoderSelectionReference(int type, int beta, int track,
        PreviewSourceFormat source, PreviewAudioTrack audio, bool restore)
    {
        var options = RfDecoderOptions.Create((RfPreviewType)type, 20_000_000, false, true, beta, track);
        Assert.Equal(source, options.SourceFormat);
        Assert.Equal(audio, options.AudioTrack);
        Assert.Equal(restore, options.Cvbs50Ohms);
        Assert.Equal(beta == 3 ? BetamaxVideoProfile.SuperBetaHiFi : BetamaxVideoProfile.Standard, options.BetamaxProfile);
        Assert.Equal(Math.Min(4, Environment.ProcessorCount), options.DecodeThreads);
        Assert.Equal(TimeSpan.FromMilliseconds(128), options.LaserDiscAc3PresentationDelay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesktopDecodeControlsPreserveEverySupportedMode(bool pal)
    {
        foreach (var mode in RfDecoderMode.Available(20_000_000, false).Where(m =>
            m.Standard == (pal ? "PAL" : "NTSC")))
        {
            var original = mode.Options;
            foreach (bool audio in new[] { true, false })
            {
                var changed = RfDecoderOptions.Configure(original, 11, -42, true, audio);
                var expected = original with
                {
                    DecodeThreads = 11,
                    Cvbs50Ohms = original.SourceFormat == PreviewSourceFormat.Cvbs,
                    LaserDiscAc3PresentationDelay = TimeSpan.FromMilliseconds(-42),
                    AudioTrack = !audio && original.AudioTrack == PreviewAudioTrack.BetamaxHiFi
                        ? PreviewAudioTrack.None : original.AudioTrack
                };
                var combo = new RealtimePreviewCombination(original.SourceFormat, original.Standard,
                    original.InputSampleRateHz, original.BetamaxProfile, expected.AudioTrack);
                var native = WindowsControls(combo, 11, -42);
                Assert.Equal(expected, native);
                Assert.Equal(expected, changed);
                Assert.True(RealtimePreviewCapabilities.IsSupported(changed));
            }
        }
    }

    [Theory]
    [InlineData(double.NaN, 0, 128)]
    [InlineData(double.PositiveInfinity, 0, 128)]
    [InlineData(-42.5, 1, -42)]
    [InlineData(6.5, 6, 6)]
    [InlineData(250.75, 64, 251)]
    [InlineData(9e15, 64, int.MaxValue)]
    [InlineData(-9e15, 1, int.MinValue)]
    public void DecoderNumericControlsKeepWinUiDefaultsAndBounds(double value, int threads, int delay)
    {
        Assert.Equal(threads == 0 ? Math.Min(4, Environment.ProcessorCount) : threads, RfDecoderOptions.ThreadCount(value));
        Assert.Equal(delay, RfDecoderOptions.Ac3DelayMilliseconds(value));
    }

    [Theory]
    [InlineData(0, -128, 128)]
    [InlineData(1, -2, 2)]
    [InlineData(2, -1, 1)]
    public void SignalRangeUsesUnclippedSignedSamplesAndClampsOnlyTheTrace(int component, double low, double high)
    {
        short[] samples = [-8192, 8192, 4096, 8192, -8192, -4096, 0, 0, 0];
        var points = new List<(double X, double Y)>();
        var range = RfSignalLine.Plot(samples, component, (x, y) => points.Add((x, y)));
        Assert.Equal((low, high), range);
        Assert.Equal(new[] { (0d, component == 0 ? 100d : 0d), (127.5, component == 0 ? 0d : 100d), (255d, 50d) }, points);
        Assert.Equal($"{low} … {high}" + (component == 0 ? " IRE" : ""), RfSignalLine.RangeText(range, component));
        Assert.Null(RfSignalLine.Plot([], component, (_, _) => Assert.Fail("Empty line drew a point")));
        Assert.Equal("", RfSignalLine.RangeText(null, component));
        Assert.Equal((0d, 0d), RfSignalLine.Plot([0, 0, 0], component,
            (x, y) => Assert.Equal((0d, 50d), (x, y))));
    }

    [Fact]
    public void HeadSwitchDisplayClearsAndRecoversAfterDiscontinuity()
    {
        const int rate = 20_000_000;
        var samples = new short[64_000];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)((i % 2 == 0 ? -1 : 1) * (i < 39_000 ? 100 : 1200));
        var trigger = new RfSwitchTrigger();
        var points = new List<(double X, double Y)>();
        void Check(long start)
        {
            var trace = trigger.Find(TimeSpan.FromSeconds((start + 40_000d) / rate), rate);
            Assert.True(RfSignalLine.PlotSwitch(trace, (x, y) => points.Add((x, y))));
            Assert.Equal(256, points.Count);
            Assert.Equal(Enumerable.Range(0, 256).Select(i => ((double)i, 50 - samples[39_000 - 128 + i] * 49d / 32768)), points);
        }
        trigger.Add(samples, 0);
        Check(0);
        trigger.Add(samples, 500_000);
        points.Clear();
        Assert.False(RfSignalLine.PlotSwitch(trigger.Find(TimeSpan.FromMilliseconds(2), rate), (_, _) => Assert.Fail("Stale trigger")));
        Check(500_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FieldNavigationPreservesReferenceFields(bool pal)
    {
        var options = RfDecoderOptions.Create(RfPreviewType.VideoOnly, 20_000_000, pal, false, 0, 4);
        var samples = CompositeFixture.Generate(pal);
        var fields = new List<PreviewField>();
        using var reference = new RealtimePreviewSession(options, fields.Add);
        reference.Process(samples, 0, TestContext.Current.CancellationToken);
        reference.Finish();
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_20msps.s16");
        try
        {
            using (var outputFile = File.Create(path))
                outputFile.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
            var file = RfPlaybackFile.Open(path, null, TestContext.Current.CancellationToken);
            Assert.True(fields.Count >= 5);
            for (int index = 0; index < fields.Count; index++)
            {
                foreach (bool forward in new[] { false, true })
                {
                    var pair = RfFieldInspection.FindAdjacentPair(file, options, fields[index], forward, null, TestContext.Current.CancellationToken);
                    if (pair is null)
                    {
                        Assert.True(forward ? index >= fields.Count - 3 : index < 2);
                        continue;
                    }
                    var field = forward ? pair.First : pair.Second;
                    var expected = fields[index + (forward ? 1 : -1)];
                    Assert.Equal(expected.Timestamp, field.Timestamp);
                    Assert.Equal(expected.IsTopField, field.IsTopField);
                    Assert.True(expected.Bgra.Span.SequenceEqual(field.Bgra.Span));
                    Assert.True(expected.SignalYuv.Span.SequenceEqual(field.SignalYuv.Span));
                }
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void PausedSeekRendersEachSelectedFieldWithoutAdvancingTheFile(bool pal, bool full)
    {
        var token = TestContext.Current.CancellationToken;
        var options = RfDecoderOptions.Create(RfPreviewType.VideoOnly, 20_000_000, pal, false, 0, 4);
        var signal = CompositeFixture.Generate(pal);
        var fields = new List<PreviewField>();
        using var reference = new RealtimePreviewSession(options, fields.Add);
        reference.Process(signal, 0, token);
        reference.Finish();
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_20msps.s16");
        try
        {
            using (var stream = File.Create(path))
                stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(signal.AsSpan()));
            var file = RfPlaybackFile.Open(path, null, token);
            long target = (long)Math.Round(fields[2].Timestamp.TotalSeconds * file.Rate);
            var cursor = Assert.IsType<RfFieldInspection>(RfFieldInspection.Locate(file, options, target, null, token));
            var later = Assert.IsType<RfFieldInspection>(cursor.Step(file, options, true, null, token));
            var earlier = Assert.IsType<RfFieldInspection>(later.Step(file, options, false, null, token));
            Assert.Same(cursor.Pair, earlier.Pair);
            Assert.True(earlier.Position(file) < later.Position(file));
            Assert.InRange(target, earlier.Position(file) - 1, later.Position(file) + 1);
            Assert.NotEqual(later.Mode, earlier.Mode);
            foreach (var selection in new[] { earlier, later })
            {
                var field = fields.Single(f => f.Timestamp == selection.Field.Timestamp);
                Assert.Equal(field.IsTopField ? 2 : 3, selection.Mode);
                Assert.Equal((long)Math.Round(field.Timestamp.TotalSeconds * file.Rate), selection.Position(file));
                var renderer = new RfFieldRenderer { FieldMode = selection.Mode, FullRaster = full };
                using var feed = renderer.ScopeFeed;
                renderer.RenderPair(selection.Pair);
                PreviewFrame? frame = null;
                Assert.True(feed.TryTakeLatest(ref frame));
                var displayed = Assert.IsType<RfPreviewDecoder.FieldPair>(frame!.SourceTag);
                Assert.Equal(selection.Mode, displayed.FieldMode);
                Assert.Same(selection.Field, displayed.SelectField(displayed.FieldMode, firstField: true));
                var rect = full ? field.RasterRect : field.ActiveVideoRect;
                Assert.Equal((rect.Width, rect.Height), (frame.Width, frame.Height));
                for (int y = 0; y < rect.Height; y++)
                    Assert.True(field.Bgra.Span.Slice((rect.Y + y) * field.Stride + rect.X * 4, rect.Width * 4)
                        .SequenceEqual(frame.Pixels.AsSpan(y * frame.Stride, rect.Width * 4)));
                Assert.True(field.SignalYuv.Span.Slice(((rect.Y + rect.Height / 2) * field.Width + rect.X) * 3, rect.Width * 3)
                    .SequenceEqual(RfSignalLine.CenterRow(selection.Field, full)));
            }
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => cursor.Step(file, options, true, null, cancelled.Token));
            Assert.ThrowsAny<OperationCanceledException>(() => RfFieldInspection.Locate(file, options, target, null, cancelled.Token));
            Assert.Null(RfFieldInspection.Locate(file with { IsIq = true }, options, target, null, token));
            Assert.Null(RfFieldInspection.Locate(file, options with { AudioTrack = PreviewAudioTrack.VhsHiFi }, target, null, token));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SeekingIntoMissingSyncReturnsNoField()
    {
        var token = TestContext.Current.CancellationToken;
        var options = RfDecoderOptions.Create(RfPreviewType.VideoOnly, 20_000_000, true, false, 0, 4);
        var signal = CompositeFixture.Generate(true);
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_20msps.s16");
        try
        {
            const int gap = 20_000_000;
            using (var stream = File.Create(path))
            {
                stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(signal.AsSpan()));
                stream.Seek(gap * sizeof(short), SeekOrigin.Current);
                stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(signal.AsSpan()));
            }
            var file = RfPlaybackFile.Open(path, null, token);
            Assert.Null(RfFieldInspection.Locate(file, options, signal.Length + gap / 2, null, token));
            Assert.NotNull(RfFieldInspection.Locate(file, options, gap + signal.Length * 3L / 2, null, token));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(312, 313, 0, 0, false)]
    [InlineData(312, 313, 22, 22, false)]
    [InlineData(312, 313, 21, 22, true)]
    [InlineData(263, 262, 0, 0, true)]
    [InlineData(263, 262, 21, 20, false)]
    [InlineData(288, 288, 0, 0, true)]
    public void WeaveStartsAtFirstRetainedRasterLine(int top, int bottom, int cropTop, int cropBottom, bool expected) =>
        Assert.Equal(expected, RfPreviewDecoder.TopStartsDisplayedRaster(top, bottom, cropTop, cropBottom));

    [Theory]
    [InlineData(8_000_000)]
    [InlineData(8_192_000)]
    [InlineData(10_000_000)]
    [InlineData(20_000_000)]
    [InlineData(40_000_000)]
    [InlineData(1_024_000)]
    public void DesktopSelectorsMatchPackageAtNegotiatedRate(int rate)
    {
        var modes = RfDecoderMode.Available(rate, iq: false).ToArray();
        Assert.Empty(RfDecoderMode.Available(rate, iq: true));
        Assert.Equal(modes.Length, modes.DistinctBy(m => (m.Family, m.Standard, m.Profile)).Count());
        var canonical = RealtimePreviewCapabilities.SupportedCombinations.Where(c => c.InputSampleRateHz == rate &&
            !(c.Standard == PreviewVideoStandard.Pal && c.SourceFormat is PreviewSourceFormat.SecamVhs or PreviewSourceFormat.MesecamVhs) &&
            !(c.BetamaxProfile == BetamaxVideoProfile.Standard && c.AudioTrack == PreviewAudioTrack.BetamaxHiFi));
        Assert.Equal(canonical.OrderBy(c => !c.HasVideo), modes.Select(m => new RealtimePreviewCombination(m.Options.SourceFormat, m.Options.Standard,
            m.Options.InputSampleRateHz, m.Options.BetamaxProfile, m.Options.AudioTrack)));
        Assert.All(modes, m => Assert.True(RealtimePreviewCapabilities.IsSupported(m.Options)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BorrowedCompositeBlocksProduceTheSameWovenRowsAsThePackage(bool pal, bool full)
    {
        var options = RfDecoderOptions.Create(RfPreviewType.VideoOnly, 20_000_000, pal, false, 0, 4);
        var signal = CompositeFixture.Generate(pal);
        var fields = new List<PreviewField>();
        using (var reference = new RealtimePreviewSession(options, fields.Add))
        {
            reference.Process(signal, 0, TestContext.Current.CancellationToken);
            reference.Finish();
        }
        Assert.True(fields.Count >= 4);
        var decoder = new RfPreviewDecoder(options, null) { FullRaster = full };
        decoder.ScopeFeed.DeinterlaceMode = PreviewDeinterlaceMode.Off;
        var buffer = new byte[131072];
        for (int i = 0; i < signal.Length;)
        {
            int count = Math.Min(buffer.Length / 2, signal.Length - i);
            Buffer.BlockCopy(signal, i * 2, buffer, 0, count * 2);
            decoder.Offer(buffer, count * 2, i);
            Array.Clear(buffer);
            i += count;
        }
        await decoder.StopAsync(drain: true);
        Assert.Null(decoder.Error);
        PreviewFrame? frame = null;
        Assert.True(decoder.ScopeFeed.TryTakeLatest(ref frame));
        var pair = Assert.IsType<RfPreviewDecoder.FieldPair>(frame!.SourceTag);
        foreach (bool first in new[] { false, true })
        {
            Assert.Same(pair.Top, pair.SelectField(2, first));
            Assert.Same(pair.Bottom, pair.SelectField(3, first));
            Assert.Same(first ? pair.First : pair.Second, pair.SelectField(0, first));
            Assert.Same(first ? pair.First : pair.Second, pair.SelectField(1, first));
        }
        var top = fields.Single(f => f.Timestamp == pair.Top.Timestamp);
        var bottom = fields.Single(f => f.Timestamp == pair.Bottom.Timestamp);
        var a = full ? top.RasterRect : top.ActiveVideoRect;
        var b = full ? bottom.RasterRect : bottom.ActiveVideoRect;
        Assert.Equal((a.Width, a.Height + b.Height), (frame.Width, frame.Height));
        Assert.Equal(full, pair.FullRaster);
        var referenceRow = top.SignalYuv.Span.Slice(((a.Y + a.Height / 2) * top.Width + a.X) * 3, a.Width * 3);
        Assert.True(referenceRow.SequenceEqual(RfSignalLine.CenterRow(pair.Top, pair.FullRaster)));
        Assert.Equal(0, RfSignalLine.PlotY(RfSignalLine.Level(64 * 120, 0), 0));
        Assert.Equal(100, RfSignalLine.PlotY(RfSignalLine.Level(-4096, 1), 1));
        Assert.Equal(50, RfSignalLine.PlotY(RfSignalLine.Level(0, 2), 2));
        Assert.True(top.SignalYuv.Span.SequenceEqual(pair.Top.SignalYuv.Span));
        Assert.True(bottom.SignalYuv.Span.SequenceEqual(pair.Bottom.SignalYuv.Span));
        bool topEven = RfPreviewDecoder.TopStartsDisplayedRaster(top.Height, bottom.Height, a.Y, b.Y);
        for (int y = 0; y < frame.Height; y++)
        {
            var (field, rect) = (y % 2 == 0) == topEven ? (top, a) : (bottom, b);
            var row = field.Bgra.Span.Slice((rect.Y + y / 2) * field.Stride + 4 * rect.X, rect.Width * 4);
            Assert.True(row.SequenceEqual(frame.Pixels.AsSpan(y * frame.Stride, row.Length)));
        }
    }

    [Fact]
    public async Task HostOpensEveryDistinctPackagedMode()
    {
        var tested = new HashSet<RealtimePreviewCombination>();
        foreach (var combo in RealtimePreviewCapabilities.SupportedCombinations)
        {
            // SECAM also accepts the legacy PAL spelling; standard+HiFi is an alias for HiFi.
            if ((combo.SourceFormat is PreviewSourceFormat.SecamVhs or PreviewSourceFormat.MesecamVhs &&
                 combo.Standard == PreviewVideoStandard.Pal) ||
                (combo.SourceFormat == PreviewSourceFormat.Betamax && combo.BetamaxProfile == BetamaxVideoProfile.Standard &&
                 combo.AudioTrack == PreviewAudioTrack.BetamaxHiFi)) continue;

            var options = WindowsControls(combo);
            Assert.Equal(combo, new RealtimePreviewCombination(options.SourceFormat, options.Standard,
                options.InputSampleRateHz, options.BetamaxProfile, options.AudioTrack));
            Assert.Equal(combo.HasVideo, options.IncludeSignalScopes);
            Assert.Equal(combo.SupportsCvbs50Ohms, options.Cvbs50Ohms);
            Assert.True(RealtimePreviewCapabilities.IsSupported(options));
            var audio = new RfPreviewAudio();
            var decoder = new RfPreviewDecoder(options, audio) { FullRaster = true, MeasureSwitch = false, FieldMode = 0 };
            decoder.Offer(new byte[8192], 8192, 0);
            await decoder.StopAsync(drain: true);
            Assert.Null(decoder.Error);
            Assert.False(audio.Read().Locked);
            tested.Add(combo);
        }
        output.WriteLine($"Opened {tested.Count} distinct source/standard/rate/profile/track combinations.");
    }

    private static RealtimePreviewOptions WindowsControls(RealtimePreviewCombination combo, double threads = double.NaN, int delay = 128)
    {
        var type = combo.SourceFormat switch
        {
            PreviewSourceFormat.Vhs => combo.HasVideo ? RfPreviewType.Vhs : RfPreviewType.VhsHifi,
            PreviewSourceFormat.Cvbs => RfPreviewType.VideoOnly,
            PreviewSourceFormat.LaserDisc => RfPreviewType.LaserDisc,
            PreviewSourceFormat.Betamax => combo.AudioTrack == PreviewAudioTrack.None ? RfPreviewType.Betamax : RfPreviewType.BetamaxHifi,
            PreviewSourceFormat.SVhs => RfPreviewType.SVhs,
            PreviewSourceFormat.SecamVhs => RfPreviewType.SecamVhs,
            PreviewSourceFormat.MesecamVhs => RfPreviewType.MesecamVhs,
            _ => throw new NotSupportedException(combo.ToString())
        };
        int track = combo.AudioTrack switch
        {
            PreviewAudioTrack.LaserDiscAnalog => 0,
            PreviewAudioTrack.LaserDiscDigitalPcm => 1,
            PreviewAudioTrack.LaserDiscDts => 2,
            PreviewAudioTrack.LaserDiscAc3Rf => 3,
            _ => 4
        };
        return RfDecoderOptions.Create(type, combo.InputSampleRateHz, combo.Standard == PreviewVideoStandard.Pal,
            true, (int)combo.BetamaxProfile, track, threads, delay);
    }

    private sealed class MediaTheoryAttribute : TheoryAttribute
    {
        public MediaTheoryAttribute(
            string variable,
            [CallerFilePath] string? sourceFilePath = null,
            [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
                Skip = $"Set {variable} to the capture fixture directory.";
        }
    }

    [Trait("Category", "PrivateRfFixture")]
    [MediaTheory("CAPTURERACK_TAPE_FIXTURES")]
    [InlineData("svhs-pal", true)]
    [InlineData("svhs-ntsc-et", false)]
    public void InspectRecordedFieldsNearPlayhead(string name, bool pal)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_TAPE_FIXTURES")!, name + ".s16");
        var file = RfPlaybackFile.Open(path, null, token) with { Rate = 40_000_000 };
        var options = RfDecoderOptions.Create(RfPreviewType.SVhs, file.Rate, pal, false, 0, 4);
        var times = new List<(double Time, bool Top)>();
        using var reference = new RealtimePreviewSession(options, f => times.Add((f.Timestamp.TotalSeconds, f.IsTopField)));
        file.ReadBlocks(0, file.Samples, null, (data, length, index) =>
            reference.Process(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(data.AsSpan(0, length)), index, token), token);
        reference.Finish();
        double target = file.Samples / 4d / file.Rate;
        output.WriteLine(string.Join(", ", times.Select(t => $"{t.Time:F4} {(t.Top ? 'T' : 'B')}")));
        var pairs = times.Zip(times.Skip(1)).Where(p => p.First.Top != p.Second.Top &&
            Math.Abs((p.Second.Time - p.First.Time) * (pal ? 50 : 60000d / 1001) - 1) < .45).ToArray();
        Assert.NotEmpty(pairs);
        var (first, second) = pairs.MinBy(p => Math.Max(0, Math.Max(p.First.Time - target, target - p.Second.Time)));
        var found = RfFieldInspection.Locate(file, options, file.Samples / 4, null, token);
        if (Math.Max(first.Time - target, target - second.Time) > 3d / (pal ? 50 : 60000d / 1001))
            Assert.Null(found);
        else
            Assert.Equal(first.Time, Assert.IsType<RfFieldInspection>(found).Pair.First.Timestamp.TotalSeconds);
        var (middleFirst, middleSecond) = pairs[pairs.Length / 2];
        long sample = (long)((middleFirst.Time + middleSecond.Time) * .5 * file.Rate);
        Assert.NotNull(RfFieldInspection.Locate(file, options, sample, null, token));
    }

    [Trait("Category", "PrivateRfFixture")]
    [MediaTheory("CAPTURERACK_SECAM_FIXTURES")]
    [InlineData("sec.s16", false)]
    [InlineData("mes.s16", true)]
    public async Task SecamCassetteFilesProduceColourAndFullRasterFields(string name, bool mesecam)
    {
        var path = Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_SECAM_FIXTURES")!, name);
        var file = RfPlaybackFile.Open(path, null, TestContext.Current.CancellationToken) with { Rate = 20_000_000 };
        var type = mesecam ? RfPreviewType.MesecamVhs : RfPreviewType.SecamVhs;
        var decoder = new RfPreviewDecoder(RfDecoderOptions.Create(type, file.Rate, false, false, 0, 0), null)
        {
            FullRaster = true, FieldMode = 2, MeasureSwitch = true
        };
        PreviewFrame? frame = null;
        int colours = 0, pairs = 0;
        var previous = TimeSpan.MinValue;
        try
        {
            await Task.Run(() => file.Play(0, null, _ => { }, (data, length, first) =>
            {
                decoder.Offer(data, length, first);
                if (!decoder.ScopeFeed.TryTakeLatest(ref frame)) return;
                var field = Assert.IsType<RfPreviewDecoder.FieldPair>(frame!.SourceTag).Top;
                Assert.True(field.Timestamp > previous);
                previous = field.Timestamp;
                Assert.Equal(50, field.FieldsPerSecond);
                Assert.Equal((field.Width, field.Height), (frame.Width, frame.Height));
                var yuv = field.SignalYuv.Span;
                Assert.Equal(field.Width * field.Height * 3, yuv.Length);
                for (int pixel = 0; pixel < field.Width * field.Height; pixel += 53)
                    if (Math.Abs((int)yuv[pixel * 3 + 1]) > 80 || Math.Abs((int)yuv[pixel * 3 + 2]) > 80)
                    {
                        colours++;
                        break;
                    }
                pairs++;
            }, CancellationToken.None));
        }
        finally { await decoder.StopAsync(drain: true); }
        Assert.Null(decoder.Error);
        output.WriteLine($"{type}: {pairs} advancing pairs; {colours} with chroma.");
        Assert.True(pairs > 3 && colours > 3);
    }

    [Trait("Category", "PrivateRfFixture")]
    [MediaTheory("CAPTURERACK_TAPE_FIXTURES")]
    [InlineData("svhs-pal", true, 0, false)]
    [InlineData("svhs-ntsc-et", false, 0, false)]
    [InlineData("superbeta", false, 2, false)]
    [InlineData("superbeta", false, 3, true)]
    [InlineData("edbeta", false, 4, true)]
    public async Task TapePlaybackRefreshesPictureAndSignalTraces(string name, bool pal, int profile, bool hifi)
    {
        const int rate = 40_000_000;
        var path = Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_TAPE_FIXTURES")!, name + ".s16");
        var source = RfPlaybackFile.Open(path, null, TestContext.Current.CancellationToken);
        var file = source with { Rate = rate, Samples = Math.Min(source.Samples, 4L * rate) };
        var type = profile == 0 ? RfPreviewType.SVhs : hifi ? RfPreviewType.BetamaxHifi : RfPreviewType.Betamax;
        var audio = new RfPreviewAudio();
        var decoder = new RfPreviewDecoder(RfDecoderOptions.Create(type, rate, pal, false, profile, 0),
            hifi ? audio : null, hifi ? "Beta Hi-Fi" : null);
        decoder.ScopeFeed.DeinterlaceMode = PreviewDeinterlaceMode.Off;
        decoder.FullRaster = true;
        PreviewFrame? frame = null;
        long offset = 0;
        async Task<long> Replay()
        {
            long generation = 0;
            bool sawSpectrum = false;
            var changes = new int[4];
            var last = new int[4];
            int pairs = 0;
            double worstGap = 0;
            var segmentStart = TimeSpan.FromSeconds((double)offset / rate);
            TimeSpan? previous = null;
            await Task.Run(() => file.Play(0, null, _ => { }, (data, length, first) =>
            {
                decoder.Offer(data, length, offset + first);
                var reading = audio.ReadForDisplay(spectrum: hifi);
                if (reading is { Locked: true, Levels: { ChannelCount: 2, LeftPeak: > 0, RightPeak: > 0 } })
                    generation = reading.Generation;
                sawSpectrum |= reading.SpectrumWindow?.Spectrum is { Count: > 1 };
                if (!decoder.ScopeFeed.TryTakeLatest(ref frame)) return;
                var pair = Assert.IsType<RfPreviewDecoder.FieldPair>(frame!.SourceTag);
                var field = pair.Second;
                var guides = Assert.IsType<PreviewRaster>(pair.Geometry);
                Assert.Equal(pair.Top.ActiveVideoRect.Width, guides.Width - guides.Left - guides.Right);
                Assert.Equal(pair.Top.ActiveVideoRect.Height + pair.Bottom.ActiveVideoRect.Height,
                    guides.Height - guides.Top - guides.Bottom);
                if (pal) Assert.Null(guides.Crop);
                else
                {
                    var (top, bottom) = guides.Crop!.Value;
                    Assert.Equal(480, guides.Height - top - bottom);
                    if (pairs == 0) output.WriteLine($"Full raster {guides.Width}x{guides.Height}: crop {top}/{bottom}, active margins {guides.Left}/{guides.Top}/{guides.Right}/{guides.Bottom}.");
                }
                // The latest-frame slot can still contain the last field from before the injected RF gap.
                if (field.Timestamp < segmentStart) return;
                if (previous.HasValue)
                {
                    double gap = (field.Timestamp - previous.Value).TotalMilliseconds;
                    Assert.True(gap > 0);
                    worstGap = Math.Max(worstGap, gap);
                }
                previous = field.Timestamp;
                var rect = field.ActiveVideoRect;
                var signal = field.SignalYuv.Span;
                Assert.Equal(field.Width * field.Height * 3, signal.Length);
                var hashes = new HashCode[4];
                int start = (rect.Y + rect.Height / 2) * field.Width + rect.X;
                for (int x = 0; x < rect.Width; x++)
                    for (int channel = 0; channel < 3; channel++)
                        hashes[channel + 1].Add(signal[(start + x) * 3 + channel]);
                hashes[0].AddBytes(frame.Pixels.AsSpan(frame.Stride * (frame.Height / 2), frame.Width * 4));
                for (int i = 0; i < hashes.Length; i++)
                {
                    var hash = hashes[i].ToHashCode();
                    if (pairs > 0 && last[i] != hash) changes[i]++;
                    last[i] = hash;
                }
                pairs++;
            }, CancellationToken.None));
            offset += file.Samples;
            output.WriteLine($"{name} profile {profile}: {pairs} pairs, longest gap {worstGap:F1} ms, picture/Y/U/V changes {string.Join("/", changes)}, stereo generation {generation}.");
            Assert.True(pairs >= 8 && worstGap < 250);
            Assert.All(changes, count => Assert.True(count >= 5));
            Assert.Equal(hifi, generation > 0);
            Assert.Equal(hifi, sawSpectrum);
            return generation;
        }

        try
        {
            long initial = await Replay();
            if (hifi)
            {
                var silence = new byte[rate / 500];
                for (int i = 0; i < 300; i++)
                {
                    decoder.Offer(silence, silence.Length, offset);
                    offset += silence.Length / 2;
                    await Task.Delay(1);
                }
                Assert.True(SpinWait.SpinUntil(() => decoder.Locks is { AudioLocked: false }
                    && audio.ReadForDisplay(true) is { Locked: false, Levels: null, SpectrumWindow: null }, TimeSpan.FromSeconds(5)));
                Assert.True(await Replay() > initial);
            }
        }
        finally { await decoder.StopAsync(drain: true); }
        Assert.Null(decoder.Error);
    }

    [Trait("Category", "PrivateRfFixture")]
    [MediaTheory("CAPTURERACK_PAL_LD_FIXTURES")]
    [InlineData("roger.s16", 40000000)]
    [InlineData("roger20.s16", 20000000)]
    public async Task PalDigitalDiscReacquiresPictureSignalPlanesAndStereoPcm(string name, int rate)
    {
        var path = Path.Combine(Environment.GetEnvironmentVariable("CAPTURERACK_PAL_LD_FIXTURES")!, name);
        var file = RfPlaybackFile.Open(path, null, TestContext.Current.CancellationToken) with { Rate = rate };
        var options = RfDecoderOptions.Create(RfPreviewType.LaserDisc, rate, true, false, 0, 1);
        var audio = new RfPreviewAudio();
        var decoder = new RfPreviewDecoder(options, audio, "LD PCM");
        decoder.ScopeFeed.DeinterlaceMode = PreviewDeinterlaceMode.Off;
        PreviewFrame? frame = null;
        long offset = 0;
        var previous = TimeSpan.MinValue;
        async Task Replay()
        {
            int displayed = 0;
            bool pcm = false, locked = false, signal = false;
            await Task.Run(() => file.Play(0, null, _ => { }, (bytes, length, index) =>
            {
                decoder.Offer(bytes, length, offset + index);
                if (decoder.Locks is { HorizontalLocked: true, VerticalLocked: true, ColorLocked: true, AudioLocked: true })
                    locked = true;
                if (audio.Read() is { Locked: true, Levels: { SampleRate: 44100, ChannelCount: 2, LeftPeak: > 0, RightPeak: > 0 } })
                    pcm = true;
                if (!decoder.ScopeFeed.TryTakeLatest(ref frame)) return;
                var pair = Assert.IsType<RfPreviewDecoder.FieldPair>(frame!.SourceTag);
                var field = pair.Second;
                Assert.True(field.Timestamp > previous);
                previous = field.Timestamp;
                Assert.Equal(field.Width * field.Height * 3, field.SignalYuv.Length);
                signal |= field.SignalYuv.Span.ContainsAnyExcept((short)0);
                displayed++;
            }, CancellationToken.None));
            output.WriteLine($"{rate} Hz: {displayed} advancing field pairs; signal={signal}, lock={locked}, stereo PCM={pcm}.");
            Assert.True(displayed >= 3 && signal && locked && pcm);
            offset += file.Samples;
        }

        try
        {
            await Replay();
            var silence = new byte[rate / 500]; // One millisecond of signed 16-bit RF.
            for (int i = 0; i < 250; i++)
            {
                decoder.Offer(silence, silence.Length, offset);
                offset += silence.Length / 2;
                await Task.Delay(1);
            }
            Assert.True(SpinWait.SpinUntil(() => decoder.Locks is { AudioLocked: false, VerticalLocked: false }
                && !audio.Read().Locked, TimeSpan.FromSeconds(5)));
            await Replay();
        }
        finally { await decoder.StopAsync(drain: true); }
        Assert.Null(decoder.Error);
    }
}
#endif
