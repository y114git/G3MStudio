using Avalonia.Controls;
using Avalonia.Input;

namespace G3MStudio.Editor;

internal static class CanvasDrag
{
    private const double TouchReach = 16;

    /// <summary>How near in screen pixels a press must be to grab a handle: a finger needs more room than the mouse.</summary>
    public static double Reach(this PointerEventArgs e, double mouse) => e.Pointer.Type == PointerType.Touch ? Math.Max(mouse, TouchReach) : mouse;

    /// <summary>Keeps the pointer for a drag. Without this a scroll area around the view takes a finger as soon as it moves, and the drag is cancelled.</summary>
    public static void Hold(this PointerPressedEventArgs e, InputElement view)
    {
        e.Pointer.Capture(view);
        e.PreventGestureRecognition();
    }

    // With scrolls, a finger that moves scrolls the area around the view, which ends the drag. Escape takes the same path as losing the pointer to another window.
    public static void CaptureDrag(this Control canvas, PointerPressedEventArgs press, bool scrolls = false)
    {
        var pointer = press.Pointer;
        canvas.Focus();
        canvas.KeyDown += Escape;
        canvas.PointerCaptureLost += End;
        if (scrolls) pointer.Capture(canvas);
        else press.Hold(canvas);

        void Escape(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            pointer.Capture(null);
        }

        void End(object? sender, PointerCaptureLostEventArgs e)
        {
            canvas.KeyDown -= Escape;
            canvas.PointerCaptureLost -= End;
        }
    }
}
