namespace CaptureRack.DeckLink;

internal interface IInputConfiguration
{
    int GetInt(uint id, out long value);
    int SetInt(uint id, long value);
    int GetFloat(uint id, out double value);
    int SetFloat(uint id, double value);
    int GetFlag(uint id, out int value);
    int SetFlag(uint id, int value);
}

public static partial class DeckLinkCapture
{
    private const uint VideoInputConnection = 0x7669636E;
    private const uint AudioInputConnection = 0x6169636E;
    private const uint VancSourceLine1Mapping = 0x76736C31; // vsl1, followed by vsl2 and vsl3
    private const int VancMappingCount = 3;
    private const uint AnalogVideoInputFlags = 0x61766966; // avif
    private const uint AnalogAudioConsumerLevels = 0x6161636C; // aacl
    private const uint AnalogAudioInputScaleChannel1 = 0x61697331; // ais1
    private const uint AnalogAudioInputScaleChannel2 = 0x61697332; // ais2
    private const long AnalogFlagCompositeSetup75 = 1L << 0;
    private const long AnalogFlagComponentBetacamLevels = 1L << 1;

    internal static uint? ReadLockedMode(IInputConfiguration configuration, uint connection, Func<bool> locked, Func<uint?> detected) =>
        configuration.GetInt(VideoInputConnection, out var route) == 0 && route == connection && locked() ? detected() : null;

    private static bool CanReadVancMappings(IInputConfiguration configuration)
    {
        for (uint index = 0; index < VancMappingCount; index++)
        {
            if (configuration.GetInt(VancSourceLine1Mapping + index, out _) != 0)
                return false;
        }

        return true;
    }

    private sealed class VancMappingScope : IDisposable
    {
        private readonly IInputConfiguration configuration;
        private readonly long[] original = new long[VancMappingCount];
        private readonly long[] current = new long[VancMappingCount];

        public VancMappingScope(IInputConfiguration configuration)
        {
            this.configuration = configuration;
            for (var index = 0; index < VancMappingCount; index++)
            {
                Check(configuration.GetInt(VancSourceLine1Mapping + (uint)index, out original[index]),
                    $"Read VANC picture line {index + 1}");
                current[index] = original[index];
            }
        }

        public void Apply(ReadOnlySpan<int> lines)
        {
            for (var index = 0; index < VancMappingCount; index++)
            {
                // Enable the first line before dependent lines, or disable it last.
                var destination = DestinationIndex(index, lines[0]);
                Check(SetLine(destination, lines[destination]), $"Set VANC picture line {destination + 1}");
            }
        }

        public void Dispose()
        {
            var firstFailure = 0;
            for (var index = 0; index < VancMappingCount; index++)
            {
                var destination = DestinationIndex(index, original[0]);
                var result = SetLine(destination, original[destination]);
                if (firstFailure == 0 && result < 0)
                    firstFailure = result;
            }

            Check(firstFailure, "Restore previous VANC input mapping");
        }

        private int SetLine(int destination, long value)
        {
            if (current[destination] == value)
                return 0;
            var result = configuration.SetInt(VancSourceLine1Mapping + (uint)destination, value);
            if (result >= 0)
                current[destination] = value;
            return result;
        }

        private static int DestinationIndex(int index, long firstLine) =>
            firstLine == 0 ? VancMappingCount - 1 - index : index;
    }

    internal sealed class InputRoutingScope : IDisposable
    {
        private readonly IInputConfiguration configuration;
        private readonly long originalVideo;
        private readonly long originalAudio;
        private readonly VancMappingScope? vancMappings;
        private long originalAnalogFlags;
        private int originalConsumerAudio;
        private double originalGainLeft;
        private double originalGainRight;
        private readonly bool videoChanged;
        private readonly bool audioChanged;
        private bool analogFlagsChanged;
        private bool consumerAudioChanged;
        private bool gainLeftChanged;
        private bool gainRightChanged;

