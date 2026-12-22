using Avalonia;
using Avalonia.Controls;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Editor;

/// <summary>A path with its canvas and a point list: pick a point in the list or on the canvas and type its X and Y.</summary>
public sealed class PathEditor : DockPanel
{
    private readonly GameMakerPath _path;
    private readonly Workspace? _workspace;
    private readonly ListBox _points = new() { Name = "PathPoints" }; // the side column is 150 px at the least, less its right margin
    private readonly NumericUpDown _x = new() { Name = "PathPointX", FormatString = "0", Minimum = -100000, Maximum = 100000 };
    private readonly NumericUpDown _y = new() { Name = "PathPointY", FormatString = "0", Minimum = -100000, Maximum = 100000 };
    private readonly NumericUpDown _speed = new() { Name = "PathPointSpeed", FormatString = "0", Minimum = 0, Maximum = 10000 };
    private readonly NumericUpDown _shiftX = new() { Name = "PathShiftX", FormatString = "0", Minimum = -100000, Maximum = 100000, Value = 0 };
    private readonly NumericUpDown _shiftY = new() { Name = "PathShiftY", FormatString = "0", Minimum = -100000, Maximum = 100000, Value = 0 };
    private bool _building;

    public PathEditor(GameMakerPath path, Workspace? workspace)
    {
        (_path, _workspace) = (path, workspace);
        Name = "PathEditor";
        View = new PathView(path, workspace);
        var moveAll = new Button { Name = "PathMoveAll", Content = Loc.Current["paths.moveAll"] }.GateKey(workspace is null ? "why.readOnly" : null);
        moveAll.Click += (_, _) =>
        {
            if (_workspace is null || _shiftX.Value is not { } dx || _shiftY.Value is not { } dy || (dx == 0 && dy == 0)) return;
            _workspace.Edit(new PathPointsCommand(_path.Name.Content ?? "", PathPointsCommand.Shift, 0, (float)dx, (float)dy));
        };
        _pointFields.Children.Add(Labelled("X", _x));
        _pointFields.Children.Add(Labelled("Y", _y));
        _pointFields.Children.Add(Labelled(Loc.Current["paths.speed"], _speed));
        var side = new StackPanel { Margin = new Thickness(0, 0, 8, 0), Spacing = 4, Children = { _points, _pointFields, new Separator(), Operations(), new Separator(), new TextBlock { Text = Loc.Current["paths.moveAll"], Classes = { "muted" } }, Labelled("X", _shiftX), Labelled("Y", _shiftY), moveAll } };
        // The side column is taller than a small tab: it scrolls instead of cutting the last buttons.
        var sideScroll = new ScrollViewer { Content = side, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        // The property splitter below sizes the tab, so the view fills its row instead of a fixed height with its own drag bar.
        View.Height = double.NaN;
        Children.Add(G3MStudio.Theme.SideSplit.Around(View, new G3MStudio.Theme.SideColumn(sideScroll, "path.side", 200, 150, true, 260)));
        _points.SelectionChanged += (_, _) =>
        {
            if (!_building) View.Selected = _points.SelectedIndex;
        };
        View.SelectionChanged += Show;
        _x.ValueChanged += (_, _) => Move();
        _y.ValueChanged += (_, _) => Move();
        _speed.ValueChanged += (_, _) => ChangeSpeed();
        if (workspace is not null)
        {
            workspace.History.Changed += Refresh;
            DetachedFromVisualTree += (_, _) => workspace.History.Changed -= Refresh;
        }

        Refresh();
    }

    public PathView View { get; }

    /// <summary>Draws the named room behind the path, or nothing for an unknown name.</summary>
    public void ShowBackdrop(string? room)
    {
        var found = _workspace?.Data.Rooms.FirstOrDefault(r => r?.Name?.Content == room);
        View.Backdrop = found is null ? null : (new Rect(0, 0, found.Width, found.Height), [.. (found.Layers ?? []).SelectMany(l => l.InstancesData?.Instances ?? []).Select(i => new Point(i.X, i.Y))]);
    }

    private readonly CheckBox _closed = new() { Name = "PathClosed" };
    private readonly CheckBox _smooth = new() { Name = "PathSmooth" };

    // Reverse, mirror and flip work on the picked points, or on all of them when none is picked.
    private StackPanel Operations()
    {
        _closed.Content = Loc.Current["editors.path.closed"];
        _smooth.Content = Loc.Current["editors.path.smooth"];
        _closed.IsCheckedChanged += (_, _) => SetFlag(PathEditCommand.Closed, _closed);
        _smooth.IsCheckedChanged += (_, _) => SetFlag(PathEditCommand.Smooth, _smooth);
        var panel = new StackPanel { Spacing = 4 };
        foreach (var (name, key, operation) in new[] { ("PathReverse", "editors.path.reverse", PathEditCommand.Reverse), ("PathMirror", "editors.path.mirror", PathEditCommand.FlipX), ("PathFlip", "editors.path.flip", PathEditCommand.FlipY) })
        {
            var button = new Button { Name = name, Content = Loc.Current[key] }.GateKey(_workspace is null ? "why.readOnly" : null);
            button.Click += (_, _) =>
            {
                if (_path.Points.Count > 0) _workspace?.Edit(new PathEditCommand(_path.Name.Content ?? "", operation, [.. View.Picked.Order()])); // nothing to reverse or flip on an empty path
            };
            panel.Children.Add(button);
        }

        var reset = new Button { Name = "PathResetView", Content = Loc.Current["editors.path.resetView"] };
        reset.Click += (_, _) => View.ResetView();
        panel.Children.Add(reset);
        var backdrop = new ComboBox { Name = "PathBackdrop", MinWidth = 120, PlaceholderText = Loc.Current["editors.path.backdrop"], ItemsSource = _workspace?.Data.Rooms.Select(r => r.Name.Content).OfType<string>().ToList() ?? [] };
        if (_workspace is not null) backdrop.ItemTemplate = NicknameUi.Template(_workspace.Nicknames, "rooms");
        backdrop.SelectionChanged += (_, _) => ShowBackdrop(backdrop.SelectedItem as string);
        panel.Children.Add(backdrop);
        var snap = new NumericUpDown { Name = "PathSnap", FormatString = "0", Minimum = 0, Maximum = 1024, Value = 0, Increment = 8 };
        snap.ValueChanged += (_, _) => View.SnapStep = (int)(snap.Value ?? 0);
        panel.Children.Add(Labelled(Loc.Current["editors.path.snap"], snap));
        panel.Children.Add(_closed);
        panel.Children.Add(_smooth);
        return panel;
    }

    private void SetFlag(string operation, CheckBox box)
    {
        if (_building || _workspace is null) return;
        var on = box.IsChecked == true;
        if (on != (operation == PathEditCommand.Closed ? _path.IsClosed : _path.IsSmooth)) _workspace.Edit(new PathEditCommand(_path.Name.Content ?? "", operation, [], on ? 1 : 0));
    }

    private static DockPanel Labelled(string text, Control box)
    {
        var label = new TextBlock { Text = text, MinWidth = 70, MaxWidth = 70, TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(label, Avalonia.Controls.Dock.Left);
        return new DockPanel { Children = { label, box } };
    }

    private void ChangeSpeed()
    {
        if (_building || _workspace is null || View.Selected < 0 || View.Selected >= _path.Points.Count || _speed.Value is not { } percent) return;
        var factor = (float)percent / 100f;
        if (Math.Abs(_path.Points[View.Selected].Speed - factor) < 1e-6) return;
        _workspace.Edit(new PathPointsCommand(_path.Name.Content ?? "", PathPointsCommand.Speed, View.Selected, factor));
    }

    private void Refresh()
    {
        _building = true;
        _points.ItemsSource = _path.Points.Select((p, i) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1}  {p.X:0.##}, {p.Y:0.##}")).ToList();
        _points.SelectedIndex = View.Selected < _path.Points.Count ? View.Selected : -1;
        (_closed.IsChecked, _smooth.IsChecked) = (_path.IsClosed, _path.IsSmooth);
        _closed.GateKey(_workspace is null ? "why.readOnly" : null);
        _smooth.GateKey(_workspace is null ? "why.readOnly" : null);
        _building = false;
        Show();
    }

    private readonly StackPanel _pointFields = new() { Name = "PathPointFields", Spacing = 4 };

    private void Show()
    {
        _building = true;
        var point = View.Selected >= 0 && View.Selected < _path.Points.Count ? _path.Points[View.Selected] : null;
        var whyNot = point is null ? "why.selectPoint" : _workspace is null ? "why.readOnly" : null;
        _x.GateKey(whyNot);
        _y.GateKey(whyNot);
        _x.Value = point is null ? null : (decimal)Math.Round(point.X);
        _y.Value = point is null ? null : (decimal)Math.Round(point.Y);
        _speed.GateKey(whyNot);
        _pointFields.IsVisible = point is not null; // no point selected: no empty boxes
        _speed.Value = point is null ? null : (decimal)Math.Round(point.Speed * 100);
        _points.SelectedIndex = View.Selected < _path.Points.Count ? View.Selected : -1;
        _building = false;
    }

    private void Move()
    {
        if (_building || _workspace is null || View.Selected < 0 || View.Selected >= _path.Points.Count || _x.Value is not { } x || _y.Value is not { } y) return;
        var point = _path.Points[View.Selected];
        if (point.X == (float)x && point.Y == (float)y) return;
        _workspace.Edit(new PathPointsCommand(_path.Name.Content ?? "", PathPointsCommand.Move, View.Selected, (float)x, (float)y));
    }
}
