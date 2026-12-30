using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Notifications;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Notifications;

/// <summary>
/// The list behind the Notifications button of the status bar: a card per notification, newest first, its level shown by a coloured bar and label,
/// with a check to dismiss it and a double check in the header to dismiss them all (their names are in the tooltips).
/// </summary>
public sealed class NotificationList : Border
{
    private readonly NotificationCenter _center;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly Button _all = new() { Content = Bigger(GlyphIcons.CheckAll()), Classes = { "icon", "ghost" }, Tag = "dismissAll" };
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };

    public NotificationList(NotificationCenter center)
    {
        _center = center;
        Focusable = true;
        Width = Math.Min(420, Core.Settings.UiSizing.ScreenFit);
        MaxHeight = Math.Min(440, Core.Settings.UiSizing.ScreenFit); // taller than a phone, the flyout would scroll around the list as well
        Padding = new Thickness(8);
        _all.Click += (_, _) => _center.Clear();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _all, _title } };
        DockPanel.SetDock(_all, Avalonia.Controls.Dock.Right);
        DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        Child = new DockPanel { Children = { header, new ScrollViewer { Content = _rows } } };
        Refresh();
        // Subscribed only while shown: a list that is built and never attached must not stay rooted by the long-lived center.
        AttachedToVisualTree += (_, _) =>
        {
            center.Changed += Refresh;
            Refresh();
            Motion.Enter(this, scale: true);
        };
        DetachedFromVisualTree += (_, _) => center.Changed -= Refresh;
    }

    private void Refresh()
    {
        _rows.Children.Clear();
        var loc = Loc.Current;
        // Set on every refresh, so a language picked while the list lives shows the next time it opens.
        _title.Text = loc["notify.title"];
        _all.Labeled("notify.dismissAll").IsVisible = _center.History.Count > 0;
        if (_center.History.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = loc["notify.empty"], Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16) });
            return;
        }

        var at = 0;
        foreach (var item in _center.History.Reverse()) _rows.Children.Add(Row(item, loc, at++));
    }

    private Border Row(Notification item, Localizer loc, int index)
    {
        var accent = Resource<IBrush>(item.Level switch { NotificationLevel.Error => "Danger", NotificationLevel.Warning => "Warning", _ => "Info" }) ?? Brushes.Gray;
        var level = loc[item.Level switch { NotificationLevel.Error => "notify.error", NotificationLevel.Warning => "notify.warning", _ => "notify.info" }];
        var dismiss = new Button { Content = Bigger(GlyphIcons.Check()), Classes = { "icon", "ghost" }, VerticalAlignment = VerticalAlignment.Top, Tag = "dismiss" }.Labeled("notify.close");
        dismiss.Click += (_, _) =>
        {
            _center.Remove(item.Id);
            // The rows were rebuilt, so the focused button is gone: move focus to the next Dismiss, or to the list when none is left.
            var left = _rows.GetLogicalDescendants().OfType<Button>().Where(b => b.Tag as string == "dismiss").ToList();
            (left.ElementAtOrDefault(index) ?? left.LastOrDefault() ?? (Control)this).Focus();
        };

        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = level, Foreground = accent, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = item.Time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture), Classes = { "muted" } },
            },
        };
        var body = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { head, new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap } } };
        // The button keeps a column of its own, so the text wraps before it and never runs under it.
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(10, 8, 6, 8), Children = { body, dismiss } };
        Grid.SetColumn(dismiss, 1);
        var bar = new Rectangle { Width = 3, Fill = accent };
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Left);
        return new Border
        {
            Background = Resource<IBrush>("Bg.Surface"),
            BorderBrush = Resource<IBrush>("Border.Subtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = Resource<CornerRadius?>("Radius.Control") ?? new CornerRadius(4),
            ClipToBounds = true,
            Tag = item.Level,
            Child = new DockPanel { Children = { bar, content } },
        };
    }

    // The marks are the only label these buttons show, so they are drawn larger than the 12 px of a toolbar glyph.
    private static Control Bigger(Control icon)
    {
        icon.Width = icon.Height = 16;
        return icon;
    }

    private static T? Resource<T>(string key) => Application.Current?.FindResource(key) is T value ? value : default;
}
