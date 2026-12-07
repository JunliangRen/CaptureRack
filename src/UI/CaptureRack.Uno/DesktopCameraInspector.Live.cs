using System.Buffers;
using System.Threading.Channels;
using CaptureRack.App;
using CaptureRack.Audio;
using CaptureRack.Camera;
using CaptureRack.Core;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.Session;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Studio;

namespace CaptureRack.Uno;

internal sealed partial class DesktopCameraInspector : IStudioCameraInput
{
    private readonly object writerGate = new();
    private CameraPacketRecording? writer;
    private Task? finalization;
    private CaptureOperation? capture;
    private volatile CameraVideoFormat? actual;
    private long received, decoded, unreadable, skipped, dropped;
    private long clipDropOrigin;
    private VideoSequenceCounter inputSequence = new();
    private long? rejected;
    private Func<string> directory = () => "";
    private Func<string> label = () => "";
    private Func<RecordingEncoding> encoding = () => new();

    public event Action<string, QcCaptureLog?>? RecordingPublished;
    public event EventHandler? StateChanged;
    public bool IsCapturing => capture != null;
    public bool IsStopping => capture?.IsStopping == true;
    public bool CanStart => !disposed && !queries.IsBusy && capture == null && (HasPreview || SupportsRecording);
    public bool HasInput => IsCapturing && ReceivedUnits > 0;
    private bool RecordOnly => actual is { } format ? format.Encoding == "MPEG2" : CameraVideoStream.SupportsRecordOnly(selected, OperatingSystem.IsMacOS());
    public bool HasPreview => actual is { } format ? format.Encoding != "MPEG2" : (OperatingSystem.IsMacOS()
        ? CameraVideoStream.AppleEncoding(selected?.PixelCode) : CameraVideoStream.LinuxEncoding(selected?.PixelCode)) != null;
    public bool CanRecord => !queries.IsBusy && HasInput && !IsStopping && SupportsRecording && !IsFinalizing && (pcmInput == null || pcmReady);
    public bool SupportsRecording => actual?.CanRecord ?? RecordOnly;
    public bool IsRecording => writer != null;
    public bool IsFinalizing => finalization != null && !IsRecording;
    public long ReceivedUnits => Interlocked.Read(ref received);
    public long DecodedFrames => Interlocked.Read(ref decoded);
    public bool HasDeinterlace => HasPreview && actual?.Scan is CameraScan.TopFirst or CameraScan.BottomFirst;
    public bool HasAudio => pcmInput != null;
    public CaptureAudioInfo? AudioInfo => pcmReady ? pcmInput?.Format : null;
    public int RecordingAudioRate => pcmInput?.Rate ?? 0;
    public int RecordingAudioChannels => pcmInput?.Channels ?? 0;
    public string? PreviewHint => CameraTelemetry.PreviewHint(IsCapturing, DecodedFrames, Interlocked.Read(ref unreadable), RecordOnly);
    public string? PreviewFailure { get; private set; }
    public string? SavedPath { get; private set; }
    public string? RecordingReportPath { get; private set; }
    public string? RecordingDetail { get; private set; }
    private static string BackendName => OperatingSystem.IsMacOS() ? "AVFoundation" : "V4L2";

    public string? BuildFilenamePreview(string label)
    {
        var tag = actual?.Encoding ?? (OperatingSystem.IsMacOS()
            ? CameraVideoStream.AppleEncoding(selected?.PixelCode) : CameraVideoStream.LinuxEncoding(selected?.PixelCode));
        if (tag == null && RecordOnly) tag = "MPEG2";
        return tag == null ? null : RecordingPaths.CameraClipName(label, null, BackendName, tag, encoding().Output);
    }

    public void Bind(Func<string, string> translate) => Localize();
    public void NotifyOutputFolderChanged() => UpdateRecordingFeedback();

