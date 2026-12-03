namespace CaptureRack.Monitoring.Session;

public enum RfSourceKind { None, File, Domesday, Rtl }

public readonly record struct RfInspectorPresentation(RfSourceKind Source, bool HasFile)
{
    public bool FilePicker => Source == RfSourceKind.File;
    public bool FileRate => FilePicker && HasFile;
    public bool CaptureTuning => Source is RfSourceKind.Domesday or RfSourceKind.Rtl;
}
