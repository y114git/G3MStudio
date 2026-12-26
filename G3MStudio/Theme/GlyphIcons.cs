using Avalonia.Controls;

namespace G3MStudio.Theme;

/// <summary>
/// Small vector marks for icon-only buttons. A text glyph (a chevron, a cross) sits low or high in its line box and never looks centred; a filled shape
/// is centred by the button, and it takes the colour the button gives its content, so it changes on hover and when disabled.
/// </summary>
public static class GlyphIcons
{
    private const string Down = "M1.5,3.5 L6,8 L10.5,3.5 L9.4,2.4 L6,5.8 L2.6,2.4 Z";
    private const string Up = "M1.5,8.5 L6,4 L10.5,8.5 L9.4,9.6 L6,6.2 L2.6,9.6 Z";
    private const string Cross = "M2,3.4 L3.4,2 L6,4.6 L8.6,2 L10,3.4 L7.4,6 L10,8.6 L8.6,10 L6,7.4 L3.4,10 L2,8.6 L4.6,6 Z";
    private const string Plus = "M5.2,1.5 L6.8,1.5 L6.8,5.2 L10.5,5.2 L10.5,6.8 L6.8,6.8 L6.8,10.5 L5.2,10.5 L5.2,6.8 L1.5,6.8 L1.5,5.2 L5.2,5.2 Z";
    private const string Minus = "M1.5,5.2 L10.5,5.2 L10.5,6.8 L1.5,6.8 Z";
    private const string Tick = "M1,6.5 L2.1,5.4 L4.6,7.9 L9.9,2.6 L11,3.7 L4.6,10.1 Z";
    // Drawn on a 24 grid, which the icon scales down: a whole check on the right, and the left one's two strokes kept apart from it.
    private const string Ticks = "M5.6,13.4 L7,12 L11.6,16.6 L21.6,6.6 L23,8 L11.6,19.4 Z M10.2,14.2 L17.6,6.8 L19,8.2 L11.6,15.6 Z M0.4,13.4 L1.8,12 L7.4,17.6 L6,19 Z";

    private const string Collapse = "M1.5,5.2 L6,0.7 L10.5,5.2 L9.6,6.1 L6,2.5 L2.4,6.1 Z M1.5,10.7 L6,6.2 L10.5,10.7 L9.6,11.6 L6,8 L2.4,11.6 Z";
    private const string Expand = "M1.5,7.1 L6,11.6 L10.5,7.1 L9.6,6.2 L6,9.8 L2.4,6.2 Z M1.5,1.6 L6,6.1 L10.5,1.6 L9.6,0.7 L6,4.3 L2.4,0.7 Z";

    private const string Left = "M8.5,1.5 L4,6 L8.5,10.5 L9.6,9.4 L6.2,6 L9.6,2.6 Z";
    private const string Right = "M3.5,1.5 L8,6 L3.5,10.5 L2.4,9.4 L5.8,6 L2.4,2.6 Z";

    public static Control Chevron(Avalonia.Layout.Orientation axis, bool towardsEnd) => Make(axis == Avalonia.Layout.Orientation.Vertical ? (towardsEnd ? Down : Up) : (towardsEnd ? Right : Left));

    /// <summary>Two chevrons pointing up: fold everything.</summary>
    public static Control CollapseAll() => Make(Collapse);

    /// <summary>Two chevrons pointing down: open everything.</summary>
    public static Control ExpandAll() => Make(Expand);

    public static Control Close() => Make(Cross);

    public static Control Add() => Make(Plus);

    /// <summary>A check mark: done with one item.</summary>
    public static Control Check() => Make(Tick);

    /// <summary>Two check marks: done with all of them.</summary>
    public static Control CheckAll() => Make(Ticks);

    public static Control Remove() => Make(Minus);

    private static PathIcon Make(string data) => new()
    {
        Data = Avalonia.Media.Geometry.Parse(data),
        Width = 12,
        Height = 12,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
    };
}
