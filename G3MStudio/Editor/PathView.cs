using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;
/// <summary>
/// A path drawn as a line through its points (a smooth path as a curve through them, a closed one joined back to the start), with the points marked.
/// With a workspace: a click on empty space adds a point at the end, a drag moves a point and Delete removes the selected point, each as one undo step.
/// </summary>
public sealed class PathView : Control
{
    private readonly GameMakerPath _path;
    private readonly Workspace? _workspace;
    private (Rect Box, double Scale)? _frame;
    private Point? _dragTo;
    private Point _dragFrom;
    private int _dragIndex = -1;
    private Point? _panFrom;
    private Vector _pan;
    private double _zoom = 1;

    public PathView(GameMakerPath path, Workspace? workspace = null)
    {
        (_path, _workspace) = (path, workspace);
        TouchNav.Attach(this, (scale, at) => { ZoomAt(at, scale); InvalidateVisual(); }, by => { _pan += by; InvalidateVisual(); }, hold: true);
        Name = "PathView";
        Classes.Add(SheetNav.PanClass);
        Height = 320;
        this.FocusInPlace(workspace is not null);
        if (workspace is null) return;
        void Refresh() => InvalidateVisual();
        AttachedToVisualTree += (_, _) => workspace.History.Changed += Refresh;
        DetachedFromVisualTree += (_, _) => workspace.History.Changed -= Refresh;
    }

    /// <summary>Applies an edit that may be refused with a warning the owner can overrule; set by the window. Without it the edit is made plainly.</summary>
    public static Func<Workspace, Func<bool, EditCommand>, string, Task<bool>>? RiskyEdit { get; set; }

    /// <summary>The picked point, or -1.</summary>
    public int Selected { get; set { field = value; Picked.Clear(); if (value >= 0) Picked.Add(value); SelectionChanged?.Invoke(); InvalidateVisual(); } } = -1;

    /// <summary>Every picked point (the one in <see cref="Selected"/> is always among them while a point is picked).</summary>
    public HashSet<int> Picked { get; } = [];

    public event Action? SelectionChanged;

    /// <summary>Shows the path at its fitted size and position again.</summary>
    public void ResetView()
    {
        (_zoom, _pan) = (1, default);
        InvalidateVisual();
    }

    /// <summary>A room drawn behind the path: its outline and its instances as dots. It joins the fitted area. Editor state only, nothing is saved.</summary>
    public (Rect Room, IReadOnlyList<Point> Instances)? Backdrop
    {
        get;
        set
        {
            field = value;
            ResetView();
        }
    }

    private string PathName => _path.Name.Content ?? "";

    private (Rect Box, double Scale) Frame()
    {
        if (_frame is { } kept) return kept;
        // Min and max by hand: Rect.Union ignores a rectangle without size, which every single point is.
        var box = new Rect(0, 0, 0, 0);
        if (_path.Points.Count > 0)
        {
            var (left, right) = (_path.Points.Min(p => p.X), _path.Points.Max(p => p.X));
            var (top, bottom) = (_path.Points.Min(p => p.Y), _path.Points.Max(p => p.Y));
            box = new Rect(left, top, right - left, bottom - top);
        }

        if (Backdrop is { } back) box = _path.Points.Count == 0 ? back.Room : box.Union(back.Room);
        var scale = Math.Min((Bounds.Width - 24) / Math.Max(1, box.Width), (Bounds.Height - 24) / Math.Max(1, box.Height));
        return (box, double.IsFinite(scale) && scale > 0 ? Math.Min(scale, 8) : 1);
    }

    public Point ToScreen(Point path)
    {
        var (box, scale) = Frame();
        return new Point(12 + _pan.X + (path.X - box.X) * scale * _zoom, 12 + _pan.Y + (path.Y - box.Y) * scale * _zoom);
    }

    /// <summary>Grid step in path units that new and dragged points snap to; 0 or 1 keeps whole units.</summary>
    public int SnapStep { get; set; }

    public Point ToPath(Point screen) => ToPath(screen, true);

