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
    internal static async Task Run(string directory, ILiveMediaSource input, ComboBox devices, FrameworkElement encodingPanel,
        Action preview, Action record, Func<bool> canRecord, Func<Func<bool>, string, Task> until, Func<long>? displayed = null,
        string? selectedDevice = null, Action<string, string>? clipPublished = null)
    {
        var clips = new List<string>();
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
                await until(() => input.IsCapturing && input.DecodedFrames >= start + 3 && (displayed == null || displayed() > shown) && canRecord(), "preview after stop " + deviceId);
            }
            preview();
            await until(() => !input.IsCapturing && devices.IsEnabled, "release " + deviceId);
        }
        File.WriteAllText(Path.Combine(directory, "firewire-window.json"), JsonSerializer.Serialize(clips));
    }
}
