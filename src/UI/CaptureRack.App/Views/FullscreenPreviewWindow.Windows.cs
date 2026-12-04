using System.Numerics;
using System.Runtime.InteropServices;
using CaptureRack.App.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace CaptureRack.App.Views;

internal sealed partial class FullscreenPreviewWindow
{
    partial void SetSurfaceCenter(double width, double height) =>
        PreviewSurface.CenterPoint = new Vector3((float)(width / 2), (float)(height / 2), 0f);

    partial void AnimateTally(bool active)
    {
        var animationsEnabled = StudioFeedback.AnimationsEnabled;
        var dotVisual = ElementCompositionPreview.GetElementVisual(RecTally.RecTallyDot);
        dotVisual.StopAnimation(nameof(Visual.Opacity));
        dotVisual.Opacity = 1f;
        if (active && animationsEnabled)
        {
            var pulse = dotVisual.Compositor.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, 1f);
            pulse.InsertKeyFrame(1f, 0.30f);
            pulse.Duration = TimeSpan.FromMilliseconds(850);
            pulse.Direction = Microsoft.UI.Composition.AnimationDirection.Alternate;
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            dotVisual.StartAnimation(nameof(Visual.Opacity), pulse);
        }

        var bars = new[] { (RecTally.RecBar1, 460, 0), (RecTally.RecBar2, 580, 150), (RecTally.RecBar3, 410, 290) };
        foreach (var (bar, durationMs, delayMs) in bars)
        {
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            visual.StopAnimation("Scale.Y");
            visual.CenterPoint = new Vector3(1f, 10f, 0f);
            visual.Scale = Vector3.One;
            if (!active || !animationsEnabled)
                continue;

            var bounce = visual.Compositor.CreateScalarKeyFrameAnimation();
            bounce.InsertKeyFrame(0f, 0.25f);
            bounce.InsertKeyFrame(0.5f, 1.0f);
            bounce.InsertKeyFrame(1f, 0.35f);
            bounce.Duration = TimeSpan.FromMilliseconds(durationMs);
            bounce.DelayTime = TimeSpan.FromMilliseconds(delayMs);
            bounce.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale.Y", bounce);
        }
    }

    private readonly ScalarTransition miniBarFade = new() { Duration = TimeSpan.FromMilliseconds(60) };
    private readonly Vector3Transition miniBarSlide = new() { Duration = TimeSpan.FromMilliseconds(60), Components = Vector3TransitionComponents.Y };
    public Microsoft.UI.DisplayId TargetDisplayId { get; private set; }

    public FullscreenPreviewWindow(DisplayArea targetDisplay)
    {
        InitializeControls();
        MiniBar.Translation = new Vector3(0f, 6f, 0f);
        TargetDisplayId = targetDisplay.DisplayId;
        MiniBar.Attach(RootCanvas, UpdateMiniBarVisibility);
        ConfigureBorderlessFullscreen(targetDisplay.OuterBounds);
    }

    public void MoveToDisplay(DisplayArea targetDisplay)
    {
        TargetDisplayId = targetDisplay.DisplayId;
        PreviewSurface.Opacity = 1;
        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        AppWindow.MoveAndResize(targetDisplay.OuterBounds);
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        UpdateSurfaceLayout();
        MiniBar.SetActive(true);
    }

    private void ConfigureBorderlessFullscreen(RectInt32 bounds)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        const int dwmwaTransitionsForceDisabled = 3;
        var disableTransitions = 1;
        _ = DwmSetWindowAttribute(hwnd, dwmwaTransitionsForceDisabled, ref disableTransitions, sizeof(int));

        AppWindow.MoveAndResize(bounds);
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private void UpdateMiniBarVisibility(bool miniBarVisible)
    {
        var opacity = miniBarVisible ? 1 : 0;
        var targetTranslation = miniBarVisible ? Vector3.Zero : new Vector3(0f, 6f, 0f);
        if (MiniBar.Opacity != opacity)
        {
            var animate = StudioFeedback.AnimationsEnabled;
            MiniBar.OpacityTransition = animate ? miniBarFade : null;
            MiniBar.TranslationTransition = animate ? miniBarSlide : null;
            MiniBar.Opacity = opacity;
            MiniBar.Translation = targetTranslation;
        }
    }

    private void RootCanvas_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        PreviewFullscreenGesture.Complete(RootCanvas, e, () => ExitRequested?.Invoke(this, EventArgs.Empty));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
