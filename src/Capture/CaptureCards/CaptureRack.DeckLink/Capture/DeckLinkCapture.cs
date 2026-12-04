using System.Diagnostics;
using System.Runtime.InteropServices;
using CaptureRack.Audio;
using CaptureRack.DeckLink.Capture;

namespace CaptureRack.DeckLink;

public static partial class DeckLinkCapture
{
    private static readonly Guid IteratorClass = new("BA6C6F44-6DA5-4DCE-94AA-EE2D1372A676");
    private static readonly Guid ApiInformationClass = new("263CA19F-ED09-482E-9F9D-84005783A237");
    private const uint NoConversion = 0x6E6F6E65;
    private const uint VideoInputSignalLocked = 0x7669736C; // visl
    private const uint DetectedInputMode = 0x6476696D;
    private const uint SupportsInputFormatDetection = 0x696E6664;
    private const uint MaximumAudioChannelsAttribute = 0x6D616368; // mach

    public static string GetApiVersion()
    {
        var api = Activate<IDeckLinkApiInformation>(ApiInformationClass);
        try
        {
            Check(api.GetInt(0x76657273, out var version), "BMDDeckLinkAPIVersion");
            return FormatApiVersion(version);
        }
        finally
        {
            Marshal.ReleaseComObject(api);
        }
    }

    public static IReadOnlyList<CaptureDevice> GetDevices(bool includeSources = false)
    {
        List<CaptureDevice> devices = [];
        VisitDevices((index, device) =>
        {
            if (device is IDeckLinkInput input)
                devices.Add(ReadDevice(index, device, input, includeSources));
            else
            {
                Check(device.GetDisplayName(out var name), "GetDisplayName");
                devices.Add(new(index, name, "Unknown", "Unknown", [], false, false, [], [], false));
            }
            return true;
        });
        return devices;
    }

    // The caller runs this on an MTA worker for the lifetime of the stream.
    public static CaptureStats Run(int index, uint? requestedMode, TimeSpan? duration,
        Action<VideoMode, CaptureStats> progress, CancellationToken cancellation,
        CaptureRouting? routing = null, PreviewFeed? preview = null,
        CapturePixelFormat pixelFormat = CapturePixelFormat.V210, string? recordingPath = null,
        CaptureAudioFormat audioFormat = CaptureAudioFormat.Pcm16, PreviewRecorder? previewRecorder = null,
        AnalogInputOptions? analogOptions = null, LocalAudioMonitor? localAudioMonitor = null,
        uint audioChannels = CaptureAudio.Channels)
    {
        if (recordingPath is not null && requestedMode is null)
            throw new InvalidOperationException("Choose a fixed input mode before recording.");
        if (previewRecorder is not null && (preview is null || recordingPath is not null))
            throw new ArgumentException("Live recording requires a preview.", nameof(previewRecorder));
        if (audioFormat is not (CaptureAudioFormat.Pcm16 or CaptureAudioFormat.Pcm32))
            throw new ArgumentOutOfRangeException(nameof(audioFormat));
        if (!CaptureAudio.IsValidChannelCount(audioChannels))
            throw new ArgumentOutOfRangeException(nameof(audioChannels), "DeckLink audio channels must be 2, 8, or 16.");

        CaptureStats? result = null;
        VisitDevices((current, device) =>
        {
            if (current != index)
                return true;
            if (device is not IDeckLinkInput input)
                throw new InvalidOperationException($"Device {index} has no video input.");

            CaptureStats Capture()
            {
                var info = ReadDevice(index, device, input, includeSources: false, pixelFormat);
                var activeAudioInput = routing?.Audio ?? info.ActiveAudioInputId;
                var effectiveChannels = CaptureAudio.NormalizeChannels(
                    audioChannels, info.MaxAudioChannels, activeAudioInput);
                return RunCapture(new ComInput(input, device as IDeckLinkStatus), info, requestedMode, duration, progress, preview,
                    pixelFormat, recordingPath, audioFormat, previewRecorder, localAudioMonitor?.Monitor, effectiveChannels, cancellation);
            }

            result = routing is { } selected
                ? new InputRoutingScope(ComConfiguration.For(device), selected, analogOptions).Run(Capture)
                : Capture();
            return false;
        });
        return result ?? throw new InvalidOperationException($"DeckLink device {index} was not found.");
    }

