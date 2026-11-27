using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using G3MStudio.Core.Workspace;
using G3MStudio.Docking;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Panels;

/// <summary>
/// The Open Editors panel: one row per open editor tab, in the order of the groups. It reads the dock's own list of tabs (nothing is copied or kept),
/// and it listens to the dock only while it is on screen, so a closed panel costs nothing. The box above the list hides the tab strips of the editor groups.
/// </summary>
public sealed class OpenEditorsPanel : UserControl
{
    private sealed record Row(TabInfo Tab, string Title);

    private readonly StudioDock _dock;
    private readonly ListBox _list = new() { Name = "OpenEditorsList" };
    private readonly CheckBox _hide = new() { Name = "OpenEditorsHideTabs", Margin = new Avalonia.Thickness(8, 4) };
    private readonly TextBlock _empty = new TextBlock { Name = "OpenEditorsEmpty", Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, Margin = new Avalonia.Thickness(12), IsHitTestVisible = false }.Tr(TextBlock.TextProperty, "openEditors.empty");
    private bool _building;
    private bool _queued;

    /// <param name="dock">The dock whose tabs are listed.</param>
    /// <param name="menu">The context menu of a tab (the tab menu of the window).</param>
    /// <param name="setHidden">Stores the choice of the box (the setting that hides the tab strips).</param>
    public OpenEditorsPanel(StudioDock dock, Func<string, ContextMenu> menu, Action<bool> setHidden)
    {
        _dock = dock;
        _hide.Content = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Tr(TextBlock.TextProperty, "openEditors.hideTabs");
        ToolTip.SetTip(_hide, Loc.Current["openEditors.hideTabsTip"]);
        _hide.IsCheckedChanged += (_, _) => { if (!_building) setHidden(_hide.IsChecked == true); };
        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) => RowView(row, menu));
        _list.SelectionChanged += (_, _) =>
        {
            if (!_building && _list.SelectedItem is Row { Tab.Id: var id }) _dock.ShowTab(id);
        };
        Avalonia.Automation.AutomationProperties.SetName(_list, Loc.Current["panel.openeditors"]);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete || _list.SelectedItem is not Row { Tab: { Pinned: false, Id: var id } }) return;
            _dock.CloseTab(id);
            e.Handled = true;
        };
        var header = new Border { Child = _hide };
        DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        Content = new DockPanel { Children = { header, new Grid { Children = { _list, _empty } } } };
        AttachedToVisualTree += (_, _) =>
        {
            _dock.Changed += Queue;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => _dock.Changed -= Queue;
    }

    /// <summary>The titles shown, in order.</summary>
    public IReadOnlyList<string> Titles => [.. _list.Items.OfType<Row>().Select(r => r.Title)];

    // Many changes arrive together (a tab opens, a group is made, the front tab changes): one rebuild follows them.
    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            if (VisualRoot is not null) Refresh();
        });
    }

    private void Refresh()
    {
        _building = true;
        try
        {
            _hide.IsChecked = _dock.TabsHidden;
            var rows = _dock.OpenTabs().Select(t => new Row(t.Tab, t.Title)).ToList();
            _list.ItemsSource = rows;
            // The tab in front of the group last used is the chosen row.
            _list.SelectedItem = rows.FirstOrDefault(r => r.Tab.Id == _dock.ActiveTabId);
            _empty.IsVisible = rows.Count == 0;
        }
        finally { _building = false; }
    }

    private Grid RowView(Row? row, Func<string, ContextMenu> menu)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        if (row is null) return grid;
        var id = row.Tab.Id;
        if (_dock.TabIcon?.Invoke(row.Tab) is { } icon) grid.Children.Add(icon);
        var title = new TextBlock { Text = row.Title, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontStyle = row.Tab.Preview ? Avalonia.Media.FontStyle.Italic : Avalonia.Media.FontStyle.Normal };
        Grid.SetColumn(title, 1);
        var close = new Button { Content = GlyphIcons.Close(), Classes = { "icon" }, Margin = new Avalonia.Thickness(4, 0, 0, 0), IsVisible = !row.Tab.Pinned }.Labeled("openEditors.close");
        close.Click += (_, e) =>
        {
            _dock.CloseTab(id);
            e.Handled = true;
        };
        Grid.SetColumn(close, 2);
        grid.Children.Add(title);
        grid.Children.Add(close);
        // The same menu as the tab itself; its commands act on the tab in front, so the row's tab is brought to the front first.
        grid.ContextRequested += (_, e) =>
        {
            _dock.ShowTab(id);
            menu(id).Open(grid);
            e.Handled = true;
        };
        grid.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Middle || row.Tab.Pinned) return;
            _dock.CloseTab(id);
            e.Handled = true;
        };
        return grid;
    }
}
