using Avalonia.Controls;
using Avalonia.Input;

namespace G3MStudio.Editor;

internal static class CanvasDrag
{
    // Escape takes the same path as losing the pointer to another window.
    public static void CaptureDrag(this Control canvas, IPointer pointer)
    {
        canvas.Focus();
        canvas.KeyDown += Escape;
        canvas.PointerCaptureLost += End;
        pointer.Capture(canvas);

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
