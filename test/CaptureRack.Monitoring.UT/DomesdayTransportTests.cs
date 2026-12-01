using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DomesdayTransportTests
{
    private static readonly RfUsbEndpoint Endpoint = new(0, 0, 0x81, 1024);

    [Fact]
    public void NormalStopConsumesAllSubmittedTransfersInOrderWithoutCancellation()
    {
        using var usb = new FakeTransport();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var session = new DomesdaySession(Guid.NewGuid().ToString());
        var observed = new List<byte>();
        usb.Stream(Endpoint, 1024, (bytes, size) =>
        {
            observed.Add(bytes[0]);
            Assert.Equal(1024, size);
            stop.Cancel();
            return true;
        }, null, session, new(), stop.Token);
        session.ThrowIfFailed();
        Assert.Equal(usb.Requests.Select(r => r.Buffer[0]), observed);
        Assert.True(observed.Count >= 2);
        Assert.All(usb.Requests, r => { Assert.Equal(0, r.Cancels); Assert.True(r.Disposed); });
    }

    [Theory]
    [InlineData("short", "Short DdD bulk read")]
    [InlineData("timeout", "timed out")]
    [InlineData("exhaustion", "underflow")]
    [InlineData("unplug", "unplugged")]
    public void TransferErrorsPreserveOperationAndRetireAllOtherRequests(string fault, string expected)
    {
        using var usb = new FakeTransport { Fault = fault };
        string id = Guid.NewGuid().ToString();
        var session = new DomesdaySession(id);
        var diag = new DomesdayDiagnostics();
        usb.Stream(Endpoint, 1024, (_, _) => true, null, session, diag, TestContext.Current.CancellationToken);
        Assert.Contains(expected, Assert.Throws<IOException>(session.ThrowIfFailed).Message);
        Assert.NotNull(diag.Fault?.Usb);
        Assert.All(usb.Requests, r => Assert.True(r.Disposed && !r.Pending));
        DomesdaySession.CheckPath(id);
    }

    [Fact]
    public void ReapFailureLocksOnlyThisDeviceAndPreservesOriginalShortRead()
    {
        using var usb = new FakeTransport { Fault = "short", Stuck = true };
        string id = Guid.NewGuid().ToString();
        var session = new DomesdaySession(id);
        usb.Stream(Endpoint, 1024, (_, _) => true, null, session, new(), TestContext.Current.CancellationToken);
        var error = Assert.Throws<IOException>(session.ThrowIfFailed);
        Assert.Contains("Short DdD", error.InnerException!.Message);
        Assert.Contains("reap timeout", error.Message);
        Assert.True(usb.HasUnreapedRequests);
        Assert.All(usb.Requests.Where(r => r.Pending), r => Assert.False(r.Disposed));
        Assert.Single(usb.Requests.Where(r => r.Cancels != 0).Select(r => r.Deadline).Distinct());
        Assert.Throws<IOException>(() => DomesdaySession.CheckPath(id));
        DomesdaySession.CheckPath(Guid.NewGuid().ToString());
    }

    [Theory]
    [InlineData(RfFileFormat.Flac)]
    [InlineData(RfFileFormat.Ldf)]
    [InlineData(RfFileFormat.Raw)]
    public async Task PreviewKeepsReceivingAcrossRecordingAttemptsWithoutAnEncoder(RfFileFormat format)
    {
        var token = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        RfUsbDevice device = new("simulated-port", "Domesday Duplicator", 0x1209, 0x2347, null);
        var output = Directory.CreateTempSubdirectory();
        try
        {
            await using var receiver = new RfReceiverMonitor(new(device, null, false, 0, false, format), null, (consume, stop) =>
            {
                var samples = new byte[8192];
                while (!stop.IsCancellationRequested)
                {
                    consume(samples, samples.Length);
                    stop.WaitHandle.WaitOne(2);
                }
            });
            while (receiver.Latest == null) await Task.Delay(5, deadline.Token);
            Assert.Null(receiver.Latest.B);
            for (int index = 0; index < 2; index++)
            {
                string prefix = Path.Combine(output.FullName, $"clip-{index}");
                if (format == RfFileFormat.Raw)
                {
                    var clip = receiver.StartClip(prefix);
                    await clip.Ready.WaitAsync(deadline.Token);
                    long before = receiver.Latest.Frames;
                    while (receiver.Latest.Frames <= before) await Task.Delay(5, deadline.Token);
                    await clip.StopAsync().WaitAsync(deadline.Token);
                    await clip.Completion.WaitAsync(deadline.Token);
                    Assert.True(new FileInfo(clip.Path).Length > 0);
                }
                else
                {
                    Assert.Contains("FFmpeg", Assert.Throws<IOException>(() => receiver.StartClip(prefix)).Message);
                    Assert.Empty(output.EnumerateFiles());
                }
                long stopped = receiver.Latest.Frames;
                while (receiver.Latest.Frames <= stopped) await Task.Delay(5, deadline.Token);
            }
        }
        finally { output.Delete(true); }
    }

    private sealed class FakeTransport : DomesdayTransport
    {
        public string? Fault;
        public bool Stuck;
        public List<Request> Requests { get; } = [];
        protected override IUsbReadRequest CreateRequest(int size, bool control)
        {
            var request = new Request(this, size, (byte)Requests.Count);
            Requests.Add(request);
            return request;
        }
        public sealed class Request(FakeTransport usb, int size, byte slot) : IUsbReadRequest
        {
            public byte[] Buffer { get; } = new byte[size];
            public bool Pending { get; private set; }
            public int Cancels;
            public long Deadline;
            public bool Disposed;
            private bool ready;
            public void Submit(byte endpoint) { Buffer[0] = slot; Pending = true; ready = false; }
            public bool Wait(int milliseconds) => ready = usb.Fault != "timeout";
            public int? Complete()
            {
                if (!ready && usb.Fault != "exhaustion") return null;
                Pending = false;
                if (usb.Fault == "unplug") throw new IOException("unplugged");
                return usb.Fault == "short" ? size - 2 : size;
            }
            public void Cancel() => Cancels++;
            public void Reap(long deadline)
            {
                Deadline = deadline;
                if (usb.Stuck && slot == 1) throw new IOException("reap timeout");
                Pending = false;
            }
            public void Dispose() => Disposed = true;
        }
        protected override void PrepareBulk(byte endpoint) { }
        public override void Dispose() { }
        public override void SetControlTimeout(uint milliseconds) => throw new NotSupportedException();
        public override string? ReadProductString(byte index) => throw new NotSupportedException();
        public override (ushort UsbVersion, ushort Vendor, ushort Product, ushort Release, byte ProductStringIndex) ReadDeviceDescriptor() => throw new NotSupportedException();
        public override IReadOnlyList<RfUsbEndpoint> ReadBulkInEndpoints() => throw new NotSupportedException();
        public override RfUsbEndpoint SelectLegacyEndpoint() => throw new NotSupportedException();
        public override uint ReadMaximumTransferSize(byte endpoint) => throw new NotSupportedException();
        public override uint ReadVendorControl(byte request, Span<byte> buffer, string operation, ushort value = 0) => throw new NotSupportedException();
        public override void Command(byte request, ushort value) => throw new NotSupportedException();
        public override void RestoreAlternate() => throw new NotSupportedException();
        public override void ClearLegacyHalt(byte endpoint) => throw new NotSupportedException();
    }
}
