using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace G3MStudio.Editor;

/// <summary>
/// Two fingers on a view zoom it by how far they spread and move it with their middle; one finger is left to the view (to draw, select or drag).
/// The handlers tunnel: from the moment a second finger lands until the last one lifts, the view sees no touch at all, and the capture the first
/// finger took is let go, so the view drops what that finger began the way it does when another window takes the pointer.
/// </summary>
public static class TouchNav
{
    private const double Slop = 6;

    /// <param name="view">The view the fingers are on; positions are in its coordinates.</param>
    /// <param name="zoom">Called with the change of scale since the last move and the point (in <paramref name="view"/>) it happens around.</param>
    /// <param name="pan">Called with how far the middle of the fingers moved.</param>
    /// <param name="started">Called when a second finger lands.</param>
    /// <param name="hold">
    /// Keeps a first finger from the view until it moves a little or lifts, so a second finger landing first makes a pinch and the view
    /// never starts a stroke, a new point or a drag.
    /// </param>
    public static void Attach(Control view, Action<double, Point> zoom, Action<Vector> pan, Action? started = null, bool hold = false)
    {
        var touches = new Dictionary<int, (IPointer Pointer, Point At)>();
        var (gesture, letGo, replaying) = (false, false, false);
        var (spread, middle) = (0.0, default(Point));
        PointerPressedEventArgs? held = null;

        void Measure()
        {
            var (a, b) = (touches.Values.First().At, touches.Values.Skip(1).First().At);
            (spread, middle) = (Point.Distance(a, b), new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
        }

        // The view gets the held press as it came, then the move or release that ended the wait.
        void Replay()
        {
            if (held is not { } press || TopLevel.GetTopLevel(view) is not { } root) return;
            held = null;
            replaying = true;
            try
            {
                (press.Source as Interactive ?? view).RaiseEvent(new PointerPressedEventArgs(press.Source, press.Pointer, root, press.GetPosition(root), press.Timestamp, press.GetCurrentPoint(null).Properties, press.KeyModifiers, press.ClickCount));
            }
            finally
            {
                replaying = false;
            }
        }

        void Forget(int id)
        {
            touches.Remove(id);
            if (held?.Pointer.Id == id) held = null;
            if (touches.Count == 0) gesture = false;
            else if (touches.Count >= 2) Measure(); // the fingers left start a fresh measure, so nothing jumps
        }

        view.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch || replaying) return;
            touches[e.Pointer.Id] = (e.Pointer, e.GetPosition(view));
            if (touches.Count == 1 && !gesture)
            {
                if (!hold) return;
                held = e;
                e.Pointer.Capture(view);
                e.Handled = true;
                return;
            }

            e.Handled = true;
            Measure();
            if (gesture) return;
            gesture = true;
            held = null;
            letGo = true;
            try
            {
                foreach (var (pointer, _) in touches.Values)
                    if (pointer.Captured is Visual captured && (captured == view || view.IsVisualAncestorOf(captured))) pointer.Capture(null);
            }
            finally
            {
                letGo = false;
            }

            started?.Invoke();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        view.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!touches.TryGetValue(e.Pointer.Id, out var touch)) return;
            var at = e.GetPosition(view);
            touches[e.Pointer.Id] = touch with { At = at };
            if (held?.Pointer.Id == e.Pointer.Id)
            {
                if (Point.Distance(held.GetPosition(view), at) < Slop) e.Handled = true;
                else Replay();
                return;
            }

            if (!gesture) return;
            e.Handled = true;
            if (touches.Count < 2) return;
            var (wasSpread, wasMiddle) = (spread, middle);
            Measure();
            // Moving first and then scaling about the new middle keeps the point that was under the fingers under them.
            pan(middle - wasMiddle);
            if (wasSpread > 1 && spread > 1) zoom(spread / wasSpread, middle);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        view.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (!touches.ContainsKey(e.Pointer.Id)) return;
            if (held?.Pointer.Id == e.Pointer.Id) Replay();
            else if (gesture) e.Handled = true;
            Forget(e.Pointer.Id);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        view.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) =>
        {
            if (!letGo && !replaying) Forget(e.Pointer.Id);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }
}
