using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace G3MStudio.Theme;

/// <summary>
/// A text block for one mark (an arrow, a star, a dot) that draws it as a shape. No bundled font has these marks, and the font a system picks instead gives
/// them another size on every device. Colour, size and classes work as for any text.
/// </summary>
public sealed class MarkText : TextBlock
{
    public const string Open = "▼", Closed = "►", Dot = "●", More = "⋯", Star = "★", EmptyStar = "☆";

    private const double Grid = 12;

    private static readonly Geometry StarShape = Geometry.Parse("M6,1.4 L7.2,4.74 L10.76,4.85 L7.95,7.03 L8.94,10.45 L6,8.45 L3.06,10.45 L4.05,7.03 L1.24,4.85 L4.8,4.74 Z");

    private static readonly Dictionary<string, Geometry> Shapes = new()
    {
        [Open] = Geometry.Parse("M2,3.5 L10,3.5 L6,9 Z"),
        [Closed] = Geometry.Parse("M3.5,2 L9,6 L3.5,10 Z"),
        [Dot] = Geometry.Parse("M2.5,6 A3.5,3.5 0 1 1 9.5,6 A3.5,3.5 0 1 1 2.5,6 Z"),
        [More] = Geometry.Parse("M1,6 A1,1 0 1 1 3,6 A1,1 0 1 1 1,6 Z M5,6 A1,1 0 1 1 7,6 A1,1 0 1 1 5,6 Z M9,6 A1,1 0 1 1 11,6 A1,1 0 1 1 9,6 Z"),
        [Star] = StarShape,
        [EmptyStar] = StarShape,
    };

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize) => string.IsNullOrEmpty(Text) ? default : new Size(FontSize, FontSize);

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (Text is not { } text || !Shapes.TryGetValue(text, out var shape)) return;
        // The whole box takes the click, not only the lines of the shape.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var scale = FontSize / Grid;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(0, (Bounds.Height - FontSize) / 2)))
            context.DrawGeometry(text == EmptyStar ? null : Foreground, text is Star or EmptyStar ? new Pen(Foreground) : null, shape);
    }
}
