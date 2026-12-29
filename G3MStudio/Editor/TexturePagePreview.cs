using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Rooms;

namespace G3MStudio.Editor;

/// <summary>A whole texture page above its properties, scrollable at its real size; the picture comes in off the UI thread.</summary>
public sealed class TexturePagePreview : Border
{
    private readonly Image _image = new() { Stretch = Stretch.None, Name = "PageImage" };
    private readonly Rectangle _hover = new() { Name = "PageHover", StrokeThickness = 2, IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };

    private readonly Rectangle _pick = new() { Name = "PageSelection", StrokeThickness = 2, StrokeDashArray = [4, 3], IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
    private readonly Chequer _chequer = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
    private readonly TextBlock _areaText = new() { Name = "PageSelectionText", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    // The area buttons float over the picture, so showing them never moves the picture under the pointer.
    private readonly WrapPanel _areaPanel = new() { Name = "PageAreaPanel", ItemSpacing = 8, LineSpacing = 4, IsVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Margin = new Thickness(8, 6, 22, 0), MaxWidth = 520 };
    private static readonly double[] Levels = ZoomSteps.Levels(1, 2, 3, 4, 6, 8);
    private int _level = Array.IndexOf(Levels, 1.0);
    private (int X, int Y, int W, int H)? _area;
    private bool _panning;

    private readonly TextBlock _size = new() { Name = "PageSize", Classes = { "muted" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };

    // actions: export, replace and groups buttons above the picture; null shows none.
    public TexturePagePreview(GameMakerEmbeddedTexture page, TextureBitmaps textures, EditHistory? history = null, IEnumerable<GameMakerTexturePageItem>? items = null, (Action Export, Action Replace, Action Groups, Action Resize)? actions = null, Action? edit = null)
    {
        Name = "TexturePagePreview";
        _image.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        _image.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = Stack(page, items) };
        var bar = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(0, 0, 0, 4) };
        bar.Children.Add(new TextBlock { Name = "PageItemCount", Classes = { "muted" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Text = Loc.Current.Format("pages.itemCount", ("count", ItemsOn(page, items))) });
        if (actions is { } a)
            foreach (var (name, key, run) in new[] { ("PageExport", "pages.export", a.Export), ("PageReplace", "pages.replace", a.Replace), ("PageGroups", "pages.groups", a.Groups), ("PageResize", "pages.resize", a.Resize) })
            {
                var button = new Button { Name = name, Content = Loc.Current[key] };
                button.Click += (_, _) => run();
                bar.Children.Add(button);
            }

        if (edit is not null)
        {
            var paint = EditorButtons.EditImage("PageEditImage", edit);
            bar.Children.Add(paint);
            _image.DoubleTapped += (_, _) => edit();
        }

        if (items is not null)
        {
            Button Area(string name, string key, string mode)
            {
                var button = new Button { Name = name, Content = Loc.Current[key] };
                button.Click += (_, _) =>
                {
                    if (_area is { } area) AreaChosen?.Invoke(button, area, mode);
                };
                _areaPanel.Children.Add(button);
                return button;
            }

            _areaPanel.Children.Add(_areaText);
            Area("PageAreaNewSprite", "pages.newSprite", SpriteFromAreaCommand.NewSprite);
            Area("PageAreaAddFrame", "pages.addFrame", SpriteFromAreaCommand.AddFrame);
            Area("PageAreaItem", "pages.itemOnly", SpriteFromAreaCommand.ItemOnly);
            var clear = new Button { Name = "PageAreaClear", Content = Loc.Current["pages.clearSelection"] };
            clear.Click += (_, _) => SetArea(null);
            _areaPanel.Children.Add(clear);
            ToolTip.SetTip(bar, Loc.Current["pages.selectHint"]);
        }

        bar.Children.Add(_size);
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        ZoomWheel.Attach(scroll, by =>
        {
            var next = Math.Clamp(_level + by, 0, Levels.Length - 1);
            if (next == _level) return false;
            _level = next;
            ApplyZoom();
            return true;
        });
        SheetNav.Attach(scroll, on =>
        {
            _panning = on;
            if (on) (_hover.IsVisible, _hovered) = (false, null);
        });
        Child = new DockPanel { Children = { bar, new Grid { Children = { scroll, _areaPanel } } } };
        Ready = ShowAsync(page, textures);
        if (history is null) return;
        // A replaced page picture is a new object: drop the decoded copy and draw the new one.
        var shown = page.TextureData?.Image;
        void OnChanged()
        {
            if (ReferenceEquals(shown, page.TextureData?.Image)) return;
            shown = page.TextureData?.Image;
            textures.Forget(page);
            Ready = ShowAsync(page, textures);
        }

        DetachedFromVisualTree += (_, _) => history.Changed -= OnChanged;
        AttachedToVisualTree += (_, _) => history.Changed += OnChanged;
    }

    /// <summary>How many page items sit on the page.</summary>
    public static int ItemsOn(GameMakerEmbeddedTexture page, IEnumerable<GameMakerTexturePageItem>? items) => items?.Count(i => ReferenceEquals(i.TexturePage, page)) ?? 0;

    /// <summary>The smallest page item of the page that holds the point (x, y) of the picture, or null; the smallest because a frame can lie inside a larger one.</summary>
    public static GameMakerTexturePageItem? ItemAt(GameMakerEmbeddedTexture page, IEnumerable<GameMakerTexturePageItem> items, double x, double y) =>
        items.Where(i => ReferenceEquals(i.TexturePage, page) && x >= i.SourceX && y >= i.SourceY && x < i.SourceX + i.SourceWidth && y < i.SourceY + i.SourceHeight)
            .OrderBy(i => i.SourceWidth * i.SourceHeight).FirstOrDefault();

    /// <summary>The zoom of the picture: 1 is one screen pixel per page pixel.</summary>
    public double Zoom => Levels[_level];

    /// <summary>An area was chosen with a button above the picture: the button, the area (page pixels) and a <see cref="SpriteFromAreaCommand"/> mode.</summary>
    public Action<Control, (int X, int Y, int W, int H), string>? AreaChosen { get; init; }

    /// <summary>Called for a click that started neither a pan nor an area pick; the host opens the item as a tab.</summary>
    public Action<GameMakerTexturePageItem>? OpenRequested { get; init; }

    /// <summary>The area picked on the picture, or null.</summary>
    public (int X, int Y, int W, int H)? Area => _area;

    /// <summary>Picks an area of the page, or clears the pick with null; an area that does not fit the picture clears it too.</summary>
    public void SetArea((int X, int Y, int W, int H)? area)
    {
        // A page resized during a drag leaves the area from before the drag, which a lost capture puts back, outside the picture.
        if (area is { } r && PictureSize is var (w, h) && (r.X + r.W > w || r.Y + r.H > h)) area = null;
        _area = area;
        Place(_pick, area);
        _areaPanel.IsVisible = area is not null;
        if (area is { } a) _areaText.Text = Loc.Current.Format("pages.selection", ("x", a.X), ("y", a.Y), ("width", a.W), ("height", a.H));
    }

    // An outline drawn just outside the pixels of a page rectangle, so no pixel of the item is covered and none lies outside the line, at any zoom.
    private void Place(Rectangle outline, (int X, int Y, int W, int H)? rect)
    {
        outline.IsVisible = rect is not null;
        if (rect is not { } r) return;
        var t = outline.StrokeThickness;
        outline.Margin = new Thickness(r.X * Zoom - t, r.Y * Zoom - t, 0, 0);
        outline.Width = r.W * Zoom + 2 * t;
        outline.Height = r.H * Zoom + 2 * t;
    }

    private void ApplyZoom()
    {
        if (_image.Source is not { } source) return;
        (_image.Width, _image.Height) = (source.Size.Width * Zoom, source.Size.Height * Zoom);
        (_chequer.Width, _chequer.Height) = (_image.Width, _image.Height);
        _image.Stretch = Stretch.Fill;
        RenderOptions.SetBitmapInterpolationMode(_image, Zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality);
        // The picture moved under the pointer: the item hovered before is no longer the one a click would hit.
        (_hover.IsVisible, _hovered) = (false, null);
        Place(_pick, _area);
    }

    // The picture with an outline of the item under the pointer and its place and size as the tooltip (UTMT-TEX-05). Shift+drag picks an area, Ctrl+click takes the
    // item under the pointer as the area, a click opens the item; while the pan button is held nothing reacts.
    private Grid Stack(GameMakerEmbeddedTexture page, IEnumerable<GameMakerTexturePageItem>? items)
    {
        _hover.Bind(Shape.StrokeProperty, this.GetResourceObservable("Text.Accent"));
        _pick.Bind(Shape.StrokeProperty, this.GetResourceObservable("Text.Accent"));
        var stack = new Grid { Children = { _chequer, _image, _hover, _pick } }; // a transparent or tiny page still shows where its pixels are
        if (items is null) return stack;
        (int X, int Y)? from = null;
        var before = Area;
        stack.Focusable = true;
        GameMakerTexturePageItem? pressed = null;
        (int X, int Y) PixelAt(PointerEventArgs e)
        {
            var at = e.GetPosition(_image);
            var (w, h) = PictureSize ?? (0, 0);
            return (Math.Clamp((int)Math.Floor(at.X / Zoom), 0, Math.Max(0, w - 1)), Math.Clamp((int)Math.Floor(at.Y / Zoom), 0, Math.Max(0, h - 1)));
        }

        void Drag(PointerEventArgs e)
        {
            if (from is not { } f) return;
            var (x, y) = PixelAt(e);
            SetArea((Math.Min(f.X, x), Math.Min(f.Y, y), Math.Abs(x - f.X) + 1, Math.Abs(y - f.Y) + 1));
        }

        stack.PointerPressed += (_, e) =>
        {
            if (_panning || from is not null || !e.GetCurrentPoint(stack).Properties.IsLeftButtonPressed) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                before = Area;
                from = PixelAt(e);
                stack.CaptureDrag(e.Pointer);
                Drag(e);
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && _hovered is { } item) SetArea((item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight));
            else pressed = _hovered;
        };
        stack.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (from is not null)
            {
                from = null;
                e.Pointer.Capture(null);
                return;
            }

            var at = e.GetPosition(_image);
            if (pressed is { } item && ReferenceEquals(item, _hovered) && at.X >= 0 && at.Y >= 0) OpenRequested?.Invoke(item);
            pressed = null;
        };
        stack.PointerCaptureLost += (_, _) =>
        {
            if (from is not null) SetArea(before);
            from = null; // a lost capture must not leave the area drag on
            pressed = null;
        };
        stack.PointerMoved += (_, e) =>
        {
            if (from is not null)
            {
                Drag(e);
                return;
            }

            if (_panning) return;
            var at = e.GetPosition(_image);
            _hovered = ItemAt(page, items, at.X / Zoom, at.Y / Zoom);
            if (_hovered is not { } item)
            {
                _hover.IsVisible = false;
                ToolTip.SetTip(stack, null);
                return;
            }

            Place(_hover, (item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight));
            ToolTip.SetTip(stack, Loc.Current.Format("pages.item", ("x", item.SourceX), ("y", item.SourceY), ("width", item.SourceWidth), ("height", item.SourceHeight)));
        };
        stack.PointerExited += (_, _) =>
        {
            _hover.IsVisible = false;
            _hovered = null;
        };
        // The pointer leaves the picture for the menu, which clears the hover: the item is taken when the menu opens.
        GameMakerTexturePageItem? target = null;
        var find = new MenuItem { Header = Loc.Current["cmd.edit.findUsages"] };
        find.Click += (_, _) =>
        {
            if (target is { } item) FindRequested?.Invoke(item);
        };
        var menu = new ContextMenu { Items = { find } };
        menu.Opening += (_, _) => target = _hovered;
        stack.ContextMenu = menu;
        return stack;
    }

    /// <summary>The decoded page size, or null when the page has no picture.</summary>
    public (int Width, int Height)? PictureSize => _image.Source is { } source ? ((int)source.Size.Width, (int)source.Size.Height) : null;

    public Task Ready { get; private set; }

    /// <summary>Find Usages was chosen on the page item under the pointer.</summary>
    public Action<GameMakerTexturePageItem>? FindRequested { get; init; }

    private GameMakerTexturePageItem? _hovered;

    private async Task ShowAsync(GameMakerEmbeddedTexture page, TextureBitmaps textures)
    {
        _image.Source = await textures.GetAsync(page);
        SetArea(_area); // a resized page can leave the picked area outside the picture
        ApplyZoom();
        _size.Text = PictureSize is var (width, height) ? $"{width} x {height}" : "";
    }
}
