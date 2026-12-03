namespace CaptureRack.Monitoring.Session;

public sealed class FullscreenBarState
{
    public bool Active { get; private set; }
    public bool Visible { get; private set; }
    public bool Hovered { get; private set; }
    public bool KeyboardFocused { get; private set; }
    public bool CanExpire => Active && Visible && !Hovered && !KeyboardFocused;

    public void SetActive(bool active)
    {
        Active = Visible = active;
        Hovered = KeyboardFocused = false;
    }

    public void Wake() => Visible = Active;
    public void Hover(bool value) { Hovered = value; if (value) Wake(); }
    public void Focus(bool value) { KeyboardFocused = value; if (value) Wake(); }
    public void Expire() { if (CanExpire) Visible = false; }
    public void Touch() { KeyboardFocused = false; if (Active) Visible = !Visible; }
}
