using System.Security.Cryptography;
using CaptureRack.DeckLink;
using CaptureRack.Recording.QuickTime;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class QuickTimeMovieTests
{
    // Whole files produced by the pre-extraction Windows writer. MOV creation times are zero.
    [Theory]
    [InlineData(486, 0x6C6F7772u, CapturePixelFormat.V210, 16, 2u, "81947e9c5cff2a7ba17ef53991b17d08c86e568788ad9de3c15ee3a4427e4ef3")]
    [InlineData(576, 0x75707072u, CapturePixelFormat.Uyvy, 32, 2u, "f52ebd607cc3dbd61385925a339defd41dad42c30c9554933f6f4ec1405419d5")]
    [InlineData(1080, 0u, CapturePixelFormat.V210, 16, 8u, "faf572eb4b49acf5614fab629707e933056b92a7c6d6142ffee893b3adfa0265")]
    [InlineData(486, 0x6C6F7772u, CapturePixelFormat.V210, 32, 16u, "0d7f6937f65767138f72c892553da1fe60328c5366a8313ef8e9e18064341a8b")]
    public void FileMatchesOriginalWindowsWriter(int height, uint fieldOrder, CapturePixelFormat pixelFormat,
        int bits, uint channels, string hash)
    {
        int width = height <= 576 ? 720 : 1920;
        int stride = pixelFormat == CapturePixelFormat.V210 ? (width + 47) / 48 * 128 : width * 2;
        byte[] video = new byte[stride * height];
        var mode = new QuickTimeVideoFormat(width, height, 1001, 30000, fieldOrder, (uint)pixelFormat, video.Length);
        using var stream = new MemoryStream();
        var movie = new QuickTimeMovie(stream, mode, bits, channels);
        for (int i = 0; i < 4; i++)
        {
            Array.Fill(video, (byte)(i + 1));
            movie.WriteVideo(video, i == 3 ? 8008 : i * 1001, 1001, VideoSignal.Present);
            int count = 4 + i % 2;
            byte[] pcm = new byte[count * channels * bits / 8];
            Array.Fill(pcm, (byte)(0x90 + i));
            movie.WriteAudio(pcm, i == 2 ? 0 : 1500 + i * 4, count, VideoSignal.Present);
        }
        movie.Finish();

        Assert.Equal(4, movie.VideoFrames);
        Assert.Equal(18, movie.AudioSamples);
        Assert.Equal(5, movie.Timing.SuspectedMissingVideoFrames);
        Assert.Equal(1, movie.Timing.AudioTimestampResets);
        stream.Position = 0;
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(stream)));
    }

    [Fact]
    public void FinalizedMovieRejectsFurtherWritesWithoutChangingFile()
    {
        using var stream = new MemoryStream();
        var movie = new QuickTimeMovie(stream, new(6, 1, 1001, 30000, 0, (uint)CapturePixelFormat.V210, 16), 16);
        Assert.Throws<InvalidOperationException>(() => movie.Finish());
        movie.WriteVideo(new byte[16], 0, 1001);
        movie.Finish();
        var original = stream.ToArray();
        Assert.Throws<InvalidOperationException>(() => movie.WriteVideo(new byte[16], 1001, 1001));
        Assert.Throws<InvalidOperationException>(() => movie.WriteAudio(new byte[4], 0, 1));
        Assert.Throws<InvalidOperationException>(() => movie.Finish());
        Assert.Equal(original, stream.ToArray());
    }

    [Fact]
    public void PcmConversionKeepsSignedHighWordsInLittleEndianChannelOrder()
    {
        byte[] target = new byte[14];
        QuickTimeMovie.CopyPcm16([int.MinValue, -1, 0x0000ffff, 0x00010000, 0x7fff0000, 0x1234abcd, int.MaxValue], target);
        Assert.Equal(new byte[] { 0, 128, 255, 255, 0, 0, 1, 0, 255, 127, 0x34, 0x12, 255, 127 }, target);
        Assert.Throws<ArgumentException>(() => QuickTimeMovie.CopyPcm16([1], new byte[1]));
        Assert.Throws<ArgumentException>(() => QuickTimeMovie.CopyPcm16([1], new byte[3]));
    }
}
