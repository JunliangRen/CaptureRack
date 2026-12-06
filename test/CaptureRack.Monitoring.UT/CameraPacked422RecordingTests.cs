using System.Buffers.Binary;
using System.Diagnostics;
using CaptureRack.Camera;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPacked422RecordingTests
{
    [Theory]
    [InlineData(46u, 128)]
    [InlineData(48u, 128)]
    [InlineData(50u, 256)]
    public void V210NegotiationRequiresWholeMediaRows(uint width, int stride)
    {
        var format = new CameraVideoFormat(new(width, 2), CameraVideoStream.AppleEncoding(0x76323130)!,
            new FrameInterval(1, 25), stride, CameraScan.Unknown);
        Assert.True(format.CanRecord);
        Assert.False((format with { Stride = stride - 1 }).CanRecord);
        Assert.True(format.IsComplete(stride * 2));
        Assert.False(format.IsComplete(stride * 2 - 1));
    }

    [Theory]
    [InlineData("YVYU")]
    [InlineData("v210")]
    public async Task OriginalAndFfv1DecodeToAllOriginalComponentValues(string tag)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (not null, not null), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        using var folder = new TempFiles();
        const int width = 50, height = 16;
        bool tenBit = tag == "v210";
        string planar = tenBit ? "yuv422p10le" : "yuv422p";
        var reference = new byte[width * height * 2 * (tenBit ? 2 : 1)];
        var random = new Random(422);
        if (tenBit)
        {
            // FFmpeg's v210 encoder reserves component codes 0..3 and 1020..1023.
            for (int i = 0; i < reference.Length; i += 2)
                BinaryPrimitives.WriteUInt16LittleEndian(reference.AsSpan(i), (ushort)random.Next(4, 1020));
        }
        else random.NextBytes(reference);
        var original = folder.File("reference.raw");
        await File.WriteAllBytesAsync(original, reference, token);
        var packed = folder.File("camera.raw");
        string[] pack = tenBit ? ["-c:v", "v210"] : ["-pix_fmt", "yvyu422"];
        await Ffmpeg(tools.FfmpegPath!, ["-f", "rawvideo", "-pixel_format", planar, "-video_size", "50x16",
            "-i", original, .. pack, "-threads:v", "1", "-f", "rawvideo", packed], token);
        var camera = await File.ReadAllBytesAsync(packed, token);
        int stride = tenBit ? 256 : 100;
        Assert.Equal(stride * height, camera.Length);
        // Compare the live conversion to a YUY2 frame assembled independently from the planar source.
        byte Component(int index) => tenBit
            ? (byte)(BinaryPrimitives.ReadUInt16LittleEndian(reference.AsSpan(index * 2)) >> 2)
            : reference[index];
        int lumaCount = width * height;
        var yuy2 = new byte[lumaCount * 2];
        for (int pixel = 0; pixel < lumaCount; pixel += 2)
        {
            yuy2[pixel * 2] = Component(pixel);
            yuy2[pixel * 2 + 1] = Component(lumaCount + pixel / 2);
            yuy2[pixel * 2 + 2] = Component(pixel + 1);
            yuy2[pixel * 2 + 3] = Component(lumaCount + lumaCount / 2 + pixel / 2);
        }
        var expectedPreview = new byte[lumaCount * 4];
        var preview = new byte[lumaCount * 4];
        Assert.True(CameraPreviewPixels.TryConvert(width, height, null, false, false, "YUY2", yuy2, expectedPreview, width, height));
        Assert.True(CameraPreviewPixels.TryConvert(width, height, null, false, false, tag, camera, preview, width, height, stride));
        Assert.Equal(expectedPreview, preview);
        foreach (var output in new[] { RecordingOutput.Native, RecordingOutput.Ffv1 })
        {
            var writer = CameraPacketRecording.StartPackedVideo(folder.File(output + ".mkv"),
                "camera", "fixture", tag, width, height, 400000, 0, new(output), tools);
            writer.Accept(true, new(camera, false, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)));
            writer.Complete();
            var path = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(45), token);
            var qc = await QcReports.RunRecordedMediaAsync(path, token);
            Assert.True(qc.Status == QcStatus.Passed, qc.Summary + " " + string.Join(", ", qc.Warnings));
            if (output == RecordingOutput.Native)
            {
                var payload = folder.File("payload.bin");
                await Ffmpeg(tools.FfmpegPath!, ["-i", path, "-map", "0:v:0", "-c", "copy", "-f", "data", payload], token);
                Assert.Equal(camera, await File.ReadAllBytesAsync(payload, token));
            }
            var decoded = folder.File(output + ".raw");
            await Ffmpeg(tools.FfmpegPath!, ["-i", path, "-pix_fmt", planar, "-threads:v", "1", "-f", "rawvideo", decoded], token);
            Assert.Equal(reference, await File.ReadAllBytesAsync(decoded, token));
        }
    }

    private static async Task Ffmpeg(string path, string[] args, CancellationToken token)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardError = true };
        start.ArgumentList.Add("-v");
        start.ArgumentList.Add("error");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Assert.True(process.ExitCode == 0, await errors);
    }

    private sealed class TempFiles : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
        public string File(string name) => Path.Combine(directory.FullName, name);
        public void Dispose() => directory.Delete(true);
    }
}
