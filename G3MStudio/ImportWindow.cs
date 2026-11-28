using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>The owner's choices for an import: what happens to each found resource, and which kinds of content come in.</summary>
public sealed record ImportChoice(IReadOnlyList<(ImportItem Item, ImportAction Action)> Items, ImportParts Parts);

/// <summary>
/// The preview of an import: every resource found with what it brings, a choice for each name the data file already has (replace, skip, or add a copy for
/// sprites and sounds), and a tick for each kind of content. Nothing changes until Import; the import is then one undo step.
/// </summary>
public sealed class ImportWindow : Window
{
    private static readonly (ImportParts Part, string Label, string Tip, string Describe)[] PartKeys =
    [
        (ImportParts.Properties, "transfer.import.partProperties", "transfer.import.tipProperties", "transfer.import.hasProperties"),
        (ImportParts.Pictures, "transfer.import.partPictures", "transfer.import.tipPictures", "transfer.import.hasPictures"),
        (ImportParts.Audio, "transfer.import.partAudio", "transfer.import.tipAudio", "transfer.import.hasAudio"),
        (ImportParts.Code, "transfer.import.partCode", "transfer.import.tipCode", "transfer.import.hasCode"),
    ];

    private readonly ImportScan _scan;
    private readonly ImportAction[] _actions;
    private readonly IReadOnlyList<ImportAction> _defaults;
    private readonly Dictionary<ImportParts, CheckBox> _parts = [];
    private readonly ComboBox _existing = new() { Name = "ImportExisting" };
    private readonly ListBox _list = new() { Name = "ImportList", MaxHeight = 360, MinHeight = 120 };
    private readonly TextBlock _notes = new TextBlock { Name = "ImportNotes", TextWrapping = TextWrapping.Wrap }.TextSize("FontSize.Small");
    private readonly Button _ok = new() { Name = "ImportOk", Content = Loc.Current["transfer.import.ok"] };
    private bool _rendering;

    public ImportWindow(ImportScan scan, IReadOnlyList<ImportAction> defaults, string source)
    {
        (_scan, _actions, _defaults) = (scan, [.. defaults], defaults);
        Title = Loc.Current["transfer.import.title"];
        Width = 680;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _notes.Foreground = (IBrush?)Avalonia.Application.Current?.FindResource("Text.Muted");

        var present = scan.Parts;
        var parts = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        foreach (var (part, label, tip, _) in PartKeys.Where(p => present.HasFlag(p.Part)))
        {
            var box = new CheckBox { Name = "ImportPart" + part, Content = Loc.Current[label], IsChecked = true };
            ToolTip.SetTip(box, Loc.Current[tip]);
            box.IsCheckedChanged += (_, _) => Render();
            _parts[part] = box;
            parts.Children.Add(box);
        }

        foreach (var key in new[] { "transfer.import.existingReplace", "transfer.import.existingSkip", "transfer.import.existingCopy" }) _existing.Items.Add(Loc.Current[key]);
        _existing.SelectedIndex = 0;
        ToolTip.SetTip(_existing, Loc.Current["transfer.import.existingTip"]);
        _existing.SelectionChanged += (_, _) => ApplyExistingMode();

        DialogFrame.Wire(this, _ok, () => Close(new ImportChoice([.. _scan.Items.Select((item, i) => (item, _actions[i]))], Parts)), DialogRole.Primary);
        DialogFrame.Show(this, new StackPanel
        {
            Spacing = Mods.ModsUi.Space(2),
            Children =
            {
                new TextBlock { Text = Loc.Current.Format("transfer.import.header", ("count", scan.Items.Count), ("source", source)), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.Current["transfer.import.hint"], TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Hint }.TextSize("FontSize.Small"),
                parts,
                new WrapPanel { ItemSpacing = 8, LineSpacing = 8, IsVisible = scan.Items.Any(i => i.Exists && i.Refusal is null), Children = { new TextBlock { Text = Loc.Current["transfer.import.existing"], VerticalAlignment = VerticalAlignment.Center }, _existing } },
                _list,
            },
        }, [_ok, DialogFrame.Cancel(this, () => Close(null), "ImportCancel")], _notes, DialogScroll.Vertical);
        Render();
    }

    private ImportParts Parts => _parts.Where(p => p.Value.IsChecked == true).Aggregate(ImportParts.None, (all, p) => all | p.Key);

    // The mode applies to every resource the data file already has; a sprite or sound can take a copy, the others skip instead.
    private void ApplyExistingMode()
    {
        foreach (var (item, i) in _scan.Items.Select((item, i) => (item, i)))
        {
            if (!item.Exists || item.Refusal is not null) continue;
            _actions[i] = _existing.SelectedIndex switch { 1 => ImportAction.Skip, 2 when item.CanCopy => ImportAction.AddCopy, 2 => ImportAction.Skip, _ => ImportAction.Replace };
        }

        Render();
    }

