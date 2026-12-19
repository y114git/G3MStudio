using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace G3MStudio.Editor;

/// <summary>
/// Ctrl+wheel zooms a view that sits in a scroll viewer, wherever the scroll position is. The handler tunnels, so the viewer
/// never sees the event and cannot scroll first (a bubbling handler lost to the viewer unless it was at its limit). A pinch zooms the same way.
/// </summary>
public static class ZoomWheel
{
    /// <summary>
    /// Calls <paramref name="zoom"/> once per wheel notch with +1 or -1 and keeps the content point under the pointer in place.
    /// The call returns false when it did not zoom (already at a limit); the wheel still does not scroll.
    /// </summary>
    public static void Attach(Control host, Func<int, bool> zoom)
    {
        var rest = 0.0; // touch pads send small deltas: they add up to a notch
        host.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            rest += e.Delta.Y;
            var steps = (int)rest;
            rest -= steps;
            var scroll = host as ScrollViewer;
            var content = scroll?.Content as Control;
            var before = content?.Bounds.Size ?? default;
            var anchor = content is null ? default : e.GetPosition(content);
            var inView = e.GetPosition(host);
            var used = false;
            for (; steps != 0; steps -= Math.Sign(steps)) used |= zoom(Math.Sign(steps));
            e.Handled = true; // Ctrl+wheel never scrolls, zoomed or not
            if (!used || scroll is null || content is null || before.Width <= 0 || before.Height <= 0) return;
            scroll.UpdateLayout();
            var after = content.Bounds.Size;
            scroll.Offset = new Vector(anchor.X * after.Width / before.Width - inView.X, anchor.Y * after.Height / before.Height - inView.Y);
        }, RoutingStrategies.Tunnel);

        // A pinch steps the zoom each time the fingers have spread or closed by a quarter; two fingers moving together scroll.
        var spread = 1.0;
        TouchNav.Attach(host, (scale, _) =>
        {
            spread *= scale;
            for (; spread >= 1.25; spread /= 1.25) zoom(1);
            for (; spread <= 0.8; spread /= 0.8) zoom(-1);
        }, by => { if (host is ScrollViewer scroll) scroll.Offset -= by; }, () => spread = 1);
    }
}
