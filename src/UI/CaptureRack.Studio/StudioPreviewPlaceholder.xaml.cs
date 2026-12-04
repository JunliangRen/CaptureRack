using CaptureRack.Monitoring.Session;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CaptureRack.Studio;

public sealed partial class StudioPreviewPlaceholder : StackPanel
{
    private (string Title, string? Hint, string Action, string Language)? labels;

    public StudioPreviewPlaceholder() => InitializeComponent();

    internal void Present(PreviewPlaceholderState state, Func<string, string> translate, string language)
    {
        var next = (state.TitleKey, state.HintKey, state.ActionKey, language);
        if (labels != next)
        {
            labels = next;
            PreviewPlaceholderText.Text = translate(state.TitleKey);
            PreviewPlaceholderHint.Text = state.HintKey is { } hint ? translate(hint) : "";
            PlaceholderStartLabel.Text = translate(state.ActionKey);
            PlaceholderStartIcon.Glyph = state.ActionKey == "RfOpenFile" ? "\uE8E5" : "\uE768";
        }
        PlaceholderStartButton.IsEnabled = state.ShowAction;
        PlaceholderStartButton.Visibility = state.ShowAction ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(state.Visible, state.WaitingForFrame);
    }

    internal void SetStatus(bool visible, bool waiting)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        bool spin = visible && waiting;
        if (Visibility == visibility && PreviewPlaceholderSpinner.IsActive == spin) return;
        Visibility = visibility;
        PreviewPlaceholderSpinner.IsActive = spin;
        PreviewPlaceholderSpinner.Visibility = spin ? Visibility.Visible : Visibility.Collapsed;
        PreviewPlaceholderIcon.Visibility = spin ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void UseFullscreenLayout()
    {
        PreviewPlaceholderText.MaxWidth = 360;
        PreviewPlaceholderHint.Visibility = PlaceholderStartButton.Visibility = Visibility.Collapsed;
    }
}