    private void UpdateRecordingFeedback()
    {
        var folder = directory();
        // Only the negotiated stride and interval establish that raw packets can be recorded.
        bool? supported = actual?.CanRecord;
        if (supported == null && !HasPreview) supported = SupportsRecording;
        Card.ShowRecordingFeedback(CameraRecordingFeedback.For(selected != null, supported,
            RecordingPaths.IsCameraOutputFolder(folder), IsRecording, RecordingReportPath));
    }
    public double? EstimateSoftwareRate(RecordingEncoding profile)
    {
        var format = actual;
        var size = format?.Size ?? selected?.Size;
        return RecordingEncodingRules.EstimateSoftwareBytesPerSecond(profile.Output, profile.VideoKbps, (uint)RecordingAudioChannels, (uint)(pcmInput?.Bits ?? 0),
            profile.AudioCodec, (int?)size?.Width, (int?)size?.Height,
            (format?.Interval ?? selected?.Interval)?.FramesPerSecond, RecordingAudioRate);
    }
    public void SetRecordingTarget(Func<string> directory, Func<string> label, Func<RecordingEncoding> encoding,
        Func<RecordingEncoding> output)
    {
        (this.directory, this.label, this.encoding) = (directory, label, encoding);
        UpdateRecordingFeedback();
    }
    public IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(long previewSkippedFrames, Func<string, string> localize, IFormatProvider formatProvider)
    {
        var metrics = CameraTelemetry.BuildLiveTelemetry(ReceivedUnits, DecodedFrames, Interlocked.Read(ref unreadable),
            previewSkippedFrames + Interlocked.Read(ref skipped), localize, formatProvider, writer?.RejectedPackets ?? rejected);
        if (capture == null) return metrics;
        if (OperatingSystem.IsLinux())
            return [.. metrics, CameraTelemetry.SequenceGaps(inputSequence.Snapshot(), localize, formatProvider)];
        if (!OperatingSystem.IsMacOS()) return metrics;
        long count = Interlocked.Read(ref dropped);
        return [.. metrics, new("camera-input-drops", localize("CameraInputDrops"), count.ToString("N0", formatProvider),
            count > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal)];
    }

