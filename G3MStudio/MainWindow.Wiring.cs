using G3MStudio.Core.Workspace;

namespace G3MStudio;

public sealed partial class MainWindow
{
    private Avalonia.Controls.Image? TabIcon(G3MStudio.Core.Workspace.TabInfo tab)
    {
        if (tab.Key.IndexOf(':', StringComparison.Ordinal) is not (>= 0 and var colon)) return null;
        var type = tab.Key[..colon];
        var icon = G3MStudio.Explorer.ResourceIcons.KeyOf(type, tab.Key[(colon + 1)..]);
        var image = new Avalonia.Controls.Image { Width = 22, Height = 16, Margin = new Avalonia.Thickness(0, 0, 6, 0), Source = G3MStudio.Explorer.ResourceIcons.Of(icon, TabIconColour(false, false)) };
        // The vector icon is tinted like an Explorer row: grey, the text colour under the pointer, the dark text on the chosen tab.
        image.AttachedToVisualTree += (_, _) =>
        {
            if (Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Dock.Avalonia.Controls.DocumentTabStripItem>(image) is not { } item) return;
            void Retint() { if (image.Source is Avalonia.Media.DrawingImage) image.Source = G3MStudio.Explorer.ResourceIcons.Of(icon, TabIconColour(item.IsSelected, item.IsPointerOver)); }
            item.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.SelectingItemsControl.IsSelectedProperty || e.Property == Avalonia.Input.InputElement.IsPointerOverProperty) Retint(); };
            Retint();
        };
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        if (_thumbs is { } pictures && ResourceThumbnails.CanHavePicture(type))
        {
            if (pictures.TryGet(tab.Key, out var cached)) { if (cached is not null) image.Source = cached; }
            else _ = ShowTabPicture(image, pictures, tab.Key);
        }

        return image;
    }

    private Avalonia.Media.Color TabIconColour(bool selected, bool pointerOver) =>
        Avalonia.Controls.ResourceNodeExtensions.TryFindResource(this, selected ? "Text.OnAccent" : pointerOver ? "Text" : "Text.Muted", ActualThemeVariant, out var found) && found is Avalonia.Media.ISolidColorBrush brush ? brush.Color : Avalonia.Media.Colors.Gray;

    private static async Task ShowTabPicture(Avalonia.Controls.Image image, G3MStudio.Explorer.ThumbnailService pictures, string key)
    {
        try
        {
            if (await pictures.GetAsync(key) is { } picture) image.Source = picture;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            // The tab keeps the icon of its type.
        }
    }

    private void WireExplorer()
    {
        Explorer.MenuRequested += ShowExplorerMenu;
        Explorer.EditQuick = EditQuick;
        Explorer.CurrentSettings = () => Workspaces.Settings.Current;
        Explorer.EditSettings = change => Workspaces.Settings.Update(change);
        Explorer.DropOnto = DropOntoRow;
        Explorer.ReorderOnto = (key, target) =>
        {
            if (Workspaces.Current is { } open && ResourceTypes.SplitKey(key) is var (type, name)) MoveResourceAsync(open, type, name, 0, target.Text).Forget();
        };
        Explorer.ViewToggleRequested += ToggleFolderView;
        Explorer.OptionsFoldChanged += folded => Workspaces.Settings.Update(x => x with { ExplorerOptionsFolded = folded });
        Explorer.ZoomChanged += zoom => Workspaces.Settings.Update(x => x with { ExplorerZoom = zoom }, notify: false);
        Explorer.CommandRequested += id => Registry?.Execute(id);
        Explorer.Pictures = _thumbs = new G3MStudio.Explorer.ThumbnailService(() => Workspaces.Current, () => _textures, () => Memory.IsLow);
        G3MStudio.Editor.LinkContext.SetPictures(this, _thumbs);
        Docking.TabIcon = TabIcon;
        AddHandler(G3MStudio.Editor.LinkContext.RequestedEvent, OnLinkRequested);
        // A floated editor or panel is in a window of its own, out of reach of the two above.
        Docking.FloatCreated = window =>
        {
            G3MStudio.Editor.LinkContext.SetPictures(window, _thumbs);
            window.AddHandler(G3MStudio.Editor.LinkContext.RequestedEvent, OnLinkRequested);
            // The shortcuts work in a floated editor too, on the focus of that window.
            window.AddHandler(KeyDownEvent, (sender, e) =>
            {
                _keyWindow = window;
                try { OnKeyDown(sender, e); }
                finally { _keyWindow = null; }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        };
        G3MStudio.Explorer.HoverCards.Bind(this,
            key => Workspaces.Current is { } ws ? ResourceHover.Describe(ws.Data, ws.Nicknames, key) : null,
            name => Workspaces.Current is { } ws ? G3MStudio.Editor.GmlNames.CardKey(ws, name) : null,
            (key, cancel) => _thumbs?.GetAsync(key, cancel) ?? Task.FromResult<Avalonia.Media.IImage?>(null));
        Closed += (_, _) => G3MStudio.Explorer.HoverCards.Release(this); // the statics must not keep a closed window alive
        Explorer.OpenRequested += (row, preview) => Docking.OpenTab(row.Key == "code" ? "code" : "resource", ResourceTypes.KeyOf(row.Key, row.Text), preview);
        Explorer.SelectionChanged += SaveView;
        Explorer.SelectionChanged += ShowInInspector;
        Explorer.Model.Changed += ShowInInspector; // a rename or a language change gives the selected header row new text
        Explorer.SelectionChanged += UpdateSelectionContext;
    }

    private void WireClosing()
    {
        // Teardown of the dock after the last save must not overwrite it.
        Closing += (_, e) =>
        {
            if (!_closeConfirmed && Workspaces.Current is { } open && (open.Rewriting || open.IsDirty || open.Archive is not null))
            {
                e.Cancel = true;
                ExitAsync().Forget();
                return;
            }

            SaveWindowPlacement();
            FlushView();
            _viewPath = null;
        };
    }
}
