using System.Runtime.InteropServices;
using System.Text.Json;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;

public static partial class StartupHook
{
    private static async Task ExerciseDecodedFileAsync(FrameworkElement page)
    {
        ((ComboBox)page.FindName("MonitorSource")).SelectedIndex = 1;
        var workspace = (UserControl)page.FindName("RfContent");
        T Control<T>(string name) where T : FrameworkElement => (T)workspace.FindName(name);
        var evidence = new List<object>();
        foreach (bool pal in new[] { false, true })
        {
            string standard = pal ? "PAL" : "NTSC";
            string? real = Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_" + standard + "_SVHS");
            using var scratch = new TempSignal(real == null, pal);
            string path = real ?? scratch.Path;
            var source = RfPlaybackFile.Open(path, null, CancellationToken.None) with { Rate = real == null ? 20_000_000 : 40_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = real == null ? "CVBS" : "VHS";
            Control<ComboBox>("Standard").SelectedItem = standard;
            if (real != null) Control<ComboBox>("Profile").SelectedItem = "S-VHS";
            Control<ComboBox>("Instrument").SelectedIndex = 2;
            Control<CheckBox>("Safe").IsChecked = true;
            Control<ComboBox>("Filter").SelectedIndex = 1;
            Control<ComboBox>("Raster").SelectedIndex = 0;
            Press(Control<Button>("PlayButton"));
            long Frames() => (long)workspace.GetType().GetField("decodedPictures", Members)!.GetValue(workspace)!;
            var picture = Control<Image>("DecodedPicture");
            var trace = Control<Polyline>("DecodedTrace");
            await Until(() => Frames() >= 2 && picture.Source is WriteableBitmap && trace.Points.Count > 100,
                standard + " decoded picture and Y waveform");
            var active = (WriteableBitmap)picture.Source;
            Control<ComboBox>("Raster").SelectedIndex = 1;
            Control<ComboBox>("SignalPlane").SelectedIndex = 1;
            long first = Frames();
            await Until(() => Frames() > first && picture.Source is WriteableBitmap full &&
                full.PixelHeight > active.PixelHeight && trace.Points.Count > 100, standard + " full raster and U");
            Control<ComboBox>("SignalPlane").SelectedIndex = 2;
            Control<ComboBox>("Filter").SelectedIndex = 2;
            first = Frames();
            await Until(() => Frames() > first + 2 && trace.Points.Count > 100, standard + " advancing V and BWDIF");
            if (Control<Grid>("ActiveBounds").Visibility != Visibility.Visible ||
                !Control<TextBlock>("DecoderStatus").Text.StartsWith("Frame ", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing guides or decoder/filter error.");
            var raster = (WriteableBitmap)picture.Source;
            evidence.Add(new { standard, source = real == null ? "generated CVBS" : "recorded S-VHS",
                active = active.PixelHeight, full = raster.PixelHeight, frames = Frames(), waveform = trace.Points.Count });
            Press(Control<Button>("PlayButton"));
            await Until(() => Equals(Control<Button>("PlayButton").Content, "Play"), "pause decoded preview");
            Control<Slider>("Progress").Value = source.Samples / 4;
            await Until(() => Control<Button>("PlayButton").IsEnabled && picture.Source == null, "seek clears stale field");
            Press(Control<Button>("PlayButton"));
            await Until(() => Frames() >= 2 && picture.Source != null, "decoded picture after seek");
            Press(Control<Button>("PlayButton"));
            await Until(() => Equals(Control<Button>("PlayButton").Content, "Play"), "pause before file change");
        }
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_BETA_HIFI") is { } tape)
        {
            var source = RfPlaybackFile.Open(tape, null, CancellationToken.None) with { Rate = 40_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = "Betamax";
            Control<ComboBox>("Standard").SelectedItem = "NTSC";
            var profiles = Control<ComboBox>("Profile");
            profiles.SelectedItem = "SuperBetaHiFi · Hi-Fi audio";
            var state = Control<TextBlock>("AudioState");
            var left = Control<ProgressBar>("AudioLeft");
            var right = Control<ProgressBar>("AudioRight");
            bool Locked() => state.Text == profiles.SelectedItem as string && left.Value > 0 && right.Value > 0;
            Press(Control<Button>("PlayButton"));
            await Until(Locked, "SuperBeta Hi-Fi stereo meter");
            await Until(() => state.Text == "Waiting for audio" && left.Value == 0 && right.Value == 0,
                "both meters clear during the RF gap");
            await Until(Locked, "stereo re-locks after the RF gap");
            profiles.SelectedItem = "SuperBeta · video";
            if (Control<StackPanel>("DecodedAudio").Visibility != Visibility.Collapsed || left.Value != 0 || right.Value != 0)
                throw new InvalidOperationException("Stale stereo reading on a video-only track.");
            File.WriteAllText(Path.Combine(Evidence, "rf-audio-window.json"), JsonSerializer.Serialize(
                new { track = "SuperBeta Hi-Fi", stereo = true, loss = true, reacquired = true, clearedOnSwitch = true }));
        }
        if (Environment.GetEnvironmentVariable("CAPTURERACK_WINDOW_LD_PCM") is { } disc)
        {
            var source = RfPlaybackFile.Open(disc, null, CancellationToken.None) with { Rate = 20_000_000 };
            await (Task)workspace.GetType().GetMethod("SetFileAsync", Members)!.Invoke(workspace, [source, 0L])!;
            Control<ComboBox>("Family").SelectedItem = "LaserDisc";
            Control<ComboBox>("Standard").SelectedItem = "PAL";
            Control<ComboBox>("Profile").SelectedItem = "Digital PCM";
            Press(Control<Button>("PlayButton"));
            await Until(() => Control<TextBlock>("AudioState").Text == "Digital PCM" &&
                Control<ProgressBar>("AudioLeft").Value > 0 && Control<ProgressBar>("AudioRight").Value > 0 &&
                Control<Image>("DecodedPicture").Source is WriteableBitmap, "PAL LaserDisc picture and digital stereo");
            File.WriteAllText(Path.Combine(Evidence, "rf-disc-window.json"), JsonSerializer.Serialize(
                new { track = "Digital PCM", standard = "PAL", picture = true, stereo = true }));
        }
        File.WriteAllText(Path.Combine(Evidence, "rf-decode-window.json"), JsonSerializer.Serialize(evidence));
    }

    private sealed class TempSignal : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + "_20msps.s16");
        public TempSignal(bool generate, bool pal)
        {
            if (!generate) return;
            var signal = CompositeFixture.Generate(pal);
            using var stream = File.Create(Path);
            for (int i = 0; i < 24; i++) stream.Write(MemoryMarshal.AsBytes(signal.AsSpan()));
        }

        public void Dispose() => File.Delete(Path);
    }
}