        public InputRoutingScope(IInputConfiguration configuration, CaptureRouting routing, AnalogInputOptions? analog)
        {
            this.configuration = configuration;
            Check(configuration.GetInt(VideoInputConnection, out originalVideo), "Read previous video input");
            Check(configuration.GetInt(AudioInputConnection, out originalAudio), "Read previous audio input");
            try
            {
                Check(configuration.SetInt(VideoInputConnection, routing.Video), "Select video input");
                videoChanged = true;
                Check(configuration.SetInt(AudioInputConnection, routing.Audio), "Select audio input");
                audioChanged = true;

                if (analog is not null)
                    ApplyAnalogOptions(routing, analog);
                if (routing.VancInput is { } vanc && (vanc.Enabled || CanReadVancMappings(configuration)))
                {
                    vancMappings = new(configuration);
                    vanc = vanc.Normalized();
                    vancMappings.Apply(vanc.Enabled ? [vanc.Line1, vanc.Line2, vanc.Line3] : [0, 0, 0]);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void ApplyAnalogOptions(CaptureRouting routing, AnalogInputOptions analog)
        {
            // Analog video flags (IRE 7.5 setup for Composite/S-Video, Betacam levels for Component).
            var isCompositeOrSVideo = routing.Video is 16 or 32;
            var isComponent = routing.Video == 8;
            if (((isCompositeOrSVideo && analog.NtscIre != AnalogNtscIreMode.Driver) ||
                (isComponent && analog.ComponentLevel != AnalogComponentLevelMode.Driver)) &&
                configuration.GetInt(AnalogVideoInputFlags, out originalAnalogFlags) == 0)
            {
                var updated = originalAnalogFlags;
                if (isCompositeOrSVideo && analog.NtscIre != AnalogNtscIreMode.Driver)
                {
                    updated = analog.NtscIre == AnalogNtscIreMode.Ire75
                        ? updated | AnalogFlagCompositeSetup75
                        : updated & ~AnalogFlagCompositeSetup75;
                }
                if (isComponent && analog.ComponentLevel != AnalogComponentLevelMode.Driver)
                {
                    updated = analog.ComponentLevel == AnalogComponentLevelMode.Betacam
                        ? updated | AnalogFlagComponentBetacamLevels
                        : updated & ~AnalogFlagComponentBetacamLevels;
                }
                if (updated != originalAnalogFlags && configuration.SetInt(AnalogVideoInputFlags, updated) == 0)
                    analogFlagsChanged = true;
            }

            // Analog audio consumer/pro level & per-channel hardware gain (Analog / XLR / RCA).
            var isAnalogAudio = routing.Audio is 4 or 8 or 16;
            if (!isAnalogAudio)
                return;

            if (analog.AudioLevel != AnalogAudioLevelMode.Driver &&
                configuration.GetFlag(AnalogAudioConsumerLevels, out originalConsumerAudio) == 0)
            {
                var consumerFlag = analog.AudioLevel == AnalogAudioLevelMode.Consumer ? 1 : 0;
                if (consumerFlag != originalConsumerAudio &&
                    configuration.SetFlag(AnalogAudioConsumerLevels, consumerFlag) == 0)
                    consumerAudioChanged = true;
            }

            // Hardware gain scaling applies when consumer max-gain mode is not forced.
            if (analog.AudioLevel != AnalogAudioLevelMode.Consumer)
            {
                if (analog.GainLeftDb is { } leftDb &&
                    configuration.GetFloat(AnalogAudioInputScaleChannel1, out originalGainLeft) == 0)
                {
                    var clamped = Math.Clamp(leftDb, -12.0, 12.0);
                    if (configuration.SetFloat(AnalogAudioInputScaleChannel1, clamped) == 0)
                        gainLeftChanged = true;
                }
                if (analog.GainRightDb is { } rightDb &&
                    configuration.GetFloat(AnalogAudioInputScaleChannel2, out originalGainRight) == 0)
                {
                    var clamped = Math.Clamp(rightDb, -12.0, 12.0);
                    if (configuration.SetFloat(AnalogAudioInputScaleChannel2, clamped) == 0)
                        gainRightChanged = true;
                }
            }
        }

        public void Dispose()
        {
            try
            {
                vancMappings?.Dispose();
            }
            finally
            {
                try
                {
                    if (gainLeftChanged)
                        configuration.SetFloat(AnalogAudioInputScaleChannel1, originalGainLeft);
                    if (gainRightChanged)
                        configuration.SetFloat(AnalogAudioInputScaleChannel2, originalGainRight);
                    if (consumerAudioChanged)
                        configuration.SetFlag(AnalogAudioConsumerLevels, originalConsumerAudio);
                    if (analogFlagsChanged)
                        configuration.SetInt(AnalogVideoInputFlags, originalAnalogFlags);
                    // Video routing can affect the audio routing. Restore it first.
                    if (videoChanged)
                        Check(configuration.SetInt(VideoInputConnection, originalVideo), "Restore previous video input");
                }
                finally
                {
                    if (videoChanged || audioChanged)
                        Check(configuration.SetInt(AudioInputConnection, originalAudio), "Restore previous audio input");
                }
            }
        }
    }
}
