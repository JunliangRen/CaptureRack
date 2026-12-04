using System.Runtime.InteropServices;
using CaptureRack.DeckLink;
using Xunit;

namespace CaptureRack.Monitoring.UT;

public sealed class DeckLinkInputRoutingTests
{
    private const uint Video = 0x7669636E, Audio = 0x6169636E, Analog = 0x61766966, Vanc = 0x76736C31;
    private const uint Consumer = 0x6161636C, Left = 0x61697331, Right = 0x61697332;

    [Theory]
    [InlineData(null)]
    [InlineData(Audio)]
    [InlineData(Vanc + 1)]
    public void RestoresRoutesAfterSuccessOrPartialConfigurationFailure(uint? failure)
    {
        var config = new Configuration { FailOnce = failure };
        var original = config.Ints.OrderBy(pair => pair.Key).ToArray();
        var gains = config.Floats.OrderBy(pair => pair.Key).ToArray();
        InputRouting();
        Assert.Equal(original, config.Ints.OrderBy(pair => pair.Key));
        Assert.Equal(gains, config.Floats.OrderBy(pair => pair.Key));
        Assert.Equal(1, config.ConsumerLevel);
        Assert.Equal(new uint[] { Video, Audio }, config.Writes.TakeLast(2));

        void InputRouting()
        {
            DeckLinkCapture.InputRoutingScope Open() => new(config,
                new CaptureRouting(16, 4) { VancInput = new(true, 18, 19, 20) },
                new() { NtscIre = AnalogNtscIreMode.Ire75, AudioLevel = AnalogAudioLevelMode.Pro, GainLeftDb = 18, GainRightDb = -15 });
            if (failure.HasValue) { Assert.Throws<COMException>(Open); return; }
            using var route = Open();
            Assert.Equal(16, config.Ints[Video]);
            Assert.Equal(4, config.Ints[Audio]);
            Assert.Equal(9, config.Ints[Analog]);
            Assert.Equal(19, config.Ints[Vanc + 1]);
            Assert.Equal(0, config.ConsumerLevel);
            Assert.Equal(12, config.Floats[Left]);
            Assert.Equal(-12, config.Floats[Right]);
        }
    }

    [Theory]
    [InlineData(true, 2u, true, true, true)]
    [InlineData(true, 2u, false, true, false)]
    [InlineData(true, 1u, true, false, false)]
    [InlineData(false, 2u, true, false, false)]
    public void IdleModeReadsOnlyTheRoutedLockedConnector(bool readable, uint route, bool locked,
        bool expectedLockRead, bool expectedModeRead)
    {
        var config = new Configuration();
        if (!readable) config.Ints.Remove(Video);
        bool readLock = false, readMode = false;
        var result = DeckLinkCapture.ReadLockedMode(config, route, () => { readLock = true; return locked; },
            () => { readMode = true; return 42u; });
        Assert.Equal(expectedLockRead, readLock);
        Assert.Equal(expectedModeRead, readMode);
        Assert.Equal<uint?>(expectedModeRead ? 42u : null, result);
        Assert.Empty(config.Writes);
    }

    private sealed class Configuration : IInputConfiguration
    {
        public readonly Dictionary<uint, long> Ints = new()
        { [Video] = 2, [Audio] = 1, [Analog] = 8, [Vanc] = 0, [Vanc + 1] = 0, [Vanc + 2] = 0 };
        public readonly Dictionary<uint, double> Floats = new() { [Left] = 2.5, [Right] = -1.5 };
        public int ConsumerLevel = 1;
        public uint? FailOnce;
        public readonly List<uint> Writes = [];
        public int GetInt(uint id, out long value) => Ints.TryGetValue(id, out value) ? 0 : -1;
        public int SetInt(uint id, long value)
        {
            Writes.Add(id);
            if (id == FailOnce) { FailOnce = null; return -1; }
            Ints[id] = value;
            if (id == Video) Ints[Audio] = 2; // The card follows video routing until the audio route is reapplied.
            return 0;
        }
        public int GetFlag(uint id, out int value) { value = ConsumerLevel; return id == Consumer ? 0 : -1; }
        public int SetFlag(uint id, int value) { Assert.Equal(Consumer, id); ConsumerLevel = value; return 0; }
        public int GetFloat(uint id, out double value) => Floats.TryGetValue(id, out value) ? 0 : -1;
        public int SetFloat(uint id, double value) { Floats[id] = value; return 0; }
    }
}
