using CaptureRack.Monitoring.Session;

namespace CaptureRack.App.Views;

public sealed partial class PlannedBackendInspectorView
{
    public void Bind(CaptureSourceDescriptor descriptor, Func<string, string> localize) =>
        Bind(new StudioSource(descriptor.BackendId, descriptor.DisplayNameKey, descriptor.SubtitleKey, descriptor.IconGlyph, StudioSourceSupport.Planned),
            localize, "SourceStatusPlanned", "PlannedInspectorHint");
}
