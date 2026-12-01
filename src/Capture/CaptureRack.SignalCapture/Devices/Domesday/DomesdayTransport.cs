namespace CaptureRack.SignalCapture;

internal interface IUsbReadRequest : IDisposable
{
    byte[] Buffer { get; }
    bool Pending { get; }
    void Submit(byte endpoint);
    bool Wait(int milliseconds);
    int? Complete();
    void Cancel();
    void Reap(long deadline);
}

internal abstract class DomesdayTransport : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentBag<(DomesdayTransport, IUsbReadRequest)> unreaped = [];
    public bool HasUnreapedRequests { get; private set; }
    public abstract (ushort UsbVersion, ushort Vendor, ushort Product, ushort Release, byte ProductStringIndex) ReadDeviceDescriptor();
    public abstract string? ReadProductString(byte index);
    public abstract IReadOnlyList<RfUsbEndpoint> ReadBulkInEndpoints();
    public abstract RfUsbEndpoint SelectLegacyEndpoint();
    public abstract void RestoreAlternate();
    public abstract void ClearLegacyHalt(byte endpoint);
    public abstract uint ReadMaximumTransferSize(byte endpoint);
    public abstract void SetControlTimeout(uint milliseconds);
    public abstract uint ReadVendorControl(byte request, Span<byte> buffer, string operation, ushort value = 0);
    public abstract void Command(byte request, ushort value);
    protected abstract void PrepareBulk(byte endpoint);
    protected abstract IUsbReadRequest CreateRequest(int size, bool control);
    public abstract void Dispose();

    public void Stream(RfUsbEndpoint endpoint, uint maximum, Func<byte[], int, bool> consume,
        DomesdayFifoTelemetry? fifo, DomesdaySession session, DomesdayDiagnostics diagnostics, CancellationToken stop)
    {
        const int depth = 32; // 8 MiB, about 105 ms at 40 MSPS with 256 KiB reads.
        var size = (int)Math.Min(maximum, 256 * 1024u) / endpoint.MaxPacketBytes * endpoint.MaxPacketBytes;
        diagnostics.BulkTransferBytes = size;
        if (size == 0) throw new IOException("Invalid USB transfer size.");
        PrepareBulk(endpoint.Address);
        var bulk = new IUsbReadRequest[depth];
        var control = fifo is null ? null : CreateRequest(23, true);
        Action? submitControl = control is null ? null : () => control.Submit(0);
        Func<int?>? completeControl = control is null ? null : control.Complete;
        int slot = 0, submitted = 0;
        int? actual = null;
        string operation = "Submit";
        UsbRequestState State(Exception? error = null) => new(operation, endpoint.Address, slot, submitted,
            size, actual, control?.Pending == true, (error?.InnerException as System.ComponentModel.Win32Exception)?.NativeErrorCode, (error as LibUsbException)?.Code);
        try
        {
            for (int i = 0; i < depth; i++)
            {
                slot = i;
                bulk[i] = CreateRequest(size, false);
                bulk[i].Submit(endpoint.Address);
                submitted++;
            }
            bool stopping = false;
            for (int i = 0; bulk[i].Pending; i = (i + 1) % depth)
            {
                slot = i;
                actual = null;
                operation = "Wait";
                var request = bulk[i];
                if (!request.Wait(2000)) throw new IOException("DdD stream timed out.");
                operation = "Complete";
                int? bytes = actual = request.Complete();
                if (bytes.HasValue) submitted--;
                if (bytes != size) throw new IOException($"Short DdD bulk read: requested {size}, received {bytes}.");
                operation = "Consume";
                diagnostics.UsbState = State();
                diagnostics.UsbCallbackTiming.Begin(slot, diagnostics.Position?.SampleIndex ?? 0);
                bool streaming;
                try { streaming = consume(request.Buffer, size); }
                finally { diagnostics.FinishUsbCallback(); }
                stopping |= stop.IsCancellationRequested;
                if (stopping) continue;
                operation = "Resubmit";
                actual = null;
                request.Submit(endpoint.Address);
                submitted++;
                operation = "CheckUnderflow";
                slot = (i + depth - 1) % depth;
                var previous = bulk[slot];
                if (streaming && previous.Pending && (actual = previous.Complete()).HasValue)
                {
                    submitted--;
                    throw new IOException("DdD USB host underflow: the preceding request was already complete.");
                }
                if (streaming && control is not null)
                    fifo!.Tick(Environment.TickCount64, submitControl!, completeControl!, control.Buffer);
            }
        }
        catch (Exception ex)
        {
            submitted = bulk.Count(item => item?.Pending == true);
            diagnostics.UsbState = State(ex);
            diagnostics.CaptureFault(ex);
            session.Fail(ex);
        }
        finally
        {
            var requests = bulk.Append(control).OfType<IUsbReadRequest>().ToArray();
            foreach (var request in requests)
                if (request.Pending) session.Cleanup("Cancel request", request.Cancel);
            long deadline = Environment.TickCount64 + 1000;
            // Darwin can complete every transfer on the endpoint after a single cancel.
            foreach (var request in requests)
                if (request.Pending) session.Cleanup("Reap request", () => request.Reap(deadline));
            foreach (var request in requests)
            {
                if (request.Pending)
                {
                    HasUnreapedRequests = true;
                    unreaped.Add((this, request));
                }
                else request.Dispose();
            }
        }
    }

}
