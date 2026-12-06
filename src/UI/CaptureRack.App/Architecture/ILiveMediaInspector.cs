namespace CaptureRack.App;

internal interface ILiveMediaInspector : Studio.IStudioMediaInput
{
    bool HasOpenDropdown { get; }
}
