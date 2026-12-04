namespace CaptureRack.Camera;

public sealed record CameraPropertyChoice(int Value, string Label, bool Localize = false);

public sealed record CameraProperty(string Id, int Minimum, int Maximum, int Step, int? DefaultValue, int Value,
    bool SupportsAuto, bool SupportsManual, bool AutoSelected)
{
    public CameraPropertyChoice[]? Choices { get; init; }
    public bool IsToggle { get; init; }

    public bool AcceptsManualValue(int value) =>
        SupportsManual && value >= Minimum && value <= Maximum && Step > 0 && ((long)value - Minimum) % Step == 0 &&
        (Choices == null || Choices.Any(choice => choice.Value == value));

    public bool IsAutomatic => !SupportsManual || (SupportsAuto && AutoSelected);
    public bool IsDiscrete => Choices != null || IsToggle;
    public bool HasSelectableDefault => DefaultValue is { } value &&
        (Choices != null ? Choices.Any(choice => choice.Value == value) : !IsToggle || value is 0 or 1);
}

public sealed record CameraPropertyChange(string Id, int Value, bool Automatic);

public delegate CameraProperty[] CameraPropertyAccess(CameraPropertyChange? change, CancellationToken cancellation);