    // Read only the currently routed input. Do not switch routes or start capture to determine the shape.
    public static uint? GetLockedVideoInputMode(CaptureDevice selected, uint connection)
    {
        const uint persistentId = 0x70656964; // peid
        uint? mode = null;
        VisitDevices((index, device) =>
        {
            if (index != selected.Index)
                return true;

            if (selected.PersistentId is { } id && (device is not IDeckLinkProfileAttributes attributes ||
                attributes.GetInt(persistentId, out var currentId) != 0 || currentId != id))
                return false;
            if (device is IDeckLinkConfiguration configuration && device is IDeckLinkStatus status)
                mode = ReadLockedMode(new ComConfiguration(configuration), connection,
                    () => status.GetFlag(VideoInputSignalLocked, out var locked) == 0 && locked != 0,
                    () => status.GetInt(DetectedInputMode, out var detected) == 0 ? (uint)detected : null);
            return false;
        });
        return mode;
    }

    private static void VisitDevices(Func<int, IDeckLink, bool> visit)
    {
        var iterator = Activate<IDeckLinkIterator>(IteratorClass);
        try
        {
            for (var index = 0; ; index++)
            {
                Check(iterator.Next(out var device), "IDeckLinkIterator.Next");
                if (device is null)
                    break;

                try
                {
                    if (!visit(index, device))
                        break;
                }
                finally
                {
                    // Casts to the device interfaces share this RCW.
                    Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(iterator);
        }
    }

    private static CaptureDevice ReadDevice(int index, IDeckLink device, IDeckLinkInput input, bool includeSources,
        CapturePixelFormat pixelFormat = CapturePixelFormat.V210)
    {
        Check(device.GetDisplayName(out var name), "GetDisplayName");
        uint video = 0;
        uint audio = 0;
        var supportsVancInputMapping = false;
        var supportsAnalogVideoFlags = false;
        var supportsConsumerAudioLevels = false;
        var supportsAnalogAudioGain = false;
        if (device is IDeckLinkConfiguration configuration)
        {
            if (configuration.GetInt(VideoInputConnection, out var videoValue) == 0)
                video = (uint)videoValue;
            if (configuration.GetInt(AudioInputConnection, out var audioValue) == 0)
                audio = (uint)audioValue;
            if (includeSources)
            {
                supportsVancInputMapping = CanReadVancMappings(new ComConfiguration(configuration));
                supportsAnalogVideoFlags = configuration.GetInt(AnalogVideoInputFlags, out _) == 0;
                supportsConsumerAudioLevels = configuration.GetFlag(AnalogAudioConsumerLevels, out _) == 0;
                supportsAnalogAudioGain = configuration.GetFloat(AnalogAudioInputScaleChannel1, out _) == 0;
            }
        }

        var attributes = device as IDeckLinkProfileAttributes;
        var supportsDetection = attributes is not null &&
            attributes.GetFlag(SupportsInputFormatDetection, out var supported) == 0 && supported != 0;
        List<VideoInputSource> videoSources = [];
        List<AudioInputSource> audioSources = [];
        var currentModes = ReadModes(input, video, pixelFormat);
        if (includeSources && attributes is not null)
        {
            if (attributes.GetInt(VideoInputConnection, out var videoMask) == 0)
            {
                foreach (var id in Connections(videoMask))
                {
                    var tenBit = id == video ? currentModes : ReadModes(input, id, CapturePixelFormat.V210);
                    videoSources.Add(new(id, DescribeVideo(id), tenBit, ReadModes(input, id, CapturePixelFormat.Uyvy)));
                }
            }

            if (attributes.GetInt(AudioInputConnection, out var audioMask) == 0)
                audioSources.AddRange(Connections(audioMask).Select(id => new AudioInputSource(id, DescribeAudio(id))));
        }

        const uint persistentIdAttribute = 0x70656964;
        long? persistentId = attributes is not null && attributes.GetInt(persistentIdAttribute, out var idValue) == 0
            ? idValue : null;
        var maxAudioChannels = attributes is not null && attributes.GetInt(MaximumAudioChannelsAttribute, out var maxCh) == 0 && maxCh > 0
            ? (int)Math.Min(maxCh, AudioMonitorRoute.MaxSupportedChannels)
            : (int)CaptureAudio.Channels;
        return new(index, name, DescribeVideo(video), DescribeAudio(audio), currentModes, true, supportsDetection,
            videoSources, audioSources, device is IDeckLinkEncoderInput)
        {
            PersistentId = persistentId,
            ActiveAudioInputId = audio,
            MaxAudioChannels = maxAudioChannels,
            SupportsVancInputMapping = supportsVancInputMapping,
            AnalogCapabilities = new AnalogInputCapabilities(
                supportsAnalogVideoFlags, supportsConsumerAudioLevels, supportsAnalogAudioGain)
        };
    }

    private static List<VideoMode> ReadModes(IDeckLinkInput input, uint connection, CapturePixelFormat format)
    {
        Check(input.GetDisplayModeIterator(out var iterator), "GetDisplayModeIterator");
        List<VideoMode> modes = [];
        try
        {
            while (true)
            {
                Check(iterator.Next(out var mode), "IDeckLinkDisplayModeIterator.Next");
                if (mode is null)
                    return modes;

                try
                {
                    var id = mode.GetDisplayMode();
                    Check(input.DoesSupportVideoMode(connection, id, (uint)format, NoConversion, 0,
                        out _, out var supported), "DoesSupportVideoMode");
                    if (supported == 0)
                        continue;

                    Check(mode.GetName(out var name), "GetName");
                    Check(mode.GetFrameRate(out var duration, out var scale), "GetFrameRate");
                    modes.Add(new(id, name, mode.GetWidth(), mode.GetHeight(), duration, scale,
                        mode.GetFieldDominance()));
                }
                finally
                {
                    Marshal.ReleaseComObject(mode);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(iterator);
        }
    }

    private sealed class ComConfiguration(IDeckLinkConfiguration config) : IInputConfiguration
    {
        internal static ComConfiguration For(IDeckLink device) => device is IDeckLinkConfiguration configuration
            ? new(configuration) : throw new InvalidOperationException("This DeckLink device does not expose input routing.");
        public int GetInt(uint id, out long value) => config.GetInt(id, out value);
        public int SetInt(uint id, long value) => config.SetInt(id, value);
        public int GetFloat(uint id, out double value) => config.GetFloat(id, out value);
        public int SetFloat(uint id, double value) => config.SetFloat(id, value);
        public int GetFlag(uint id, out int value) => config.GetFlag(id, out value);
        public int SetFlag(uint id, int value) => config.SetFlag(id, value);
    }

    private sealed class ComInput(IDeckLinkInput input, IDeckLinkStatus? status) : IVancScanInput
    {
        public int SetScanCallback(VancFrameCollector? collector) =>
            input.SetCallback(collector == null ? null : new ComVancCallback(collector));
        public uint DetectedMode => status is not null && status.GetInt(DetectedInputMode, out var id) == 0 ? (uint)id : 0;
        public bool? SignalLocked => status is not null && status.GetFlag(VideoInputSignalLocked, out var value) == 0 ? value != 0 : null;
        public int EnableVideoInput(uint mode, uint format, uint flags) => input.EnableVideoInput(mode, format, flags);
        public int EnableAudioInput(uint rate, uint depth, uint channels) => input.EnableAudioInput(rate, depth, channels);
        public int SetCallback(CaptureCallback? callback) => input.SetCallback(callback);
        public int StartStreams() => input.StartStreams();
        public int StopStreams() => input.StopStreams();
        public int DisableAudioInput() => input.DisableAudioInput();
        public int DisableVideoInput() => input.DisableVideoInput();
    }

    private static T Activate<T>(Guid clsid) where T : class =>
        (T)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;

}
