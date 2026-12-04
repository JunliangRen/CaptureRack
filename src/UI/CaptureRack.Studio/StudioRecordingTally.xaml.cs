using CaptureRack.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace CaptureRack.Studio;

public sealed partial class StudioRecordingTally : UserControl
{
    public StudioRecordingTally() => InitializeComponent();

    private bool animating;
    private Storyboard? bars;

    internal void ShowRecording(bool recording, bool animate)
    {
        Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        bool run = recording && animate && StudioFeedback.AnimationsEnabled;
        if (animating == run) return;
        animating = run;
        StudioFeedback.SetRecordingOpacity(RecTallyDot, run, 1f, .30f, 850);
        if (run)
        {
            bars ??= CreateBars();
            bars.Begin();
        }
        else bars?.Stop();
    }

    private Storyboard CreateBars()
    {
        var storyboard = new Storyboard();
        AddBar(BarScale1, 460, 0);
        AddBar(BarScale2, 580, 150);
        AddBar(BarScale3, 410, 290);
        return storyboard;

        void AddBar(ScaleTransform transform, int durationMs, int delayMs)
        {
            var bounce = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                RepeatBehavior = RepeatBehavior.Forever
            };
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = .25 });
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(durationMs / 2), Value = 1 });
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(durationMs), Value = .35 });
            Storyboard.SetTarget(bounce, transform);
            Storyboard.SetTargetProperty(bounce, nameof(ScaleTransform.ScaleY));
            storyboard.Children.Add(bounce);
        }
    }
}
