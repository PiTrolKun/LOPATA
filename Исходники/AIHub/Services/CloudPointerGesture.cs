namespace AIHub.Services;

/// <summary>A completed drag never becomes a click, even if the pointer returns to its origin.</summary>
public sealed class CloudPointerGesture
{
    private double _startX, _startY;
    private string? _tag;
    public bool IsPressed { get; private set; }
    public bool IsDrag { get; private set; }
    public void Begin(double x, double y, string? tag)
    { _startX = x; _startY = y; _tag = tag; IsPressed = true; IsDrag = false; }
    public void Move(double x, double y)
    {
        if (IsPressed && Math.Pow(x - _startX, 2) + Math.Pow(y - _startY, 2) >= 36) IsDrag = true;
    }
    public string? End(double x, double y, string? tag)
    {
        if (!IsPressed) return null;
        Move(x, y);
        var clicked = !IsDrag && tag == _tag ? _tag : null;
        Cancel(); return clicked;
    }
    public void Cancel() { IsPressed = false; IsDrag = false; _tag = null; }
}
