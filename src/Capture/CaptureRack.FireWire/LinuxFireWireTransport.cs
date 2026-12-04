using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.DirectShow.Windows.FireWire.MsTape;

namespace CaptureRack.FireWire;

public sealed partial class LinuxFireWireSession
{
    private void PollTransport(int port, ushort node, ulong guid, CancellationToken stop)
    {
        if (stop.IsCancellationRequested)
            return;
        nint handle = Native.raw1394_new_handle_on_port(port);
        if (handle == 0)
        {
            StatusUnavailable("FCP port unavailable");
            return;
        }
        try
        {
            var generation = Native.raw1394_get_generation(handle);
            if (Native.rom1394_get_guid(handle, node) != guid || generation != Native.raw1394_get_generation(handle))
                throw new IOException("Selected FireWire tape device changed.");
            var transport = new FcpReader(handle, node, generation, stop);
            transport.Poll(info =>
            {
                SetTransportSupported(true);
                SetTransportInfo(info);
            });
        }
        catch (IOException ex) { StatusUnavailable(ex.Message); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            SetTransportSupported(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { Native.raw1394_destroy_handle(handle); }

        void StatusUnavailable(string diagnostic) =>
            SetTransportInfo(new(DateTimeOffset.Now, null, null, [new("FwInfoTransportCode", null, FireWireReadState.Unavailable, diagnostic)]));
    }

    // The FCP event loop has its own port handle. A slow status transaction must
    // neither dispatch the recording's ISO callbacks nor delay their next read.
    private sealed unsafe class FcpReader(nint handle, ushort node, uint generation, CancellationToken stop)
    {
        private byte subunit;
        private byte opcode;
        private byte[]? response;

        public void Poll(Action<FireWireTransportInfo> publish)
        {
            Native.FcpHandler callback = OnResponse;
            var previous = Native.raw1394_set_fcp_handler(handle, Marshal.GetFunctionPointerForDelegate(callback));
            try
            {
                if (Native.raw1394_start_fcp_listen(handle) < 0)
                    throw new IOException($"FCP listen errno {Marshal.GetLastPInvokeError()}");
                try
                {
                    var status = new AvcTapeStatus(Query);
                    while (!stop.IsCancellationRequested)
                    {
                        var info = status.Read(DateTimeOffset.Now);
                        CheckSession();
                        publish(info);
                        stop.WaitHandle.WaitOne(1000);
                    }
                }
                finally { _ = Native.raw1394_stop_fcp_listen(handle); }
            }
            finally
            {
                _ = Native.raw1394_set_fcp_handler(handle, previous);
                GC.KeepAlive(callback);
            }
        }

        private AvcStatusReply Query(ReadOnlySpan<byte> request)
        {
            CheckSession();
            subunit = request[1];
            opcode = request[2];
            response = null;
            // AV/C status requests are sent as big-endian octets, padded to quadlets.
            Span<uint> words = stackalloc uint[(request.Length + 3) / 4];
            var data = MemoryMarshal.AsBytes(words);
            data.Fill(0xff);
            request.CopyTo(data);
            const ulong fcpCommand = 0xfffff0000b00;
            fixed (uint* packet = words)
                if (Native.raw1394_write(handle, node, fcpCommand, (nuint)data.Length, packet) < 0)
                    return new([], $"errno {Marshal.GetLastPInvokeError()}");

            var fd = new PollFd { Fd = Native.raw1394_get_fd(handle), Events = 1 };
            var start = Stopwatch.GetTimestamp();
            while (response is null && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 200)
            {
                CheckSession();
                int ready = Native.poll(ref fd, 1, 20);
                if (ready < 0 && Marshal.GetLastPInvokeError() == 4) continue;
                if (ready < 0 || (fd.Returned & (8 | 16 | 32)) != 0 ||
                    (ready > 0 && Native.raw1394_loop_iterate(handle) < 0))
                    throw new IOException("FireWire status connection closed.");
            }
            CheckSession();
            return new(response ?? [], response is null ? "FCP timeout" : "FCP");
        }

        private void CheckSession()
        {
            stop.ThrowIfCancellationRequested();
            if (Native.raw1394_get_generation(handle) != generation)
                throw new IOException("FireWire bus changed during tape status read.");
        }

        private int OnResponse(nint _, ushort from, int isResponse, nuint length, byte* bytes)
        {
            if (response is not null || from != node || isResponse == 0 || length is < 3 or > 512 || bytes == null)
                return 0;
            var data = new ReadOnlySpan<byte>(bytes, (int)length);
            if (data[1] == subunit && data[0] is >= 8 and <= 0x0e &&
                (data[2] == opcode || (opcode == 0xd0 && data[2] is 0xc1 or 0xc2 or 0xc3 or 0xc4)))
                response = data.ToArray();
            return 0;
        }
    }
}
