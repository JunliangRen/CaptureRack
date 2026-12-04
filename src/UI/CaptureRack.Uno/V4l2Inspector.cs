using CaptureRack.Camera;
using CaptureRack.Camera.Linux;
using CaptureRack.Monitoring.Session;
using CaptureRack.Studio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Uno;

internal sealed partial class V4l2Inspector : IDisposable
{
    internal StudioCameraSourceCard Card { get; } = new();
    private CancellationTokenSource? operation;
    private CameraProbe? probe;
    private CameraMode? selected;
    private bool updating;
    private bool disposed;
    private string? language;
    private string? noticeKey;
    private string? detail;
    private CameraNodeError[] discoveryErrors = [];

    internal V4l2Inspector()
    {
        Localize();
        Card.RefreshButton.Click += (_, _) => Refresh();
        Card.DevicePicker.SelectionChanged += (_, _) =>
        {
            if (!updating && !disposed) _ = LoadAsync(false);
        };
        Card.FormatChanged += (sender, _) =>
        {
            if (!updating && !disposed)
            {
                SelectFormat((ComboBox)sender);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    private string deviceDirectory = "/dev";

    internal void Refresh(string? directory = null)
    {
        if (directory != null) deviceDirectory = directory;
        _ = LoadAsync(true);
    }

    internal void Localize()
    {
        if (language == StudioLabels.Culture.Name) return;
        language = StudioLabels.Culture.Name;
        Card.ApplyLanguage(StudioLabels.Get, "V4l2CameraName");
        DisplayNotice();
        SelectFormat(null);
    }

    private void DisplayNotice()
    {
        Card.NoticeBanner.Visibility = noticeKey == null ? Visibility.Collapsed : Visibility.Visible;
        Card.NoticeTitle.Text = noticeKey == null ? "" : StudioLabels.Get(noticeKey);
        Card.NoticeMessage.Text = detail ?? "";
        Card.NoticeMessage.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectFormat(ComboBox? changed)
    {
        updating = true;
        try
        {
            if (probe == null || probe.Choices.Length == 0)
            {
                selected = null;
                Card.ReportedFormatText.Visibility = Visibility.Collapsed;
                Card.ClearFormats();
                Card.FormatPanel.Visibility = Visibility.Collapsed;
                return;
            }
            Card.FormatPanel.Visibility = Visibility.Visible;
            selected = Card.SelectFormats(probe.Choices, selected, changed, m => new CameraModeKey(
                (int?)m.Size?.Width, (int?)m.Size?.Height, m.Interval?.FramesPerSecond, m.Format.Encoding)).FirstOrDefault();
            ShowReportedFormat();
        }
        finally { updating = false; }
    }

    private void ShowReportedFormat()
    {
        var lines = new List<string>();
        static string Size(CameraSize s) => $"{s.Width} × {s.Height}";
        static string Interval(FrameInterval t) => $"{t.Numerator}/{t.Denominator} s";
        if (selected is { } mode)
        {
            var active = probe?.Active.FirstOrDefault(a => a.BufferType == mode.Format.BufferType);
            if (active != null)
            {
                var encoding = probe!.Choices.FirstOrDefault(m => m.Format.FourCc == active.FourCc)?.Format.Encoding;
                lines.Add($"{StudioLabels.Get("CameraCurrent")}: {Size(active.Size)} · {encoding ?? $"0x{active.FourCc:X8}"}" +
                    (active.Interval is { } t ? $" · {Interval(t)}" : ""));
            }
            if (mode.Size is { } size && mode.Format.Sizes.FirstOrDefault(r => r.Minimum != r.Maximum && r.Contains(size)) is { } sizes)
                lines.Add($"{StudioLabels.Get("DsResolution")}: {Size(sizes.Minimum)} – {Size(sizes.Maximum)} ({StudioLabels.Get("CameraStep")} {Size(sizes.Step)})");
            if (mode.IntervalRange is { } rates)
                lines.Add($"{StudioLabels.Get("CameraInterval")}: {Interval(rates.Minimum)} – {Interval(rates.Maximum)}" +
                    (rates.Step is { } step ? $" ({StudioLabels.Get("CameraStep")} {Interval(step)})" : ""));
        }
        Card.ReportedFormatText.Text = string.Join(Environment.NewLine, lines);
        Card.ReportedFormatText.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadAsync(bool refresh)
    {
        if (disposed || !OperatingSystem.IsLinux()) return;
        operation?.Cancel();
        using var pending = new CancellationTokenSource();
        operation = pending;
        var token = pending.Token;
        var previous = Card.DevicePicker.SelectedItem as CameraNode;
        var previousMode = refresh ? selected : null;
        probe = null;
        selected = null;
        noticeKey = detail = null;
        DisplayNotice();
        SelectFormat(null);
        Card.BusyBar.Visibility = Visibility.Visible;
        try
        {
            if (refresh)
            {
                var found = await Task.Run(() => OperatingSystem.IsLinux() ? V4l2Camera.Discover(deviceDirectory, token) : throw new PlatformNotSupportedException(), token);
                token.ThrowIfCancellationRequested();
                discoveryErrors = found.Errors;
                updating = true;
                try
                {
                    Card.DevicePicker.ItemsSource = found.Devices;
                    Card.DevicePicker.SelectedItem = found.Devices.FirstOrDefault(d => d == previous) ?? found.Devices.FirstOrDefault();
                }
                finally { updating = false; }
            }
            if (Card.DevicePicker.SelectedItem is CameraNode device)
            {
                var result = await Task.Run(() =>
                {
                    if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
                    using var camera = V4l2Camera.OpenCaptureNode(device.Path) ?? throw new IOException(device.Path);
                    return camera.Probe(token);
                }, token);
                // A superseded probe must never replace the selected device's formats.
                token.ThrowIfCancellationRequested();
                probe = result;
                selected = previous?.Path == device.Path && previousMode != null
                    ? probe.Choices.FirstOrDefault(m => m.Size == previousMode.Size && m.Interval == previousMode.Interval &&
                        m.Format.FourCc == previousMode.Format.FourCc && m.Format.BufferType == previousMode.Format.BufferType)
                    : null;
                selected ??= probe.Choices.FirstOrDefault(m => probe.Active.Any(a =>
                    m.Format.BufferType == a.BufferType && m.Format.FourCc == a.FourCc && m.Size == a.Size && m.Interval == a.Interval));
                SelectFormat(null);
            }
            else noticeKey = "V4l2NoDevices";
            if (discoveryErrors.Length > 0)
            {
                noticeKey = "CameraInspectionFailed";
                detail = string.Join(Environment.NewLine, discoveryErrors.Select(e => e.Path + " · " + e.Message));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            noticeKey = "CameraInspectionFailed";
            detail = error.Message;
        }
        finally
        {
            if (ReferenceEquals(operation, pending))
            {
                operation = null;
                Card.BusyBar.Visibility = Visibility.Collapsed;
                DisplayNotice();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose()
    {
        disposed = true;
        operation?.Cancel();
        operation = null;
    }
}
