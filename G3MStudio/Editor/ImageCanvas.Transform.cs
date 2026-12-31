using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using G3MStudio.Core.Workspace;
using G3MStudio.Theme;

namespace G3MStudio.Editor;

/// <summary>
/// Free transform: a box around the selected pixels (the whole layer without a selection) that is dragged to change them in place. A side or corner sizes it
/// (Shift keeps the ratio, Alt sizes about the centre), a drag outside turns it (Shift in 15 degree steps), a drag inside moves it and the arrows nudge it.
/// The picture shows the real result while it changes. Enter, a double click or the command again applies it as one edit; Escape puts the pixels back.
/// </summary>
public sealed partial class ImageCanvas
{
    private const double TurnStep = 15;

    private enum FreeGrip { Move, Size, Turn }

    private sealed class FreeBox(PixelBuffer before, PixelSelection? selection, Box start)
    {
        public PixelBuffer Before { get; } = before;

        public PixelSelection? Selection { get; } = selection;

        public Box Start { get; } = start;

        public int Width { get; set; } = start.Width;

        public int Height { get; set; } = start.Height;

        public int Dx { get; set; }

        public int Dy { get; set; }

        public double Angle { get; set; }

        public (FreeGrip Grip, Handle Handle, Point From, int Width, int Height, int Dx, int Dy, double Angle)? Drag { get; set; }

        public string? Shown { get; set; }

        public Point Centre => CentreOf(Start, Width, Height, Angle, Dx, Dy);

        public bool Changed => (Width, Height, Dx, Dy) != (Start.Width, Start.Height, 0, 0) || Angle % 360 != 0;
    }

    private FreeBox? _free;
    private Point _freePointer;

    /// <summary>True while a free transform is on.</summary>
    public bool Transforming => _free is not null;

    /// <summary>Raised when a free transform starts (true) or ends (false).</summary>
    public event Action<bool>? TransformingChanged;

    /// <summary>Starts a free transform of the selected pixels, or of the whole layer without a selection; when one is on, applies it.</summary>
    public void FreeTransform()
    {
        if (_free is not null)
        {
            ApplyFreeTransform();
            return;
        }

        if (Refuse() || (State.Selection is null ? new Box(0, 0, Picture.Width, Picture.Height) : State.Selection.Bounds()) is not { } box) return;
        CancelPoints();
        _free = new FreeBox(Picture.Copy(), State.Selection?.Copy(), box);
        TransformingChanged?.Invoke(true);
        InvalidateVisual();
    }

    /// <summary>Applies the free transform as one edit; nothing happens when the box was not changed.</summary>
    public void ApplyFreeTransform()
    {
        if (_free is not { } free) return;
        Restore(free);
        EndFree();
        if (free.Changed) Run(FreeOp(free));
        else Refresh();
    }

    /// <summary>Escape: the pixels go back where they were. True when a free transform was on.</summary>
    public bool CancelFreeTransform()
    {
        if (_free is not { } free) return false;
        Restore(free);
        EndFree();
        Upload(true);
        InvalidateVisual();
        SelectionChanged?.Invoke();
        return true;
    }

    // The layer was replaced under the box (an undo, another frame): the box ends without putting the old pixels back.
    private void DropFreeTransform()
    {
        if (_free is not null) EndFree();
    }

    private void EndFree()
    {
        _free = null;
        UpdateCursor();
        TransformingChanged?.Invoke(false);
    }

    private ImageOp FreeOp(FreeBox free) => ImageOps.FreeTransformOf(free.Width, free.Height, free.Angle, free.Dx, free.Dy, Smooth);

    private void Restore(FreeBox free)
    {
        free.Before.Data.CopyTo(Picture.Data, 0);
        State.Selection = free.Selection?.Copy();
        _outline = null;
    }

    // Shows the real result: the layer as it was, with the edit run on it, so the preview and the applied edit give the same pixels.
    private void ShowFree(FreeBox free)
    {
        var op = FreeOp(free);
        var text = op.ToString();
        if (text == free.Shown) return;
        free.Shown = text;
        Restore(free);
        if (free.Changed) ImageOps.Run(State, op);
        Upload(true);
        SelectionChanged?.Invoke();
    }

