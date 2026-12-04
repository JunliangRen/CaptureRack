using System.Runtime.InteropServices;

namespace CaptureRack.DeckLink;

internal static partial class DeckLinkNative
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Samples(IntPtr video, IntPtr audio);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Mode(uint id);

    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_open_for_status")]
    internal static partial int OpenForStatus(int index, int useId, long id, out IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_open")]
    internal static partial int Open(int index, int useId, long id, out IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_close")]
    internal static partial void Close(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_has_status")]
    internal static partial int HasStatus(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_busy")]
    internal static partial int Busy(IntPtr handle, out long value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_packet_iterator")]
    internal static partial int PacketIterator(IntPtr frame, out IntPtr iterator);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_next_vanc_line")]
    internal static partial int NextVancLine(IntPtr iterator, out uint line);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_end_packets")]
    internal static partial void EndPackets(IntPtr iterator);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_ancillary")]
    internal static partial int Ancillary(IntPtr frame, out IntPtr ancillary, out CapturePixelFormat format);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_vbi_row")]
    internal static partial IntPtr VbiRow(IntPtr ancillary, uint line);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_end_ancillary")]
    internal static partial void EndAncillary(IntPtr ancillary);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_detected")]
    internal static partial int Detected(IntPtr handle, out long mode);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_lock")]
    internal static partial int Lock(IntPtr handle, out int value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_get_int")]
    internal static partial int GetInt(IntPtr handle, uint id, out long value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_set_int")]
    internal static partial int SetInt(IntPtr handle, uint id, long value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_get_float")]
    internal static partial int GetFloat(IntPtr handle, uint id, out double value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_set_float")]
    internal static partial int SetFloat(IntPtr handle, uint id, double value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_get_flag")]
    internal static partial int GetFlag(IntPtr handle, uint id, out int value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_set_flag")]
    internal static partial int SetFlag(IntPtr handle, uint id, int value);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_enable_video")]
    internal static partial int EnableVideo(IntPtr handle, uint mode, uint format, uint flags);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_enable_audio")]
    internal static partial int EnableAudio(IntPtr handle, uint rate, uint depth, uint channels);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_callback")]
    internal static partial int Callback(IntPtr handle, Samples? samples, Mode? mode);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_start")]
    internal static partial int Start(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_stop")]
    internal static partial int Stop(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_disable_audio")]
    internal static partial int DisableAudio(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_disable_video")]
    internal static partial int DisableVideo(IntPtr handle);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_time")]
    internal static partial int Time(IntPtr frame, out long time, out long duration, long scale);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_read")]
    internal static partial int Read(IntPtr frame, out IntPtr buffer);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_buffer")]
    internal static partial int Buffer(IntPtr buffer, out IntPtr data, out ulong length);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_end_read")]
    internal static partial int EndRead(IntPtr buffer);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_audio_frames")]
    internal static partial int AudioFrames(IntPtr packet);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_audio_time")]
    internal static partial int AudioTime(IntPtr packet, out long time, long scale);
    [LibraryImport("CaptureRackDeckLink", EntryPoint = "cr_decklink_audio_data")]
    internal static partial int AudioData(IntPtr packet, out IntPtr data);
}
