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

    [Theory]
    [InlineData(1, 1, 8, false)]
    [InlineData(2, 2, 8, false)]
    [InlineData(8, 4, 10, true)]
    [InlineData(16, 8, 9, true)]
    [InlineData(32, 16, 9, true)]
    [InlineData(0, 32, 8, false)]
    public void OnlyTheChosenConnectorsReceiveAnalogOptions(uint video, uint audio, long expectedFlags, bool analogAudio)
    {
        var config = new Configuration();
        using (new DeckLinkCapture.InputRoutingScope(config, new(video, audio), new()
        {
            NtscIre = AnalogNtscIreMode.Ire75,
            ComponentLevel = AnalogComponentLevelMode.Betacam,
            AudioLevel = AnalogAudioLevelMode.Pro,
            GainLeftDb = 3.5,
            GainRightDb = -4.5
        }))
        {
            Assert.Equal(expectedFlags, config.Ints[Analog]);
            Assert.Equal(analogAudio ? 0 : 1, config.ConsumerLevel);
            Assert.Equal(analogAudio ? 3.5 : 2.5, config.Floats[Left]);
            Assert.Equal(analogAudio ? -4.5 : -1.5, config.Floats[Right]);
        }
        Assert.Equal(8, config.Ints[Analog]);
        Assert.Equal(1, config.ConsumerLevel);
        Assert.Equal(2.5, config.Floats[Left]);
        Assert.Equal(-1.5, config.Floats[Right]);
    }

    [Theory]
    [InlineData(16, 10)]
    [InlineData(32, 10)]
    [InlineData(8, 9)]
    public void StandardReferenceClearsOnlyItsBitAndConsumerSkipsGain(uint video, int flags)
    {
        var config = new Configuration { ConsumerLevel = 0 };
        config.Ints[Analog] = 11;
        using (new DeckLinkCapture.InputRoutingScope(config, new(video, 4), new()
        {
            NtscIre = AnalogNtscIreMode.Ire0,
            ComponentLevel = AnalogComponentLevelMode.Smpte,
            AudioLevel = AnalogAudioLevelMode.Consumer,
            GainLeftDb = 10,
            GainRightDb = 10
        }))
        {
            Assert.Equal(flags, config.Ints[Analog]);
            Assert.Equal(1, config.ConsumerLevel);
            Assert.DoesNotContain(Left, config.Writes);
            Assert.DoesNotContain(Right, config.Writes);
        }
        Assert.Equal(11, config.Ints[Analog]);
        Assert.Equal(0, config.ConsumerLevel);
    }

    [Fact]
    public void DriverDefaultsAndUnsupportedOptionalRegistersAreLeftAlone()
    {
        var config = new Configuration();
        using (new DeckLinkCapture.InputRoutingScope(config, new(16, 4), new())) { }
        Assert.Equal(new[] { Video, Audio, Video, Audio }, config.Writes);
        config.Writes.Clear();
        config.Ints.Remove(Analog);
        config.Floats.Remove(Right);
        using (new DeckLinkCapture.InputRoutingScope(config, new(16, 4), new()
        {
            NtscIre = AnalogNtscIreMode.Ire75,
            GainLeftDb = 5,
            GainRightDb = 6
        })) Assert.Equal(5, config.Floats[Left]);
        Assert.DoesNotContain(Right, config.Writes);
        Assert.DoesNotContain(Analog, config.Writes);
        Assert.Equal(2.5, config.Floats[Left]);
    }

    [Theory]
    [InlineData(Analog)]
    [InlineData(Consumer)]
    [InlineData(Left)]
    [InlineData(Right)]
    public void RejectedExplicitWriteRollsBackEarlierSettings(uint reject)
    {
        var config = new Configuration { FailOnce = reject };
        Assert.Throws<COMException>(() => new DeckLinkCapture.InputRoutingScope(config, new(16, 4), new()
        {
            NtscIre = AnalogNtscIreMode.Ire75,
            AudioLevel = AnalogAudioLevelMode.Pro,
            GainLeftDb = 4,
            GainRightDb = 6
        }));
        Assert.Equal(8, config.Ints[Analog]);
        Assert.Equal(1, config.ConsumerLevel);
        Assert.Equal(2.5, config.Floats[Left]);
        Assert.Equal(-1.5, config.Floats[Right]);
        Assert.Equal(2, config.Ints[Video]);
        Assert.Equal(1, config.Ints[Audio]);
    }

    [Fact]
    public void ReportsBothSetupAndRestorationFailuresAndStillRestoresOtherRegisters()
    {
        var config = new Configuration { FailOnce = Right, FailOnRestore = Left };
        var exception = Assert.Throws<AggregateException>(() => new DeckLinkCapture.InputRoutingScope(config, new(16, 4), new()
        {
            NtscIre = AnalogNtscIreMode.Ire75,
            AudioLevel = AnalogAudioLevelMode.Pro,
            GainLeftDb = 4,
            GainRightDb = 6
        }));
        Assert.Collection(exception.InnerExceptions,
            e => Assert.Contains("Set analog audio gain", e.Message),
            e => Assert.Contains("Restore left analog gain", e.Message));
        Assert.Equal(4, config.Floats[Left]);
        Assert.Equal(8, config.Ints[Analog]);
        Assert.Equal(1, config.ConsumerLevel);
        Assert.Equal(2, config.Ints[Video]);
        Assert.Equal(1, config.Ints[Audio]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StreamErrorSurvivesRestoration(bool rejectRestore)
    {
        var config = new Configuration { FailOnRestore = rejectRestore ? Left : null };
        var route = new DeckLinkCapture.InputRoutingScope(config, new(16, 4), new() { GainLeftDb = 4 });
        var streamError = new IOException("Stream interrupted");
        if (rejectRestore)
        {
            var combined = Assert.Throws<AggregateException>(() => route.Run<int>(() => throw streamError));
            Assert.Collection(combined.InnerExceptions, e => Assert.Same(streamError, e),
                e => Assert.Contains("Restore left analog gain", e.Message));
        }
        else Assert.Same(streamError, Assert.Throws<IOException>(() => route.Run<int>(() => throw streamError)));
        Assert.Equal(2, config.Ints[Video]);
        Assert.Equal(1, config.Ints[Audio]);
        var writes = config.Writes.Count;
        route.Dispose();
        Assert.Equal(writes, config.Writes.Count);
    }

    private sealed class Configuration : IInputConfiguration
    {
        public readonly Dictionary<uint, long> Ints = new()
        { [Video] = 2, [Audio] = 1, [Analog] = 8, [Vanc] = 0, [Vanc + 1] = 0, [Vanc + 2] = 0 };
        public readonly Dictionary<uint, double> Floats = new() { [Left] = 2.5, [Right] = -1.5 };
        public int ConsumerLevel = 1;
        public uint? FailOnce;
        public uint? FailOnRestore;
        private bool Reject(uint id)
        {
            var restoring = Writes.Contains(id);
            Writes.Add(id);
            if (id == FailOnce) { FailOnce = null; return true; }
            return restoring && id == FailOnRestore;
        }
        public readonly List<uint> Writes = [];
        public int GetInt(uint id, out long value) => Ints.TryGetValue(id, out value) ? 0 : -1;
        public int SetInt(uint id, long value)
        {
            if (Reject(id)) return -1;
            Ints[id] = value;
            if (id == Video) Ints[Audio] = 2; // The card follows video routing until the audio route is reapplied.
            return 0;
        }
        public int GetFlag(uint id, out int value) { value = ConsumerLevel; return id == Consumer ? 0 : -1; }
        public int SetFlag(uint id, int value) { Assert.Equal(Consumer, id); if (Reject(id)) return -1; ConsumerLevel = value; return 0; }
        public int GetFloat(uint id, out double value) => Floats.TryGetValue(id, out value) ? 0 : -1;
        public int SetFloat(uint id, double value) { if (Reject(id)) return -1; Floats[id] = value; return 0; }
    }
}
