using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CaptureRack.Audio;
using CaptureRack.Recording.QuickTime;

namespace CaptureRack.DeckLink;

public static partial class DeckLinkCapture
{
    public static string FormatApiVersion(long version) => $"{version >> 24}.{(version >> 16) & 255}.{(version >> 8) & 255}";

    public static bool IsNtscMode(uint? id) => id is 0x6E747363 or 0x6E743233 or 0x6E747370;

    internal static void Check(int result, string operation)
    {
        if (result < 0)
            throw new COMException($"{operation} failed (0x{result:X8}).", result);
    }

    internal static IEnumerable<uint> Connections(long mask)
    {
        for (var bit = 0; bit < 32; bit++)
        {
            var flag = 1u << bit;
            if ((mask & flag) != 0)
                yield return flag;
        }
    }

    internal static string DescribeVideo(uint video) => video switch
    {
        1 => "SDI",
        2 => "HDMI",
        4 => "Optical SDI",
        8 => "Component",
        16 => "Composite",
        32 => "S-Video",
        64 => "Ethernet",
        128 => "Optical Ethernet",
        256 => "Internal",
        _ => $"0x{video:X}"
    };

    internal static string DescribeAudio(uint audio) => audio switch
    {
        1 => "Embedded",
        2 => "AES/EBU",
        4 => "Analog",
        8 => "Analog XLR",
        16 => "Analog RCA",
        32 => "Microphone",
        64 => "Headphones",
        _ => $"0x{audio:X}"
    };

    public static bool IsVancScanInput(uint connection) => connection is 1 or 4 or 8 or 16 or 32;

    public static double EstimateRecordingBytesPerSecond(VideoMode mode, CapturePixelFormat video,
        CaptureAudioFormat audio, uint audioChannels = CaptureAudio.Channels) =>
        (double)StoredRowBytes(mode.Width, video) * mode.Height * mode.FramesPerSecond +
        CaptureAudio.SampleRate * CaptureAudio.BytesPerFrame(audio, audioChannels);

