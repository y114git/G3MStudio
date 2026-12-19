using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace G3MStudio.Mobile;

/// <summary>
/// Touch in a menu: a drag scrolls the list and only a tap picks an item. A menu taller than the screen otherwise moved only by its arrows,
/// and lifting the finger after a swipe picked whatever item was under it.
/// </summary>
internal static class MenuTouch
{
    // About the slop of a tap on a phone, in device-independent pixels.
    private const double Slop = 12;

    private static Point _start;
    private static double _lastY;
    private static bool _pressed;
    private static bool _dragged;

    public static void Use()
    {
        InputElement.PointerPressedEvent.AddClassHandler<MenuItem>((_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch) return;
            _start = e.GetPosition(null);
            _lastY = _start.Y;
            (_pressed, _dragged) = (true, false);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        InputElement.PointerMovedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            // The menu bar item the popup belongs to sees the event too; only the item in the list scrolls it.
            if (!_pressed || e.Pointer.Type != PointerType.Touch || item.FindAncestorOfType<ScrollViewer>() is not { } list) return;
            var at = e.GetPosition(null);
            if (!_dragged && Math.Abs(at.Y - _start.Y) + Math.Abs(at.X - _start.X) < Slop) return;
            _dragged = true;
            list.Offset = list.Offset.WithY(list.Offset.Y - (at.Y - _lastY));
            _lastY = at.Y;
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        InputElement.PointerReleasedEvent.AddClassHandler<MenuItem>((_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch) return;
            if (_dragged) e.Handled = true;
            _pressed = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
}
