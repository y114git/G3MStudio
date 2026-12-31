using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Rooms;
using G3MStudio.Theme;

namespace G3MStudio.Editor;

/// <summary>
/// One frame of a sprite at a whole-number zoom with the three things a modder drags on it: the origin cross, the collision box with eight handles,
/// and the four nine-slice guides. Dragging only reports the new value when the button is released; the panel turns it into one undo step.
/// </summary>
public sealed class SpriteCanvas : Control
{
    private enum Grab { None, Origin, Box, Guide }

    private readonly GameMakerSprite _sprite;
    private readonly TextureBitmaps _textures;
    private (IImage Picture, Rect Target)? _picture;
    private readonly List<(IImage Picture, Rect Target)> _ghosts = [];
    private int _run;
    private int _signature;
    private readonly CanvasHandles _handles;
    private Grab _grab;
    private BoxHandle _handle;
    private string _side = "";
    private Point _from;
    private MaskBox _box;
    private (int X, int Y) _origin;
    private (int Left, int Top, int Right, int Bottom) _slice;

    public SpriteCanvas(GameMakerSprite sprite, TextureBitmaps textures)
    {
        (_sprite, _textures) = (sprite, textures);
        Name = "SpriteCanvas";
        Zoom = Math.Clamp(256 / (int)Math.Max(1, Math.Max(sprite.Width, sprite.Height)), 1, 16);
        this.FocusInPlace();
        // The outer handles sit beyond the collision box handles (which reach 4 pixels past the border), so the two never share a pixel.
        _handles = new CanvasHandles(this, () => PictureRect, () => Zoom, () => (W, H)) { HandleSize = () => 4, Gap = 6 };
        _handles.DragChanged += spec => ResizeDragging?.Invoke(spec);
        _handles.Hovered += over => HandleHovered?.Invoke(over);
        _handles.SideChanged += () => Cursor = new Cursor(_handles.Active is { } side ? CanvasHandles.SideCursor(side) : StandardCursorType.Arrow);
        _handles.Dropped += spec => ResizeDropped?.Invoke(spec) == true;
        CanResize = sprite.Textures.Count > 0;
        Resize();
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
    }

    /// <summary>Room around the picture for the canvas handles, in screen pixels: the handle, its gap from the box handles and the room to grab it.</summary>
    public const double Pad = 26;

    private Rect PictureRect => new(Pad, Pad, W * Zoom, H * Zoom);

    /// <summary>The longest side of the control in screen pixels; beyond it a graphics card cannot draw the canvas, so the zoom gives way.</summary>
    internal const int MaxExtent = 8192;

    private double FitZoom => MaxExtent / (double)Math.Max(1, Math.Max(W, H)) is var fit && fit >= 1 ? Math.Floor(fit) : Math.Max(ZoomSteps.Floor, fit);

    private void Resize()
    {
        if (Zoom > FitZoom) Zoom = FitZoom; // a sprite that grew (a resize, an undo) must not keep a zoom that no longer fits
        Width = (W * Zoom) + 1 + (2 * Pad);
        Height = (H * Zoom) + 1 + (2 * Pad);
    }

    /// <summary>The editor toggle "All frames": a handle drag then applies to every frame of the sprite.</summary>
    public bool AllFrames
    {
        get => _handles.AllFrames;
        set => _handles.AllFrames = value;
    }

    /// <summary>The canvas size being dragged (with the modifiers that were held); null when no drag is on.</summary>
    public ResizeSpec? ResizeDrag => _handles.Drag;

    /// <summary>Raised when the dragged size changes, and with null when the drag ends or is cancelled.</summary>
    public event Action<ResizeSpec?>? ResizeDragging;

    /// <summary>Raised on release with the new size; the handler returns false when it could not be applied.</summary>
    public event Func<ResizeSpec, bool>? ResizeDropped;

    /// <summary>Raised when the pointer comes onto a canvas handle (true) or leaves it (false).</summary>
    public event Action<bool>? HandleHovered;

    /// <summary>False hides the canvas handles (a sprite the file cannot resize).</summary>
    public bool CanResize
    {
        get => _handles.Enabled;
        set
        {
            _handles.Enabled = value;
            InvalidateVisual();
        }
    }

