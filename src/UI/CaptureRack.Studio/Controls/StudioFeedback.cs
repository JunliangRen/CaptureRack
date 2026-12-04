using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace CaptureRack.App.Controls;

internal static class StudioFeedback
{
    private static readonly UISettings UiSettings = new();
    private static readonly ConditionalWeakTable<FontIcon, FlashState> ActiveFlashes = [];

    public static bool AnimationsEnabled => UiSettings.AnimationsEnabled;

    internal static void SetRecordingOpacity(UIElement element, bool animate, float from, float to, int milliseconds)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.Opacity = 1f;
        if (!animate) return;
        var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0f, from);
        pulse.InsertKeyFrame(.5f, to);
        pulse.InsertKeyFrame(1f, from);
        pulse.Duration = TimeSpan.FromMilliseconds(2 * milliseconds);
        pulse.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation(nameof(Visual.Opacity), pulse);
    }

    public static void AnimateChevron(FontIcon chevron, bool expanded)
    {
        var visual = ElementCompositionPreview.GetElementVisual(chevron);
        var halfWidth = (float)(chevron.ActualWidth > 0 ? chevron.ActualWidth / 2 : chevron.FontSize / 2);
        var halfHeight = (float)(chevron.ActualHeight > 0 ? chevron.ActualHeight / 2 : chevron.FontSize / 2);
        visual.CenterPoint = new Vector3(halfWidth, halfHeight, 0f);
        visual.StopAnimation(nameof(Visual.RotationAngleInDegrees));
        visual.RotationAngleInDegrees = expanded ? 180f : 0f;
    }

    public static void PulseElement(UIElement element, int durationMs = 280)
    {
        if (!AnimationsEnabled)
            return;

        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var pulse = compositor.CreateScalarKeyFrameAnimation();
        pulse.Target = nameof(UIElement.Opacity);
        pulse.InsertKeyFrame(0f, 1f);
        pulse.InsertKeyFrame(0.35f, 0.58f);
        pulse.InsertKeyFrame(1f, 1f);
        pulse.Duration = TimeSpan.FromMilliseconds(durationMs);
        element.StartAnimation(pulse);
    }

    public static async void FlashCopied(FontIcon icon, string originalGlyph, TextBlock? label = null,
        string? copiedLabel = null, Func<string>? getOriginalLabel = null, FrameworkElement? themeRoot = null)
    {
        FlashState state;
        if (ActiveFlashes.TryGetValue(icon, out var existing))
        {
            existing.Cancellation.Cancel();
            existing.Cancellation.Dispose();
            state = existing with { Cancellation = new CancellationTokenSource() };
            ActiveFlashes.AddOrUpdate(icon, state);
        }
        else
        {
            var localForeground = icon.ReadLocalValue(IconElement.ForegroundProperty);
            state = new FlashState(
                new CancellationTokenSource(),
                HasLocalForeground: localForeground != DependencyProperty.UnsetValue,
                LocalForeground: localForeground as Brush);
            ActiveFlashes.AddOrUpdate(icon, state);
        }

        var token = state.Cancellation.Token;
        icon.Glyph = "\uE73E";
        if (themeRoot is not null)
            icon.Foreground = StudioBrushes.Resolve(themeRoot, "StudioSignalLockBrush");
        if (label is not null && copiedLabel is not null)
            label.Text = copiedLabel;

        try
        {
            await Task.Delay(1100, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
            return;

        ActiveFlashes.Remove(icon);
        state.Cancellation.Dispose();

        try
        {
            if (icon.DispatcherQueue?.HasThreadAccess != true)
                return;

            icon.Glyph = originalGlyph;
            if (state.HasLocalForeground)
                icon.Foreground = state.LocalForeground!;
            else
                icon.ClearValue(IconElement.ForegroundProperty);

            if (label is not null && getOriginalLabel is not null && label.Text == copiedLabel)
                label.Text = getOriginalLabel();
        }
        catch (COMException)
        {
        }
    }

    private sealed record FlashState(CancellationTokenSource Cancellation, bool HasLocalForeground, Brush? LocalForeground);
}
