using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using CaptureRack.Monitoring.Session;
using Windows.ApplicationModel.DataTransfer;

namespace CaptureRack.App.Views;

public sealed partial class PlannedBackendStageView : UserControl
{
    private string? cliCommand;

    public event EventHandler? SwitchToDeckLinkRequested;

    public PlannedBackendStageView() => InitializeComponent();

    internal void Bind(StudioSource source, Func<string, string> localize, string badgeKey, WorkspaceCapabilities caps, string? command, string noticeKey, string returnKey)
    {
        cliCommand = command;
        BackendIcon.Glyph = source.Icon;
        BackendTitle.Text = localize(source.Name);
        BackendSubtitle.Text = localize(source.Description);
        StatusBadgeText.Text = localize(badgeKey);
        CapabilitiesHeading.Text = localize("PlannedCapabilitiesHeading");
        CliHeading.Text = localize("PlannedCliHeading");
        PlannedNoticeText.Text = localize(noticeKey);
        SwitchToDeckLinkButton.Content = localize(returnKey);
        ToolTipService.SetToolTip(CopyCliButton, localize("PlannedCliHeading"));
        AutomationProperties.SetName(CopyCliButton, localize("PlannedCliHeading"));

        List<string> labels = [];
        if (caps.SupportsVideoPreview) labels.Add(localize("CapVideoPreview"));
        if (caps.SupportsVideoScopes) labels.Add(localize("ScopesTab"));
        if (caps.SupportsAudioMeters) labels.Add(localize("StereoMeter"));
        if (caps.SupportsAudioSpectrum) labels.Add(localize("SpectrumTab"));
        if (caps.SupportsEvents) labels.Add(localize("EventsTab"));
        if (caps.SupportsTransportControl) labels.Add(localize("CapTransportControl"));
        if (caps.SupportsStandaloneAudioOverlay) labels.Add(localize("CapAudioOverlay"));
        CapabilitiesList.ItemsSource = labels.ToArray();
        CapabilitiesCard.Visibility = labels.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(command))
        {
            CliCommandText.Text = command;
            CliHintCard.Visibility = Visibility.Visible;
        }
        else
        {
            CliHintCard.Visibility = Visibility.Collapsed;
        }
    }

    private void CopyCliButton_Click(object sender, RoutedEventArgs e)
    {
        if (cliCommand is not { Length: > 0 } command)
            return;

        var package = new DataPackage();
        package.SetText(command);
        Clipboard.SetContent(package);
        ShowCopiedFeedback();
    }

    partial void ShowCopiedFeedback();

    private void SwitchToDeckLinkButton_Click(object sender, RoutedEventArgs e) =>
        SwitchToDeckLinkRequested?.Invoke(this, EventArgs.Empty);
}
