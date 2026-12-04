using CaptureRack.Core;
using CaptureRack.QualityControl;
using CaptureRack.Recording;
using CaptureRack.Recording.TransportStream;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RawStreamPublicationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(188)]
    [InlineData(192)]
    public void PublicationPreservesBorrowedBytesAndRetainsThePartialOnFailure(int stride)
    {
        var folder = Directory.CreateTempSubdirectory("raw-recording-");
        try
        {
            var path = Path.Combine(folder.FullName, stride == 0 ? "录制.dv" : "录制.ts");
            var data = MakeStream(stride);
            RawSampleRecording Open() => stride == 0 ? new DvRecording(path) :
                new TsRecording(path, stride == 188 ? TsLayout.Ts188 : TsLayout.Ts192);
            using (var writer = Open())
            {
                var borrowed = data.ToArray();
                Assert.True(writer.TryReceive(new CaptureSample(borrowed.AsSpan(0, 3), true)));
                Assert.True(writer.TryReceive(new CaptureSample(borrowed.AsSpan(3), false)));
                Array.Clear(borrowed);
                writer.Complete();
                writer.Complete();
                Assert.True(writer.Finalized, writer.Failure?.Message);
                Assert.Equal(1, writer.DiscontinuitySamples);
                Assert.Equal(data, File.ReadAllBytes(path));
                Assert.False(File.Exists(writer.PartialPath));
            }
            using (var blocked = Open())
            {
                var other = data.ToArray();
                other[^1] ^= 1;
                Assert.True(blocked.TryReceive(new CaptureSample(other, false)));
                blocked.Complete();
                Assert.Equal(5, blocked.Failure?.Code);
                Assert.Equal(data, File.ReadAllBytes(path));
                Assert.Equal(other, File.ReadAllBytes(blocked.PartialPath));
            }
            File.Delete(path);
            File.Delete(path + ".partial");
            using var truncated = Open();
            Assert.True(truncated.TryReceive(new CaptureSample(data.AsSpan(0, data.Length - 1), false)));
            truncated.Complete();
            Assert.Equal(4, truncated.Failure?.Code);
            Assert.False(File.Exists(path));
            Assert.Equal(data[..^1], File.ReadAllBytes(truncated.PartialPath));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] MakeStream(int stride)
    {
        if (stride == 0)
        {
            var frame = new byte[120000];
            for (int sequence = 0; sequence < 10; sequence++)
            {
                int start = sequence * 12000;
                frame[start] = 0x1f;
                frame[start + 1] = (byte)(sequence * 16 + 7);
                frame[start + 3] = 0x3f;
            }
            return frame;
        }

        var packets = new byte[8 * stride];
        for (int i = 0; i < 8; i++)
        {
            int start = i * stride;
            if (stride == 192) packets[start] = (byte)(i + 1);
            int header = start + stride - 188;
            packets[header] = 0x47;
            packets[header + 1] = 1;
            packets[header + 3] = (byte)(0x10 + i);
        }
        return packets;
    }
}
