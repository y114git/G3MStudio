using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.History;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>What the open UTMT project does not have yet: the edits waiting to be written, with a box each when the user picks them, and the ones it has no place for.</summary>
public sealed class UtmtAssetsWindow : Window
{
    private readonly ProjectLink _link;
    private readonly ListBox _pending = new() { Name = "PendingAssets", MinHeight = 120 };
    private readonly TextBlock _lost = new() { Name = "UnsupportedAssets", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), [HelpText.KindProperty] = HelpKind.Hint };
    private readonly Button _write;
    private readonly TextBlock _message = new() { Name = "PendingMessage", TextWrapping = TextWrapping.Wrap };

    public UtmtAssetsWindow(ProjectLink link)
    {
        _link = link;
        Title = Loc.Current["project.pending.title"];
        Width = 520;
        Height = 480;
        MinWidth = 380;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _pending.ItemTemplate = new FuncDataTemplate<UtmtAsset>((asset, _) => Row(asset));
        _write = new Button { Name = "WriteNow", Content = Loc.Current["project.pending.write"] };
        _write.Click += (_, _) => WriteAsync().Forget();
        var lost = new ScrollViewer { MaxHeight = 120, Content = _lost };
        DockPanel.SetDock(lost, Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(_hint, Avalonia.Controls.Dock.Top);
        DialogFrame.Show(this, new DockPanel { LastChildFill = true, Children = { _hint, lost, _pending } }, [_write, DialogFrame.Close(this)], _message);
        Opened += (_, _) => RefreshAsync().Forget();
    }

    /// <summary>The type and the name of an asset, as the lists of the window and the questions about it show them.</summary>
    internal static string Text(UtmtAsset asset) => asset.TypeKey == "data" ? Loc.Current["project.utmt.otherEdits"]
        : asset.Name.Length == 0 ? HistoryView.TypeLabel(asset.TypeKey) : $"{HistoryView.TypeLabel(asset.TypeKey)}: {asset.Name}";

    private Control Row(UtmtAsset? asset)
    {
        if (asset is null) return new Control();
        if (!_link.Settings.Marked) return new TextBlock { Text = Text(asset), TextWrapping = TextWrapping.Wrap };
        var box = new CheckBox { Content = Text(asset), IsChecked = _link.MarkedAssets.Contains(asset) };
        box.IsCheckedChanged += (_, _) => _link.Mark(asset, box.IsChecked == true);
        return box;
    }

    private async Task RefreshAsync()
    {
        try
        {
            var pending = await _link.PendingAssetsAsync();
            _pending.ItemsSource = pending.OrderBy(Text, StringComparer.OrdinalIgnoreCase).ToList();
            _write.IsEnabled = _pending.IsVisible = pending.Length > 0;
            _hint.Text = pending.Length == 0 ? "" : Loc.Current[_link.Settings.Marked ? "project.pending.hintMarked" : "project.pending.hint"];
            if (pending.Length == 0 && string.IsNullOrEmpty(_message.Text) && _link.UnsupportedEdits.Count == 0) _message.Text = Loc.Current["project.pending.none"];
        }
        catch (InvalidOperationException e)
        {
            _message.Text = e.Message; // a write is running
        }

        var lost = _link.UnsupportedEdits.Select(Text).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        _lost.Text = lost.Count == 0 ? "" : Loc.Current["project.pending.unsupported"] + Environment.NewLine + string.Join(Environment.NewLine, lost);
    }

    private async Task WriteAsync()
    {
        _write.IsEnabled = false;
        try
        {
            var written = await _link.SaveToProjectAsync();
            _message.Text = Loc.Current.Format("project.pending.written", ("count", written));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
        {
            _message.Text = Loc.Current.Format("project.writeFailed", ("reason", e.Message));
        }

        await RefreshAsync();
    }
}
