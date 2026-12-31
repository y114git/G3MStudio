using Avalonia;
using G3MStudio.Commands;
using Avalonia.Input;
using Avalonia.Media;
using G3MStudio.Core.Workspace;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Rooms;

/// <summary>Scale and rotate handles around the selected instances. A drag previews the result and reports one request on release, so it is one undo step.</summary>
public sealed partial class RoomView
{
    private const double HandleSize = 8;
    private const double RotateReach = 24;
    private const double AngleStep = 15;

    private Handle _handle;
    private RoomBox _boxStart;
    private double _angleStart;
    private double _turn;
    private Matrix? _transform;
    private (double Fx, double Fy, double Ax, double Ay)? _scaling;
    private List<(GameObject Instance, Placement Start)> _starts = [];

    public event Action<IReadOnlyList<(GameObject Instance, Placement To)>>? Transformed;

    /// <summary>The bounds of the selected instances in room pixels, or null when no instance is selected.</summary>
    public RoomBox? SelectionBox()
    {
        if (Scene is null) return null;
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        var any = false;
        foreach (var instance in _selection)
        {
            if (instance is not GameObject || Scene.BoundsOf(instance) is not { } r) continue;
            (left, top, right, bottom, any) = (Math.Min(left, r.Left), Math.Min(top, r.Top), Math.Max(right, r.Right), Math.Max(bottom, r.Bottom), true);
        }

        return any ? new RoomBox(left, top, right, bottom) : null;
    }

    private IEnumerable<(Handle Handle, Point At)> HandlePoints(RoomBox b)
    {
        yield return (Handle.TopLeft, new Point(b.Left, b.Top));
        yield return (Handle.Top, new Point(b.CenterX, b.Top));
        yield return (Handle.TopRight, new Point(b.Right, b.Top));
        yield return (Handle.Right, new Point(b.Right, b.CenterY));
        yield return (Handle.BottomRight, new Point(b.Right, b.Bottom));
        yield return (Handle.Bottom, new Point(b.CenterX, b.Bottom));
        yield return (Handle.BottomLeft, new Point(b.Left, b.Bottom));
        yield return (Handle.Left, new Point(b.Left, b.CenterY));
        yield return (Handle.Rotate, new Point(b.CenterX, b.Top - RotateReach / _zoom));
    }

    // turnBeside: a press beside a corner turns; off for Shift and Ctrl, which add to the selection there
    private Handle HandleAt(Point room, bool turnBeside = true, double within = HandleSize)
    {
        if (Tool != RoomTool.None || SelectionBox() is not { } box) return Handle.None;
        // a finger's wider reach shrinks on a small box, so its inside stays free to move it
        var reach = Math.Clamp(Math.Min(box.Width, box.Height) * _zoom / 4, HandleSize, within) / _zoom;
        var near = HandlePoints(box).Where(h => Math.Abs(room.X - h.At.X) <= reach && Math.Abs(room.Y - h.At.Y) <= reach)
            .OrderBy(h => (room.X - h.At.X) * (room.X - h.At.X) + (room.Y - h.At.Y) * (room.Y - h.At.Y)).ToList();
        if (near.Count > 0) return near[0].Handle;
        // just outside a corner turns the selection, so a turn does not need the small round handle; an element there still takes the click
        var outside = room.X < box.Left || room.X > box.Right || room.Y < box.Top || room.Y > box.Bottom;
        var turnReach = 3 * HandleSize / _zoom;
        var nearCorner = new[] { (box.Left, box.Top), (box.Right, box.Top), (box.Right, box.Bottom), (box.Left, box.Bottom) }
            .Any(c => Math.Abs(room.X - c.Item1) <= turnReach && Math.Abs(room.Y - c.Item2) <= turnReach);
        return turnBeside && outside && nearCorner && HitTest(room) is null ? Handle.Rotate : Handle.None;
    }

    // made on first use: a cursor needs the windowing platform, and the static drawing helpers of this class run without one
    private static Dictionary<Handle, Cursor> HandleCursors => field ??= new()
    {
        [Handle.TopLeft] = new Cursor(StandardCursorType.TopLeftCorner),
        [Handle.BottomRight] = new Cursor(StandardCursorType.BottomRightCorner),
        [Handle.TopRight] = new Cursor(StandardCursorType.TopRightCorner),
        [Handle.BottomLeft] = new Cursor(StandardCursorType.BottomLeftCorner),
        [Handle.Top] = new Cursor(StandardCursorType.SizeNorthSouth),
        [Handle.Bottom] = new Cursor(StandardCursorType.SizeNorthSouth),
        [Handle.Left] = new Cursor(StandardCursorType.SizeWestEast),
        [Handle.Right] = new Cursor(StandardCursorType.SizeWestEast),
        [Handle.Rotate] = new Cursor(StandardCursorType.Hand),
        [Handle.None] = new Cursor(StandardCursorType.SizeAll),
    };

    /// <summary>The pointer shows what a press does here: resize on a side or corner, turn outside a corner, move on a selected item.</summary>
    private void ShowCursorAt(Point room, object? hit, KeyModifiers modifiers)
    {
        var handle = HandleAt(room, (modifiers & (KeyModifiers.Shift | KeyModifiers.Control | Shortcuts.Command)) == 0);
        Cursor = handle != Handle.None || (Tool == RoomTool.None && hit is not null && _selection.Contains(hit)) ? HandleCursors[handle] : null;
    }

