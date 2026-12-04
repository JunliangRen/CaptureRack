using System.Diagnostics;
using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Monitoring.Video;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class CameraPlanar420Tests
{
    [Theory]
    [InlineData(V4l2Yuv420.Yu12, "I420", false, false)]
    [InlineData(V4l2Yuv420.Yv12, "YV12", true, false)]
    [InlineData(V4l2Yuv420.Ym12, "I420", false, true)]
    [InlineData(V4l2Yuv420.Ym21, "YV12", true, true)]
    public void PaddedChromaUsesTheDriverPlaneOrderAndRejectsShortPlanes(uint fourcc, string tag, bool vFirst, bool separate)
    {
        Assert.Equal(tag, CameraVideoStream.LinuxEncoding(fourcc));
        var fmt = new CameraStreamFormat(new(4, 4), fourcc, 1, new(1, 25), separate
            ? [new(8, 64), new(3, 16), new(5, 16)] : [new(8, 64)]);
        var layout = new V4l2Yuv420(fmt);
        int[] pitches = separate ? [8, 3, 5] : [8, 4, 4];
        var planes = new byte[3][];
        var expected = new List<byte>();
        for (int p = 0; p < 3; p++)
        {
            int width = p == 0 ? 4 : 2, rows = width;
            planes[p] = [.. Enumerable.Repeat((byte)0xee, pitches[p] * rows + (separate ? p : 0))];
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < width; x++)
                {
                    byte sample = (byte)((p == 0 ? 32 : (p == 1) == vFirst ? 140 : 80) + y * width + x);
                    planes[p][y * pitches[p] + x] = sample;
                    expected.Add(sample);
                }
        }
        var source = planes.SelectMany(plane => plane).ToArray();
        var lengths = separate ? planes.Select(plane => plane.Length).ToArray() : [source.Length];
        Assert.Equal(expected, layout.Pack(source, lengths).ToArray());
        if (separate)
        {
            // Keep total bytes constant, but make the middle plane one byte short.
            int missing = lengths[1] - (pitches[1] + 1);
            lengths[1] -= missing;
            lengths[2] += missing;
            Assert.True(layout.Pack(source, lengths).IsEmpty);
        }
        else Assert.True(layout.Pack(source.AsSpan(..^3), [source.Length - 3]).IsEmpty);
        Assert.Equal(vFirst ? "YV12 (full)" : "f420", new V4l2Yuv420(fmt with { Quantization = 1 }).Encoding);
    }

    [Theory]
    [InlineData("I420", 90, 240, 0, 0, 255)]
    [InlineData("YV12", 240, 90, 0, 0, 255)]
    [InlineData("f420", 90, 240, 14, 14, 238)]
    [InlineData("YV12 (full)", 240, 90, 14, 14, 238)]
    public void PreviewUsesRangeAndChromaOrder(string tag, byte first, byte second, byte b, byte g, byte r)
    {
        byte[] output = new byte[16];
        Assert.True(CameraPreviewPixels.TryConvert(2, 2, null, false, false, tag, [81, 81, 81, 81, first, second], output, 2, 2));
        Assert.Equal(Enumerable.Repeat(new byte[] { b, g, r, 255 }, 4).SelectMany(pixel => pixel), output);
    }

    [Theory]
    [InlineData("I420", "tv", false)]
    [InlineData("YV12", "tv", true)]
    [InlineData("f420", "pc", false)]
    [InlineData("YV12 (full)", "pc", true)]
    public async Task PublishedNativeAndFfv1FilesPreserveRangeAndAllThreePlanes(string tag, string range, bool vFirst)
    {
        var tools = QcReports.FindTools();
        Assert.SkipWhen(tools is not (string, string), "Requires FFmpeg and FFprobe.");
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const int width = 64, height = 32, ySize = width * height, uvSize = ySize / 4;
            byte[] expected = new byte[ySize + uvSize * 2];
            new Random(21419).NextBytes(expected);
            byte[] input = vFirst ? [.. expected[..ySize], .. expected[(ySize + uvSize)..], .. expected[ySize..(ySize + uvSize)]] : expected;
            foreach (var output in new[] { RecordingOutput.Native, RecordingOutput.Ffv1 })
            {
                var writer = CameraPacketRecording.StartPackedVideo(Path.Combine(folder.FullName, output + ".mkv"),
                    "camera", "planar fixture", tag, width, height, 400000, 0, new(output), tools);
                writer.Accept(true, new(input, false, TimeSpan.Zero, TimeSpan.FromMilliseconds(40)));
                writer.Complete();
                var path = await writer.Completion.WaitAsync(TimeSpan.FromSeconds(45), token);
                Assert.Equal(range, (await RunTool(tools.FfprobePath!, ["-v", "error", "-select_streams", "v:0", "-show_entries",
                    "stream=color_range", "-of", "default=nw=1:nk=1", path], token)).Trim());
                var raw = Path.Combine(folder.FullName, output + ".yuv");
                await RunTool(tools.FfmpegPath!, ["-v", "error", "-i", path, "-vf", $"scale=in_range={range}:out_range={range}",
                    "-pix_fmt", "yuv420p", "-threads:v", "1", "-f", "rawvideo", raw], token);
                Assert.Equal(expected, await File.ReadAllBytesAsync(raw, token));
                var qc = await QcReports.RunRecordedMediaAsync(path, token);
                Assert.True(qc.Status == QcStatus.Passed, qc.Summary + " " + string.Join(", ", qc.Warnings));
                Assert.Equal(1, qc.DecodedVideoFrames);
            }
        }
        finally { folder.Delete(true); }
    }

    private static async Task<string> RunTool(string program, string[] arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var text = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Assert.True(process.ExitCode == 0, await error);
        return await text;
    }
}
