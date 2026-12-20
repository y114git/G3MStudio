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
public sealed class TouchNav
{
    private const double Slop = 6;
    private const ulong TapMs = 300;

    private readonly Control _view;
    private readonly Action<double, Point> _zoom;
    private readonly Action<Vector> _pan;
    private readonly Action? _started;
    private readonly Action<int>? _tapped;
    private readonly bool _hold;
    private readonly Dictionary<int, (IPointer Pointer, Point At, Point From)> _touches = [];
    private bool _gesture, _lettingGo, _replaying, _moved;
    private int _fingers;
    private ulong _since;
    private double _spread;
    private Point _middle;
    private PointerPressedEventArgs? _held;

    private TouchNav(Control view, Action<double, Point> zoom, Action<Vector> pan, Action? started, Action<int>? tapped, bool hold) =>
        (_view, _zoom, _pan, _started, _tapped, _hold) = (view, zoom, pan, started, tapped, hold);

    /// <param name="view">The view the fingers are on; positions are in its coordinates.</param>
    /// <param name="zoom">Called with the change of scale since the last move and the point (in <paramref name="view"/>) it happens around.</param>
    /// <param name="pan">Called with how far the middle of the fingers moved.</param>
    /// <param name="started">Called when a second finger lands.</param>
    /// <param name="tapped">Called with the number of fingers when two or more touch and lift together without moving.</param>
    /// <param name="hold">
    /// Keeps a first finger from the view until it moves a little or lifts, so a second finger landing first makes a pinch and the view
    /// never starts a stroke, a new point or a drag.
    /// </param>
    public static void Attach(Control view, Action<double, Point> zoom, Action<Vector> pan, Action? started = null, Action<int>? tapped = null, bool hold = false)
    {
        var nav = new TouchNav(view, zoom, pan, started, tapped, hold);
        view.AddHandler(InputElement.PointerPressedEvent, (_, e) => nav.Pressed(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerMovedEvent, (_, e) => nav.Moved(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerReleasedEvent, (_, e) => nav.Released(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) => { if (!nav._lettingGo && !nav._replaying) nav.Forget(e.Pointer.Id); }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void Pressed(PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || _replaying) return;
        var at = e.GetPosition(_view);
        _touches[e.Pointer.Id] = (e.Pointer, at, at);
        if (_touches.Count == 1 && !_gesture)
        {
            _since = e.Timestamp;
            _moved = false;
            if (!_hold) return;
            _held = e;
            e.Pointer.Capture(_view);
            e.Handled = true;
            return;
        }

        e.Handled = true;
        Measure();
        _fingers = Math.Max(_fingers, _touches.Count);
        if (_gesture)
        {
            LetGo();
            return;
        }

        _gesture = true;
        _fingers = _touches.Count;
        _held = null;
        LetGo();
        _started?.Invoke();
    }

    // The capture of the first finger goes, so the view ends its drag or stroke as it does for any lost capture. Then the view itself holds
    // every finger, so one that slides off it and lifts there still ends the gesture.
    private void LetGo()
    {
        _lettingGo = true;
        try
        {
            foreach (var (pointer, _, _) in _touches.Values)
            {
                if (pointer.Captured is Visual captured && captured != _view && !_view.IsVisualAncestorOf(captured)) continue;
                pointer.Capture(null);
                pointer.Capture(_view);
            }
        }
        finally
        {
            _lettingGo = false;
        }
    }

    private void Moved(PointerEventArgs e)
    {
        if (!_touches.TryGetValue(e.Pointer.Id, out var touch)) return;
        var at = e.GetPosition(_view);
        _touches[e.Pointer.Id] = touch with { At = at };
        _moved |= Point.Distance(touch.From, at) >= Slop; // a finger that moved before the others landed makes no tap either
        if (_held?.Pointer.Id == e.Pointer.Id)
        {
            if (Point.Distance(_held.GetPosition(_view), at) < Slop) e.Handled = true;
            else Replay();
            return;
        }

        if (!_gesture) return;
        e.Handled = true;
        if (_touches.Count < 2) return;
        var (spread, middle) = (_spread, _middle);
        Measure();
        // Moving first and then scaling about the new middle keeps the point that was under the fingers under them.
        _pan(_middle - middle);
        if (spread > 1 && _spread > 1) _zoom(_spread / spread, _middle);
    }

    private void Released(PointerReleasedEventArgs e)
    {
        if (!_touches.ContainsKey(e.Pointer.Id)) return;
        if (_held?.Pointer.Id == e.Pointer.Id) Replay();
        else if (_gesture) e.Handled = true;
        var gesture = _gesture;
        Forget(e.Pointer.Id);
        // Two or three fingers that touch and lift at once, without moving, are a tap: the drawing apps' undo and redo.
        if (gesture && _touches.Count == 0 && !_moved && e.Timestamp - _since <= TapMs) _tapped?.Invoke(_fingers);
    }

    private void Measure()
    {
        var (a, b) = (_touches.Values.First().At, _touches.Values.Skip(1).First().At);
        (_spread, _middle) = (Point.Distance(a, b), new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
    }

    // The view gets the held press as it came, then the move or release that ended the wait.
    private void Replay()
    {
        if (_held is not { } press || TopLevel.GetTopLevel(_view) is not { } root) return;
        _held = null;
        _replaying = true;
        try
        {
            (press.Source as Interactive ?? _view).RaiseEvent(new PointerPressedEventArgs(press.Source, press.Pointer, root, press.GetPosition(root), press.Timestamp, press.GetCurrentPoint(null).Properties, press.KeyModifiers, press.ClickCount));
        }
        finally
        {
            _replaying = false;
        }
    }

    private void Forget(int id)
    {
        _touches.Remove(id);
        if (_held?.Pointer.Id == id) _held = null;
        if (_touches.Count == 0) _gesture = false;
        else if (_touches.Count >= 2) Measure(); // the fingers left start a fresh measure, so nothing jumps
    }
}
