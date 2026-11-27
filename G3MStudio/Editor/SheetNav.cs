using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace G3MStudio.Editor;

/// <summary>
/// Free movement over a big picture: the pan button (the middle one unless Settings > Image says otherwise) held and dragged scrolls the view, and while it is held
/// nothing under the pointer reacts, so a sheet can be crossed with no hints, outlines or clicks on the way.
/// </summary>
public static class SheetNav
{
    /// <summary>"Mouse3" (middle), "Mouse4" (back) or "Mouse5" (forward); set from the settings.</summary>
    public static string PanButton { get; set; } = "Mouse3";

    /// <summary>The style class of a view the pan button moves; a press of that button over one pans and does not run the command bound to the button.</summary>
    public const string PanClass = "pans";

    /// <summary>True for a press of the pan button over a view it moves.</summary>
    internal static bool Takes(PointerPressedEventArgs e) =>
        IsPan(e) && e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<StyledElement>().Any(v => v.Classes.Contains(PanClass));

    private static MouseButton Button => PanButton switch
    {
        "Mouse4" => MouseButton.XButton1,
        "Mouse5" => MouseButton.XButton2,
        _ => MouseButton.Middle,
    };

    internal static bool IsPan(PointerPressedEventArgs e) =>
        e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(null).Properties.PointerUpdateKind == (PanButton switch
        {
            "Mouse4" => PointerUpdateKind.XButton1Pressed,
            "Mouse5" => PointerUpdateKind.XButton2Pressed,
            _ => PointerUpdateKind.MiddleButtonPressed,
        });

    /// <summary>
    /// Makes the pan button drag the view of <paramref name="scroll"/>. <paramref name="panning"/> is called with true when a pan starts and false when it ends; the view
    /// hides its hover outline then. The handlers tunnel, so the picture under the pointer never sees the press.
    /// </summary>
    public static void Attach(ScrollViewer scroll, Action<bool>? panning = null)
    {
        Point from = default;
        Vector start = default;
        var active = false;
        void End()
        {
            if (!active) return;
            active = false;
            scroll.Cursor = null;
            panning?.Invoke(false);
        }

        scroll.Classes.Add(PanClass);
        scroll.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!IsPan(e)) return;
            (active, from, start) = (true, e.GetPosition(scroll), scroll.Offset);
            scroll.Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(scroll);
            panning?.Invoke(true);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!active) return;
            var at = e.GetPosition(scroll);
            scroll.Offset = new Vector(Math.Max(0, start.X - (at.X - from.X)), Math.Max(0, start.Y - (at.Y - from.Y)));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            // Only the pan button ends the pan: another button pressed and let go meanwhile does not.
            if (!active || e.InitialPressMouseButton != Button) return;
            e.Pointer.Capture(null);
            End();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        scroll.PointerCaptureLost += (_, _) => End();
    }
}
