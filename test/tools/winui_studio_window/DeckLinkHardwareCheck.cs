using CaptureRack.DeckLink;
using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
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
            var modes = (ComboBox)deckLinkInspector.FindName("ModePicker");
            var levels = (ComboBox)deckLinkInspector.FindName("AnalogAudioLevelPicker");
            var sourcePicker = (ComboBox)deckLinkInspector.FindName("VideoInputPicker");
            var audioPicker = (ComboBox)deckLinkInspector.FindName("AudioInputPicker");
            if (!modes.IsEnabled || !sourcePicker.IsEnabled || !audioPicker.IsEnabled)
                throw new InvalidDataException("Preview locked input routing.");
            async Task ChangeDuringPreview(ComboBox picker, int index)
            {
                var previous = captureTask;
                picker.SelectedIndex = index;
                await until(() => captureTask != null && captureTask != previous && RecordButton.IsEnabled,
                    "preview reopened after changing " + picker.Name);
            }
            var originalMode = modes.SelectedIndex;
            if (modes.Items.Count > 1)
            {
                await ChangeDuringPreview(modes, originalMode == 0 ? 1 : 0);
                await ChangeDuringPreview(modes, originalMode);
            }
            if (CaptureRouting.UsesAnalogAudio(audio.Id) && device.AnalogCapabilities.SupportsConsumerAudioLevels)
            {
                var originalLevel = levels.SelectedIndex;
                await ChangeDuringPreview(levels, originalLevel == 2 ? 1 : 2);
                await ChangeDuringPreview(levels, originalLevel);
            }
            if (deckLinkInspector.CanMapVancInput)
            {
                var before = captureTask;
                await ScanVancAsync();
                await until(() => !restartPreviewRequested && captureTask != before && captureTask != null &&
                    RecordButton.IsEnabled, "preview resumed after VANC scan");
            }
            var receiver = captureTask ?? throw new InvalidOperationException("No running capture.");
            var paths = new List<string>();
            QcSessionHistoryEntry? queuedFirst = null;
            _ = clipChecks.Enqueue(Path.Combine(evidence, "held-qc.mov"), () => release.Task);
            for (int i = 0; i < 2; i++)
            {
                if (i == 1)
                {
                    RecordingOutputPicker.SelectedIndex = 1;
                    VideoCodecPicker.SelectedItem = VideoCodecPicker.Items.OfType<ComboBoxItem>().Single(x => Equals(x.Tag, "Mpeg2"));
                    AudioCodecPicker.SelectedIndex = 0;
                }
                press("RecordButton");
                await until(() => recordingSession && !recordingTransition, "open physical clip");
                if (modes.IsEnabled || sourcePicker.IsEnabled || audioPicker.IsEnabled)
                    throw new InvalidDataException("Recording permitted changes to the active inputs.");
                if (i == 1)
                {
                    if (clipChecks.Count < 2 || File.Exists(Path.ChangeExtension(paths[0], ".capture.json")))
                        throw new InvalidDataException("First QC did not overlap second recording.");
                    queuedFirst = qcHistory.Entries.Single(e => e.FilePath == paths[0]);
                    if (queuedFirst.TitleKey != "ClipQcQueued" || queuedFirst.MediaCheckStatus != null)
                        throw new InvalidDataException("A waiting check displayed a result before it ran.");
                    release.SetResult();
                }
                await Task.Delay(1000);
                press("RecordButton");
                await until(() => RecordButton.IsEnabled && !recordingSession && !recordingTransition, "finish physical clip");
                if (!ReferenceEquals(captureTask, receiver) || statusTitle != "RecordingSaved" || !File.Exists(statusFilePath))
                    throw new InvalidDataException("Physical preview or published clip was lost.");
                paths.Add(statusFilePath!);
                if (i == 1 && Path.GetExtension(statusFilePath) != ".mp4")
                    throw new InvalidDataException("The MPEG-2 clip did not publish an MP4.");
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
            var completedFirst = qcHistory.Find(queuedFirst!.Id);
            if (completedFirst?.CheckedAt != queuedFirst.CheckedAt || completedFirst.FilePath != paths[0] ||
                !ReferenceEquals(queuedFirst.CaptureLog, completedFirst.CaptureLog))
                throw new InvalidDataException("The completed check no longer describes the queued physical clip.");

            // Model a file removed externally after publication. Keep the two real recordings intact.
            var missing = Path.Combine(evidence, "unavailable-after-publication.mov");
            await QueueRecordingQcAsync(missing, queuedFirst.CaptureLog!);
            var failed = qcHistory.Entries.Single(e => e.FilePath == missing);
            if (failed.TitleKey != "QcFailed" || failed.Severity != TelemetrySeverity.Danger ||
                !RecordButton.IsEnabled || !File.Exists(paths[0]) || !File.Exists(paths[1]))
                throw new InvalidDataException("A QC read failure disabled recording or lost a saved clip.");
            RecordingOutputPicker.SelectedIndex = 0;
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
