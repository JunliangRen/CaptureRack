using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioRecordingClock : UserControl
{
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private long displayedSecond = -1;
    public StudioRecordingClock() => InitializeComponent();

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
