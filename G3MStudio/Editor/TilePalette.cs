using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using G3MLib.DataFile.Models;
using G3MStudio.Localization;
using G3MStudio.Rooms;
using G3MStudio.Theme;

namespace G3MStudio.Editor;

/// <summary>The picture of a tile set with a click to choose a tile. Index 0 is the empty tile; the tile set's own border and column count give the cell of each index.</summary>
public sealed class TilePalette : ScrollViewer
{
    // A control theme is looked up by the exact type: without this the scroll viewer template is missing and nothing scrolls.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private readonly GameMakerBackground _set;
    private readonly Canvas _canvas = new();
    private static readonly double[] Levels = ZoomSteps.Levels(1, 2, 3, 4, 5, 6, 7, 8);
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Border _marker = new Border { BorderBrush = G3MStudio.Theme.CanvasTheme.Line, IsHitTestVisible = false }.BindSize(Border.BorderThicknessProperty, "Border.Width");

    public TilePalette(GameMakerBackground set, TextureBitmaps textures)
    {
        _set = set;
        Name = "TilePalette";
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        RenderOptions.SetBitmapInterpolationMode(_canvas, BitmapInterpolationMode.None);
        Content = new LayoutTransformControl { Child = _canvas, LayoutTransform = _scale };
        // A new border width moves the marker out by the new width.
        _marker.PropertyChanged += (_, e) => { if (e.Property == Border.BorderThicknessProperty) Select(SelectedIndex); };
        // Ctrl+wheel zooms and the pan button drags, like the other sheets.
        ZoomWheel.Attach(this, by =>
        {
            var next = ZoomSteps.Step(Levels, _scale.ScaleX, by);
            if (next == _scale.ScaleX) return false;
            (_scale.ScaleX, _scale.ScaleY) = (next, next);
            RenderOptions.SetBitmapInterpolationMode(_canvas, next < 1 ? BitmapInterpolationMode.MediumQuality : BitmapInterpolationMode.None);
            return true;
        });
        SheetNav.Attach(this);
        Ready = ShowAsync(textures);
        PointerPressed += OnPointer;
        // The click that opens the menu also chose the tile under the pointer, so the item asks about the tile in the marker.
        var find = new MenuItem { Name = "FindTileUses", Header = Loc.Current["tileSet.findRooms"] };
        find.Click += (_, _) => FindRequested?.Invoke(_set, SelectedIndex);
        ContextMenu = new ContextMenu { Items = { find } };
        ContextMenu.Opening += (_, e) => e.Cancel = SelectedIndex <= 0; // tile 0 is the empty cell, no layer uses it
        Select(set.GMS2TileCount > 1 ? 1 : 0); // tile 0 is the empty cell, so a set with no tiles has nothing to paint
    }

    public int SelectedIndex { get; private set; }

    /// <summary>Mirror (bit 0), flip (bit 1) and quarter turn (bit 2) put on tiles painted from this palette.</summary>
    public int Flags
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            FlagsChanged?.Invoke();
        }
    }

    /// <summary>The flags changed, by a check box, a key or Pick; the check boxes follow.</summary>
    public event Action? FlagsChanged;

    /// <summary>The value to store in a tile map cell: the index with the flags in bits 28 to 30.</summary>
    public uint TileValue => (uint)SelectedIndex | (uint)(Flags & 7) << 28;

    /// <summary>Find uses was chosen: the tile set and the tile index.</summary>
    public event Action<GameMakerBackground, int>? FindRequested;

    public Task Ready { get; }

    private double CellWidth => _set.GMS2TileWidth + 2 * _set.GMS2OutputBorderX;

    private double CellHeight => _set.GMS2TileHeight + 2 * _set.GMS2OutputBorderY;

    private async Task ShowAsync(TextureBitmaps textures)
    {
        if (_set.Texture is not { TexturePage: not null, SourceWidth: > 0, SourceHeight: > 0 } item || await textures.GetPieceAsync(item) is not { } picture) return;
        var image = new Image { Source = picture, Width = item.SourceWidth, Height = item.SourceHeight, Stretch = Stretch.None };
        // The page may hold the sheet without its empty margin: the picture goes back to its place in the full sheet, where the cells and the marker are measured.
        _canvas.Width = Math.Max(item.BoundingWidth, item.TargetX + item.SourceWidth);
        _canvas.Height = Math.Max(item.BoundingHeight, item.TargetY + item.SourceHeight);
        Canvas.SetLeft(image, item.TargetX);
        Canvas.SetTop(image, item.TargetY);
        _canvas.Children.Clear();
        _canvas.Children.Add(image);
        _canvas.Children.Add(_marker);
        Select(SelectedIndex);
    }

    /// <summary>Chooses a tile by index and moves the marker to its cell.</summary>
    public void Select(int index)
    {
        SelectedIndex = Math.Max(0, index);
        var columns = Math.Max(1, (int)_set.GMS2TileColumns);
        // The border is drawn inside its box, so the box is one border wider on each side and no pixel of the tile is covered.
        var line = _marker.BorderThickness.Left;
        _marker.Width = _set.GMS2TileWidth + 2 * line;
        _marker.Height = _set.GMS2TileHeight + 2 * line;
        Canvas.SetLeft(_marker, SelectedIndex % columns * CellWidth + _set.GMS2OutputBorderX - line);
        Canvas.SetTop(_marker, SelectedIndex / columns * CellHeight + _set.GMS2OutputBorderY - line);
    }

    private void OnPointer(object? sender, PointerPressedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(_canvas).Properties;
        if (!buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed) return; // right selects the tile its menu is about
        var at = e.GetPosition(_canvas);
        var columns = Math.Max(1, (int)_set.GMS2TileColumns);
        if (at.X < 0 || at.Y < 0 || CellWidth <= 0 || CellHeight <= 0) return;
        var index = (int)(at.Y / CellHeight) * columns + (int)(at.X / CellWidth);
        if (index < _set.GMS2TileCount) Select(index);
    }
}
