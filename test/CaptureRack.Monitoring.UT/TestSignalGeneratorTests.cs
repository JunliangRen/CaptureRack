using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CaptureRack.DeckLink;
using CaptureRack.Monitoring.TestSignals;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class TestSignalGeneratorTests
{
    [Theory]
    [InlineData(TestSignalScenario.Normal, 2)]
    [InlineData(TestSignalScenario.TimingFaults, 2)]
    [InlineData(TestSignalScenario.MultiChannel, 8)]
    [InlineData((TestSignalScenario)999, 2)]
    public void InspectorChannelCountMatchesTheInterleavedPacket(TestSignalScenario scenario, int expected)
    {
        Assert.Equal(expected, TestSignalGenerator.ChannelCount(scenario));
        var source = new TestSignalGenerator(scenario);
        source.Render(1);
        Assert.Equal(expected, source.Channels);
        Assert.Equal(expected * source.AudioSampleFrames, source.AudioSamples.Length);
    }

    // SHA-256 of the original Windows generator's complete v210 frame and interleaved PCM packet.
    [Theory]
    [InlineData(TestSignalScenario.Normal, 0, 0, 1601, 0L,
        "97ecc9b6664e1c2eb5dd7e1c64a315e4b91c29f8c86bb1001fcc316df4757dbd",
        "e2a88bffdf5d067c9ab9451e7db867832b78259e632b533a2b240911d0cf9bff")]
    [InlineData(TestSignalScenario.Normal, 1, 1601, 1602, 333666L,
        "a6bed4e77bd6360b280ee481cfe8200a30a7ebdfd46228688c7295a9584dd32e",
        "d118d0045d9cfa65beb2c7147e864c85846d7c3cce276852256a89fcc934a4cd")]
    [InlineData(TestSignalScenario.Normal, 1000000, 1601600000, 1601, 333666666666L,
        "97ecc9b6664e1c2eb5dd7e1c64a315e4b91c29f8c86bb1001fcc316df4757dbd",
        "fd21db9fab6aa7c8e7c8bc4f81cb282b8b9c8e4f83af37cb7cb3972b1b27f015")]
    [InlineData(TestSignalScenario.TimingFaults, 29, 46446, 1602, 9676333L,
        "90ac4002d9b4326ed21b68be62631ea7575394073bc045aee53569f449f4ed53",
        "f9ac26ed7944d917a813b8fb32e483eb99058d0f5b23f3aa2ffa35465d84a7bf")]
    [InlineData(TestSignalScenario.TimingFaults, 30, 48048, 1601, 10010000L,
        null,
        "9c97c498d6e8f1a90a367c3d58d2ccb8dd7a79c7af1ce40d969375d00d49d91f")]
    [InlineData(TestSignalScenario.TimingFaults, 45, 72072, 1601, 15015000L,
        "f17d1f49d2c70e14fd2c310da7d1413945ca0f56f5891a60b36b1e5a6e0bcafe",
        "fe3c8a80be638624e6c419acc85f278ab06c5d1704bed27b62a899d9d8a55cd9")]
    [InlineData(TestSignalScenario.TimingFaults, 56, 89689, 1602, 18685333L,
        "f17d1f49d2c70e14fd2c310da7d1413945ca0f56f5891a60b36b1e5a6e0bcafe",
        "4a0ff4969d4bc109a5b536e3697e59fa347f6a389fbfbe30c73871d6ccf0a39b")]
    [InlineData(TestSignalScenario.TimingFaults, 57, 91291, 1601, 19019000L,
        "e1d98646c54afffaf3567a53d5580a825aa0fdbca8c820e7965531d50ba50ee1",
        "c2f9d0782f716d0d807909ccc817df6111470b4f4673722ca43ee0620a289932")]
    [InlineData(TestSignalScenario.TimingFaults, 70, 107312, 1601, 23356666L,
        "5356050d3338237d6355dbd0901fc309afe33fffc298e3970868a339f5430eb2",
        "e1eec899294ed136bda577ce5031e4f4060e04b1b44b11a2b07a7bb39bf26bf3")]
    [InlineData(TestSignalScenario.TimingFaults, 120, 187392, 1601, 40040000L,
        "ba9fbb9ae041e98033c30f6dd04d4815f90b10c47b50f8ddca64436979e20568",
        "b54dbf7d01acf29e7969175eac115a3ec2c17d89c75aa76330874366c5d8da86")]
    [InlineData(TestSignalScenario.MultiChannel, 0, 0, 1601, 0L,
        "97ecc9b6664e1c2eb5dd7e1c64a315e4b91c29f8c86bb1001fcc316df4757dbd",
        "bc54d8d45a266901317f31143f7cc83a4d0252cbd7bee319e405befc464d0c99")]
    [InlineData(TestSignalScenario.MultiChannel, 119, 190590, 1602, 39706333L,
        "f16a99bb9022dc03b7e5e115e52cc12ad8b7f1ede8b6628f4c9eca91c2c4f404",
        "a00b87f3379d2a194068e04797996ab42e6e638e5e2f60e6c08edf9daa73924f")]
    [InlineData(TestSignalScenario.MultiChannel, 150, 240240, 1601, 50050000L,
        "db13a5af85072b7af76fd9ebb24d230cb3f1886c6ec839ea8e00d809436378c9",
        "9fc5aee8fa37f7c96f58f8bfcead4203edb44d6297d2fdd27f7bd3a1de4a5386")]
    public void PacketMatchesOriginalWindowsCapture(TestSignalScenario scenario, long index, long audioTime,
        int sampleFrames, long ticks, string? videoHash, string audioHash)
    {
        var generator = new TestSignalGenerator(scenario);
        generator.Render(index);
        Assert.Equal(index, generator.FrameIndex);
        Assert.Equal(ticks, generator.Elapsed.Ticks);
        Assert.Equal(audioTime, generator.AudioTimestamp);
        Assert.Equal(sampleFrames, generator.AudioSampleFrames);
        Assert.Equal(videoHash is not null, generator.HasVideo);
        Assert.Equal(videoHash is null ? 0 : 1920 * 486, generator.VideoBytes.Length);
        if (videoHash is not null)
            Assert.Equal(videoHash, Convert.ToHexStringLower(SHA256.HashData(generator.VideoBytes)));
        Assert.Equal(sampleFrames * generator.Channels, generator.AudioSamples.Length);
        Assert.Equal(audioHash, Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(generator.AudioSamples))));
    }

    [Fact]
    public void FaultScheduleRepeatsWithoutLosingPcmDuringAnOmittedVideoFrame()
    {
        var generator = new TestSignalGenerator(TestSignalScenario.TimingFaults);
        long samples = 0;
        for (int index = 0; index < 240; index++)
        {
            generator.Render(index);
            var phase = index % 120;
            Assert.Equal(phase != 30, generator.HasVideo);
            Assert.Equal(phase is >= 45 and < 57, generator.NoInput);
            Assert.Equal(generator.NoInput, !generator.AudioSamples.ContainsAnyExcept(0));
            var priorResets = (index >= 70 ? 1 : 0) + (index >= 190 ? 1 : 0);
            Assert.Equal(samples - priorResets * 4800, generator.AudioTimestamp);
            samples += generator.AudioSampleFrames;
        }
        Assert.Equal(384384, samples);
    }

    [Theory]
    [InlineData(89, false, false)]
    [InlineData(90, true, false)]
    [InlineData(149, true, false)]
    [InlineData(150, true, true)]
    [InlineData(269, true, true)]
    [InlineData(270, false, true)]
    [InlineData(300, false, false)]
    public void MultichannelRoutingPreservesAllFourPairs(long index, bool second, bool third)
    {
        var generator = new TestSignalGenerator(TestSignalScenario.MultiChannel);
        generator.Render(index);
        Assert.Equal(8, generator.Channels);
        bool[] active = new bool[8];
        for (int i = 0; i < generator.AudioSamples.Length; i++)
            active[i % 8] |= generator.AudioSamples[i] != 0;
        Assert.Equal([true, true, second, second, third, third, false, false], active);
    }

    [Fact]
    public void RejectsInvalidFrameIndexWithoutPublishingPartialPacket()
    {
        var generator = new TestSignalGenerator(TestSignalScenario.Normal);
        Assert.False(generator.HasVideo);
        Assert.True(generator.AudioSamples.IsEmpty);
        generator.Render(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => generator.Render(-1));
        Assert.Throws<OverflowException>(() => generator.Render(long.MaxValue));
        Assert.Equal(1, generator.FrameIndex);
        Assert.Equal(333666, generator.Elapsed.Ticks);
        Assert.Equal(1601, generator.AudioTimestamp);
    }
}
