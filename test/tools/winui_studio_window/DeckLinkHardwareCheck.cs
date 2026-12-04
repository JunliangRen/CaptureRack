using CaptureRack.DeckLink;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CaptureRack.App;

public sealed partial class MainWindow
{
    private async Task<bool> CheckPhysicalDeckLinkAsync(string evidence, string name, Action<string> press,
        Func<Func<bool>, string, Task> until)
    {
        var scan = await Task.Run(() => DeckLink.ScanDevices(includeCapabilities: true));
        var device = scan.Devices.Single(d => d.Name == name);
        var video = device.VideoSources.Single(v => v.Name == device.VideoInput);
        var audio = device.AudioSources.Single(a => a.Name == device.AudioInput);
        var mode = await Task.Run(() => DeckLinkCapture.GetLockedVideoInputMode(device, video.Id));
        void Save(string outcome, List<string> paths) =>
            File.WriteAllText(Path.Combine(evidence, "card.json"), JsonSerializer.Serialize(new
            {
                outcome, device.Name, scan.ApiVersion, device.VideoInput, device.AudioInput, mode,
                selectedVideo = deckLinkInspector.SelectedVideoSource?.Name, selectedAudio = deckLinkInspector.SelectedAudioSource?.Name,
                signal = displayedStats?.Signal.ToString(), paths
            }));

        if (!mode.HasValue && !device.SupportsFormatDetection)
        {
            Save("no-detected-mode", []);
            return false;
        }
        deckLinkScanned = true;
        sdkVersion = scan.ApiVersion ?? "";
        SelectBackendModule(DeckLinkBackend.BackendId, false);
        deckLinkInspector.SetDevices([device], device.PersistentId, name, video.Id, audio.Id, true, mode);
        OutputPath.Text = evidence;
        UpdateControls();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            press("StartButton");
            var timer = Stopwatch.StartNew();
            await until(() => RecordButton.IsEnabled || timer.Elapsed > TimeSpan.FromSeconds(10), "check routed input");
            if (!RecordButton.IsEnabled)
            {
                Save("recording-unavailable", []);
                return false;
            }
            var receiver = captureTask ?? throw new InvalidOperationException("No running capture.");
            var paths = new List<string>();
            _ = clipChecks.Enqueue(Path.Combine(evidence, "held-qc.mov"), () => release.Task);
            for (int i = 0; i < 2; i++)
            {
                press("RecordButton");
                await until(() => recordingSession && !recordingTransition, "open physical clip");
                if (i == 1)
                {
                    if (clipChecks.Count < 2 || File.Exists(Path.ChangeExtension(paths[0], ".capture.json")))
                        throw new InvalidDataException("First QC did not overlap second recording.");
                    release.SetResult();
                }
                await Task.Delay(1000);
                press("RecordButton");
                await until(() => RecordButton.IsEnabled && !recordingSession && !recordingTransition, "finish physical clip");
                if (!ReferenceEquals(captureTask, receiver) || statusTitle != "RecordingSaved" || !File.Exists(statusFilePath))
                    throw new InvalidDataException("Physical preview or published clip was lost.");
                paths.Add(statusFilePath!);
                long Deliveries() => displayedStats is { } s ? s.VideoFrames + s.NoInputFrames : 0;
                var stoppedAt = Deliveries();
                await until(() => Deliveries() > stoppedAt, "input callbacks continue after stop");
            }
            await clipChecks.Completion;
            if (paths.Distinct().Count() != 2) throw new InvalidDataException("Duplicate physical clip path.");
            foreach (var path in paths)
            {
                var entry = qcHistory.Entries.Single(e => e.FilePath == path);
                var expected = entry.CaptureLog!.Expected;
                if (expected.VideoFrames <= 0 || expected.VideoFrames != entry.MovResult?.DecodedVideoFrames ||
                    expected.AudioSampleFrames != entry.MovResult.DecodedAudioSampleFrames || entry.CaptureLog.Device != name)
                    throw new InvalidDataException("Physical clip report mismatch: " + path);
            }
            press("StartButton");
            await until(() => captureTask == null, "stop physical preview");
            press("StartButton");
            await until(() => RecordButton.IsEnabled, "reopen physical preview");
            press("RecordButton");
            await until(() => recordingSession && !recordingTransition, "open clip for window close");
            await Task.Delay(1000);
            paths.Add(statusFilePath ?? throw new InvalidDataException("No active clip path."));
            Save("close-requested", paths);
            using var process = Process.GetCurrentProcess();
            if (!process.CloseMainWindow()) throw new InvalidOperationException("Could not request window close.");
            return true;
        }
        finally
        {
            release.TrySetResult();
            if (captureTask is { IsCompleted: false } && !recordingSession && !recordingTransition)
            {
                captureStop?.Cancel();
                await until(() => captureTask == null, "retire physical preview");
            }
        }
    }
}
