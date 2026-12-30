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
    private readonly CameraRecordingProgress recordingProgress = new();
    private CameraPacketRecording? writer;
    private Task? finalization;
    private CaptureOperation? capture;
    private volatile CameraVideoFormat? actual;
    private long received, unreadable, dropped;
    private CameraPreviewQueue<Packet>? previewFrames;
    private long clipDropOrigin;
    private VideoSequenceCounter inputSequence = new();
    private long? rejected;
    private Func<string> directory = () => "";
    private Func<string> label = () => "";
    private Func<RecordingEncoding> encoding = () => new();
    private Func<RecordingEncoding> previewEncoding = () => new();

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
    public long DecodedFrames => previewFrames?.Decoded ?? 0;
    private long UnreadableFrames => Interlocked.Read(ref unreadable) + (previewFrames?.DecodeFailures ?? 0);
    public bool HasDeinterlace => HasPreview && actual?.Scan is CameraScan.TopFirst or CameraScan.BottomFirst;
    public bool HasAudio => pcmInput != null;
    public CaptureAudioInfo? AudioInfo => pcmReady ? pcmInput?.Format : null;
    public int RecordingAudioRate => pcmInput?.Rate ?? 0;
    public int RecordingAudioChannels => pcmInput?.Channels ?? 0;
    public string? PreviewHint => CameraTelemetry.PreviewHint(IsCapturing, DecodedFrames, UnreadableFrames, RecordOnly);
    public string? PreviewFailure { get; private set; }
    public string? SavedPath { get; private set; }
    public string? RecordingReportPath { get; private set; }
    public string? RecordingDetail { get; private set; }
    public string? RecordingReportError { get; private set; }
    private static string BackendName => OperatingSystem.IsMacOS() ? "AVFoundation" : "V4L2";

    public string? BuildFilenamePreview(string label)
    {
        var tag = actual?.Encoding ?? (OperatingSystem.IsMacOS()
            ? CameraVideoStream.AppleEncoding(selected?.PixelCode) : CameraVideoStream.LinuxEncoding(selected?.PixelCode));
        if (tag == null && RecordOnly) tag = "MPEG2";
        return tag == null ? null : CameraClipNaming.FromPixelFormat(BackendName, tag, previewEncoding().Output).Preview(label);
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
            RecordingPaths.IsCameraOutputFolder(folder), Activity.Recording, RecordingReportPath));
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
        (this.directory, this.label, this.encoding, previewEncoding) = (directory, label, encoding, output);
        UpdateRecordingFeedback();
    }
    public IReadOnlyList<TelemetryMetric> BuildLiveTelemetry(long previewSkippedFrames, Func<string, string> localize, IFormatProvider formatProvider)
    {
        if (capture == null || actual == null)
            return CameraTelemetry.ForPreview(null, previewSkippedFrames, localize, formatProvider);

        var counters = new CameraPreviewCounters(ReceivedUnits, DecodedFrames, UnreadableFrames,
            previewFrames?.Skipped ?? 0, writer?.RejectedPackets ?? rejected);
        TelemetryMetric? input = null;
        if (OperatingSystem.IsLinux())
            input = CameraTelemetry.SequenceGaps(inputSequence.Snapshot(), localize, formatProvider);
        else if (OperatingSystem.IsMacOS())
        {
            long count = Interlocked.Read(ref dropped);
            input = new("camera-input-drops", localize("CameraInputDrops"), count.ToString("N0", formatProvider),
                count > 0 ? TelemetrySeverity.Danger : TelemetrySeverity.Normal);
        }
        return CameraTelemetry.ForPreview(counters, previewSkippedFrames, localize, formatProvider, input);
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
        received = unreadable = dropped = 0;
        pcmFailure = null;
        PreviewFailure = RecordingDetail = SavedPath = RecordingReportPath = RecordingReportError = null;
        rejected = null;
        var channel = previewFrames = new CameraPreviewQueue<Packet>();
        var decoder = Task.Run(async () =>
        {
            try
            {
                await channel.DecodeAsync(packet => new ValueTask<bool>(Decode(feed, packet)), run.Token).ConfigureAwait(false);
            }
            catch
            {
                run.RequestStop();
                throw;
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
                    channel.Offer(new Packet(sample.Bytes, fmt, scan));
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
            channel.Complete();
            try { await decoder; }
            catch (Exception ex) { PreviewFailure ??= ex.Message; }
            finally
            {
                channel.DiscardPending();
                if (finalization != null) await finalization;
                formatChecks.EndPreview();
                previewState = PreviewFailure != null ? "error" : requestedStop ? "cancelled" : "end_of_stream";
                capture = null;
                actual = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private sealed class Packet(ReadOnlySpan<byte> source, CameraVideoFormat format, CameraScan scan) : CameraPreviewPacket(source)
    {
        public CameraVideoFormat Format { get; } = format;
        public CameraScan Scan { get; } = scan;
    }

    private static bool Decode(PreviewFeed feed, Packet packet)
    {
        var fmt = packet.Format;
        var picture = new CameraPreviewPicture(checked((int)fmt.Size.Width), checked((int)fmt.Size.Height),
            fmt.Encoding, Scan(packet.Scan), fmt.Interval?.FramesPerSecond ?? 0);
        if (fmt.Encoding == "MJPG")
        {
            var jpeg = CameraJpegDecoder.Decode(packet.Buffer, packet.Length, picture.Width, picture.Height);
            picture.SubmitBgra(feed, jpeg);
            return true;
        }
        return picture.TrySubmitRaw(feed, packet.Buffer.AsSpan(0, packet.Length), bytesPerLine: fmt.Stride);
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
        // An unsuccessful open must not inherit a previous clip's report warning.
        RecordingReportError = null;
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
            var naming = CameraClipNaming.FromPixelFormat(backend, fmt.Encoding, profile.Output);
            string path = naming.AvailablePath(folder, label(), DateTime.Now);
            var dispatcher = Card.DispatcherQueue;
            var report = recordingProgress.Begin(work => dispatcher.TryEnqueue(() => work()), StudioLabels.Get, detail =>
            {
                RecordingDetail = detail;
                StateChanged?.Invoke(this, EventArgs.Empty);
            });
            var target = CameraPacketRecording.StartPackedVideo(path, backend, node.Name, fmt.Encoding,
                checked((int)fmt.Size.Width), checked((int)fmt.Size.Height),
                (long)Math.Round(TimeSpan.TicksPerSecond * ((double)rate.Numerator / rate.Denominator)),
                fmt.Scan switch { CameraScan.Progressive => 0u, CameraScan.TopFirst => 1u, CameraScan.BottomFirst => 6u, _ => null }, profile, QcReports.FindTools(), pcmInput?.Format, selected?.Input, report);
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
        catch (Exception ex)
        {
            recordingProgress.End();
            RecordingDetail = string.Format(StudioLabels.Get("DsRecordError"), ex.Message);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private async Task ObserveWriterAsync(CameraPacketRecording target, RecordingEncoding profile)
    {
        await Task.Yield();
        try
        {
            string? published = null;
            Exception? failure = null;
            try { published = await target.Completion; }
            catch (Exception ex) { failure = ex; }

            recordingProgress.End();
            var result = CameraClipResult.Resolve(profile, published, target.PartialPath, target.ReportError, failure);
            SavedPath = result.PublishedPath;
            RecordingReportPath = result.ReportPath;
            RecordingReportError = result.ReportError;
            RecordingDetail = result.Detail(StudioLabels.Get);
            if (published != null)
            {
                try { RecordingPublished?.Invoke(published, null); }
                catch (Exception ex) { RecordingDetail += Environment.NewLine + ex.Message; }
            }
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
            if (writer != null)
            {
                writer.Complete(failure);
                writer = null;
                RecordingDetail = StudioLabels.Get("DsRecordFinalizing");
            }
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
