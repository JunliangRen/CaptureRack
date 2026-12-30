using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Recording;

namespace CaptureRack.SignalCapture;

public enum RfFileFormat { Flac, Raw, Ldf }

public sealed record RfRecording(RfUsbDevice? Ddd, RtlSdrDevice? Rtl, bool HalfRate, uint Frequency,
    bool RealRf, RfFileFormat Format, bool TestRamp = false, string? Sw401 = null, int SoftwareDecimation = 1, int RtlSampleRate = RfRecording.DefaultRtlSampleRate)
{
    public RfRecording(RfUsbDevice? Ddd, RtlSdrDevice? Rtl, bool HalfRate, uint Frequency,
        bool RealRf, bool Flac, bool TestRamp = false, string? Sw401 = null, int SoftwareDecimation = 1, int RtlSampleRate = RfRecording.DefaultRtlSampleRate)
        : this(Ddd, Rtl, HalfRate, Frequency, RealRf, Flac ? RfFileFormat.Flac : RfFileFormat.Raw, TestRamp, Sw401, SoftwareDecimation, RtlSampleRate) { }

    public bool Flac
    {
        get => Format is RfFileFormat.Flac or RfFileFormat.Ldf;
        init => Format = value ? RfFileFormat.Flac : RfFileFormat.Raw;
    }
    internal string FormatName => Format switch { RfFileFormat.Ldf => "LDF", RfFileFormat.Flac => "FLAC", _ => "s16le" };
    public const int DefaultRtlSampleRate = RfPlaybackFile.DefaultRtlSampleRate;
    internal const int DddWriteQueueBlocks = 256; // Up to 64 MiB at 256 KiB per WinUSB transfer.
    public int Rate => Rtl is not null && RealRf ? 8_000_000 : HardwareRate / SoftwareDecimation;
    public int HardwareRate => Ddd is not null ? HalfRate ? 20_000_000 : 40_000_000 : RtlSampleRate;
    public double EstimatedSecondsRemaining(ulong bytes) => bytes / ((double)Rate * (Flac ? 1 : 2));
    public RecordingCapacity Capacity(ulong availableBytes) =>
        RecordingCapacity.WithLowTimeWarning(availableBytes, EstimatedSecondsRemaining(availableBytes), LowSpaceSeconds);

    public const int LowSpaceSeconds = 10 * 60;

    public string PreviewName(string? label) => RecordingPaths.DisplayPrefix(label) + Suffix;

    public string Suffix
    {
        get
        {
            string source = Ddd is not null ? (TestRamp ? "TestData_DdD" : "DdD") : $"RTL-{Frequency}Hz";
            if (Rtl is not null) source += RealRf ? "_hifi_rf_16-bit" : "_IQ";
            string extension = Format switch
            {
                RfFileFormat.Ldf => "ldf",
                RfFileFormat.Flac => "flac",
                _ => Rtl is not null && !RealRf ? "cu8" : "s16"
            };
            return FormattableString.Invariant($"_{source}_{Rate / 1e6:0.000###}msps.{extension}");
        }
    }

    // USB readers own their buffers until the callback returns. A full queue is a recording error.
    public void Run(string prefix, string? ffmpeg, Func<int?> vga, Action<RfMeasurement> report, CancellationToken stop, Action? verifying = null)
    {
        var qc = Capture(prefix, ffmpeg, vga, report, stop);
        if (qc is null) return;
        verifying?.Invoke();
        qc.VerifyAndPublish();
    }

    public RfRampQc? Capture(string prefix, string? ffmpeg, Func<int?> vga, Action<RfMeasurement> report, CancellationToken stop) =>
        Capture(prefix, ffmpeg, vga, report, null, null, stop);

    internal RfRampQc? Capture(string prefix, string? ffmpeg, Func<int?> vga, Action<RfMeasurement> report,
        Action? mediaOpened, Action? reportOpened, CancellationToken stop)
    {
        if ((Ddd is null) == (Rtl is null)) throw new ArgumentException("Select one RF source.");
        if (TestRamp && Ddd is null) throw new ArgumentException("FPGA test mode requires a DdD.");
        RampResult? ramp = null;
        var diagnostics = Ddd is null ? null : new DomesdayDiagnostics();
        if (Ddd is null)
            RecordSamples(prefix, ffmpeg, report, stop, (enqueue, token) =>
            {
                mediaOpened?.Invoke();
                RtlSdrProbe.Stream(Rtl!, new(Frequency, (uint)RtlSampleRate, 0, VgaIndex: vga()), vga, enqueue, token);
            }, reportOpened: reportOpened);
        else diagnostics!.WithReport(prefix + Suffix + ".fifo.json", () =>
        {
            reportOpened?.Invoke();
            DomesdayStream.WithDevice(Ddd, (usb, probe, session) =>
            {
                diagnostics.Source = new(Ddd.UsbId, Ddd.InstanceId, probe.Firmware.ToString(), probe.FirmwareRelease,
                    probe.Fx3Commit, probe.GatewareCommit, Rate, HalfRate ? 2 : 1, TestRamp, Sw401, FormatName, SoftwareDecimation);
                RecordSamples(prefix, ffmpeg, report, stop, (enqueue, token) =>
                {
                    mediaOpened?.Invoke();
                    ramp = DomesdayStream.Read(usb, probe, session, HalfRate, TestRamp, diagnostics, enqueue, token);
                },
                    inspect: TestRamp ? (_, frames) =>
                    {
                        if (ramp is null || ramp.Samples != frames) throw new InvalidDataException("Live ramp and writer counts differ.");
                    } : null, deferPublish: TestRamp, diagnostics: diagnostics);
            });
        });
        return TestRamp ? new RfRampQc(prefix + Suffix, Flac, ffmpeg, ramp!, SoftwareDecimation) : null;
    }

    internal void RecordSamples(string prefix, string? ffmpeg, Action<RfMeasurement> report, CancellationToken stop,
        Action<Action<byte[], int>, CancellationToken> acquire, Action<string, long>? inspect = null, bool deferPublish = false, DomesdayDiagnostics? diagnostics = null, Action? reportOpened = null)
    {
        if (Rtl is not null)
        {
            RecordRtlSamples(prefix, ffmpeg, report, stop, acquire, inspect, deferPublish, reportOpened);
            return;
        }
        WriteSamplesFile(prefix, ffmpeg, report, stop, acquire, inspect, deferPublish, diagnostics);
    }

    private void RecordRtlSamples(string prefix, string? ffmpeg, Action<RfMeasurement> report, CancellationToken stop,
        Action<Action<byte[], int>, CancellationToken> acquire, Action<string, long>? inspect, bool deferPublish, Action? reportOpened)
    {
        string final = prefix + Suffix;
        long received = 0, accepted = 0, converted = 0;
        int overflows = 0;
        bool owned = false;
        Exception? failure = null;
        try
        {
            if (File.Exists(final + ".json")) throw new IOException("RF recording report already exists.");
            WriteSamplesFile(prefix, ffmpeg, report, stop, (enqueue, token) =>
            {
                owned = true;
                acquire((data, count) =>
                {
                    if (count < 0 || count > data.Length || (count & 1) != 0)
                        throw new InvalidDataException("Incomplete RTL-SDR I/Q pair.");
                    received += count / 2;
                    enqueue(data, count);
                    accepted += count / 2;
                }, token);
            }, (partial, frames) =>
            {
                long expected = RealRf ? checked((long)(((Int128)accepted * Rate + RtlSampleRate - 1) / RtlSampleRate)) : accepted;
                if (frames != accepted || received != accepted || (RealRf && converted != expected) ||
                    (!Flac && new FileInfo(partial).Length != checked(2 * expected)))
                    throw new InvalidDataException("RTL-SDR received, queued and recorded sample counts differ.");
                inspect?.Invoke(partial, frames);
            }, deferPublish, null, () => overflows++, count => converted += count);
        }
        catch (Exception ex) when (owned) { failure = ex; }

        string media = failure is null && !deferPublish ? final : final + ".partial";
        try
        {
            // An interrupted encoder may have accepted PCM that never reached a complete FLAC frame.
            long? written = RealRf ? converted : accepted;
            if (!Flac) written = File.Exists(media) ? new FileInfo(media).Length / 2 : 0;
            else if (failure != null) written = null;
            object result = RealRf
                ? new RtlHifiReport(Rtl!, Frequency, RtlSampleRate, Rate, received, accepted, converted, written, overflows, null, failure?.Message)
                : new
                {
                    Device = Rtl!,
                    CenterFrequencyHz = Frequency,
                    SampleRateHz = RtlSampleRate,
                    ReceivedIqPairs = received,
                    AcceptedIqPairs = accepted,
                    WrittenIqPairs = written,
                    QueueOverflows = overflows,
                    DeviceDroppedIqPairs = (long?)null,
                    Error = failure?.Message
                };
            using var stream = new FileStream(final + ".json", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            reportOpened?.Invoke();
            System.Text.Json.JsonSerializer.Serialize(stream, result);
        }
        catch (Exception reportError) when (failure is not null && reportError is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{failure.Message} (RF report: {reportError.Message})", failure);
        }
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void WriteSamplesFile(string prefix, string? ffmpeg, Action<RfMeasurement> report, CancellationToken stop,
        Action<Action<byte[], int>, CancellationToken> acquire, Action<string, long>? inspect, bool deferPublish, DomesdayDiagnostics? diagnostics, Action? overflow = null, Action<int>? convertedSamples = null)
    {
        if (Format == RfFileFormat.Ldf && Ddd is null) throw new ArgumentException("LaserDisc LDF recording requires a Domesday Duplicator source.");
        var final = prefix + Suffix;
        var partial = final + ".partial";
        if (File.Exists(final) || File.Exists(partial)) throw new IOException("RF output already exists.");
        var decimator = SoftwareDecimation > 1 ? new DomesdayDecimator(SoftwareDecimation) : null;
        var converter = Rtl is not null && RealRf ? new RtlHifiConverter(Frequency, RtlSampleRate) : null;
        using var output = new SampleWriter(partial, Flac, ffmpeg, this, diagnostics?.Source);
        int capacity = Ddd is null ? 128 : DddWriteQueueBlocks;
        var queue = new Queue<(byte[] Data, int Length)>(capacity);
        bool finishedAdding = false;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop);
        RfMeasurement? lastReading = null;
        long frames = 0;
        var clock = new RfMeterClock();
        var adcA = new RfLevelWindow();
        var adcB = new RfLevelWindow();
        bool iq = Rtl is not null;
        void WriteSamples(byte[] data, int length, short[] converted)
        {
            long started = diagnostics == null ? 0 : Stopwatch.GetTimestamp();
            if (iq)
            {
                adcA.AddIq(data.AsSpan(0, length), 0);
                adcB.AddIq(data.AsSpan(0, length), 1);
            }
            else adcA.AddDdd(MemoryMarshal.Cast<byte, short>(data.AsSpan(0, length)));
            long measured = diagnostics == null ? 0 : Stopwatch.GetTimestamp();
            if (decimator is not null)
            {
                int count = decimator.Process(MemoryMarshal.Cast<byte, short>(data.AsSpan(0, length)), converted);
                output.Write(MemoryMarshal.AsBytes(converted.AsSpan(0, count)));
                diagnostics?.Wrote(count);
            }
            else if (converter is null) output.Write(data.AsSpan(0, length));
            else
            {
                var count = converter.Process(data.AsSpan(0, length), converted);
                output.Write(MemoryMarshal.AsBytes(converted.AsSpan(0, count)));
                convertedSamples?.Invoke(count);
            }
            diagnostics?.ObserveWriter(started, measured, Stopwatch.GetTimestamp());
            frames += length / 2;
            if (clock.IsDue())
            {
                report(lastReading = new(frames, iq ? 128 : 512, adcA.Take(), iq ? adcB.Take() : null, diagnostics?.Latest, diagnostics?.PollingDisabled == true, diagnostics?.LegacyMarkerState));
            }
        }
        Exception? firstError = null;
        // Both receiver acquisition and encoder pipe writes block. The writer must be able to
        // drain its bounded queue even when the application thread pool is occupied.
        var consumer = Task.Factory.StartNew(() =>
        {
            short[] converted = converter is null ? [] : new short[converter.OutputCapacity(32768)];
            try
            {
                while (true)
                {
                    (byte[] Data, int Length) block;
                    lock (queue)
                    {
                        while (queue.Count == 0 && !finishedAdding) Monitor.Wait(queue);
                        if (!queue.TryDequeue(out block)) break;
                    }
                    try
                    {
                        if (converter is not null && converted.Length < converter.OutputCapacity(block.Length / 2))
                            converted = new short[converter.OutputCapacity(block.Length / 2)];
                        if (decimator is not null && converted.Length < block.Length / 2 + 32)
                            converted = new short[block.Length / 2 + 32];
                        WriteSamples(block.Data, block.Length, converted);
                        if (decimator is null) diagnostics?.Wrote(block.Length / 2);
                    }
                    finally { ArrayPool<byte>.Shared.Return(block.Data); }
                }
                if (decimator is not null && frames > 0)
                {
                    int count = decimator.Finish(converted);
                    output.Write(MemoryMarshal.AsBytes(converted.AsSpan(0, count)));
                    diagnostics?.Wrote(count);
                }
                if (converter is not null)
                {
                    int count = converter.Finish(converted);
                    output.Write(MemoryMarshal.AsBytes(converted.AsSpan(0, count)));
                    convertedSamples?.Invoke(count);
                }
            }
            catch (Exception ex)
            {
                diagnostics?.CaptureFault(ex);
                Interlocked.CompareExchange(ref firstError, ex, null);
                cancel.Cancel();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        void Enqueue(byte[] buffer, int count)
        {
            diagnostics?.InputSamples += count / 2;
            EnqueueBlock(queue, capacity, buffer, count, diagnostics, overflow);
        }
        try
        {
            acquire(Enqueue, cancel.Token);
        }
        catch (Exception ex)
        {
            var previous = Interlocked.CompareExchange(ref firstError, ex, null);
            if (previous is not null)
                firstError = new IOException($"{previous.Message} [Acquisition: {ex.Message}]", previous);
        }
        finally
        {
            lock (queue)
            {
                finishedAdding = true;
                Monitor.Pulse(queue);
            }
            try { consumer.GetAwaiter().GetResult(); }
            finally { while (queue.TryDequeue(out var block)) ArrayPool<byte>.Shared.Return(block.Data); }
        }
        if (firstError is not null)
        {
            if (diagnostics?.LegacyMarkerState == "Lost" && lastReading is not null)
                report(lastReading with { LegacyMarkerState = "Lost" });
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }
        if (frames == 0) throw new IOException("No RF samples received.");
        if (adcA.Count > 0) report(new(frames, iq ? 128 : 512, adcA.Take(), iq ? adcB.Take() : null, diagnostics?.Latest, diagnostics?.PollingDisabled == true, diagnostics?.LegacyMarkerState));
        if (diagnostics is not null)
        {
            diagnostics.PositiveClips = adcA.PositiveClips;
            diagnostics.NegativeClips = adcA.NegativeClips;
        }
        output.Finish();
        inspect?.Invoke(partial, frames);
        if (!deferPublish) File.Move(partial, final);
    }

    internal static void EnqueueBlock(Queue<(byte[] Data, int Length)> queue, int capacity,
        byte[] buffer, int count, DomesdayDiagnostics? diagnostics, Action? overflow = null)
    {
        var timing = diagnostics?.UsbCallbackTiming;
        timing?.Stage(CallbackStage.Rent);
        var copy = ArrayPool<byte>.Shared.Rent(count);
        timing?.Stage(CallbackStage.Copy);
        Buffer.BlockCopy(buffer, 0, copy, 0, count);
        timing?.Stage(CallbackStage.QueueLock);
        lock (queue)
        {
            timing?.Stage(CallbackStage.Enqueue);
            if (queue.Count < capacity)
            {
                queue.Enqueue((copy, count));
                if (queue.Count == 1) Monitor.Pulse(queue);
                if (diagnostics is not null)
                {
                    int depth = queue.Count;
                    diagnostics.ObserveQueue(depth);
                    timing!.Queued(depth);
                }
                return;
            }
        }
        ArrayPool<byte>.Shared.Return(copy);
        overflow?.Invoke();
        throw new IOException("RF recording queue overflow. Output retained as partial.");
    }

    private int FlacHeaderRate => (Rate + 500) / 1000;
    private bool PlainDomesdayFlac => Ddd != null && Format == RfFileFormat.Flac;

    internal IEnumerable<string> RecordingTags(DomesdaySource? provenance)
    {
        yield return $"RF_SAMPLE_RATE_HZ={Rate}";
        yield return $"RF_SAMPLE_RATE={Rate}";
        yield return FormattableString.Invariant($"RF_SAMPLE_RATE_KHZ={Rate / 1000m:0.###}");
        if (provenance != null)
            foreach (var tag in provenance.FlacTags()) yield return tag;
        else if (TestRamp) yield return "DDD_TEST_MODE=true";
        if (Rtl != null)
        {
            yield return $"RF_SOURCE={(RealRf ? "RTLSDR_HIFI" : "RTLSDR_IQ")}";
            yield return $"SOURCE_SAMPLE_RATE={RtlSampleRate}";
            yield return $"SOURCE_CENTER_FREQUENCY={Frequency}";
        }
    }

    private sealed class SampleWriter : IDisposable
    {
        private readonly Stream stream;
        private readonly RfFlacWriter? nativeFlac;
        private readonly Process? encoder;
        private readonly Task<string>? errors;
        private bool closed;
        public SampleWriter(string path, bool flac, string? ffmpeg, RfRecording source, DomesdaySource? provenance)
        {
            if (!flac)
            {
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 256 * 1024);
                return;
            }
            if (ffmpeg is null) throw new IOException("FFmpeg is required for FLAC.");
            if (source.PlainDomesdayFlac && RfFlacWriter.Available)
            {
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 256 * 1024);
                try { nativeFlac = new(stream, source.FlacHeaderRate, source.RecordingTags(provenance)); }
                catch { stream.Dispose(); throw; }
                return;
            }
            var start = new ProcessStartInfo(ffmpeg)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
            bool iq = source.Rtl != null && !source.RealRf;
            string headerRate = source.FlacHeaderRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // A kHz-scale I/Q file clock makes the raw demuxer emit tiny packets. Read in
            // larger packets, then set the file clock without resampling either component.
            foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-n", "-f", iq ? "u8" : "s16le",
                "-ar", iq ? "48000" : headerRate, "-ac", iq ? "2" : "1",
                "-i", "pipe:0", "-c:a", "flac", "-compression_level", "0" })
                start.ArgumentList.Add(arg);
            if (iq)
            {
                start.ArgumentList.Add("-af");
                start.ArgumentList.Add("asetrate=" + headerRate);
            }
            if (source.PlainDomesdayFlac || iq)
            {
                start.ArgumentList.Add("-frame_size");
                start.ArgumentList.Add("4096");
            }
            foreach (var tag in source.RecordingTags(provenance))
            {
                start.ArgumentList.Add("-metadata");
                start.ArgumentList.Add(tag);
            }
            start.ArgumentList.Add("-f");
            start.ArgumentList.Add(source.Format == RfFileFormat.Ldf ? "ogg" : "flac");
            start.ArgumentList.Add(path);
            encoder = Process.Start(start) ?? throw new IOException("Could not launch FFmpeg.");
            errors = encoder.StandardError.ReadToEndAsync();
            stream = encoder.StandardInput.BaseStream;
        }
        public void Write(ReadOnlySpan<byte> data)
        {
            if (nativeFlac != null) nativeFlac.Write(data);
            else stream.Write(data);
        }
        public void Finish()
        {
            nativeFlac?.Finish();
            stream.Dispose();
            closed = true;
            if (encoder is null) return;
            encoder.WaitForExit();
            if (encoder.ExitCode != 0) throw new IOException(errors!.GetAwaiter().GetResult());
        }
        public void Dispose()
        {
            // Finish reports close/encoder failures on success. During unwinding
            // preserve the acquisition or writer failure that led here.
            nativeFlac?.Dispose();
            try { if (!closed) stream.Dispose(); }
            catch (IOException) when (!closed) { }
            finally { encoder?.WaitForExit(); encoder?.Dispose(); }
        }
    }
}
