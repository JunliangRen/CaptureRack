using CaptureRack.Monitoring.Session;

namespace CaptureRack.App.Views;

public sealed partial class PlannedBackendStageView
{
    partial void ShowCopiedFeedback() => Controls.StudioFeedback.FlashCopied(CopyCliIcon, "\uE8C8", themeRoot: this);

    public void Bind(CaptureSourceDescriptor descriptor, Func<string, string> localize) =>
        Bind(new StudioSource(descriptor.BackendId, descriptor.DisplayNameKey, descriptor.SubtitleKey, descriptor.IconGlyph, StudioSourceSupport.Planned),
            localize, "SourceStatusPlanned", descriptor.Capabilities, descriptor.CliCommandHint, "PlannedBackendStageNotice", "SwitchBackToDeckLink");
}
