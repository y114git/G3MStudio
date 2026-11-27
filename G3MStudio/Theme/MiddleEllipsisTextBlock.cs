using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace G3MStudio.Theme;

/// <summary>Cuts a text in the middle ("Verylong…word"): the pure part of <see cref="MiddleEllipsisTextBlock"/>, kept apart from fonts so it can be tested exactly.</summary>
public static class MiddleEllipsis
{
    public const string Mark = "…";

    /// <summary>
    /// The text itself when <paramref name="fits"/> accepts it, else the longest head and tail (the head gets the odd one) joined by an ellipsis that it accepts,
    /// at least the ellipsis alone. A surrogate pair or a letter with its combining marks is never split.
    /// </summary>
    public static string Fit(string text, Func<string, bool> fits)
    {
        if (text.Length == 0 || fits(text)) return text;
        var starts = StringInfo.ParseCombiningCharacters(text);
        var count = starts.Length;
        string Build(int kept)
        {
            var (head, tail) = ((kept + 1) / 2, kept / 2);
            return string.Concat(text.AsSpan(0, head < count ? starts[head] : text.Length), Mark, text.AsSpan(tail == 0 ? text.Length : starts[count - tail]));
        }

        // Longer keeps are wider, so the largest keep that fits is found by halving.
        int low = 0, high = count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (fits(Build(mid))) low = mid;
            else high = mid - 1;
        }

        return Build(low);
    }

    /// <summary>Cuts only the words (runs without a space) that do not fit on a line alone; the spaces stay, so the rest still wraps at word borders.</summary>
    public static string FitWords(string text, Func<string, bool> wordFits)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !char.IsWhiteSpace(text[i])) continue;
            if (i > start) result.Append(Fit(text[start..i], wordFits));
            if (i < text.Length) result.Append(text[i]);
            start = i + 1;
        }

        return result.ToString();
    }
}

/// <summary>
/// A text block for names and paths whose useful part is at the end too. What does not fit is cut in the middle with an ellipsis, measured with the real font:
/// on one line, or (with wrapping) only the words wider than a line, and the whole text only when <see cref="TextBlock.MaxLines"/> or the given height is still too small.
/// The full text goes in <see cref="FullText"/>; it is the tooltip and the accessible name while the shown text is shorter.
/// </summary>
public sealed class MiddleEllipsisTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> FullTextProperty = AvaloniaProperty.Register<MiddleEllipsisTextBlock, string?>(nameof(FullText));

    static MiddleEllipsisTextBlock() => FullTextProperty.Changed.AddClassHandler<MiddleEllipsisTextBlock>((block, _) => block.InvalidateMeasure());

    private (string Full, double Width, double Height, string Font, TextWrapping Wrap, int Lines, string Shown)? _last;
    private bool _ownTip;
    private bool _ownName;

    public string? FullText
    {
        get => GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    // Styles written for TextBlock (muted, headings) apply to this one too.
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        Show(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Only a room clearly smaller than the measured text changes it: a text swap here invalidates the measure, so a rounding difference must not trigger one.
        if (finalSize.Width + 0.5 < DesiredSize.Width) Show(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    private void Show(Size room)
    {
        var full = FullText ?? "";
        var shown = Shorten(full, room);
        if (Text != shown) SetCurrentValue(TextProperty, shown);
        var cut = shown != full;
        if (cut)
        {
            // A tip the owner set (a hover card, a longer description) is kept.
            if (_ownTip || ToolTip.GetTip(this) is null)
            {
                ToolTip.SetTip(this, full);
                _ownTip = true;
            }

            if (_ownName || AutomationProperties.GetName(this) is null)
            {
                AutomationProperties.SetName(this, full);
                _ownName = true;
            }
        }
        else
        {
            if (_ownTip) ClearValue(ToolTip.TipProperty);
            if (_ownName) ClearValue(AutomationProperties.NameProperty);
            (_ownTip, _ownName) = (false, false);
        }
    }

    private string Shorten(string full, Size room)
    {
        if (full.Length == 0 || room.Width <= 0) return full;
        if (double.IsInfinity(room.Width)) return _last is { } kept && kept.Full == full ? kept.Shown : full; // an unconstrained measure keeps the cut an arrange made, so the two do not undo each other
        var font = $"{FontFamily}|{FontStyle}|{FontWeight}|{FontStretch}|{FontSize}|{LineHeight}";
        if (_last is { } last && last.Full == full && last.Width == room.Width && last.Height == room.Height && last.Font == font && last.Wrap == TextWrapping && last.Lines == MaxLines) return last.Shown;

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        FormattedText Measure(string text, double wrapAt = double.PositiveInfinity) =>
            new(text, CultureInfo.CurrentCulture, FlowDirection, typeface, FontSize, null) { MaxTextWidth = wrapAt };
        var width = room.Width - Padding.Left - Padding.Right + 0.01; // the layout rounds; a text that exactly fills the room fits

        string shown;
        if (TextWrapping == TextWrapping.NoWrap) shown = MiddleEllipsis.Fit(full, t => Measure(t).Width <= width);
        else
        {
            shown = MiddleEllipsis.FitWords(full, t => Measure(t).Width <= width);
            var line = double.IsNaN(LineHeight) ? Measure("Ag").Height : LineHeight;
            var limit = Math.Min(MaxLines > 0 ? MaxLines * line : double.PositiveInfinity, room.Height);
            if (!double.IsInfinity(limit)) shown = MiddleEllipsis.Fit(shown, t => Measure(t, width).Height <= limit + 0.5);
        }

        _last = (full, room.Width, room.Height, font, TextWrapping, MaxLines, shown);
        return shown;
    }
}