    private Point ToPath(Point screen, bool snap)
    {
        var (box, scale) = Frame();
        var at = new Point((screen.X - 12 - _pan.X) / (scale * _zoom) + box.X, (screen.Y - 12 - _pan.Y) / (scale * _zoom) + box.Y);
        return snap && SnapStep > 1 ? new Point(Math.Round(at.X / SnapStep) * SnapStep, Math.Round(at.Y / SnapStep) * SnapStep) : at;
    }

    private int PointAt(Point screen, double reach = 10)
    {
        for (var i = _path.Points.Count - 1; i >= 0; i--)
        {
            var at = ToScreen(new Point(_path.Points[i].X, _path.Points[i].Y));
            if ((at - screen).X is var dx && (at - screen).Y is var dy && dx * dx + dy * dy <= reach * reach) return i;
        }

        return -1;
    }

    /// <summary>The index of the point that starts the segment within 8 pixels of <paramref name="screen"/>, or -1. The closing segment of a closed path counts as the last one.</summary>
    private int SegmentAt(Point screen)
    {
        var points = _path.Points.Select(p => ToScreen(new Point(p.X, p.Y))).ToList();
        var segments = _path.IsClosed ? points.Count : points.Count - 1;
        for (var i = 0; i < segments; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var length = dx * dx + dy * dy;
            var t = length == 0 ? 0 : Math.Clamp(((screen.X - a.X) * dx + (screen.Y - a.Y) * dy) / length, 0, 1);
            var (ex, ey) = (screen.X - (a.X + t * dx), screen.Y - (a.Y + t * dy));
            if (ex * ex + ey * ey <= 64) return i;
        }

        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_dragTo is not null || _panFrom is not null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (SheetNav.IsPan(e) || e.GetCurrentPoint(this).Properties.IsRightButtonPressed) _panFrom = e.GetPosition(this);
            if (_panFrom is not null) e.Hold(this);
            return;
        }

        if (_workspace is null) return;
        Focus();
        var at = e.GetPosition(this);
        var hit = PointAt(at);
        if (hit < 0) hit = PointAt(at, e.Reach(10));
        if (hit >= 0 && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (!Picked.Remove(hit)) Picked.Add(hit);
            SelectionChanged?.Invoke();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (hit < 0)
        {
            var added = ToPath(at);
            var after = SegmentAt(at);
            _workspace.Edit(new PathPointsCommand(PathName, PathPointsCommand.Add, after < 0 ? -1 : after + 1, (float)Math.Round(added.X), (float)Math.Round(added.Y)));
            Selected = after < 0 ? _path.Points.Count - 1 : after + 1;
        }
        else
        {
            if (!Picked.Contains(hit)) Selected = hit;
            _dragIndex = hit;
            _frame = Frame();
            _dragTo = _dragFrom = ToPath(at);
            this.CaptureDrag(e);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_panFrom is { } from)
        {
            var now = e.GetPosition(this);
            (_pan, _panFrom) = (_pan + (now - from), now);
            InvalidateVisual();
            return;
        }

        if (_dragTo is null) return;
        _dragTo = ToPath(e.GetPosition(this));
        InvalidateVisual();
    }

