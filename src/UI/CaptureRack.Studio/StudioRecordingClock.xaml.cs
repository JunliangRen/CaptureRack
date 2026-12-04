using System.Numerics;
using CaptureRack.App.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace CaptureRack.Studio;

public sealed partial class StudioRecordingClock : UserControl
{
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private long displayedSecond = -1;
    public StudioRecordingClock() => InitializeComponent();

    private bool animating;

    internal void AnimateRecording(bool animate)
    {
        bool run = animate && StudioFeedback.AnimationsEnabled;
        if (animating == run) return;
        animating = run;
        StudioFeedback.SetRecordingOpacity(RecordingIndicator, run, 1f, .30f, 850);
        var visual = ElementCompositionPreview.GetElementVisual(RecordingReelRotor);
        visual.StopAnimation(nameof(Visual.RotationAngleInDegrees));
        visual.CenterPoint = new Vector3(7.5f, 7.5f, 0f);
        visual.RotationAngleInDegrees = 0f;
        if (!run) return;
        var spin = visual.Compositor.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f, visual.Compositor.CreateLinearEasingFunction());
        spin.Duration = TimeSpan.FromMilliseconds(2200);
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation(nameof(Visual.RotationAngleInDegrees), spin);
    }

    internal string Update(bool recording)
    {
        if (recording != elapsed.IsRunning)
        {
            if (recording) elapsed.Restart(); else elapsed.Reset();
            Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!recording) return "";
        var time = elapsed.Elapsed;
        if ((long)time.TotalSeconds != displayedSecond)
        {
            displayedSecond = (long)time.TotalSeconds;
            RecordingElapsed.Text = $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        }
        return RecordingElapsed.Text;
    }
}
