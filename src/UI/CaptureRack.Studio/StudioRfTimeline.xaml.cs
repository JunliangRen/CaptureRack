using CaptureRack.App;
using CaptureRack.Monitoring.Session;
using CaptureRack.SignalCapture;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CaptureRack.Studio;

public sealed partial class StudioRfTimeline : StackPanel
{
    private readonly RfPlaybackSeek gesture = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer seekTimer;

    public StudioRfTimeline()
    {
        InitializeComponent();
        seekTimer = DispatcherQueue.CreateTimer();
        seekTimer.Interval = TimeSpan.FromMilliseconds(65);
        seekTimer.IsRepeating = false;
        seekTimer.Tick += (_, _) => FlushPendingSeek();
        RfSeek.ValueChanged += (_, args) =>
        {
            if (gesture.Move(args.NewValue, RfSeek.IsEnabled, updatingPosition) is not { } sample) return;
            seekTimer.Stop();
            CursorChanged?.Invoke(sample, args.NewValue);
            if (gesture.PointerDown) seekTimer.Start();
            else FlushPendingSeek();
        };
        ActualThemeChanged += (_, _) => RefreshFileBrush();
        RfSeek.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => SetPointerDown(true)), true);
        var end = new PointerEventHandler((_, _) => SetPointerDown(false));
        RfSeek.AddHandler(PointerReleasedEvent, end, true);
        RfSeek.AddHandler(PointerCanceledEvent, end, true);
        RfSeek.AddHandler(PointerCaptureLostEvent, end, true);
    }

    internal bool CanFollowReader => gesture.CanFollowReader;
    internal bool SeekPending => gesture.Pending;
    internal event Action<long, double>? CursorChanged;
    internal event Action<long>? SeekRequested;

    private void SetPointerDown(bool down)
    {
        if (down) gesture.BeginDrag();
        else
        {
            seekTimer.Stop();
            if (gesture.EndDrag() is { } sample) SeekRequested?.Invoke(sample);
        }
    }

    internal void FlushPendingSeek()
    {
        seekTimer.Stop();
        if (gesture.Commit() is { } sample) SeekRequested?.Invoke(sample);
    }

    internal void CancelPendingSeek()
    {
        seekTimer.Stop();
        gesture.Cancel();
    }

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

    private bool updatingPosition;

    internal void ShowPosition(RfPlaybackFile? file, long sample, bool force)
    {
        if (gesture.Bind(file)) seekTimer.Stop();
        double maximum = file?.DurationSeconds ?? 1;
        double seconds = file?.SecondsAt(sample) ?? 0;
        updatingPosition = true;
        try
        {
            if (RfSeek.Maximum != maximum) RfSeek.Maximum = maximum;
            if (force || (CanFollowReader && Math.Abs(RfSeek.Value - seconds) >= 0.01))
                RfSeek.Value = seconds;
        }
        finally { updatingPosition = false; }
    }

    internal Slider Seek => RfSeek;
}
