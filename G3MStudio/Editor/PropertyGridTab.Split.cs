using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;

namespace G3MStudio.Editor;

public sealed partial class PropertyGridTab
{
    /// <summary>The header (a room, sprite, font, sound player, path or object tab) and the properties share the tab through a splitter at any window size.</summary>
    private static ScrollViewer Split(Control header, string type, DockPanel body, PaneMemory? memory)
    {
        var tall = header is RoomPreview or SpriteEditorView or TexturePagePreview or TextureItemView or PathEditor or CurveEditor || type is "fonts" or "uiLayers"; // a font's glyph list and a UI layer's tree, fields and preview need most of the tab, with a splitter instead of a cap
        var top = new RowDefinition(tall ? new GridLength(header is RoomPreview ? 13 : header is SpriteEditorView or TexturePagePreview or TextureItemView or PathEditor or CurveEditor ? 5 : 3, GridUnitType.Star) : GridLength.Auto) { MinHeight = tall ? (Core.Commands.AppCommands.Mobile && header is (SpriteEditorView or PathEditor) ? 480 : header is SpriteEditorView ? 320 : header is RoomPreview ? 150 : 200) : 48 };
        var bottom = new RowDefinition(header is RoomPreview ? 7 : 2, GridUnitType.Star) { MinHeight = header is RoomPreview ? 130 : 120 };
        var split = new Grid { RowDefinitions = { top, new RowDefinition(GridLength.Auto), bottom } };
        var splitter = new GridSplitter { Name = "PropertySplitter", Height = UiSizing.Grip, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows };
        ToolTip.SetTip(splitter, Loc.Current["fonts.dragResize"]);
        // A header that is not tall takes the room its content needs, at most 60% of the tab, and scrolls beyond that, until the user drags the splitter (a sound player is short: no cap, except on a phone, where it is not).
        // The cap is also set on the scroller itself: a row limit alone leaves the scroller measured at its full height with nothing to scroll.
        // It never scrolls sideways (the content wraps or ends in an ellipsis instead of being cut), and the right padding keeps the overlay scroll bar off the content.
        ScrollViewer? stacked = header is RoomPreview or SpriteEditorView or TexturePagePreview or TextureItemView or PathEditor or CurveEditor ? null : new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 14, 0), Content = header };
        var page = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Background = Avalonia.Media.Brushes.Transparent, Content = split };
        // The property list keeps the height the user gave it and the header takes what is left; the height is kept per editor type.
        var (key, sized) = ("properties." + type, false);
        // In the low tab of a phone in landscape, a header that scrolls inside a page that scrolls catches every swipe. There the header takes its whole height and the tab
        // scrolls as one page, with a strip at the right edge free of inner lists, so a swipe on it always moves the page.
        var flat = false;
        var (headerRow, listRow) = (top.Height, bottom.Height);
        // Below the room the rows need, the whole tab scrolls instead of cutting the lower part (the header and the list keep their minimum height).
        double Needed() => tall || sized ? top.MinHeight + splitter.Height + bottom.MinHeight : header is SoundPlayerView && !Core.Commands.AppCommands.Mobile ? header.DesiredSize.Height + splitter.Height + bottom.MinHeight : bottom.MinHeight / 0.4;
        void Fit()
        {
            var low = stacked is not null && Core.Commands.AppCommands.Mobile && page.Bounds.Height is > 0 and < UiSizing.OnePageBelow;
            if (low != flat) Flatten(low);
            if (flat) (split.Height, bottom.Height) = (double.NaN, new GridLength(Math.Max(bottom.MinHeight, page.Bounds.Height * 0.8)));
            else split.Height = Math.Max(page.Bounds.Height, Needed());
        }

        void Flatten(bool on)
        {
            flat = on;
            splitter.IsVisible = !on;
            page.Padding = on ? new Thickness(0, 0, 32, 0) : default;
            stacked?.VerticalScrollBarVisibility = on ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
            top.MaxHeight = bottom.MaxHeight = double.PositiveInfinity;
            stacked?.MaxHeight = double.PositiveInfinity;
            (top.Height, bottom.Height) = on ? (GridLength.Auto, bottom.Height) : (headerRow, listRow);
        }

        void Give(double height)
        {
            sized = true;
            top.MaxHeight = double.PositiveInfinity;
            stacked?.MaxHeight = double.PositiveInfinity;
            (headerRow, listRow) = (top.Height, bottom.Height) = (GridLength.Star, new GridLength(height));
            Fit();
        }

        if (memory?.Get(key) is { } saved) Give(saved);
        splitter.DragCompleted += (_, _) =>
        {
            if (bottom.ActualHeight < 1) return;
            var height = Math.Round(bottom.ActualHeight);
            Give(height);
            memory?.Set(key, height);
        };
        split.SizeChanged += (_, e) =>
        {
            if (flat) return;
            if (sized) bottom.MaxHeight = Math.Max(bottom.MinHeight, e.NewSize.Height - top.MinHeight - splitter.Height);
            else if (!tall && (header is not SoundPlayerView || Core.Commands.AppCommands.Mobile)) top.MaxHeight = (stacked ?? header).MaxHeight = e.NewSize.Height * 0.6;
        };
        // The room's toolbar wraps onto more rows in a narrow tab: its row keeps the room the toolbar and a usable canvas need, and the tab scrolls beyond that.
        if (header is RoomPreview room)
            room.LayoutUpdated += (_, _) =>
            {
                var needed = Math.Max(150, Math.Ceiling(room.MinimumHeight));
                if (Math.Abs(top.MinHeight - needed) < 0.5) return;
                top.MinHeight = needed;
                Fit();
            };
        Grid.SetRow(splitter, 1);
        Grid.SetRow(body, 2);
        split.Children.Add(stacked ?? header);
        split.Children.Add(splitter);
        split.Children.Add(body);
        page.SizeChanged += (_, _) => Fit();
        if (header is SoundPlayerView) header.SizeChanged += (_, _) => Fit();
        return page;
    }
}