    public async Task StartAsync(PreviewFeed feed)
    {
        if (!CanStart || selected is not { } mode || Card.DevicePicker.SelectedItem is not CameraInspectorDevice node) return;
        using var run = capture = new CaptureOperation();
        formatChecks.BeginPreview();
        previewState = "active";
        observedPcm = null;
        observedFormat = null;
        observedSample = null;
        inputSequence = new();
        received = decoded = unreadable = skipped = dropped = 0;
        pcmFailure = null;
        PreviewFailure = RecordingDetail = SavedPath = RecordingReportPath = null;
        rejected = null;
        var channel = Channel.CreateBounded<Packet>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true
        }, dropped => { ArrayPool<byte>.Shared.Return(dropped.Bytes); Interlocked.Increment(ref skipped); });
        var decoder = Task.Run(async () =>
        {
            await foreach (var packet in channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (!run.Token.IsCancellationRequested)
                    {
                        Decode(feed, packet);
                        Interlocked.Increment(ref decoded);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException)
                { Interlocked.Increment(ref unreadable); }
                catch
                {
                    run.RequestStop();
                    throw;
                }
                finally { ArrayPool<byte>.Shared.Return(packet.Bytes); }
            }
        });
        long hostOrigin = System.Diagnostics.Stopwatch.GetTimestamp();
        var audioTask = StartPcmAsync(pcmInput, hostOrigin, run);
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var input = pcmInput;
            if (OperatingSystem.IsMacOS() && input != null) OpenPcm(input);
            await Task.Run(() =>
            {
                void Negotiated(CameraVideoFormat fmt)
                {
                    actual = observedFormat = fmt;
                    Card.DispatcherQueue.TryEnqueue(() => { if (capture == run) StateChanged?.Invoke(this, EventArgs.Empty); });
                }
                void Receive(CaptureSample sample, CameraScan scan, bool corrupt)
                {
                    var fmt = actual!;
                    inputSequence.Observe(sample.FrameSequence);
                    if (Interlocked.Increment(ref received) == 1)
                    {
                        observedSample = CameraSampleEvidence.From(fmt, sample, scan, corrupt);
                        Card.DispatcherQueue.TryEnqueue(() => { if (capture == run) UpdateFormatDetails(); });
                    }
                    corrupt |= sample.Bytes.IsEmpty;
                    lock (writerGate)
                    {
                        if (writer is { } target)
                        {
                            if (corrupt || !fmt.IsComplete(sample.Bytes.Length))
                                target.RejectIncompleteVideo(sample.FrameSequence);
                            else target.Accept(true, sample);
                        }
                    }
                    if (corrupt) { Interlocked.Increment(ref unreadable); return; }
                    if (fmt.Encoding == "MPEG2") return;
                    var bytes = ArrayPool<byte>.Shared.Rent(sample.Bytes.Length);
                    sample.Bytes.CopyTo(bytes);
                    if (!channel.Writer.TryWrite(new(bytes, sample.Bytes.Length, fmt, scan))) ArrayPool<byte>.Shared.Return(bytes);
                }
                void Dropped()
                {
                    lock (writerGate)
                    {
                        long count = Interlocked.Increment(ref dropped);
                        writer?.ReportDriverDrops(count - clipDropOrigin);
                    }
                }
                if (OperatingSystem.IsMacOS() && input != null)
                    CameraVideoStream.RunWithAudio(node.Id, mode, Negotiated, Receive, Dropped, run.Token, input,
                        sample => ReceivePcm(input, run, sample), error => FailPcm(run, error));
                else CameraVideoStream.Run(node.Id, mode, Negotiated, Receive, Dropped, run.Token, input == null ? null : hostOrigin,
                    access => liveProperties = access);
            });
        }
        catch (OperationCanceledException) when (run.IsStopping) { }
        catch (Exception ex) { PreviewFailure = ex.Message; }
        finally
        {
            bool requestedStop = run.IsStopping;
            liveProperties = null;
            Detach(PreviewFailure == null ? null : new IOException(PreviewFailure));
            run.RequestStop();
            queries.Cancel();
            await audioTask;
            if (OperatingSystem.IsMacOS()) ClosePcm();
            channel.Writer.TryComplete();
            try { await decoder; }
            catch (Exception ex) { PreviewFailure ??= ex.Message; }
            finally
            {
                while (channel.Reader.TryRead(out var pending)) ArrayPool<byte>.Shared.Return(pending.Bytes);
                if (finalization != null) await finalization;
                formatChecks.EndPreview();
                previewState = PreviewFailure != null ? "error" : requestedStop ? "cancelled" : "end_of_stream";
                capture = null;
                actual = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private sealed record Packet(byte[] Bytes, int Length, CameraVideoFormat Format, CameraScan Scan);
    private static void Decode(PreviewFeed feed, Packet packet)
    {
        var fmt = packet.Format;
        int width = checked((int)fmt.Size.Width), height = checked((int)fmt.Size.Height);
        var (w, h) = CameraPreviewPixels.DisplaySize(width, height);
        var tag = fmt.Encoding;
        bool? top = packet.Scan switch { CameraScan.TopFirst => true, CameraScan.BottomFirst => false, _ => null };
        if (top.HasValue && h > 1) h &= ~1;
        if (tag == "MJPG")
        {
            var jpeg = CameraJpegDecoder.Decode(packet.Bytes, packet.Length, w, h);
            feed.SubmitDecodedFrame(jpeg, w, h, top, fmt.Interval?.FramesPerSecond ?? 0, width, height, 0, tag, Scan(packet.Scan));
            return;
        }
        var pixels = ArrayPool<byte>.Shared.Rent(w * h * 4);
        try
        {
            if (!CameraPreviewPixels.TryConvert(width, height, null, false, top.HasValue, tag,
                packet.Bytes.AsSpan(0, packet.Length), pixels, w, h, fmt.Stride))
                throw new InvalidDataException("Incomplete camera preview frame.");
            feed.SubmitDecodedFrame(pixels, w, h, top, fmt.Interval?.FramesPerSecond ?? 0, width, height, 0, tag, Scan(packet.Scan));
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    private static PreviewScanMode Scan(CameraScan scan) => scan switch
    {
        CameraScan.Progressive => PreviewScanMode.Progressive,
        CameraScan.TopFirst => PreviewScanMode.TopFirst,
        CameraScan.BottomFirst => PreviewScanMode.BottomFirst,
        _ => PreviewScanMode.Unknown
    };

    public Task ToggleRecordingAsync()
    {
        if (writer != null) { Detach(null); return finalization ?? Task.CompletedTask; }
        if (!CanRecord || actual is not { Interval: { } rate } fmt || Card.DevicePicker.SelectedItem is not CameraInspectorDevice node)
            return Task.CompletedTask;
        try
        {
            var folder = RecordingPaths.PrepareCameraOutputFolder(directory());
            if (folder == null)
            {
                RecordingDetail = StudioLabels.Get("DsRecordChooseFolder");
                StateChanged?.Invoke(this, EventArgs.Empty);
                return Task.CompletedTask;
            }
            string backend = BackendName;
            var profile = encoding();
            string path = Path.Combine(folder, RecordingPaths.CameraClipName(label(), DateTime.Now, backend, fmt.Encoding, profile.Output));
            var target = CameraPacketRecording.StartPackedVideo(path, backend, node.Name, fmt.Encoding,
                checked((int)fmt.Size.Width), checked((int)fmt.Size.Height),
                (long)Math.Round(TimeSpan.TicksPerSecond * ((double)rate.Numerator / rate.Denominator)),
                fmt.Scan switch { CameraScan.Progressive => 0u, CameraScan.TopFirst => 1u, CameraScan.BottomFirst => 6u, _ => null }, profile, QcReports.FindTools(), pcmInput?.Format, selected?.Input);
            lock (writerGate)
            {
                clipDropOrigin = Interlocked.Read(ref dropped);
                if (OperatingSystem.IsMacOS()) target.ReportDriverDrops(0);
                writer = target;
                // A device can disappear while the encoder or MOV writer is opening.
                if (pcmFailure != null) target.Complete(pcmFailure);
            }
            SavedPath = RecordingReportPath = RecordingDetail = null;
            rejected = null;
            finalization = ObserveWriterAsync(target, profile);
        }
        catch (Exception ex) { RecordingDetail = ex.Message; }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private async Task ObserveWriterAsync(CameraPacketRecording target, RecordingEncoding profile)
    {
        await Task.Yield();
        try
        {
            SavedPath = await target.Completion;
            var report = profile.IsSoftware ? SavedPath + ".encoding.json" : NativeCaptureReport.PathFor(SavedPath);
            RecordingReportPath = File.Exists(report) ? report : null;
            RecordingDetail = target.ReportError ?? SavedPath;
            RecordingPublished?.Invoke(SavedPath, null);
        }
        catch (Exception ex)
        {
            string report = profile.IsSoftware ? target.PartialPath + ".checkpoint.json" : NativeCaptureReport.PathFor(target.PartialPath);
            RecordingReportPath = File.Exists(report) ? report : null;
            RecordingDetail = File.Exists(target.PartialPath) ? ex.Message + Environment.NewLine + target.PartialPath : ex.Message;
        }
        finally
        {
            lock (writerGate) writer = null;
            rejected = target.RejectedPackets;
            finalization = null;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Detach(Exception? failure)
    {
        lock (writerGate)
        {
            writer?.Complete(failure);
            writer = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopPreview()
    {
        if (capture is not { IsStopping: false } run) return;
        run.RequestStop();
        queries.Cancel();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task StopForCloseAsync()
    {
        var completion = capture?.Completion ?? finalization ?? Task.CompletedTask;
        StopPreview();
        return completion;
    }
}
