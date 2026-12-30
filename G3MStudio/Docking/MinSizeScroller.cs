using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace G3MStudio.Docking;

/// <summary>
/// Hosts a panel at least <c>minWidth</c> by <c>minHeight</c> in size. In a smaller space (a small floating window, a low dock) the panel keeps that size and
/// scrolls, so its list keeps more than one row and its buttons are not cut off. In a larger space it fills it, as if it were not wrapped.
/// </summary>
internal sealed class MinSizeScroller : Decorator
{
    private readonly Filler _inner;
    private readonly double _minWidth, _minHeight;

    public MinSizeScroller(Control content, double minWidth, double minHeight)
    {
        (_minWidth, _minHeight) = (minWidth, minHeight);
        _inner = new Filler(minWidth, minHeight);
        // A new layout is filled before the old one is released: the panel leaves the old wrapper here.
        if (content.Parent is Filler { Parent: ScrollViewer { Parent: MinSizeScroller old } }) old.Release();
        _inner.Child = content;
        Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _inner };
    }

    /// <summary>
    /// Lets go of the panel so another host can take it; a panel is one control for the whole session. The host takes itself apart too: the compositor still points
    /// from the panel at the wrapper it had, and a wrapper that keeps its parents would keep the whole layout it belonged to alive.
    /// </summary>
    public void Release()
    {
        _inner.Child = null;
        if (Child is ScrollViewer scroll) scroll.Content = null;
        Child = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var bar = this.TryFindResource("Scrollbar.Width", ActualThemeVariant, out var found) && found is double size ? size : 0;
        // The bars follow the space of the host, never the viewport. Left to themselves (Auto) they would stay once shown:
        // they shrink the viewport below the panel, which keeps the size of the host, so there is "something to scroll" for good.
        var narrow = availableSize.Width < _minWidth;
        var low = availableSize.Height - (narrow ? bar : 0) < _minHeight;
        narrow |= low && availableSize.Width - bar < _minWidth && _minWidth > 0;
        if (Child is ScrollViewer scroll)
        {
            scroll.HorizontalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            scroll.VerticalScrollBarVisibility = low ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        }

        _inner.Fit(availableSize, low ? bar : 0);
        return base.MeasureOverride(availableSize);
    }

    // The panel gets an explicit size, never an infinite one, so it keeps filling a space it is given (a list scrolls itself) instead of growing to its content.
    // The scroll viewer measures its content without a limit and then arranges it at the space it has, so the panel is measured at the space of the host (Fit, at
    // least the minimum) and arranged at that same size; measuring it once at the minimum and again at the arranged size made every layout pass measure a tab's
    // whole panel twice. No property is set on the way, so an arrange that differs from the measure cannot invalidate the measure again.
    private sealed class Filler(double minWidth, double minHeight) : Decorator
    {
        private Size _space = new(minWidth, minHeight);
        private Size _measured;

        // In a low space the vertical bar takes its width from the panel, or it would scroll sideways as well.
        public void Fit(Size available, double tall)
        {
            var space = new Size(double.IsInfinity(available.Width) ? minWidth : Math.Max(available.Width - tall, minWidth), double.IsInfinity(available.Height) ? minHeight : Math.Max(available.Height, minHeight));
            if (space == _space) return;
            _space = space;
            InvalidateMeasure(); // the scroll viewer asks with the same unlimited size as before, so the panel would keep its old measure
        }

        // A side that does not scroll is measured with the viewport; one that does, without a limit.
        protected override Size MeasureOverride(Size availableSize)
        {
            _measured = new Size(double.IsInfinity(availableSize.Width) ? _space.Width : Math.Max(availableSize.Width, minWidth),
                double.IsInfinity(availableSize.Height) ? _space.Height : Math.Max(availableSize.Height, minHeight));
            Child?.Measure(_measured);
            return _measured;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = new Size(Math.Max(finalSize.Width, minWidth), Math.Max(finalSize.Height, minHeight));
            // A host that arranges at another size than it measured (an unbounded parent) measures the panel again. Layout rounding alone never does: at a scaled UI
            // the measured 721.4 is arranged as 722, and measuring the panel again at 722 invalidates this control, whose measure puts it back at 721.4, so the layout
            // loops until the pass gives up and leaves the whole panel stale (a fold or a longer text that shows only after the window is resized).
            // shortcut: rounding differences are taken as anything under 4 px, which holds above a 50 percent UI scale; upgrade if a real host arranges within 4 px of its measure.
            if (Math.Abs(size.Width - _measured.Width) >= 4 || Math.Abs(size.Height - _measured.Height) >= 4) Child?.Measure(size);
            Child?.Arrange(new Rect(size));
            return size;
        }
    }
}