    // The size the turned pixels take, as PixelBuffer.Rotated makes it.
    private static (int Width, int Height) OutSize(int width, int height, double degrees)
    {
        if (degrees % 360 == 0) return (width, height);
        var r = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Abs(Math.Cos(r)), Math.Abs(Math.Sin(r)));
        return (Math.Max(1, (int)Math.Ceiling(width * cos + height * sin - 1e-9)), Math.Max(1, (int)Math.Ceiling(width * sin + height * cos - 1e-9)));
    }

    // Where the edit puts the middle of the result: ImageOps places it at start + (start size - size) / 2 + offset in whole pixels, so the box and the pixels agree.
    private static Point CentreOf(Box start, int width, int height, double degrees, int dx, int dy)
    {
        var (w, h) = OutSize(width, height, degrees);
        return new Point(start.X + (start.Width - w) / 2 + dx + w / 2.0, start.Y + (start.Height - h) / 2 + dy + h / 2.0);
    }

    // The offset that puts the middle of the result at the centre, to the nearest whole pixel.
    private static (int Dx, int Dy) OffsetFor(Box start, int width, int height, double degrees, Point centre)
    {
        var (w, h) = OutSize(width, height, degrees);
        return ((int)Math.Round(centre.X - w / 2.0, MidpointRounding.AwayFromZero) - start.X - (start.Width - w) / 2, (int)Math.Round(centre.Y - h / 2.0, MidpointRounding.AwayFromZero) - start.Y - (start.Height - h) / 2);
    }

    private static Point Turn(Point p, double degrees)
    {
        var r = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Cos(r), Math.Sin(r));
        return new Point(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
    }

    private static readonly (Handle Handle, int X, int Y)[] FreeHandles =
    [
        (Handle.TopLeft, -1, -1), (Handle.Top, 0, -1), (Handle.TopRight, 1, -1), (Handle.Right, 1, 0),
        (Handle.BottomRight, 1, 1), (Handle.Bottom, 0, 1), (Handle.BottomLeft, -1, 1), (Handle.Left, -1, 0),
    ];

    // A point of the box in screen pixels: (sx, sy) runs from -1 to 1 across and down the box as it is turned.
    private Point FreePoint(FreeBox free, double sx, double sy)
    {
        var p = free.Centre + Turn(new Point(sx * free.Width / 2, sy * free.Height / 2), free.Angle);
        return new Point(Origin.X + p.X * Zoom, Origin.Y + p.Y * Zoom);
    }

    private (FreeGrip Grip, Handle Handle) FreeGripAt(FreeBox free, Point screen, double within)
    {
        // the handles reach less on a small box, so its inside stays free to move it
        var reach = Math.Min(within, Math.Min(free.Width, free.Height) * Zoom / 4);
        foreach (var (handle, x, y) in FreeHandles)
            if (FreePoint(free, x, y) is var at && Math.Abs(screen.X - at.X) <= reach && Math.Abs(screen.Y - at.Y) <= reach) return (FreeGrip.Size, handle);
        var local = Turn(ToPicture(screen) - free.Centre, -free.Angle);
        return Math.Abs(local.X) <= free.Width / 2.0 && Math.Abs(local.Y) <= free.Height / 2.0 ? (FreeGrip.Move, Handle.None) : (FreeGrip.Turn, Handle.None);
    }

    // The arrows of a side handle as the box is turned, to the nearest eighth of a turn.
    private static (int X, int Y) TurnedSide(Handle handle, double degrees)
    {
        var (_, x, y) = FreeHandles.First(h => h.Handle == handle);
        var step = Math.Round((Math.Atan2(y, x) * 180 / Math.PI + degrees) / 45) * 45 * Math.PI / 180;
        return ((int)Math.Round(Math.Cos(step)), (int)Math.Round(Math.Sin(step)));
    }

    private bool PressFree(PointerPressedEventArgs e)
    {
        if (_free is not { } free) return false;
        var at = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return true;
        var (grip, handle) = FreeGripAt(free, at, e.Reach(HandleSize + 5));
        if (grip == FreeGrip.Move && e.ClickCount == 2)
        {
            ApplyFreeTransform();
            return true;
        }

        _freePointer = at;
        free.Drag = (grip, handle, ToPicture(at), free.Width, free.Height, free.Dx, free.Dy, free.Angle);
        e.Hold(this);
        return true;
    }

    private bool MoveFree(Point at, KeyModifiers modifiers)
    {
        if (_free is not { } free) return false;
        _freePointer = at;
        _hoverCell = Cell(at);
        Hovered?.Invoke(_hoverCell);
        if (free.Drag is not { } drag)
        {
            var (grip, handle) = FreeGripAt(free, at, HandleSize + 5);
            Cursor = new Cursor(grip switch
            {
                FreeGrip.Move => StandardCursorType.SizeAll,
                FreeGrip.Turn => StandardCursorType.Hand,
                _ => SideCursor(TurnedSide(handle, free.Angle)),
            });
            InvalidateVisual();
            return true;
        }

        var (shift, alt) = (modifiers.HasFlag(KeyModifiers.Shift), modifiers.HasFlag(KeyModifiers.Alt));
        var p = ToPicture(at);
        var startCentre = CentreOf(free.Start, drag.Width, drag.Height, drag.Angle, drag.Dx, drag.Dy);
        switch (drag.Grip)
        {
            case FreeGrip.Move:
                (free.Dx, free.Dy) = (drag.Dx + (int)Math.Round(p.X - drag.From.X), drag.Dy + (int)Math.Round(p.Y - drag.From.Y));
                break;
            case FreeGrip.Turn:
                var turned = drag.Angle + (Math.Atan2(p.Y - startCentre.Y, p.X - startCentre.X) - Math.Atan2(drag.From.Y - startCentre.Y, drag.From.X - startCentre.X)) * 180 / Math.PI;
                turned = shift ? Math.Round(turned / TurnStep) * TurnStep : Math.Round(turned);
                free.Angle = ((turned % 360) + 540) % 360 - 180;
                break;
            default:
                // Sized in the box's own turned frame, about the opposite side (the centre with Alt); the box never turns inside out.
                // The handle follows the pointer by the distance it was grabbed at, so a press beside it does not make the box jump.
                var (w0, h0) = (drag.Width / 2.0, drag.Height / 2.0);
                var (_, sx, sy) = FreeHandles.First(h => h.Handle == drag.Handle);
                var grabbed = new Point(sx * w0, sy * h0) - Turn(drag.From - startCentre, -drag.Angle);
                var local = Turn(p - startCentre, -drag.Angle) + grabbed;
                var (rawX, rawY, anchorX, anchorY) = RoomTransform.Factors(new RoomBox(-w0, -h0, w0, h0), drag.Handle, local.X, local.Y, shift, alt, minFactor: 0);
                (free.Width, free.Height) = (Math.Max(1, (int)Math.Round(drag.Width * rawX)), Math.Max(1, (int)Math.Round(drag.Height * rawY)));
                // the factors of the whole-pixel size, so the anchored side lands where it was
                var (fx, fy) = ((double)free.Width / drag.Width, (double)free.Height / drag.Height);
                var centre = startCentre + Turn(new Point(anchorX * (1 - fx), anchorY * (1 - fy)), drag.Angle);
                (free.Dx, free.Dy) = OffsetFor(free.Start, free.Width, free.Height, free.Angle, centre);
                break;
        }

        ShowFree(free);
        InvalidateVisual();
        return true;
    }

    // Only the left button that started a box drag ends it; a pan release goes on to the pan.
    private bool ReleaseFree(PointerReleasedEventArgs e)
    {
        if (_free is not { Drag: not null } free || e.InitialPressMouseButton != MouseButton.Left) return false;
        free.Drag = null;
        e.Pointer.Capture(null);
        return true;
    }

    internal bool FreeKey(KeyEventArgs e)
    {
        if (_free is not { } free) return false;
        switch (e.Key)
        {
            case Key.Enter: ApplyFreeTransform(); break;
            case Key.Escape: CancelFreeTransform(); break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 8 : 1;
                free.Dx += e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                free.Dy += e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                ShowFree(free);
                InvalidateVisual();
                break;
            default: return false;
        }

        e.Handled = true;
        return true;
    }

    private void DrawFreeBox(DrawingContext context)
    {
        if (_free is not { } free) return;
        var corners = new[] { FreePoint(free, -1, -1), FreePoint(free, 1, -1), FreePoint(free, 1, 1), FreePoint(free, -1, 1) };
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(corners[0], false);
            foreach (var corner in corners.Skip(1)) g.LineTo(corner);
            g.EndFigure(true);
        }

        context.DrawGeometry(null, new Pen(Brushes.Black, 3), geometry);
        context.DrawGeometry(null, new Pen(CanvasTheme.Handle, 1), geometry);
        var size = HandleSize + 1;
        foreach (var (_, x, y) in FreeHandles)
        {
            var at = FreePoint(free, x, y);
            context.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1), new Rect(at.X - size, at.Y - size, size * 2, size * 2));
        }

        if (free.Drag is null) return;
        // the size and the turn beside the pointer while a drag changes them
        var text = new FormattedText($"{free.Width} × {free.Height}   {free.Angle:0.#}°", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
        var plate = new Rect(_freePointer.X + 16, _freePointer.Y + 16, text.Width + 8, text.Height + 4);
        context.FillRectangle(new SolidColorBrush(Colors.Black, 0.7), plate, 3);
        context.DrawText(text, plate.TopLeft + new Vector(4, 2));
    }
}
