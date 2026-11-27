using System.Text.RegularExpressions;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace G3MStudio.Editor;

/// <summary>Marks every match of the Search panel query on the lines on screen. It scans only those lines, so a long entry costs nothing.</summary>
internal sealed class SearchHighlightRenderer : IBackgroundRenderer
{
    public Regex? Pattern { get; set; }

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Pattern is not { } pattern || !textView.VisualLinesValid) return;
        var brush = new SolidColorBrush(OverlayBrush.Of("Selection.Bg", Colors.Gray), 0.45);
        try
        {
            foreach (var line in textView.VisualLines)
            {
                var document = line.FirstDocumentLine;
                foreach (Match m in pattern.Matches(textView.Document.GetText(document.Offset, document.Length)))
                    if (m.Length > 0)
                        foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = document.Offset + m.Index, Length = m.Length }))
                            drawingContext.DrawRectangle(brush, null, rect);
            }
        }
        catch (RegexMatchTimeoutException) { Pattern = null; } // a pattern that is too slow marks nothing, and is not tried again on every redraw
    }
}
