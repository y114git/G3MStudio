using System.Globalization;
using Avalonia.Controls;
using G3MStudio.Core.Navigation;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Editor;

/// <summary>
/// Number fields and an object picker for the selected instances of a room. Typing a value sets it on every selected instance as one
/// undoable edit. With several selected the fields show the first instance; a field you do not touch is not changed.
/// </summary>
public sealed class InstanceInspector : StackPanel
{
    private static readonly (string Field, string Label)[] Numbers =
    [
        ("x", "rooms.inspector.x"), ("y", "rooms.inspector.y"), ("scalex", "rooms.inspector.scaleX"), ("scaley", "rooms.inspector.scaleY"),
        ("rotation", "rooms.inspector.rotation"), ("imageindex", "rooms.inspector.frame"), ("imagespeed", "rooms.inspector.speed"),
    ];

    private readonly Workspace _workspace;
    private readonly string _room;
    private readonly Dictionary<string, NumericUpDown> _boxes = [];
    private readonly ComboBox _object = new() { Name = "InstanceObject", MinWidth = 160 };
    private readonly TextBlock _title = new() { Name = "InstanceTitle", Classes = { "muted" } };
    private readonly Button _code = new() { Name = "InstanceCode", Content = Loc.Current["roomEditor.editInstanceCode"] };
    private readonly Button _goObject = new() { Name = "InstanceGoObject", Content = Loc.Current["cmd.go.object"], Classes = { "link" }, IsVisible = false };
    private readonly Button _goSprite = new() { Name = "InstanceGoSprite", Content = Loc.Current["cmd.go.sprite"], Classes = { "link" }, IsVisible = false };
    private IReadOnlyList<GameObject> _selection = [];
    private bool _building;
    private readonly Action<string>? _goTo;

    /// <summary>Gives the tooltip of a command with its live shortcut; the buttons keep the plain title until it is set.</summary>
    public Func<string, string>? TipFor { get; set; }

    public InstanceInspector(Workspace workspace, string room, Action<GameObject>? editCode = null, Action<string>? goTo = null)
    {
        (_workspace, _room) = (workspace, room);
        Name = "InstanceInspector";
        Spacing = 4;
        Children.Add(_title);
        foreach (var (field, label) in Numbers)
        {
            var box = new NumericUpDown { Name = "Instance_" + field, FormatString = field is "x" or "y" or "imageindex" ? "0" : "0.###", Increment = field is "x" or "y" or "imageindex" ? 1 : 0.1m, MinWidth = 120 };
            box.ValueChanged += (_, e) =>
            {
                if (!_building && e.NewValue is { } value) Set(field, value.ToString(CultureInfo.InvariantCulture));
            };
            _boxes[field] = box;
            Children.Add(new WrapPanel { ItemSpacing = 6, Children = { new TextBlock { Text = Loc.Current[label], MinWidth = 70, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, box } });
        }

        _object.ItemsSource = workspace.Data.GameObjects.Select(o => o?.Name?.Content).OfType<string>().ToList();
        _object.ItemTemplate = NicknameUi.Template(workspace.Nicknames, "objects");
        _object.SelectionChanged += (_, _) =>
        {
            if (!_building && _object.SelectedItem is string name) Set("object", name);
        };
        Children.Add(new WrapPanel { ItemSpacing = 6, Children = { new TextBlock { Text = Loc.Current["rooms.inspector.object"], MinWidth = 70, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, _object, _goObject, _goSprite } });
        if (goTo is not null)
        {
            _goObject.Click += (_, _) => { if (_selection.Count == 1 && ResourceLinks.ObjectKeyOf(_selection[0]) is { } key) goTo(key); };
            _goSprite.Click += (_, _) => { if (_selection.Count == 1 && ResourceLinks.SpriteKeyOf(_selection[0]) is { } key) goTo(key); };
        }
        _goTo = goTo;
        if (editCode is not null)
        {
            _code.Click += (_, _) =>
            {
                if (_selection.Count == 1) editCode(_selection[0]);
            };
            Children.Add(_code);
        }

        Show([]);
    }

    /// <summary>Lists the objects the file has now (one was created, renamed or deleted); the chosen object stays chosen while it exists.</summary>
    public void RefreshObjects()
    {
        var names = _workspace.Data.GameObjects.Select(o => o?.Name?.Content).OfType<string>().ToList();
        if (_object.ItemsSource is List<string> shown && shown.SequenceEqual(names)) return;
        var chosen = _object.SelectedItem as string;
        _building = true;
        _object.ItemsSource = names;
        _object.SelectedItem = chosen is not null && names.Contains(chosen) ? chosen : null;
        _building = false;
    }

    /// <summary>A nickname changed: the object list shows the new names.</summary>
    public void RefreshNames()
    {
        _building = true;
        NicknameUi.Relabel(_object, _workspace.Nicknames, "objects");
        _building = false;
    }

    /// <summary>Fills the fields from the first selected instance; with nothing selected they are disabled.</summary>
    public void Show(IReadOnlyList<GameObject> selection)
    {
        _building = true;
        _selection = selection;
        var first = selection.Count > 0 ? selection[0] : null;
        _title.Text = first is null ? Loc.Current["rooms.inspector.none"] : Loc.Current.Format("rooms.inspector.title", ("id", first.InstanceID), ("count", selection.Count));
        foreach (var (field, box) in _boxes)
        {
            box.GateKey(first is null ? "why.selectInstance" : null);
            if (box.Parent is Control row) row.IsVisible = first is not null; // the title says nothing is selected: no empty boxes
            box.Value = first is null ? null : (decimal)Read(first, field);
        }

        _code.IsVisible = selection.Count == 1;
        _goObject.IsVisible = _goTo is not null && selection.Count == 1 && ResourceLinks.ObjectKeyOf(selection[0]) is not null;
        _goSprite.IsVisible = _goTo is not null && selection.Count == 1 && ResourceLinks.SpriteKeyOf(selection[0]) is not null;
        ToolTip.SetTip(_goObject, TipFor?.Invoke("go.object") ?? _goObject.Content);
        ToolTip.SetTip(_goSprite, TipFor?.Invoke("go.sprite") ?? _goSprite.Content);
        _object.GateKey(first is null ? "why.selectInstance" : null);
        if (_object.Parent is Control objectRow) objectRow.IsVisible = first is not null;
        _object.SelectedItem = first?.ObjectDefinition?.Name.Content;
        _building = false;
    }

    private static double Read(GameObject i, string field) => field switch
    {
        "x" => i.X,
        "y" => i.Y,
        "scalex" => i.ScaleX,
        "scaley" => i.ScaleY,
        "rotation" => i.Rotation,
        "imageindex" => i.ImageIndex,
        _ => i.ImageSpeed,
    };

    /// <summary>Sets one field on every selected instance; values that are already right are skipped.</summary>
    public void Set(string field, string value)
    {
        // The box may hold a decimal or a huge number: whole fields are rounded here, and a value out of range is left alone.
        if (field is "x" or "y" or "imageindex")
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < int.MinValue || number > int.MaxValue) return;
            value = Math.Round(number).ToString(CultureInfo.InvariantCulture);
        }

        var commands = _selection.Select(i => new RoomInstanceCommand(_room, RoomInstanceCommand.Set, i.InstanceID, objectName: field) { Value = value }).ToList();
        if (commands.Count > 0) _workspace.Edit(commands.Count == 1 ? commands[0] : new GroupCommand(commands));
    }
}