    public static string FormatFourCc(uint value) =>
        Encoding.ASCII.GetString([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    internal static int StoredRowBytes(int width, CapturePixelFormat format) => format == CapturePixelFormat.V210
        ? checked(((width + 47) / 48) * 128)
        : checked(width * 2);
}

public enum VancScanMethod { Direct, Mapping }
public enum VancLineKind { Waveform, Caption608, AncPacket }
public sealed record VancScanLine(int Line, VancLineKind Kind);
public sealed record VancScanResult(VideoMode Mode, VancScanMethod Method, IReadOnlyList<VancScanLine> Lines,
    bool Readable);
public readonly record struct VancScanProgress(int LinesScanned, int TotalLines);

public sealed record AnalogInputCapabilities(
    bool SupportsAnalogVideoFlags,
    bool SupportsConsumerAudioLevels,
    bool SupportsAnalogAudioGain);

public enum AnalogNtscIreMode { Driver, Ire0, Ire75 }

public enum AnalogComponentLevelMode { Driver, Smpte, Betacam }

public enum AnalogAudioLevelMode { Driver, Pro, Consumer }

public sealed record AnalogInputOptions
{
    public AnalogNtscIreMode NtscIre { get; init; } = AnalogNtscIreMode.Driver;
    public AnalogComponentLevelMode ComponentLevel { get; init; } = AnalogComponentLevelMode.Driver;
    public AnalogAudioLevelMode AudioLevel { get; init; } = AnalogAudioLevelMode.Driver;
    public double? GainLeftDb { get; init; }
    public double? GainRightDb { get; init; }
}

public sealed record CaptureDevice(int Index, string Name, string VideoInput, string AudioInput,
    IReadOnlyList<VideoMode> Modes, bool HasVideoInput, bool SupportsFormatDetection,
    IReadOnlyList<VideoInputSource> VideoSources, IReadOnlyList<AudioInputSource> AudioSources,
    bool HasHardwareEncoderInput)
{
    public long? PersistentId { get; init; }
    internal uint ActiveAudioInputId { get; init; } = 1;
    public int MaxAudioChannels { get; init; } = (int)CaptureAudio.Channels;
    public bool SupportsVancInputMapping { get; init; }
    public AnalogInputCapabilities AnalogCapabilities { get; init; } = new(false, false, false);
}

public sealed record VideoInputSource(uint Id, string Name, IReadOnlyList<VideoMode> TenBitModes,
    IReadOnlyList<VideoMode> EightBitModes)
{
    public IReadOnlyList<VideoMode> ModesFor(CapturePixelFormat format) =>
        format == CapturePixelFormat.V210 ? TenBitModes : EightBitModes;

    public bool SupportsMode(CapturePixelFormat format, uint? modeId)
    {
        var modes = ModesFor(format);
        return modeId.HasValue ? modes.Any(mode => mode.Id == modeId.Value) : modes.Count > 0;
    }
}

public sealed record AudioInputSource(uint Id, string Name);

public sealed record CaptureRouting(uint Video, uint Audio)
{
    public static bool UsesCompositeSetup(uint video) => video is 16 or 32;
    public static bool UsesComponentLevels(uint video) => video == 8;
    public static bool UsesAnalogAudio(uint audio) => audio is 4 or 8 or 16;

    public VancInputOptions? VancInput { get; init; }
}

public sealed record VancInputOptions(bool Enabled = false, int Line1 = 18, int Line2 = 19, int Line3 = 20)
{
    private const int MaximumSourceLine = 30;

    public VancInputOptions Normalized() =>
        new(Enabled, Math.Clamp(Line1, 1, MaximumSourceLine), Math.Clamp(Line2, 0, MaximumSourceLine),
            Math.Clamp(Line3, 0, MaximumSourceLine));

    public VancInputOptions? WithDetectedLines(IReadOnlyList<VancScanLine> lines)
    {
        var mapped = lines.Where(line => line.Kind != VancLineKind.Waveform && line.Line is >= 1 and <= MaximumSourceLine)
            .Select(line => line.Line).Distinct().Order().Take(3).ToArray();
        if (mapped.Length == 0)
            return null;

        return new(Enabled, mapped[0], mapped.ElementAtOrDefault(1), mapped.ElementAtOrDefault(2));
    }
}

public static class CaptureAudio
{
    public const uint SampleRate = 48000;
    public const uint Channels = 2;

    public static bool IsValidChannelCount(uint channels) => channels is 2 or 8 or 16;

    public static bool SupportsMultiChannelInput(uint audioInputId) => audioInputId is 1 or 2; // Embedded or AES/EBU

    public static uint[] SupportedChannelCounts(int maxDeviceChannels, uint audioInputId)
    {
        if (!SupportsMultiChannelInput(audioInputId) || maxDeviceChannels < 8)
            return [2];
        return maxDeviceChannels >= 16 ? [2, 8, 16] : [2, 8];
    }

    public static uint[] ChannelFallbackOrder(uint requested) => requested switch
    {
        >= 16 => [16, 8, 2],
        >= 8 => [8, 2],
        _ => [2]
    };

    public static uint NormalizeChannels(uint requested, int maxDeviceChannels, uint audioInputId)
    {
        var supported = SupportedChannelCounts(maxDeviceChannels, audioInputId);
        if (supported.Contains(requested))
            return requested;
        for (var i = supported.Length - 1; i >= 0; i--)
            if (supported[i] <= requested)
                return supported[i];
        return Channels;
    }

    public static bool SupportsRecordingFormat(CaptureAudioFormat input, CaptureAudioFormat output) =>
        output == CaptureAudioFormat.Pcm16 && input is CaptureAudioFormat.Pcm16 or CaptureAudioFormat.Pcm32 ||
        output == CaptureAudioFormat.Pcm32 && input == CaptureAudioFormat.Pcm32;

    public static int BytesPerFrame(CaptureAudioFormat format, uint channels = Channels) =>
        (int)((uint)format / 8 * channels);
}

public sealed record VideoMode(uint Id, string Name, int Width, int Height, long FrameDuration, long TimeScale,
    uint FieldDominance)
{
    public double FramesPerSecond => (double)TimeScale / FrameDuration;
    public bool IsInterlaced => PreviewFeed.IsInterlaced(FieldDominance);
    internal QuickTimeVideoFormat ToMovieFormat(CapturePixelFormat format, int sampleBytes) =>
        new(Width, Height, FrameDuration, TimeScale, FieldDominance, (uint)format, sampleBytes);
    internal long PreviewFieldInterval => TimeScale > 0 && FrameDuration > 0
        ? (long)Math.Round(Stopwatch.Frequency * ((double)FrameDuration / TimeScale / 2))
        : 0;
    public string Description => $"{Name}  ·  {Width} × {Height}  ·  {FramesPerSecond:0.###} fps";
}
