using System.Runtime.InteropServices;
using CaptureRack.Audio;

namespace CaptureRack.DeckLink;

public sealed record DeckLinkInputSnapshot(CaptureDevice Device, bool? ActiveInputLocked)
{
    internal uint RoutedVideoId { get; init; }
    public bool? LockFor(VideoInputSource? selected) =>
        RoutedVideoId != 0 && selected?.Id == RoutedVideoId ? ActiveInputLocked : null;
}

public sealed record UnixDeckLinkCatalog(uint? ApiVersion, IReadOnlyList<DeckLinkInputSnapshot> Inputs)
{
    public static UnixDeckLinkCatalog Discover() => Read(NativeCatalog);

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceRow
    {
        public long PersistentId;
        public uint HasId, VideoMask, AudioMask, CurrentVideo, CurrentAudio, MaxChannels;
        public uint HasInput, DetectsFormat, HardwareEncoder, VancMapping, AnalogFlags, ConsumerLevels, AudioGain;
        public int Locked;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int DeviceCallback(in DeviceRow device, IntPtr name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ModeCallback(uint connection, uint pixelFormat, uint mode, int width, int height,
        long duration, long scale, uint dominance, IntPtr name);
    internal delegate int Enumerate(out uint version, DeviceCallback device, ModeCallback mode);

    [DllImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_catalog", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeCatalog(out uint version, DeviceCallback device, ModeCallback mode);

    private sealed class Input(DeviceRow row, string name)
    {
        public readonly Dictionary<(uint, uint), List<VideoMode>> Modes = new();
        public DeckLinkInputSnapshot Build(int index)
        {
            IReadOnlyList<VideoMode> For(uint connection, CapturePixelFormat format) =>
                Modes.TryGetValue((connection, (uint)format), out var modes) ? modes : [];
            var device = new CaptureDevice(index, name, DeckLinkCapture.DescribeVideo(row.CurrentVideo),
                DeckLinkCapture.DescribeAudio(row.CurrentAudio), For(row.CurrentVideo, CapturePixelFormat.V210),
                row.HasInput != 0, row.DetectsFormat != 0,
                DeckLinkCapture.Connections(row.VideoMask).Select(id => new VideoInputSource(id,
                    DeckLinkCapture.DescribeVideo(id), For(id, CapturePixelFormat.V210), For(id, CapturePixelFormat.Uyvy))).ToArray(),
                DeckLinkCapture.Connections(row.AudioMask).Select(id => new AudioInputSource(id, DeckLinkCapture.DescribeAudio(id))).ToArray(),
                row.HardwareEncoder != 0)
            {
                PersistentId = row.HasId != 0 ? row.PersistentId : null,
                ActiveAudioInputId = row.CurrentAudio,
                MaxAudioChannels = row.MaxChannels == 0 ? (int)CaptureAudio.Channels :
                    (int)Math.Min(row.MaxChannels, AudioMonitorRoute.MaxSupportedChannels),
                SupportsVancInputMapping = row.VancMapping != 0,
                AnalogCapabilities = new(row.AnalogFlags != 0, row.ConsumerLevels != 0, row.AudioGain != 0)
            };
            return new(device, row.Locked switch { 1 => true, 0 => false, _ => null }) { RoutedVideoId = row.CurrentVideo };
        }
    }

    internal static UnixDeckLinkCatalog Read(Enumerate enumerate)
    {
        var inputs = new List<Input>();
        Exception? failure = null;
        int Device(in DeviceRow row, IntPtr name)
        {
            try
            {
                inputs.Add(new(row, Marshal.PtrToStringUTF8(name) ?? throw new InvalidDataException("Missing DeckLink name.")));
                return 1;
            }
            catch (Exception ex) { failure = ex; return 0; }
        }
        int Mode(uint route, uint format, uint id, int width, int height, long duration, long scale,
            uint dominance, IntPtr name)
        {
            try
            {
                var modes = inputs[^1].Modes;
                if (!modes.TryGetValue((route, format), out var group))
                    modes[(route, format)] = group = [];
                group.Add(new(id, Marshal.PtrToStringUTF8(name) ?? throw new InvalidDataException("Missing DeckLink mode name."),
                    width, height, duration, scale, dominance));
                return 1;
            }
            catch (Exception ex) { failure = ex; return 0; }
        }

        var status = enumerate(out var version, Device, Mode);
        if (failure != null || status is not (0 or 1))
            throw new IOException("DeckLink device enumeration failed.", failure);
        if (status == 1) return new(null, []);
        return new(version, inputs.Select((input, index) => input.Build(index)).ToArray());
    }
}
