using System.Threading.Channels;
using CaptureRack.Camera;
using CaptureRack.Core;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;

namespace CaptureRack.DirectShow.Windows.Capture;

internal readonly record struct DirectShowPreviewEvidence(DirectShowFormat? Video, DirectShowFormat? Audio,
    CapturePacketInfo? VideoPacket, CameraPcmSampleEvidence? Pcm)
{
    public int? VideoBytes => VideoPacket?.Bytes;
}

// A negotiated graph supplies borrowed samples. The attached writer sees each sample
// before the independently bounded preview queue chooses its latest frame.
public sealed class DirectShowSampleSession
{
    private readonly CameraPreviewQueue<RawFrame> frames = new();
    private DirectShowFormat? videoFormat, audioFormat;
    private CameraPcmSampleEvidence? firstAudioSample;
    private CapturePacketInfo? firstVideoPacket;
    internal event Action? EvidenceChanged;

    internal DirectShowPreviewEvidence ReadPreviewEvidence()
    {
        lock (recordingGate) return new(videoFormat, audioFormat, firstVideoPacket, firstAudioSample);
    }
    private readonly Lock recordingGate = new();
    private DirectShowRecording? recording;
    private bool ended;
    private long received, unreadable;
    public long SkippedBeforeDecode => frames.Skipped;
    internal void DiscardPending() => frames.DiscardPending();

    public ChannelReader<RawFrame> Frames => frames.Reader;

    public DirectShowRecording StartRecording(string path, (string?, string?) tools = default, string? device = null,
        Action<NativeContainerAttempt>? progress = null, RecordingEncoding? recordingEncoding = null)
    {
        lock (recordingGate)
        {
            if (ended || videoFormat is null || recording is not null)
                throw new InvalidOperationException("The DirectShow recording cannot start in the current preview state.");
            recording = DirectShowRecording.Start(path, videoFormat, audioFormat, tools, device, progress, recordingEncoding);
            return recording;
        }
    }

    public void FinishRecording(DirectShowRecording target)
    {
        lock (recordingGate)
        {
            if (recording == target)
                recording = null;
            target.Complete();
        }
    }

    public void End(Exception? error)
    {
        lock (recordingGate)
        {
            ended = true;
            frames.Complete();
            recording?.Complete(error);
            recording = null;
        }
    }

    public string? Encoding { get; private set; }

    public long Unreadable => Interlocked.Read(ref unreadable);
    public DirectShowFormat? NegotiatedVideo => Volatile.Read(ref videoFormat);
    public DirectShowFormat? NegotiatedAudio => Volatile.Read(ref audioFormat);

    public long Received => Interlocked.Read(ref received);
    public void SetFormats(DirectShowFormat video, DirectShowFormat? audio)
    {
        Encoding = DirectShowPreviewVideo.Encoding(video);
        if (Encoding is null && !video.IsMpeg2Video)
            throw new NotSupportedException(video.Description);
        lock (recordingGate)
        {
            if (videoFormat == video && audioFormat == audio) return;
            if (videoFormat != video) firstVideoPacket = null;
            if (audioFormat != audio) firstAudioSample = null;
            Volatile.Write(ref audioFormat, audio);
            Volatile.Write(ref videoFormat, video);
        }
        EvidenceChanged?.Invoke();
    }

    public bool ReceiveVideo(CaptureSample sample)
    {
        bool first;
        lock (recordingGate)
        {
            recording?.Accept(true, sample);
            first = !ended && videoFormat != null && firstVideoPacket == null;
            if (first) firstVideoPacket = CapturePacketInfo.From(sample);
        }
        Interlocked.Increment(ref received);
        if (first) EvidenceChanged?.Invoke();
        if (Encoding is null)
            return true;
        if (sample.Bytes.IsEmpty || sample.Bytes.Length > 256 * 1024 * 1024)
        {
            Interlocked.Increment(ref unreadable);
            return true;
        }
        frames.Offer(new RawFrame(sample.Bytes));
        return true;
    }

    public void ReceiveAudio(CaptureSample sample)
    {
        lock (recordingGate)
        {
            recording?.Accept(false, sample);
            if (ended || firstAudioSample != null || sample.Bytes.IsEmpty || audioFormat is not { IsPcm: true, BlockAlign: int align }) return;
            firstAudioSample = CameraPcmSampleEvidence.FromBlockAlign(align, sample);
        }
        EvidenceChanged?.Invoke();
    }

    public sealed class RawFrame : CameraPreviewPacket
    {
        internal RawFrame(ReadOnlySpan<byte> source) : base(source) { }
    }
}
