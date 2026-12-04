using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static class FireWireWindowContract
{
    internal static async Task Run(string directory, ILiveMediaSource input, ComboBox devices, FrameworkElement encodingPanel, FrameworkElement hud,
        Action preview, Action record, Func<bool> canRecord, Func<Func<bool>, string, Task> until, Func<long>? displayed = null,
        string? selectedDevice = null, Action<string, string>? clipPublished = null)
    {
        var clips = new List<string>();
        var tape = (TextBlock)hud.FindName("PreviewTapeDetail");
        var frame = (TextBlock)hud.FindName("PreviewDetail");
        var captions = new List<string>();
        bool HasTimecode() => tape.Visibility == Visibility.Visible && tape.Text.StartsWith("DV · TC 01:00:", StringComparison.Ordinal);

        string[] inputs = selectedDevice == null ? ["simulate:dv-pal", "simulate:hdv-188", "simulate:hdv-192"] : [selectedDevice];
        foreach (string deviceId in inputs)
        {
            object? Device() => devices.Items.Cast<object>().FirstOrDefault(item =>
                Equals(item.GetType().GetProperty("Id")?.GetValue(item), deviceId));
            await until(() => devices.IsEnabled && devices.Items.Count > 0, "enumerate FireWire devices");
            devices.SelectedItem = Device() ?? throw new InvalidDataException("FireWire device not found: " + deviceId);
            if (encodingPanel.Visibility != Visibility.Collapsed) throw new InvalidDataException("FireWire encoding selector is visible.");
            preview();
            await until(() => input.DecodedFrames >= 5 && canRecord(), "decode " + deviceId);
            if (deviceId == "simulate:dv-pal")
            {
                await until(HasTimecode, "embedded DV timecode in the preview");
                string first = tape.Text;
                await until(() => HasTimecode() && tape.Text != first, "advancing tape timecode");
                captions.Add(first);
                captions.Add(tape.Text);
                // Send a failed filter frame through the same HUD instance while the tape caption is visible.
                var show = hud.GetType().GetMethod("Show", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                Func<string, string> label = key => key == "PreviewFrameDetail" ? "{0} {1}x{2} {3} {4} {5}" : key;
                foreach (string? error in new string?[] { "test filter exit", null })
                {
                    show.Invoke(hud, [false, 720, 576, "DV", CaptureRack.DeckLink.PreviewScanMode.BottomFirst, 1L,
                        label, System.Globalization.CultureInfo.InvariantCulture, error]);
                    if (frame.Text.Contains("BWDIF: test filter exit", StringComparison.Ordinal) != (error != null) ||
                        tape.Visibility != Visibility.Visible || tape.Text != captions[^1])
                        throw new InvalidDataException("The preview filter error and tape timecode interfered.");
                }
            }
            else if (deviceId.StartsWith("simulate:", StringComparison.Ordinal) && tape.Visibility != Visibility.Collapsed)
                throw new InvalidDataException("A previous DV timecode remained on the transport stream.");
            for (int index = 0; index < 2; index++)
            {
                record();
                await until(() => input.IsRecording && canRecord(), "record " + deviceId);
                long start = input.DecodedFrames;
                long shown = displayed?.Invoke() ?? 0;
                await until(() => input.DecodedFrames >= start + 32 && (displayed == null || displayed() >= shown + 3), "decode while recording " + deviceId);
                record();
                await until(() => !input.IsRecording && !input.IsFinalizing && input.SavedPath is { } path &&
                    File.Exists(path) && !clips.Contains(path), "publish " + deviceId);
                clips.Add(input.SavedPath!);
                if (Device() is not { } expected || !Equals(devices.SelectedItem, expected))
                    throw new InvalidDataException("FireWire device changed during recording.");
                clipPublished?.Invoke(deviceId, input.SavedPath!);
                start = input.DecodedFrames;
                shown = displayed?.Invoke() ?? 0;
                try
                {
                    await until(() => input.IsCapturing && input.DecodedFrames >= start + 3 &&
                        (displayed == null || displayed() > shown) && canRecord(), "preview after stop " + deviceId);
                }
                catch (TimeoutException error)
                {
                    throw new TimeoutException($"{deviceId}, clip {index + 1}: capturing={input.IsCapturing}, " +
                        $"received={input.ReceivedUnits}, decoded={start}->{input.DecodedFrames}, displayed={shown}->{displayed?.Invoke()}, " +
                        $"recordEnabled={canRecord()}, finalizing={input.IsFinalizing}, previewError={input.PreviewFailure}", error);
                }
            }
            preview();
            await until(() => !input.IsCapturing && devices.IsEnabled, "release " + deviceId);
            await until(() => tape.Visibility == Visibility.Collapsed, "clear the tape caption on stop");
        }
        File.WriteAllText(Path.Combine(directory, "tape-hud.json"), JsonSerializer.Serialize(captions));
        File.WriteAllText(Path.Combine(directory, "firewire-window.json"), JsonSerializer.Serialize(clips));
    }
}