    /// <summary>The handle a press at the control point grabs, for tests.</summary>
    internal (int X, int Y)? HandleAt(Point screen) => _handles.HandleAt(screen);

    /// <summary>The size of the picture on show, in pixels, or (0, 0) while it is not decoded.</summary>
    internal (int Width, int Height) PictureSize => _picture is { } p ? ((int)p.Target.Width, (int)p.Target.Height) : (0, 0);

    /// <summary>The bitmap on show; changes whenever the picture is cut again.</summary>
    internal IImage? PictureBitmap => _picture?.Picture;

    /// <summary>The cut of the frame on show is on screen when this ends.</summary>
    public Task Ready { get; private set; } = Task.CompletedTask;

    /// <summary>The picture facts that decide what is cut: sprite size, the frames shown, their page items and the page images behind them.</summary>
    private int PictureSignature()
    {
        var hash = new HashCode();
        hash.Add(_sprite.Width);
        hash.Add(_sprite.Height);
        hash.Add(_sprite.Textures.Count);
        foreach (var frame in new[] { Frame - 1, Frame, Frame + 1 })
        {
            var item = Onion || frame == Frame ? _sprite.Textures.ElementAtOrDefault(frame)?.Texture : null;
            hash.Add(item is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item));
            if (item is null) continue;
            hash.Add((item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight, item.TargetX, item.TargetY));
            hash.Add((item.TargetWidth, item.TargetHeight));
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item.TexturePage?.TextureData?.Image));
        }

        return hash.ToHashCode();
    }

    /// <summary>The data changed (an edit, undo, redo, another editor): the size follows at once, the picture is cut again only when what it shows changed, the box and guides are drawn from the data.</summary>
    public void Refresh()
    {
        CanResize = _sprite.Textures.Count > 0;
        Resize();
        if (PictureSignature() == _signature) InvalidateVisual();
        else ShowFrameAsync(Frame).Forget();
    }

    /// <summary>The zoom steps of the buttons and the wheel: 0.1, 0.25, 0.5, 0.75, then 1 to 32.</summary>
    public static readonly double[] Levels = ZoomSteps.Levels([.. Enumerable.Range(1, 32).Select(i => (double)i)]);

    /// <summary>Magnification, 0.1 to 32.</summary>
    public double Zoom
    {
        get;
        set
        {
            var zoom = Math.Clamp(value, ZoomSteps.Floor, Math.Max(ZoomSteps.Floor, Math.Min(32, FitZoom)));
            if (zoom == field) return;
            field = zoom;
            Resize();
            InvalidateVisual();
            ZoomChanged?.Invoke();
        }
    }

    /// <summary>Raised when the zoom changes, also when the sprite grew and the zoom had to shrink with it.</summary>
    public event Action? ZoomChanged;

    public int Frame { get; private set; }

    /// <summary>Show the collision box and its handles.</summary>
    public bool ShowBox { get; set { field = value; InvalidateVisual(); } } = true;

    /// <summary>Show the nine-slice guides (drawn and draggable only when the sprite's nine-slice is on).</summary>
    public bool ShowSlice { get; set { field = value; InvalidateVisual(); } } = true;

    public event Action<int, int>? OriginChanged;

    public event Action<MaskBox>? BoxChanged;

    public event Action<int, int, int, int>? SliceChanged;

    /// <summary>Draws the frames before and after the shown one faintly under it (onion skin).</summary>
    public bool Onion
    {
        get;
        set
        {
            field = value;
            ShowFrameAsync(Frame).Forget();
        }
    }

    private async Task<(IImage Picture, Rect Target)?> CutAsync(int frame)
    {
        if (_sprite.Textures.ElementAtOrDefault(frame)?.Texture is not { TexturePage: not null, SourceWidth: > 0, SourceHeight: > 0 } item || await _textures.GetPieceAsync(item) is not { } bitmap) return null;
        return (bitmap, new Rect(item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight));
    }

    public Task ShowFrameAsync(int frame) => Ready = LoadAsync(frame);

    // The picture on show stays until the new cut is ready, so a refresh does not flash an empty canvas; a newer call ends an older one that is still waiting for a page.
    private async Task LoadAsync(int frame)
    {
        var wanted = Frame = Math.Clamp(frame, 0, Math.Max(0, _sprite.Textures.Count - 1));
        var run = ++_run;
        _signature = PictureSignature();
        Resize();
        var cut = await CutAsync(wanted);
        if (run != _run) return;
        _picture = cut;
        var ghosts = new List<(IImage Picture, Rect Target)>();
        if (Onion)
            foreach (var neighbour in new[] { wanted - 1, wanted + 1 })
                if (neighbour >= 0 && neighbour < _sprite.Textures.Count && await CutAsync(neighbour) is { } ghost)
                {
                    if (run != _run) return;
                    ghosts.Add(ghost);
                }

        if (run != _run) return;
        _ghosts.Clear();
        _ghosts.AddRange(ghosts);
        InvalidateVisual();
    }

    private (int Left, int Top, int Right, int Bottom) Slice => _sprite.V3NineSlice is { Enabled: true } n ? (n.Left, n.Top, n.Right, n.Bottom) : (0, 0, 0, 0);

    private MaskBox CurrentBox => _grab == Grab.Box ? _box : StoredBox();

    private MaskBox StoredBox() => SpriteMaskCommand.BoxOf(_sprite);

    private Point ToPixel(Point screen) => new((screen.X - Pad) / Zoom, (screen.Y - Pad) / Zoom);

    private GameMakerTexturePageItem? Item => _sprite.Textures.ElementAtOrDefault(Frame)?.Texture;

    private int W => Math.Max((int)_sprite.Width, Item is { } item ? item.TargetX + item.TargetWidth : 0);

    private int H => Math.Max((int)_sprite.Height, Item is { } item ? item.TargetY + item.TargetHeight : 0);

    private string? GuideAt(Point pixel, double within = 4)
    {
        if (!ShowSlice || _sprite.V3NineSlice is not { Enabled: true }) return null;
        var (s, reach) = (Slice, within / Zoom);
        if (Math.Abs(pixel.X - s.Left) <= reach) return "left";
        if (Math.Abs(pixel.X - (W - s.Right)) <= reach) return "right";
        if (Math.Abs(pixel.Y - s.Top) <= reach) return "top";
        return Math.Abs(pixel.Y - (H - s.Bottom)) <= reach ? "bottom" : null;
    }

    private bool GrabInside(Point pixel, double originReach, double reach, double boxReach)
    {
        // over the picture the box's sides take the wide reach at once, but never so much that its middle cannot be grabbed to move it
        var inside = PictureRect.Contains(new Point(Pad + pixel.X * Zoom, Pad + pixel.Y * Zoom));
        var box = StoredBox();
        boxReach = Math.Min(boxReach, Math.Max(4, Math.Min(box.Right - box.Left + 1, box.Bottom - box.Top + 1) * Zoom / 4));
        if (Math.Abs(pixel.X - (_sprite.OriginX + 0.5)) <= originReach / Zoom && Math.Abs(pixel.Y - (_sprite.OriginY + 0.5)) <= originReach / Zoom)
        {
            (_grab, _origin) = (Grab.Origin, (_sprite.OriginX, _sprite.OriginY));
        }
        else if (GuideAt(pixel, reach) is { } side)
        {
            (_grab, _side, _slice) = (Grab.Guide, side, Slice);
        }
        else if (ShowBox && SpriteMask.HandleAt(box, pixel.X, pixel.Y, (inside ? boxReach : reach) / Zoom) is { } handle)
        {
            (_grab, _handle, _box) = (Grab.Box, handle, box);
        }

        return _grab != Grab.None;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _handles.Dragging || _grab != Grab.None) return; // a second button during a drag starts nothing
        var pixel = ToPixel(e.GetPosition(this));
        _from = pixel;
        // What is right under the pointer wins; a finger then also gets what is near it, the handles around the picture first.
        if (!GrabInside(pixel, 6, 4, e.Reach(4)))
        {
            if (_handles.Begin(e, e.GetPosition(this)))
            {
                Focus(); // Escape reaches the drag
                e.Handled = true;
                return;
            }

            if (!GrabInside(pixel, e.Reach(6), e.Reach(4), e.Reach(4))) return;
        }

        e.Hold(this);
        Focus(); // Escape reaches the drag
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pixel = ToPixel(e.GetPosition(this));
        if (_handles.Dragging)
        {
            _handles.Move(e.GetPosition(this), e.KeyModifiers);
            return;
        }

        if (_grab == Grab.None)
        {
            // The inner handles and the origin win near the border; the outer handles only start beyond them.
            var shape = HoverShape(pixel);
            if (shape == StandardCursorType.Arrow) _handles.Move(e.GetPosition(this), e.KeyModifiers);
            else _handles.ClearHover();
            if (_handles.Active is null) Cursor = new Cursor(shape);
            return;
        }

        Drag(pixel);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _handles.ClearHover();
    }

    // Alt+Tab or another window taking the pointer mid-drag ends the drag without a resize.
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _handles.Cancel();
        CancelGrab();
    }

    // The origin, box and guide drags work on copies of the values, so letting go of the grab keeps what the sprite holds.
    private bool CancelGrab()
    {
        if (_grab == Grab.None) return false;
        _grab = Grab.None;
        InvalidateVisual();
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        _handles.Modifiers(e.KeyModifiers);
        if (e.Key != Key.Escape || !(_handles.Cancel() | CancelGrab())) return;
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        _handles.Modifiers(e.KeyModifiers);
    }

    private StandardCursorType HoverShape(Point pixel)
    {
        if (Math.Abs(pixel.X - (_sprite.OriginX + 0.5)) <= 6.0 / Zoom && Math.Abs(pixel.Y - (_sprite.OriginY + 0.5)) <= 6.0 / Zoom) return StandardCursorType.SizeAll;
        if (GuideAt(pixel) is { } side) return side is "left" or "right" ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth;
        return ShowBox && SpriteMask.HandleAt(StoredBox(), pixel.X, pixel.Y, 4.0 / Zoom) is not null ? StandardCursorType.Hand : StandardCursorType.Arrow;
    }

    private void Drag(Point pixel)
    {
        int dx = (int)Math.Round(pixel.X - _from.X), dy = (int)Math.Round(pixel.Y - _from.Y);
        switch (_grab)
        {
            case Grab.Origin:
                _origin = ((int)Math.Floor(pixel.X), (int)Math.Floor(pixel.Y));
                break;
            case Grab.Box:
                _box = SpriteMask.Drag(StoredBox(), _handle, dx, dy, W, H);
                break;
            case Grab.Guide:
                var at = (int)Math.Round(_side is "left" or "right" ? pixel.X : pixel.Y);
                _slice = SpriteMask.MoveGuide(Slice, _side, at, W, H);
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_handles.Dragging)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            _handles.End(e.KeyModifiers); // lets go of the pointer before the drop runs, so a throwing drop cannot leave it captured
            e.Pointer.Capture(null);
            return;
        }

        var grab = _grab;
        if (grab == Grab.None || e.InitialPressMouseButton != MouseButton.Left) return; // another button's release does not end the drag
        Drag(ToPixel(e.GetPosition(this)));
        _grab = Grab.None;
        e.Pointer.Capture(null);
        switch (grab)
        {
            case Grab.Origin when _origin != (_sprite.OriginX, _sprite.OriginY):
                OriginChanged?.Invoke(_origin.X, _origin.Y);
                break;
            case Grab.Box when _box != StoredBox():
                BoxChanged?.Invoke(_box);
                break;
            case Grab.Guide when _slice != Slice:
                SliceChanged?.Invoke(_slice.Left, _slice.Top, _slice.Right, _slice.Bottom);
                break;
        }

        InvalidateVisual();
    }

    // Zoomed in a pixel is a hard-edged square; zoomed out, neighbours are averaged so thin lines do not drop out.
    private BitmapInterpolationMode Smoothing => Zoom < 1 ? BitmapInterpolationMode.MediumQuality : BitmapInterpolationMode.None;

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the room around the picture takes presses too, not only the drawn handles
        var view = this.GetVisualParent() is { } parent && parent.TranslatePoint(default, this) is { } top
            ? new Rect(top, parent.Bounds.Size) : new Rect(Bounds.Size);
        var area = _handles.Preview;
        var drag = ResizeDrag;
        var whole = drag is not null && (drag.AllFrames || _sprite.Textures.Count < 2);
        var destination = drag is { Scale: true } ? area : PictureRect;
        var sx = destination.Width / Math.Max(1, W);
        var sy = destination.Height / Math.Max(1, H);
        Rect Map(Rect r) => new(destination.X + r.X * sx, destination.Y + r.Y * sy, r.Width * sx, r.Height * sy);
        Chequer.Draw(context, drag is null ? area : area.Intersect(view), 8);
        using (context.PushClip(area))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Smoothing }))
        {
            using (context.PushOpacity(0.3))
                foreach (var (ghost, place) in _ghosts)
                    context.DrawImage(ghost, new Rect(ghost.Size), whole ? Map(place) : new Rect(Pad + place.X * Zoom, Pad + place.Y * Zoom, place.Width * Zoom, place.Height * Zoom));
            if (_picture is { } shown) context.DrawImage(shown.Picture, new Rect(shown.Picture.Size), Map(shown.Target));
        }

        var overlay = whole ? area : PictureRect;
        var follow = whole && drag is not { Scale: true, ScaleBox: false };
        if (ShowBox)
        {
            var box = CurrentBox;
            var bounds = follow ? Map(new Rect(box.Left, box.Top, box.Width, box.Height))
                : new Rect(overlay.X + box.Left * Zoom, overlay.Y + box.Top * Zoom, box.Width * Zoom, box.Height * Zoom);
            if (follow && _sprite.BBoxMode == (uint)MaskMode.Full) bounds = area;
            DrawBox(context, whole ? bounds.Intersect(area) : bounds);
        }

        if (_sprite.V3NineSlice is { Enabled: true } && ShowSlice) DrawSlice(context, overlay, _grab == Grab.Guide ? _slice : Slice);
        var (ox, oy) = _grab == Grab.Origin ? _origin : (_sprite.OriginX, _sprite.OriginY);
        var at = follow ? Map(new Rect(ox, oy, 1, 1)).Center : new Point(overlay.X + (ox + 0.5) * Zoom, overlay.Y + (oy + 0.5) * Zoom);
        foreach (var (pen, reach) in new[] { (new Pen(Brushes.Black, 3), 7.0), (new Pen(CanvasTheme.Handle, 1), 6.0) })
        {
            context.DrawLine(pen, at - new Vector(reach, 0), at + new Vector(reach, 0));
            context.DrawLine(pen, at - new Vector(0, reach), at + new Vector(0, reach));
        }

        _handles.Draw(context, view); // outside the picture, in control coordinates
    }

    private static void DrawBox(DrawingContext context, Rect rect)
    {
        context.DrawRectangle(null, new Pen(Brushes.Black, 4), rect);
        context.DrawRectangle(CanvasTheme.Soft(CanvasTheme.Point, 0.15), new Pen(CanvasTheme.Point, 2), rect);
        foreach (var corner in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight, new Point(rect.Center.X, rect.Top), new Point(rect.Center.X, rect.Bottom), new Point(rect.Left, rect.Center.Y), new Point(rect.Right, rect.Center.Y) })
            context.DrawRectangle(CanvasTheme.Handle, new Pen(Brushes.Black, 2), new Rect(corner.X - 3, corner.Y - 3, 6, 6));
    }

    private void DrawSlice(DrawingContext context, Rect area, (int Left, int Top, int Right, int Bottom) s)
    {
        var pen = new Pen(CanvasTheme.Guide, 2, DashStyle.Dash);
        double l = area.Left + s.Left * Zoom, r = area.Right - s.Right * Zoom, t = area.Top + s.Top * Zoom, b = area.Bottom - s.Bottom * Zoom;
        context.DrawLine(pen, new Point(l, area.Top), new Point(l, area.Bottom));
        context.DrawLine(pen, new Point(r, area.Top), new Point(r, area.Bottom));
        context.DrawLine(pen, new Point(area.Left, t), new Point(area.Right, t));
        context.DrawLine(pen, new Point(area.Left, b), new Point(area.Right, b));
    }
}
