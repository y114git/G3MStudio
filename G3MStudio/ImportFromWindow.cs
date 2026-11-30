using G3MStudio.Theme;
using Avalonia.Controls;
using Avalonia.Media;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>
/// The first step of Import Resources from Another Data File: the resources of that file, narrowed by type and name, ticked one by one or all shown at once.
/// The answer is the ticked resources, or null when cancelled; the copy preview comes next.
/// </summary>
public sealed class ImportFromWindow : Window
{
    private readonly List<(string Type, string Name, string Label)> _all;
    private readonly HashSet<(string Type, string Name)> _ticked = [];
    private readonly Dictionary<(string Type, string Name), string> _labels = [];
    private readonly ComboBox _type = new() { Name = "ImportFromType", MinWidth = 160 };
    private readonly TextBox _filter = new() { Name = "ImportFromFilter", PlaceholderText = Loc.Current["importFrom.filter"], MinWidth = 200 };
    private readonly ListBox _list = new() { Name = "ImportFromList", MaxHeight = 360, MinHeight = 160 };
    private readonly TextBlock _count = new TextBlock { Name = "ImportFromCount", TextWrapping = TextWrapping.Wrap }.TextSize("FontSize.Small");
    private readonly Button _ok = new() { Name = "ImportFromOk", Content = Loc.Current["importFrom.next"], IsEnabled = false };
    private readonly string[] _types;
    private bool _rendering;

    public ImportFromWindow(Workspace source)
    {
        Title = Loc.Current.Format("importFrom.title", ("source", source.Name));
        Width = 560;
        MinWidth = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _all = Items(source);
        foreach (var (type, name, label) in _all) _labels.TryAdd((type, name), label);
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<(string Type, string Name)>((item, _) => Row(item));
        _types = [.. CopyPlanner.Supported.Where(t => _all.Any(i => i.Type == t))];
        _type.Items.Add(Loc.Current["importFrom.allTypes"]);
        foreach (var type in _types) _type.Items.Add(Loc.Current["explorer.type." + type]);
        _type.SelectedIndex = 0;
        _type.SelectionChanged += (_, _) => Render();
        _filter.TextChanged += (_, _) => Render();
        _count.Foreground = (IBrush?)Avalonia.Application.Current?.FindResource("Text.Muted");
        var all = new Button { Name = "ImportFromSelectShown", Content = Loc.Current["importFrom.selectShown"] };
        all.Click += (_, _) => Tick(Shown(), true);
        var none = new Button { Name = "ImportFromClear", Content = Loc.Current["importFrom.clear"] };
        none.Click += (_, _) => Tick([.. _ticked], false);
        DialogFrame.Wire(this, _ok, () => Close(_ticked.Count == 0 ? null : (IReadOnlyList<(string Type, string Name)>)[.. _all.Select(i => (i.Type, i.Name)).Where(_ticked.Contains)]), DialogRole.Primary);
        DialogFrame.Show(this, new StackPanel
        {
            Spacing = Mods.ModsUi.Space(2),
            Children =
            {
                new TextBlock { Text = Loc.Current["importFrom.hint"], TextWrapping = TextWrapping.Wrap },
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _type, _filter } },
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { all, none } },
                _list,
            },
        }, [_ok, DialogFrame.Cancel(this, () => Close(null), "ImportFromCancel")], _count, DialogScroll.Vertical);
        Render();
    }

    // Every resource the copy can take, in Explorer order, by the name the Explorer shows (a nickname with the real name behind it).
    private static List<(string Type, string Name, string Label)> Items(Workspace source)
    {
        var items = new List<(string, string, string)>();
        using (source.Lock.Read())
            foreach (var type in ResourceTypes.All.Where(t => CopyPlanner.Supported.Contains(t.Key)))
                foreach (var item in type.Items(source.Data) ?? [])
                    if (ResourceTypes.NameOf(item) is { Length: > 0 } name) items.Add((type.Key, name, source.Nicknames.Label(type.Key, name)));
        return items;
    }

    private List<(string Type, string Name)> Shown()
    {
        var type = _type.SelectedIndex > 0 ? _types[_type.SelectedIndex - 1] : null;
        var text = _filter.Text?.Trim() ?? "";
        return [.. _all.Where(i => (type is null || i.Type == type) && (text.Length == 0 || i.Label.Contains(text, StringComparison.OrdinalIgnoreCase))).Select(i => (i.Type, i.Name))];
    }

    private void Tick(IEnumerable<(string Type, string Name)> items, bool on)
    {
        foreach (var item in items)
            if (on) _ticked.Add(item);
            else _ticked.Remove(item);
        Render();
    }

    private void Render()
    {
        _rendering = true;
        _list.ItemsSource = Shown();
        _rendering = false;
        Count();
    }

    // Rows are made only for what is in view, so a file with thousands of code entries opens at once.
    private CheckBox Row((string Type, string Name) item)
    {
        var box = new CheckBox { Content = $"{Loc.Current["explorer.type." + item.Type]}  {_labels.GetValueOrDefault(item, item.Name)}", IsChecked = _ticked.Contains(item) };
        box.IsCheckedChanged += (_, _) =>
        {
            if (_rendering) return;
            if (box.IsChecked == true) _ticked.Add(item);
            else _ticked.Remove(item);
            Count();
        };
        return box;
    }

    private void Count()
    {
        _count.Text = Loc.Current.Format("importFrom.count", ("count", _ticked.Count), ("total", _all.Count));
        _ok.IsEnabled = _ticked.Count > 0;
    }

    /// <summary>The ticked resources, or null.</summary>
    public async Task<IReadOnlyList<(string Type, string Name)>?> AskAsync(Window owner) => await ShowDialog<IReadOnlyList<(string Type, string Name)>?>(owner);
}