    /// <summary>Esc during a drag puts everything back where the drag started; true when there was a drag to cancel.</summary>
    private bool CancelDrag()
    {
        if (_handle == Handle.None && !_moving && _cameraDrag is null && _stroke is null && _paintSource is null && _marquee is null) return false;
        CancelCameraDrag();
        DropGestures();
        return true;
    }

    private void DropGestures()
    {
        (_handle, _transform, _scaling, _turn) = (Handle.None, null, null, 0);
        (_moving, _moveDelta, _marquee, _panFrom, _collapseTo) = (false, default, null, null, null);
        (_stroke, _paintSource, _paintPoints) = (null, null, []);
        IgnoreLocks = false;
        InvalidateVisual();
    }

    private bool BeginTransform(Point room, KeyModifiers modifiers, double within)
    {
        var handle = HandleAt(room, (modifiers & (KeyModifiers.Shift | KeyModifiers.Control | Shortcuts.Command)) == 0, within);
        if (handle == Handle.None || SelectionBox() is not { } box) return false;
        (_handle, _boxStart) = (handle, box);
        _starts = [.. _selection.OfType<GameObject>().Select(i => (i, new Placement(i.X, i.Y, i.ScaleX, i.ScaleY, i.Rotation)))];
        _angleStart = RoomTransform.AngleOf(box.CenterX, box.CenterY, room.X, room.Y);
        return true;
    }

    private void DragTransform(Point room, KeyModifiers modifiers)
    {
        var (shift, alt) = (modifiers.HasFlag(KeyModifiers.Shift), modifiers.HasFlag(KeyModifiers.Alt));
        if (_handle == Handle.Rotate)
        {
            var (cx, cy) = (_boxStart.CenterX, _boxStart.CenterY);
            var raw = RoomTransform.AngleOf(cx, cy, room.X, room.Y) - _angleStart;
            _turn = SnapToGrid || shift ? RoomTransform.SnapAngle(raw, AngleStep) : Math.Round(raw);
            _scaling = null;
            _transform = Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(-_turn * Math.PI / 180) * Matrix.CreateTranslation(cx, cy);
        }
        else
        {
            var f = RoomTransform.Factors(_boxStart, _handle, Snap(room.X, GridWidth), Snap(room.Y, GridHeight), shift, alt);
            _scaling = f;
            _transform = Matrix.CreateTranslation(-f.AnchorX, -f.AnchorY) * Matrix.CreateScale(f.Fx, f.Fy) * Matrix.CreateTranslation(f.AnchorX, f.AnchorY);
        }

        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelCameraDrag();
        // Alt-tab or a dialog ends the drag without a release; dropping every gesture keeps a later click from committing it or from being swallowed by it.
        DropGestures();
    }

    private void EndTransform()
    {
        var result = new List<(GameObject Instance, Placement To)>();
        foreach (var (instance, start) in _starts)
        {
            var to = _handle == Handle.Rotate
                ? RoomTransform.Rotate(start, _boxStart.CenterX, _boxStart.CenterY, _turn)
                : _scaling is { } s ? RoomTransform.Scale(start, s.Ax, s.Ay, s.Fx, s.Fy) : start;
            if (to != start) result.Add((instance, to));
        }

        (_handle, _transform, _scaling, _turn) = (Handle.None, null, null, 0);
        if (result.Count > 0) Transformed?.Invoke(result);
        InvalidateVisual();
    }

    // the angle, scale or move of a drag, beside the pointer at screen size on a dark plate so it reads over any room
    private void DrawReadout(DrawingContext context, string text)
    {
        var caption = RoomMarker.MakeCaption(text);
        var at = ToRoom(_pointer + new Vector(16, 16));
        using var screen = context.PushTransform(Matrix.CreateScale(1 / _zoom, 1 / _zoom) * Matrix.CreateTranslation(at.X, at.Y));
        context.FillRectangle(new SolidColorBrush(Colors.Black, 0.7), new Rect(-4, -2, caption.Width + 8, caption.Height + 4), 3);
        context.DrawText(caption, default);
    }

    private void DrawHandles(DrawingContext context)
    {
        if (_moving && _selection.Count > 0)
        {
            var (dx, dy) = SnappedDelta(_selection.First(), _moveDelta);
            DrawReadout(context, $"{dx:+0;-0;0}, {dy:+0;-0;0}");
        }

        if (_moving || SelectionBox() is not { } box) return;
        var pen = new Pen(G3MStudio.Theme.CanvasTheme.Line, 2 / _zoom);
        var size = HandleSize / _zoom;
        if (_transform is { } matrix)
        {
            using (context.PushTransform(matrix)) context.DrawRectangle(null, pen, new Rect(box.Left, box.Top, box.Width, box.Height));
            DrawReadout(context, _scaling is { } f ? $"{f.Fx * 100:0.#}% \u00d7 {f.Fy * 100:0.#}%" : $"{_turn:0.#}\u00b0");
            return;
        }

        context.DrawLine(pen, new Point(box.CenterX, box.Top), new Point(box.CenterX, box.Top - RotateReach / _zoom));
        foreach (var (handle, at) in HandlePoints(box))
        {
            if (handle == Handle.Rotate) context.DrawEllipse(Brushes.White, pen, at, size / 2, size / 2);
            else context.DrawRectangle(Brushes.White, pen, new Rect(at.X - size / 2, at.Y - size / 2, size, size));
        }
    }
}
