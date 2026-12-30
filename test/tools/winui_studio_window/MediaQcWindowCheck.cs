using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private async Task<bool> CheckMediaRecordingQcAsync(string evidence, string device, Action<string> press,
        Func<Func<bool>, string, Task> until)
    {
        bool tape = device.StartsWith("simulate:", StringComparison.Ordinal);
        SelectBackendModule(tape ? "windows.firewire" : "windows.directshow", false);
        OutputPath.Text = evidence;
        if (!IsInspectorOpen) ToggleInspector();
        var input = LiveMediaSource ?? throw new InvalidOperationException("Missing capture source");
        var picker = tape ? (ComboBox)fireWireView.FindName("DevicePicker") : directShowCapabilitiesView.CheckDevicePicker;
        object? Device() => picker.Items.Cast<object>().FirstOrDefault(item =>
            Equals(item.GetType().GetProperty(tape ? "Id" : "Name")?.GetValue(item), device));
        await until(() => picker.IsEnabled && Device() != null, "find " + device);
        picker.SelectedItem = Device();
        await until(() => input.CanStart && StartButton.IsEnabled, "ready " + device);
        if (!tape)
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, true, false,
                L("WaitingPreview"), "", L("StartPreview"));
        press("StartButton");
        await until(() => input.DecodedFrames >= 5 && RecordButton.IsEnabled && previewBitmap != null, "live preview");
        if (!tape)
        {
            var diagnostic = directShowCapabilitiesView.CheckRunningPreviewDiagnostic();
            string[] keys = ["State", "NegotiatedVideo", "NegotiatedAudio", "ReceivedFrames", "DecodedFrames", "UnreadableFrames", "Failure"];
            if (diagnostic.TryGetProperty("FirstAudioSample", out var pcm))
            {
                var format = diagnostic.GetProperty("NegotiatedAudio");
                if (format.ValueKind != JsonValueKind.Object || !format.GetProperty("IsPcm").GetBoolean() ||
                    pcm.GetProperty("Bytes").GetInt32() <= 0)
                    throw new InvalidDataException("First PCM packet without a delivered audio stream: " + diagnostic);
            }
            if (diagnostic.TryGetProperty("FirstVideoPacket", out var packet) &&
                (packet.GetProperty("Bytes").GetInt32() < 0 || !packet.TryGetProperty("Discontinuity", out _)))
                throw new InvalidDataException("Invalid first video packet: " + diagnostic);
            if (!diagnostic.EnumerateObject().Where(property => property.Name is not ("FirstAudioSample" or "FirstVideoPacket")).Select(property => property.Name).SequenceEqual(keys) ||
                diagnostic.GetProperty("State").GetString() != "active" ||
                diagnostic.GetProperty("NegotiatedVideo").ValueKind != JsonValueKind.Object ||
                diagnostic.GetProperty("DecodedFrames").GetInt64() < 5 ||
                diagnostic.GetProperty("ReceivedFrames").GetInt64() < 5 ||
                diagnostic.GetProperty("UnreadableFrames").GetInt64() < 0 ||
                diagnostic.GetProperty("Failure").ValueKind != JsonValueKind.Null)
                throw new InvalidDataException("The DirectShow v1 preview report changed: " + diagnostic);
            File.WriteAllText(Path.Combine(evidence, "active-preview.json"), diagnostic.GetRawText());
            if (input.PreviewHint != "DsWaitingForFrames") throw new InvalidDataException("Unexpected DirectShow preview hint.");
            StudioWindowContract.CheckPlaceholder(PreviewPlaceholder, false, false);
        }
        string? newCameraFolder = null;
        if (!tape && Environment.GetEnvironmentVariable("CAPTURERACK_CHECK_CAMERA_DIRECTORY") == "1")
        {
            string conflict = Path.Combine(evidence, "occupied.txt");
            File.WriteAllText(conflict, "retain");
            OutputPath.Text = conflict;
            press("RecordButton");
            await until(() => !input.IsRecording && input.RecordingDetail != null, "occupied camera output");
            if (!input.IsCapturing || File.ReadAllText(conflict) != "retain")
                throw new InvalidDataException("A failed recording disturbed preview or the existing file.");
            newCameraFolder = Path.Combine(evidence, "new camera folder", "clips");
            OutputPath.Text = newCameraFolder;
            if (Directory.Exists(newCameraFolder)) throw new InvalidDataException("Editing the camera path created it.");
        }
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<string>();
        bool foreground = Environment.GetEnvironmentVariable("CAPTURERACK_MEDIA_QC_BASELINE") == "1";
        bool closeDuringRf = Environment.GetEnvironmentVariable("CAPTURERACK_MEDIA_QC_RF_CLOSE") == "1";
        bool closeActiveClip = !foreground && !closeDuringRf;
        int clipCount = closeActiveClip ? 3 : 2;
        var reference = Path.Combine(evidence, "reference.mov");
        if (!QcCenterPage.CanCheckFile) throw new InvalidDataException("Live media preview blocked a manual check.");
        var manualCheck = RunMediaQcFileAsync(reference);
        if (qcStop == null || RecordButton.IsEnabled || !StartButton.IsEnabled)
            throw new InvalidDataException("Manual QC did not preserve preview stop and disable recording.");
        await manualCheck;
        if (qcHistory.Entries.Single(e => e.FilePath == reference).MovResult?.DecodedVideoFrames != 5 ||
            !input.IsCapturing || !RecordButton.IsEnabled)
            throw new InvalidDataException("Checking the reference lost its report or changed preview.");
        if (!foreground)
            _ = clipChecks.Enqueue(Path.Combine(evidence, "held-qc.mov"), () => hold.Task);
        try
        {
            for (int index = 0; index < clipCount; index++)
            {
                press("RecordButton");
                await until(() => input.IsRecording && RecordButton.IsEnabled, "record");
                if (!tape && newCameraFolder != null)
                {
                    if (input.SavedPath != null || directShowCapabilitiesView.RecordingReportPath != null ||
                        directShowCapabilitiesView.RecordingReportError != null ||
                        input.RecordingDetail?.Contains(newCameraFolder, StringComparison.Ordinal) != true)
                        throw new InvalidDataException("Active clip retained a previous result or lost its destination.");
                    File.WriteAllText(Path.Combine(evidence, $"active-{index}.txt"), input.RecordingDetail);
                }
                if (!foreground && (QcCenterPage.CanCheckFile || await RunMediaQcFileAsync(reference) ||
                    qcHistory.Entries.Count(e => e.FilePath == reference) != 1))
                    throw new InvalidDataException("Recording admitted a second manual check.");
                long start = input.DecodedFrames;
                await until(() => input.DecodedFrames >= start + (device.StartsWith("simulate:hdv-", StringComparison.Ordinal) ? 40 : 20), "deliver samples");
                if (index == 2) break;
                var progress = new List<string>();
                void Observe(object? sender, EventArgs args)
                {
                    if (input.IsFinalizing && input.RecordingDetail is { } text &&
                        progress.LastOrDefault() != text) progress.Add(text);
                }
                input.StateChanged += Observe;
                try
                {
                    press("RecordButton");
                    await until(() => !input.IsRecording && !input.IsFinalizing && RecordButton.IsEnabled
                        && input.SavedPath is { } path && !saved.Contains(path), "clip published");
                }
                finally { input.StateChanged -= Observe; }
                if (!tape)
                {
                    File.WriteAllText(Path.Combine(evidence, $"progress-{index}.json"), JsonSerializer.Serialize(progress));
                    if (progress.FirstOrDefault() != L("DsRecordFinalizing"))
                        throw new InvalidDataException("Missing camera finalization notice.");
                }
                if (newCameraFolder != null &&
                    (input.RecordingDetail != string.Format(L("DsRecordSaved"), input.SavedPath) ||
                    directShowCapabilitiesView.RecordingReportPath != CaptureRack.QualityControl.NativeCaptureReport.PathFor(input.SavedPath!) ||
                    directShowCapabilitiesView.RecordingReportError != null))
                    throw new InvalidDataException("Unexpected camera clip result: " + input.RecordingDetail);
                saved.Add(input.SavedPath!);
                if (newCameraFolder != null && Path.GetDirectoryName(saved[^1]) != newCameraFolder)
                    throw new InvalidDataException("The camera published outside the selected directory.");
                if (foreground)
                {
                    await until(() => qcStop == null && qcHistory.Entries.Any(e => e.FilePath == saved[^1]), "previous foreground QC");
                }
                else
                {
                    var row = qcHistory.Entries.Single(e => e.FilePath == saved[^1]);
                    if (qcStop != null || row.TitleKey != "ClipQcQueued" || clipChecks.Count != saved.Count + 1)
                        throw new InvalidDataException("A saved clip opened foreground QC or was queued more than once.");
                }
                start = input.DecodedFrames;
                await until(() => input.IsCapturing && input.DecodedFrames > start, "preview continues after stop");
            }
            if (!closeActiveClip)
            {
                press("StartButton");
                await until(() => !input.IsCapturing, "stop preview");
            }
            if (closeDuringRf)
            {
                SelectBackendModule("windows.signalcapture", false);
                await until(() => CanOpenRfPlayback, "RF file source");
                var tone = Path.Combine(evidence, "silence_1.000msps.s16");
                using (var stream = File.Create(tone)) stream.SetLength(16_000_000);
                await OpenRfPlaybackPathAsync(tone);
                await until(() => StudioWindowContract.FindVisible(RootShell, "RfPlayPauseButton") is Button { IsEnabled: true },
                    "visible RF file transport");
                press("RfPlayPauseButton");
                await until(() => rfSession.PreviewActive, "RF playing with pending tape QC");
            }
            Closed += (_, _) =>
            {
                try
                {
                    if (closeActiveClip)
                        saved.Add(input.SavedPath ?? throw new InvalidDataException("Closing lost the final clip."));
                    if (clipChecks.Count != 0 || saved.Distinct().Count() != clipCount)
                        throw new InvalidDataException("Window closed before each clip was checked.");
                    var rows = saved.Select(path =>
                    {
                        var entry = qcHistory.Entries.Single(e => e.FilePath == path);
                        if (!File.Exists(path) || entry.MovResult == null && entry.DvReport == null && entry.TsReport == null)
                            throw new InvalidDataException("No completed report for " + path);
                        return new { path, entry.Id, media = entry.MovResult?.DecodedVideoFrames,
                            dv = entry.DvReport?.Analysis.Frames, packets = entry.TsReport?.Analysis.Packets };
                    });
                    File.WriteAllText(Path.Combine(evidence, "published.json"), JsonSerializer.Serialize(rows));
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(evidence, "error.txt"), ex.ToString()); }
            };
            using var process = Process.GetCurrentProcess();
            if (!process.CloseMainWindow()) throw new InvalidOperationException("Could not request close.");
            if (closeDuringRf)
                await until(() => finishingMediaForClose && !rfSession.PreviewActive, "stop RF with pending tape QC");
            if (closeActiveClip)
                await until(() => !input.IsRecording && !input.IsFinalizing && clipChecks.Count == 4, "close publishes third clip");
            return true;
        }
        finally { hold.TrySetResult(); }
    }
}
