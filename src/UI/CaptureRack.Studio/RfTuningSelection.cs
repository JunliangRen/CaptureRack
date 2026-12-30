using CaptureRack.SignalCapture;

namespace CaptureRack.Studio;

internal readonly record struct RfTuningSelection(int FormatIndex, uint FrequencyHz, int RtlSampleRate, bool Hifi,
    int HardwareMsps, int OutputMsps, bool TestRamp, string? SwitchPattern)
{
    internal string? RtlError => RtlTuning.ValidationError(FrequencyHz, RtlSampleRate, Hifi);

    // LDF is a Domesday-only choice. A different receiver uses plain FLAC instead.
    internal static int AvailableFormat(int index, bool domesday) =>
        index == 2 && !domesday ? 0 : index;

    internal RfRecording? Recording(RfDeviceChoice? device)
    {
        if (device == null || device.File) return null;
        var format = AvailableFormat(FormatIndex, device.Ddd != null) switch
        {
            1 => RfFileFormat.Raw,
            2 => RfFileFormat.Ldf,
            _ => RfFileFormat.Flac
        };
        if (device.Rtl is { } rtl)
            return RtlTuning.Recording(rtl, FrequencyHz, RtlSampleRate, Hifi, format);
        return device.Ddd is { } usb
            ? new RfRecording(usb, null, HardwareMsps == 20, FrequencyHz, Hifi, format, TestRamp, SwitchPattern,
                HardwareMsps / OutputMsps)
            : null;
    }
}
