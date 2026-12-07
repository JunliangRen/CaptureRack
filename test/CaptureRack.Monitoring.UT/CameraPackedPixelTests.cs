using System.Diagnostics;
using System.Text;
using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Camera.MacOS;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPackedPixelTests
{
    [Theory]
    [InlineData("RGB3", "rgb24", 24u, "rgb")]
    [InlineData("BGR3", "bgr24", 0x32344247u, "bgr")]
    [InlineData("AR24", "bgra", 0x42475241u, "bgra")]
    [InlineData("RA24", "abgr", 0x41424752u, "abgr")]
    [InlineData("AB24", "rgba", 0x52474241u, "rgba")]
    [InlineData("BA24", "argb", 32u, "argb")]
    [InlineData("XR24", "bgr0", 0u, "bgrx")]
    [InlineData("RX24", "0bgr", 0u, "xbgr")]
    [InlineData("XB24", "rgb0", 0u, "rgbx")]
    [InlineData("BX24", "0rgb", 0u, "xrgb")]
    public void NegotiatedMemoryOrderAgreesAcrossCaptureAndPreview(string fourcc, string tag, uint apple, string order)
    {
        uint linux = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(fourcc));
        Assert.Equal(tag, CameraVideoStream.LinuxEncoding(linux));
        var size = new CameraSize(1, 2);
        var source = order.Select(channel => Component(channel, 0)).Concat(order.Select(channel => Component(channel, 1))).ToArray();
        var rows = new V4l2PackedRows(size, 8, tag);
        byte[] padded = [.. source[..order.Length], .. new byte[8 - order.Length], .. source[order.Length..]];
        Assert.Equal(source, rows.Pack(padded).ToArray());
        Assert.True(rows.Pack(padded.AsSpan(0, padded.Length - 1)).IsEmpty);
        var rate = new FrameInterval(1, 25);
        var format = new CameraVideoFormat(size, tag, rate, rows.RowBytes, CameraScan.Progressive);
        Assert.True(format.CanRecord && format.IsComplete(source.Length));
        Assert.False(format.IsComplete(source.Length - 1));
        Assert.False((format with { Stride = 8 }).CanRecord);
        if (apple != 0)
        {
            Assert.Equal(tag, CameraVideoStream.AppleEncoding(apple));
            var receiver = new AvCameraStream.Receiver(new(0, 0, apple, tag, size, rate), actual => Assert.Equal(format, actual),
                (sample, _, _, _) => Assert.Equal(source, sample.Bytes.ToArray()), () => throw new InvalidOperationException());
            receiver.Deliver(source, CameraScan.Progressive, 0, 400000);
        }
        byte[] bgra = new byte[8];
        Assert.True(CameraPreviewPixels.TryConvert(1, 2, null, false, false, tag, padded, bgra, 1, 2, 8));
        Assert.Equal(new byte[] { 0x12, 0x45, 0xb7, 255, 0xe3, 0x75, 0x28, 255 }, bgra);
    }

    [Theory]
    [InlineData(0x59455247u, "gray", 1, 0)]
    [InlineData(0x20363159u, "gray16le", 2, 1)]
    [InlineData(0xa0363159u, "gray16be", 2, 0)]
    public void MonoSamplesKeepBothRowsAndUseTheNegotiatedByteOrder(uint code, string tag, int bytesPerPixel, int highByte)
    {
        Assert.Equal(tag, CameraVideoStream.LinuxEncoding(code));
        var size = new CameraSize(3, 2);
        var rows = new V4l2PackedRows(size, 8, tag);
        byte[] tight = new byte[6 * bytesPerPixel];
        for (int i = 0; i < 6; i++)
        {
            if (bytesPerPixel == 2) tight[i * 2 + 1 - highByte] = (byte)(0xff - i);
            tight[i * bytesPerPixel + highByte] = (byte)(i / 2 * 100);
        }
        byte[] padded = [.. tight[..rows.RowBytes], .. Enumerable.Repeat((byte)0xee, 8 - rows.RowBytes), .. tight[rows.RowBytes..]];
        var format = new CameraVideoFormat(size, tag, new(1, 30), rows.RowBytes, CameraScan.Progressive);
        Assert.True(format.CanRecord && format.IsComplete(tight.Length));
        Assert.False(format.IsComplete(tight.Length - 1));
        Assert.Equal(tight, rows.Pack(padded).ToArray());
        Assert.True(rows.Pack(padded.AsSpan(..^1)).IsEmpty);
        byte[] output = new byte[24];
        Assert.True(CameraPreviewPixels.TryConvert(3, 2, null, false, false, tag, padded, output, 3, 2, 8));
        for (int i = 0; i < 6; i++)
        {
            byte gray = (byte)(i / 2 * 100);
            Assert.Equal(new byte[] { gray, gray, gray, 255 }, output[(4 * i)..(4 * i + 4)]);
        }
    }

    private static byte Component(char channel, int row) => channel switch
    {
        'r' => row == 0 ? (byte)0xb7 : (byte)0x28,
        'g' => row == 0 ? (byte)0x45 : (byte)0x75,
        'b' => row == 0 ? (byte)0x12 : (byte)0xe3,
        _ => (byte)(0xcc + row)
    };

    [Theory]
    [InlineData("gray", 1)]
    [InlineData("gray16le", 2)]
    [InlineData("gray16be", 2)]
    [InlineData("rgb24", 3)]
    [InlineData("bgr24", 3)]
    [InlineData("argb", 4)]
    [InlineData("rgba", 4)]
    [InlineData("bgra", 4)]
    [InlineData("abgr", 4)]
    [InlineData("rgb0", 4)]
    [InlineData("bgr0", 4)]
    [InlineData("0rgb", 4)]
    [InlineData("0bgr", 4)]
    public async Task NativeAndFfv1KeepTheCapturedPixels(string tag, int bytesPerPixel)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const int width = 65, height = 32;
            var bytes = new byte[width * height * bytesPerPixel];
            new Random(61883).NextBytes(bytes);
            foreach (var output in new[] { RecordingOutput.Native, RecordingOutput.Ffv1 })
            {
                var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, output + ".mkv"),
                    "camera", "packed pixel fixture", tag, width, height, 400000, 0, new(output), tools);
                writer.Accept(true, new(bytes, false, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)));
                writer.Complete();
                var path = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(45), token);
                if (output == RecordingOutput.Native)
                {
                    var qc = await QcReports.RunRecordedMediaAsync(path, token);
                    Assert.True(qc.Status == QcStatus.Passed, qc.Summary + " " + string.Join(", ", qc.Warnings));
                }
                var raw = Path.Combine(folder.FullName, output + ".raw");
                var start = new ProcessStartInfo(tools.FfmpegPath!) { UseShellExecute = false, RedirectStandardError = true };
                foreach (var arg in new[] { "-v", "error", "-i", path, "-pix_fmt", tag, "-threads:v", "1", "-f", "rawvideo", raw })
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                var errors = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);
                Assert.True(process.ExitCode == 0, await errors);
                var decoded = await File.ReadAllBytesAsync(raw, token);
                Assert.Equal(bytes.Length, decoded.Length);
                // In XRGB layouts the padding component is undefined after pixel conversion.
                int unused = tag.IndexOf('0');
                if (unused >= 0 && output == RecordingOutput.Ffv1)
                    for (int i = unused; i < decoded.Length; i += bytesPerPixel) decoded[i] = bytes[i];
                Assert.Equal(bytes, decoded);
            }
        }
        finally { folder.Delete(true); }
    }
}
