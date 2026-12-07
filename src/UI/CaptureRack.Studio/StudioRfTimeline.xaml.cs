using CaptureRack.App;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTimeline : StackPanel
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer seekTimer;

    public StudioRfTimeline()
    {
        InitializeComponent();
        seekTimer = DispatcherQueue.CreateTimer();
        seekTimer.Interval = TimeSpan.FromMilliseconds(65);
        seekTimer.IsRepeating = false;
        seekTimer.Tick += (_, _) => SeekRequested?.Invoke();
        ActualThemeChanged += (_, _) => RefreshFileBrush();
        RfSeek.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => SetPointerDown(true)), true);
        var end = new PointerEventHandler((_, _) => SetPointerDown(false));
        RfSeek.AddHandler(PointerReleasedEvent, end, true);
        RfSeek.AddHandler(PointerCanceledEvent, end, true);
        RfSeek.AddHandler(PointerCaptureLostEvent, end, true);
    }

    internal bool PointerDown { get; private set; }
    internal bool SeekPending => seekTimer.IsRunning;
    internal event Action? SeekRequested;

    private void SetPointerDown(bool down)
    {
        if (PointerDown == down) return;
        PointerDown = down;
        if (!down && SeekPending)
        {
            CancelPendingSeek();
            SeekRequested?.Invoke();
        }
    }

    internal void RequestSeek()
    {
        CancelPendingSeek();
        if (PointerDown) seekTimer.Start();
        else SeekRequested?.Invoke();
    }

    internal void CancelPendingSeek() => seekTimer.Stop();

    private bool hasFile;

    private void RefreshFileBrush() =>
        RfPlaybackName.Foreground = StudioBrushes.Resolve(this, hasFile ? "StudioTextPrimaryBrush" : "StudioTextSecondaryBrush");

    internal void ShowFile(string? path, Func<string, string> label)
    {
        RfPlaybackName.Text = path == null ? label("RfPlaybackDropHint") : System.IO.Path.GetFileName(path);
        hasFile = path != null;
        RefreshFileBrush();
        AutomationProperties.SetName(RfSeek, label("RfPlayback"));
    }

    public Microsoft.UI.Xaml.UIElement? Detail
    {
        get => DetailSlot.Content as Microsoft.UI.Xaml.UIElement;
        set => DetailSlot.Content = value;
    }

    internal bool UpdatingPosition { get; private set; }

    internal void ShowPosition(RfPlaybackFile? file, long sample, bool force)
    {
        double maximum = file?.DurationSeconds ?? 1;
        double seconds = file?.SecondsAt(sample) ?? 0;
        UpdatingPosition = true;
        try
        {
            if (RfSeek.Maximum != maximum) RfSeek.Maximum = maximum;
            if (force || (!PointerDown && !SeekPending && Math.Abs(RfSeek.Value - seconds) >= 0.01))
                RfSeek.Value = seconds;
        }
        finally { UpdatingPosition = false; }
    }

    internal Slider Seek => RfSeek;
}
