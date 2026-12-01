using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class LibUsbCancellationTests
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Count();

    [Fact]
    public void InjectedDropReapsEveryEndpointCallbackBeforeAnyBufferIsReleased()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("CAPTURERACK_DDD_CANCEL_TEST"));
        var library = NativeLibrary.Load(Environment.GetEnvironmentVariable("CAPTURERACK_DOMESDAY_LIBUSB")!);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            int Stat(string name) => Marshal.GetDelegateForFunctionPointer<Count>(NativeLibrary.GetExport(library, name))();
            var device = Assert.Single(DomesdayDevices.List());
            var capture = new RfRecording(device, null, false, 0, false, RfFileFormat.Raw, TestRamp: true);
            string prefix = Path.Combine(folder.FullName, "drop");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            stop.CancelAfter(TimeSpan.FromSeconds(15));
            var error = Assert.Throws<InvalidDataException>(() => capture.Capture(prefix, null, () => null, _ => { }, stop.Token));
            const int position = 131072 + 12345;
            Assert.Contains($"FPGA ramp at sample {position}:", error.Message);
            using var report = JsonDocument.Parse(File.ReadAllBytes(prefix + capture.Suffix + ".fifo.json"));
            var fault = report.RootElement.GetProperty("Fault");
            Assert.Equal(position, fault.GetProperty("Sequence").GetProperty("SampleIndex").GetInt32());
            Assert.Equal(131072 * 2, new FileInfo(prefix + capture.Suffix + ".partial").Length);
            Assert.False(File.Exists(prefix + capture.Suffix));
            Assert.True(Stat("ddd_cancelled") > 1);
            Assert.Equal(Stat("ddd_cancelled"), Stat("ddd_callbacks"));
            Assert.Equal(0, Stat("ddd_premature_free"));
            Assert.Equal("3.2.0", DomesdayDevices.Probe(device).FirmwareRelease);
        }
        finally
        {
            NativeLibrary.Free(library);
            folder.Delete(true);
        }
    }
}
