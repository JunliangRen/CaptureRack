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
        private bool disposed;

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
            catch (Exception setupError)
            {
                RestoreAfterFailure(setupError);
                throw;
            }
        }

        internal T Run<T>(Func<T> operation)
        {
            T result;
            try { result = operation(); }
            catch (Exception error)
            {
                RestoreAfterFailure(error);
                throw;
            }
            Dispose();
            return result;
        }

        private void RestoreAfterFailure(Exception primary)
        {
            try { Dispose(); }
            catch (Exception restoreError)
            {
                throw new AggregateException("DeckLink operation and input restoration failed.", primary, restoreError);
            }
        }

        private void ApplyAnalogOptions(CaptureRouting routing, AnalogInputOptions analog)
        {
            if (CaptureRouting.UsesCompositeSetup(routing.Video) && analog.NtscIre != AnalogNtscIreMode.Driver)
                ApplyVideoFlag(AnalogFlagCompositeSetup75, analog.NtscIre == AnalogNtscIreMode.Ire75);
            if (CaptureRouting.UsesComponentLevels(routing.Video) && analog.ComponentLevel != AnalogComponentLevelMode.Driver)
                ApplyVideoFlag(AnalogFlagComponentBetacamLevels, analog.ComponentLevel == AnalogComponentLevelMode.Betacam);
            if (!CaptureRouting.UsesAnalogAudio(routing.Audio))
                return;

            if (analog.AudioLevel != AnalogAudioLevelMode.Driver &&
                configuration.GetFlag(AnalogAudioConsumerLevels, out originalConsumerAudio) == 0)
            {
                var consumerFlag = analog.AudioLevel == AnalogAudioLevelMode.Consumer ? 1 : 0;
                if (consumerFlag != originalConsumerAudio)
                {
                    Check(configuration.SetFlag(AnalogAudioConsumerLevels, consumerFlag), "Set analog audio reference level");
                    consumerAudioChanged = true;
                }
            }

            if (analog.AudioLevel == AnalogAudioLevelMode.Consumer) return;
            gainLeftChanged = ApplyGain(AnalogAudioInputScaleChannel1, analog.GainLeftDb, out originalGainLeft);
            gainRightChanged = ApplyGain(AnalogAudioInputScaleChannel2, analog.GainRightDb, out originalGainRight);
        }

        private void ApplyVideoFlag(long flag, bool enabled)
        {
            if (configuration.GetInt(AnalogVideoInputFlags, out originalAnalogFlags) != 0) return;
            var updated = enabled ? originalAnalogFlags | flag : originalAnalogFlags & ~flag;
            if (updated == originalAnalogFlags) return;
            Check(configuration.SetInt(AnalogVideoInputFlags, updated), "Set analog video level");
            analogFlagsChanged = true;
        }

        private bool ApplyGain(uint channel, double? requested, out double original)
        {
            original = 0;
            if (requested == null || configuration.GetFloat(channel, out original) != 0) return false;
            var db = Math.Clamp(requested.Value, -12, 12);
            if (original == db) return false;
            Check(configuration.SetFloat(channel, db), "Set analog audio gain");
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Try every restoration even when another register rejects its write.
            List<Exception>? failures = null;
            void Restore(Action action)
            {
                try { action(); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            if (vancMappings != null) Restore(vancMappings.Dispose);
            if (gainLeftChanged) Restore(() => Check(configuration.SetFloat(AnalogAudioInputScaleChannel1, originalGainLeft), "Restore left analog gain"));
            if (gainRightChanged) Restore(() => Check(configuration.SetFloat(AnalogAudioInputScaleChannel2, originalGainRight), "Restore right analog gain"));
            if (consumerAudioChanged) Restore(() => Check(configuration.SetFlag(AnalogAudioConsumerLevels, originalConsumerAudio), "Restore analog audio reference level"));
            if (analogFlagsChanged) Restore(() => Check(configuration.SetInt(AnalogVideoInputFlags, originalAnalogFlags), "Restore analog video level"));
            // Changing video routing can also change the selected audio input.
            if (videoChanged) Restore(() => Check(configuration.SetInt(VideoInputConnection, originalVideo), "Restore previous video input"));
            if (videoChanged || audioChanged) Restore(() => Check(configuration.SetInt(AudioInputConnection, originalAudio), "Restore previous audio input"));

            if (failures?.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
            if (failures != null) throw new AggregateException("DeckLink input restoration failed.", failures);
        }
    }
}