    private void Render()
    {
        _rendering = true;
        _list.ItemsSource = _scan.Items.Select(Row).ToList();
        _rendering = false;
        var parts = Parts;
        var counted = _scan.Items.Select((item, i) => (item, Action: _actions[i] != ImportAction.Refused && ResourceImport.PartsTaken(item, _actions[i], parts) == ImportParts.None ? ImportAction.Skip : _actions[i])).ToList();
        int Count(params ImportAction[] actions) => counted.Count(c => actions.Contains(c.Action));
        var lines = new List<string>
        {
            Loc.Current.Format("transfer.import.counts", ("replace", Count(ImportAction.Replace)), ("add", Count(ImportAction.Add, ImportAction.AddCopy)), ("skip", Count(ImportAction.Skip)), ("refused", Count(ImportAction.Refused))),
        };
        if (_scan.Ignored.Count > 0)
            lines.Add(Loc.Current.Format("transfer.import.ignored", ("count", _scan.Ignored.Count), ("list", string.Join("; ", _scan.Ignored.Take(5)) + (_scan.Ignored.Count > 5 ? $" ... +{_scan.Ignored.Count - 5}" : ""))));
        lines.Add(Loc.Current["transfer.import.undo"]);
        _notes.Text = string.Join(Environment.NewLine, lines);
        _ok.IsEnabled = Count(ImportAction.Replace, ImportAction.Add, ImportAction.AddCopy) > 0;
    }

    private Grid Row(ImportItem item, int index)
    {
        var what = string.Join(", ", PartKeys.Where(p => item.Parts.HasFlag(p.Part)).Select(p => Describe(item, p.Part)));
        var off = ResourceImport.PartsTaken(item, _actions[index], Parts) == ImportParts.None;
        var why = item.Refusal ?? item.Note;
        var label = $"{Loc.Current["explorer.typeOne." + item.Type]}  {item.Name}  ({what})" + (why is null ? "" : "  " + why);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        if (item.Refusal is not null) text.Foreground = (IBrush?)Avalonia.Application.Current?.FindResource("Danger");
        else if (off) text.Classes.Add("muted");
        var choice = Choice(item, index);
        Grid.SetColumn(text, 1);
        return new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(1, GridUnitType.Star) }, Children = { choice, text } };
    }

    private static string Describe(ImportItem item, ImportParts part) => part switch
    {
        ImportParts.Pictures when item.Frames is var (count, width, height) => Loc.Current.Format("transfer.import.hasFrames", ("count", count), ("width", width), ("height", height)),
        _ => Loc.Current[PartKeys.First(p => p.Part == part).Describe],
    };

    // A found resource that can be imported gets a choice: replace, skip or copy for a name in use, add or skip for a new one.
    private Control Choice(ImportItem item, int index)
    {
        if (item.Refusal is not null) return new TextBlock { Text = Loc.Current["transfer.import.actionRefused"], MinWidth = 120, VerticalAlignment = VerticalAlignment.Center };
        var actions = item.Exists
            ? item.CanCopy ? [ImportAction.Replace, ImportAction.Skip, ImportAction.AddCopy] : new[] { ImportAction.Replace, ImportAction.Skip }
            : _defaults[index] == ImportAction.AddCopy ? [ImportAction.AddCopy, ImportAction.Skip] : [ImportAction.Add, ImportAction.Skip];
        var box = new ComboBox { MinWidth = 120 };
        foreach (var action in actions) box.Items.Add(Loc.Current[ActionKey(action)]);
        box.SelectedIndex = Math.Max(0, Array.IndexOf(actions, _actions[index]));
        ToolTip.SetTip(box, Loc.Current["transfer.import.actionTip"]);
        box.SelectionChanged += (_, _) =>
        {
            if (_rendering || box.SelectedIndex < 0) return;
            _actions[index] = actions[box.SelectedIndex];
            Render();
        };
        return box;
    }

    private static string ActionKey(ImportAction action) => action switch
    {
        ImportAction.Replace => "transfer.import.actionReplace",
        ImportAction.AddCopy => "transfer.import.actionCopy",
        ImportAction.Skip => "transfer.import.actionSkip",
        _ => "transfer.import.actionAdd",
    };

    /// <summary>The choices the owner accepted, or null.</summary>
    public async Task<ImportChoice?> AskAsync(Window owner) => await ShowDialog<ImportChoice?>(owner);
}