    // Another window or a second finger took the pointer: the drag ends where the point was.
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        (_panFrom, _dragTo, _frame) = (null, null, null);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panFrom is not null)
        {
            _panFrom = null;
            e.Pointer.Capture(null);
            return;
        }

        if (_dragTo is not { } to || e.InitialPressMouseButton != MouseButton.Left || _workspace is null) return;
        e.Pointer.Capture(null);
        (_dragTo, _frame) = (null, null);
        var index = _dragIndex;
        if (Picked.Count > 1 && Picked.Contains(index))
        {
            var (dx, dy) = ((float)Math.Round(to.X - _dragFrom.X), (float)Math.Round(to.Y - _dragFrom.Y));
            if (dx != 0 || dy != 0) _workspace.Edit(new PathEditCommand(PathName, PathEditCommand.Shift, [.. Picked.Order()], dx, dy));
        }
        else if (index >= 0 && index < _path.Points.Count && (Math.Round(to.X) != _path.Points[index].X || Math.Round(to.Y) != _path.Points[index].Y))
        {
            _workspace.Edit(new PathPointsCommand(PathName, PathPointsCommand.Move, index, (float)Math.Round(to.X), (float)Math.Round(to.Y)));
        }

        InvalidateVisual();
    }

    private void ZoomAt(Point at, double factor)
    {
        var before = ToPath(at, false);
        _zoom = Math.Clamp(_zoom * factor, 0.1, 64);
        _pan += at - ToScreen(before); // keep the point under the pointer where it was
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var at = e.GetPosition(this);
        // The plain vertical wheel zooms here; a sideways wheel or swipe pans, and Shift+wheel pans sideways.
        var side = WheelPan.Of(e).X;
        if (side != 0) _pan += new Vector(side * WheelPan.Step, 0);
        if (e.Delta.Y != 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            ZoomAt(at, e.Delta.Y > 0 ? 1.25 : 0.8);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Delete || _workspace is null || Selected < 0 || Selected >= _path.Points.Count) return;
        if (Picked.Count > 1 && Picked.Count < _path.Points.Count)
        {
            _workspace.Edit(new PathEditCommand(PathName, PathEditCommand.Delete, [.. Picked.Order()]));
            Selected = -1;
            e.Handled = true;
            return;
        }

        var (name, at) = (PathName, Selected);
        _ = RiskyEdit?.Invoke(_workspace, force => new PathPointsCommand(name, PathPointsCommand.Delete, at, force: force), name) ?? Task.FromResult(_workspace.Edit(new PathPointsCommand(name, PathPointsCommand.Delete, at)));
        Selected = -1;
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(G3MStudio.Theme.CanvasTheme.Bg, new Rect(Bounds.Size));
        var points = _path.Points.Select(p => new Point(p.X, p.Y)).ToList();
        if (_dragTo is { } to && _dragIndex >= 0 && _dragIndex < points.Count)
        {
            var delta = to - _dragFrom;
            if (Picked.Count > 1 && Picked.Contains(_dragIndex)) foreach (var i in Picked.Where(i => i < points.Count)) points[i] += delta;
            else points[_dragIndex] = to;
        }
        if (Backdrop is { } back)
        {
            var (a, b) = (ToScreen(back.Room.TopLeft), ToScreen(back.Room.BottomRight));
            context.DrawRectangle(G3MStudio.Theme.CanvasTheme.Soft(G3MStudio.Theme.CanvasTheme.Handle, 0.06), new Pen(G3MStudio.Theme.CanvasTheme.Point, 1, DashStyle.Dash), new Rect(a, b));
            foreach (var dot in back.Instances) context.DrawEllipse(G3MStudio.Theme.CanvasTheme.Soft(G3MStudio.Theme.CanvasTheme.Handle, 0.35), null, ToScreen(dot), 2, 2);
        }

        if (points.Count == 0) return;
        Point Map(Point p) => ToScreen(p);
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(Map(points[0]), false);
            for (var i = 1; i < points.Count; i++)
            {
                if (_path.IsSmooth && i >= 1 && points.Count > 2)
                {
                    var mid = new Point((points[i - 1].X + points[i].X) / 2, (points[i - 1].Y + points[i].Y) / 2);
                    g.QuadraticBezierTo(Map(points[i - 1]), Map(mid));
                }

                g.LineTo(Map(points[i]));
            }

            g.EndFigure(_path.IsClosed);
        }

        context.DrawGeometry(null, new Pen(G3MStudio.Theme.CanvasTheme.Line, 2), line);
        for (var i = 0; i < points.Count; i++) context.DrawEllipse(Picked.Contains(i) ? G3MStudio.Theme.CanvasTheme.Handle : G3MStudio.Theme.CanvasTheme.Point, null, Map(points[i]), Picked.Contains(i) ? 5 : 3, Picked.Contains(i) ? 5 : 3);
    }
}
