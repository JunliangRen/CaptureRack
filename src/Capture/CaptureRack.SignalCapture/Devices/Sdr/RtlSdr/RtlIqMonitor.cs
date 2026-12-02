namespace CaptureRack.SignalCapture;

public sealed record RtlIqReport(RtlSdrDevice Device, uint CenterFrequencyHz, int SampleRateHz,
    long ReceivedIqPairs, long AcceptedIqPairs, long WrittenIqPairs, int QueueOverflows, long? DeviceDroppedIqPairs, string? Error);

public sealed record RtlHifiReport(RtlSdrDevice Device, uint CenterFrequencyHz, int SampleRateHz, int OutputRateHz,
    long ReceivedIqPairs, long AcceptedIqPairs, long ConvertedRfSamples, long? WrittenRfSamples,
    int QueueOverflows, long? DeviceDroppedIqPairs, string? Error);

public sealed class RtlIqMonitor : RfReceiverMonitor
{
    public RtlIqMonitor(RtlSdrDevice device, uint frequency = 1_500_000, int sampleRate = RfRecording.DefaultRtlSampleRate)
        : this(device, frequency, sampleRate, null) { }

    internal RtlIqMonitor(RtlSdrDevice device, uint frequency, int sampleRate,
        Action<Action<byte[], int>, CancellationToken>? read)
        : base(new RfRecording(null, device, false, frequency, false, RfFileFormat.Raw, RtlSampleRate: sampleRate), null, read) { }

    internal override RfReceiverClip CreateClip(string path) => new RtlIqClip(path);
    public new RtlIqClip StartClip(string prefix) => (RtlIqClip)base.StartClip(prefix);
}

public sealed class RtlIqClip : RfReceiverClip
{
    internal RtlIqClip(string path) : base(path) { }
}
