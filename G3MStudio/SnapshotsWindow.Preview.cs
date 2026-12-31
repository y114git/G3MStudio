using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Mods;
using G3MStudio.Theme;

namespace G3MStudio;

public sealed partial class SnapshotsWindow
{
    private enum PreviewKind { Text, Picture }
    private sealed record PreviewFile(string Name, string? Before, string? After, PreviewKind Kind)
    {
        public override string ToString() => Name;
    }

    private Task PreviewAsync() => RunAsync(async () =>
    {
        if (_changes.SelectedItem is not SnapshotChange { Deletion: null } change || Selected is not { } entry || _against.SelectedItem is not Entry against) return;
        var store = _link.Snapshots;
        var files = await Task.Run(() => PreviewFiles(
            change.Before is { } before ? store.ResourcePath(before) : null,
            change.After is not { } after ? null : against.Snapshot.Id.Length == 0 ? Path.Combine(_link.Folder, after.Path) : store.ResourcePath(after)));
        if (!IsVisible) return;
        var window = new Window { Title = change.Path, Width = 800, Height = 525, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var note = Label("");
        var picker = new ComboBox { ItemsSource = files }.Labeled("snapshots.file");
        var content = new ContentControl();
        var bitmaps = new List<Bitmap>();
        var revision = 0;
        async Task ReadAsync()
        {
            var version = ++revision;
            if (picker.SelectedItem is not PreviewFile file) return;
            content.Content = null;
            foreach (var bitmap in bitmaps) bitmap.Dispose();
            bitmaps.Clear();
            note.Text = Loc.Current["snapshots.loading"];
            try
            {
                if (file.Kind == PreviewKind.Text)
                {
                    var rows = await Task.Run(() =>
                    {
                        var left = file.Before is { } a ? File.ReadAllText(a) : "";
                        var right = file.After is { } b ? File.ReadAllText(b) : "";
                        return CodeView.Unified(CodeView.Lines(left, right, false), 3).Split('\n');
                    });
                    if (version != revision) return;
                    content.Content = DiffList(rows);
                }
                else
                {
                    var (before, after) = await Task.Run(() => ReadPictures(file));
                    if (version != revision)
                    {
                        before?.Dispose();
                        after?.Dispose();
                        return;
                    }
                    var images = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8 };
                    images.Children.Add(Picture(before, EntryText(entry)));
                    var right = Picture(after, EntryText(against));
                    Grid.SetColumn(right, 1);
                    images.Children.Add(right);
                    content.Content = images;
                }
                note.Text = "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                if (version == revision) note.Text = Loc.Current.Format("snapshots.error", ("reason", e.Message));
            }
        }

        Control Picture(Bitmap? bitmap, string title)
        {
            if (bitmap is null) return Panel(Label(title), Label(Loc.Current["mods.diff.none"]));
            bitmaps.Add(bitmap);
            var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            return Panel(Label(title), image);
        }

        window.Closed += (_, _) =>
        {
            revision++;
            foreach (var bitmap in bitmaps) bitmap.Dispose();
        };
        picker.SelectionChanged += (_, _) => ReadAsync().Forget();
        picker.IsVisible = files.Count > 0;
        if (files.Count == 0) note.Text = Loc.Current["snapshots.noPreview"];
        else picker.SelectedIndex = 0;
        DialogFrame.Show(window, Panel(picker, content), [DialogFrame.Close(window)], note);
        await window.ShowDialog(this);
    });

    private static ListBox DiffList(string[] rows) => new()
    {
        FontFamily = (FontFamily?)Application.Current?.FindResource("Font.Code") ?? FontFamily.Default,
        [ScrollViewer.HorizontalScrollBarVisibilityProperty] = ScrollBarVisibility.Auto,
        ItemsSource = rows,
        ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((line, _) => new TextBlock
        {
            Text = line,
            Foreground = line?.StartsWith('+') == true ? ModsUi.Ink(ChangeKind.Added)
                : line?.StartsWith('-') == true ? ModsUi.Ink(ChangeKind.Removed) : null,
        }),
    };

    private static (Bitmap? Before, Bitmap? After) ReadPictures(PreviewFile file)
    {
        var before = file.Before is { } left ? new Bitmap(left) : null;
        try { return (before, file.After is { } right ? new Bitmap(right) : null); }
        catch
        {
            before?.Dispose();
            throw;
        }
    }

    private static List<PreviewFile> PreviewFiles(string? before, string? after)
    {
        static Dictionary<string, string> Files(string? path)
        {
            if (path is null) return [];
            if (File.Exists(path)) return new(StringComparer.Ordinal) { [Path.GetFileName(path)] = path };
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(path, f), StringComparer.Ordinal);
        }

        var left = Files(before);
        var right = Files(after);
        var previews = new List<PreviewFile>();
        foreach (var name in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            var a = left.GetValueOrDefault(name);
            var b = right.GetValueOrDefault(name);
            var kind = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".json" or ".gml" or ".asm" or ".txt" or ".glsl" or ".hlsl" or ".vsh" or ".fsh" or ".vert" or ".frag" or ".xml" or ".yy" => (PreviewKind?)PreviewKind.Text,
                ".png" or ".jpeg" or ".jpg" or ".bmp" or ".webp" => PreviewKind.Picture,
                _ => null,
            };
            if (kind is { } supported) previews.Add(new(name, a, b, supported));
        }
        return previews;
    }
}
