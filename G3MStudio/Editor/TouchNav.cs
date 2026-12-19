using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace G3MStudio.Editor;

/// <summary>
/// Two fingers on a view zoom it by how far they spread and move it with their middle; one finger is left to the view (to draw, select or drag).
/// The handlers tunnel, so while two fingers are down the view sees neither the second press nor any move.
/// </summary>
public static class TouchNav
{
    /// <param name="view">The view the fingers are on; positions are in its coordinates.</param>
    /// <param name="zoom">Called with the change of scale since the last move and the point (in <paramref name="view"/>) it happens around.</param>
    /// <param name="pan">Called with how far the middle of the two fingers moved.</param>
    /// <param name="started">Called when a second finger lands, so the view can drop what the first one began.</param>
    public static void Attach(Control view, Action<double, Point> zoom, Action<Vector> pan, Action? started = null)
    {
        var touches = new Dictionary<int, Point>();
        var (spread, middle) = (0.0, default(Point));

        (double Spread, Point Middle) Measure()
        {
            var (a, b) = (touches.Values.First(), touches.Values.Skip(1).First());
            return (Point.Distance(a, b), new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
        }

        view.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch) return;
            touches[e.Pointer.Id] = e.GetPosition(view);
            if (touches.Count != 2) return;
            (spread, middle) = Measure();
            e.Handled = true;
            started?.Invoke();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        view.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!touches.ContainsKey(e.Pointer.Id)) return;
            touches[e.Pointer.Id] = e.GetPosition(view);
            if (touches.Count < 2) return;
            e.Handled = true;
            var (nowSpread, nowMiddle) = Measure();
            // Moving first and then scaling about the new middle keeps the point that was under the fingers under them.
            pan(nowMiddle - middle);
            if (spread > 1 && nowSpread > 1) zoom(nowSpread / spread, nowMiddle);
            (spread, middle) = (nowSpread, nowMiddle);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        void Lift(PointerEventArgs e)
        {
            // The release of the second finger stays with the gesture; the first one's goes on, so the view ends what it began.
            if (touches.Remove(e.Pointer.Id) && touches.Count >= 1 && e is PointerReleasedEventArgs) e.Handled = true;
        }

        view.AddHandler(InputElement.PointerReleasedEvent, (_, e) => Lift(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) => touches.Remove(e.Pointer.Id), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }
}
