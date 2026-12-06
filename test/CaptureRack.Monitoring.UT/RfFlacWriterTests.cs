using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CaptureRack.SignalCapture;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class RfFlacWriterTests
{
    public static bool LibraryAvailable => RfFlacWriter.Available;

    [Fact(Skip = "Requires the Xiph FLAC runtime.", SkipUnless = nameof(LibraryAvailable))]
    public void FinishesTheHeaderWithTheInputCountAndPcmDigestAcrossUnevenWrites()
    {
        var pcm = new short[35003];
        new Random(15).NextBytes(MemoryMarshal.AsBytes(pcm.AsSpan()));
        using var stream = new MemoryStream();
        using (var writer = new RfFlacWriter(stream, 40000, ["RF_SOURCE=Domesday Duplicator", "LABEL=磁带"]))
        {
            writer.Write(MemoryMarshal.AsBytes(pcm.AsSpan(0, 71)));
            writer.Write(MemoryMarshal.AsBytes(pcm.AsSpan(71)));
            writer.Finish();
        }
        var bytes = stream.ToArray();
        Assert.True(bytes.AsSpan(0, 4).SequenceEqual("fLaC"u8));
        Assert.Equal(4096, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(8, 2)));
        ulong fields = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(18, 8));
        Assert.Equal(40000UL, fields >> 44);
        Assert.Equal((ulong)pcm.Length, fields & 0xfffffffffUL);
        Assert.Equal(MD5.HashData(MemoryMarshal.AsBytes(pcm.AsSpan())), bytes[26..42]);
        Assert.Contains("LABEL=磁带", Encoding.UTF8.GetString(bytes));
    }

    [Theory(Skip = "Requires the Xiph FLAC runtime.", SkipUnless = nameof(LibraryAvailable))]
    [InlineData("header")]
    [InlineData("samples")]
    [InlineData("seek")]
    public void FileErrorsSurviveTheNativeCallback(string stage)
    {
        using var stream = new FaultingStream();
        stream.FailWrites = stage == "header";
        var error = Assert.Throws<IOException>(() =>
        {
            using var writer = new RfFlacWriter(stream, 40000, []);
            stream.FailWrites = stage == "samples";
            writer.Write(new byte[65536]);
            stream.FailSeek = stage == "seek";
            writer.Finish();
        });
        Assert.Same(stream.Failure, error.InnerException);
    }

    private sealed class FaultingStream : MemoryStream
    {
        internal readonly IOException Failure = new("Injected storage failure.");
        internal bool FailWrites, FailSeek;
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (FailWrites) throw Failure;
            base.Write(buffer);
        }
        public override long Position
        {
            get => base.Position;
            set
            {
                if (FailSeek) throw Failure;
                base.Position = value;
            }
        }
    }
}
