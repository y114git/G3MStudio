using Avalonia;
using Avalonia.Input;

namespace G3MStudio.Editor;

/// <summary>
/// One reading of a wheel event for the views that pan themselves: the horizontal wheel or a touch pad swipe pans sideways, the
/// vertical one pans up and down, a diagonal swipe does both. The delta keeps the direction the system gives (natural scrolling).
/// </summary>
public static class WheelPan
{
    /// <summary>Pixels of content per wheel notch.</summary>
    public const double Step = 48;

    /// <summary>
    /// The pan in notches. Shift turns the vertical wheel into a sideways pan and leaves a horizontal one as it is, so it never inverts.
    /// </summary>
    public static Vector Of(PointerWheelEventArgs e) =>
        e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? new Vector(e.Delta.X + e.Delta.Y, 0) : e.Delta;
}
