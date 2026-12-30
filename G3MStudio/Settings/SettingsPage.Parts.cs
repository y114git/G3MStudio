using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Fonts;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Settings;

public sealed partial class SettingsPage
{
    // One row per decompiler setting of the library (UTMT-GMLS-01 to GMLS-08): a check box for a switch, a box for a text value. A value equal to the default is not stored, so the file only holds what the user changed.
    private List<Control> DecompilerRows(AppSettings s)
    {
        var rows = new List<Control>();
        foreach (var field in DecompilerOptions.Fields)
        {
            var name = field.Name;
            // A setting the library adds later has no text yet: its own name, split into words, stands in.
            var key = "settings.decompilerOptions." + name;
            var label = Loc.Current.Has(key) ? Loc.Current[key] : DecompilerOptions.Label(name);
            var tip = Loc.Current.Has(key + "Tip") ? Loc.Current[key + "Tip"] : null;
            var current = s.Decompiler.TryGetValue(name, out var saved) && DecompilerOptions.Valid(field, saved) ? saved : DecompilerOptions.DefaultOf(field);
            void Store(string value)
            {
                current = value;
                _store.Update(x => x with { Decompiler = DecompilerOptions.DefaultOf(field) == value ? x.Decompiler.Where(p => p.Key != name).ToDictionary(p => p.Key, p => p.Value) : new Dictionary<string, string>(x.Decompiler) { [name] = value } });
            }

            if (DecompilerOptions.IsText(field))
            {
                var box = new TextBox { Name = "Decompiler_" + name, Text = current, MinWidth = 220, Tag = label };
                box.LostFocus += (_, _) =>
                {
                    if (_building || box.Text == current) return;
                    if (DecompilerOptions.Valid(field, box.Text ?? "")) Store(box.Text ?? "");
                    else box.Text = current;
                };
                ToolTip.SetTip(box, tip);
                rows.Add(new StackPanel { Spacing = 4, Tag = label, Children = { new TextBlock { Text = label }, box } });
            }
            else
            {
                var check = DecompilerSwitch(name, label, string.Equals(current, "true", StringComparison.OrdinalIgnoreCase), Store);
                ToolTip.SetTip(check, tip);
                rows.Add(check);
            }
        }

        return rows;
    }

    private CheckBox DecompilerSwitch(string name, string label, bool on, Action<string> store)
    {
        var check = new CheckBox { Name = "Decompiler_" + name, Content = label, Tag = label, IsChecked = on };
        check.IsCheckedChanged += (_, _) => { if (!_building) store(check.IsChecked == true ? "true" : "false"); };
        return check;
    }

    /// <summary>The accent and the code colors: a swatch, a #RRGGBB box and a reset button per color. A change is stored and shown at once.</summary>
    private StackPanel Colors()
    {
        static string HexOf(string token) =>
            Application.Current is { } app && app.TryGetResource(token, app.ActualThemeVariant, out var found) && found is SolidColorBrush { Color: var c } ? Hex(c) : "#000000";

        // #RRGGBB, or #AARRGGBB when the color is not opaque.
        static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

        var block = new StackPanel { Spacing = Mods.ModsUi.Space(3) };
        var labels = new List<string>();
        var shows = new List<Action>(); // every row looks again after a change: the hover, pressed and selected colors follow the accent
        foreach (var (group, keys) in ThemeColors.Groups)
        {
            block.Children.Add(SubHeading(group));
            foreach (var key in keys)
            {
                var label = Loc.Current["colors." + key];
                labels.Add(label);
                var swatch = new Border { Name = "ColorSwatch_" + key, Width = 24, Height = 24, CornerRadius = new CornerRadius(4) }.BindSize(Border.BorderThicknessProperty, "Border.Width");
                swatch.Bind(Border.BorderBrushProperty, swatch.GetResourceObservable("Border.Subtle"));
                var view = new ColorView { Name = "ColorView_" + key, IsAlphaEnabled = true, IsAlphaVisible = true, IsColorPaletteVisible = false, IsHexInputVisible = true, HexInputAlphaPosition = AlphaComponentPosition.Leading };
                var open = new Button { Name = "ColorOpen_" + key, Classes = { "square" }, Content = swatch, Padding = new Thickness(3), Flyout = new Flyout { Content = view, Placement = PlacementMode.BottomEdgeAlignedLeft } };
                Avalonia.Automation.AutomationProperties.SetName(open, label);
                var box = new TextBox { Name = "Color_" + key, Width = 110, MaxLength = 9 };
                Avalonia.Automation.AutomationProperties.SetName(box, label);
                var reset = new Button { Name = "ColorReset_" + key, Content = Loc.Current["settings.reset"] };
                var shown = "";
                var syncing = false;
                var pending = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; // a change in the picker is applied when it pauses, not at every pixel
                var dragging = false; // a drag is applied when the button is let go: recoloring the app mid-drag stalled the slider under the pointer
                void Show()
                {
                    var changed = _store.Current.Colors.TryGetValue(key, out var custom);
                    // The theme token holds the color in use: the user's, or the default once the override is taken away.
                    var hex = custom ?? (ThemeColors.WithFollowers(_store.Current.Colors).TryGetValue(key, out var followed) ? followed : HexOf(ThemeColors.Tokens(key).First()));
                    box.Text = shown = hex;
                    swatch.Background = new SolidColorBrush(Color.Parse(hex));
                    syncing = true;
                    view.Color = Color.Parse(hex); // the picker opens on the color in use
                    syncing = false;
                    reset.IsEnabled = changed;
                }

                void Commit()
                {
                    var text = box.Text?.Trim() ?? "";
                    // A box left as it was keeps the color in use: storing it would turn a default that follows the accent into a fixed choice.
                    if (ThemeColors.IsValid(text) && !text.Equals(shown, StringComparison.OrdinalIgnoreCase)) _store.Update(x => x with { Colors = new Dictionary<string, string>(x.Colors) { [key] = text.ToUpperInvariant() } });
                    foreach (var show in shows) show(); // a value that is not #RRGGBB goes back to the color in use
                }

                view.ColorChanged += (_, e) =>
                {
                    if (syncing) return;
                    box.Text = Hex(e.NewColor);
                    swatch.Background = new SolidColorBrush(e.NewColor);
                    pending.Stop();
                    pending.Start();
                };
                pending.Tick += (_, _) =>
                {
                    pending.Stop();
                    if (!dragging) Commit();
                };
                view.AddHandler(PointerPressedEvent, (_, _) => dragging = true, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                view.AddHandler(PointerReleasedEvent, (_, _) =>
                {
                    if (!dragging) return;
                    dragging = false;
                    pending.Stop();
                    Commit();
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                if (open.Flyout is { } flyout) flyout.Closed += (_, _) =>
                {
                    dragging = false;
                    pending.Stop();
                    Commit();
                };
                // A valid code is applied when typing pauses, so a click on empty space (which does not take the focus away) is not needed.
                var typing = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                typing.Tick += (_, _) =>
                {
                    typing.Stop();
                    if (!dragging && ThemeColors.IsValid(box.Text?.Trim())) Commit(); // the picker writes the code too: a drag waits for the release
                };
                box.TextChanged += (_, _) =>
                {
                    typing.Stop();
                    if (!syncing && box.Text != shown && ThemeColors.IsValid(box.Text?.Trim())) typing.Start();
                };
                box.LostFocus += (_, _) =>
                {
                    typing.Stop();
                    Commit();
                };
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Avalonia.Input.Key.Enter) Commit();
                };
                reset.Click += (_, _) =>
                {
                    _store.Update(x => x with { Colors = x.Colors.Where(p => p.Key != key).ToDictionary() });
                    foreach (var show in shows) show();
                };
                shows.Add(Show);
                Show();
                // Where the color shows, on hover over its name or anywhere on the row, so a theme can be made without trying each color.
                var row = new WrapPanel { ItemSpacing = 8, Children = { new TextBlock { Text = label, MinWidth = 200, VerticalAlignment = VerticalAlignment.Center }, open, box, reset } };
                if (Loc.Current.Has("colors.tip." + key)) ToolTip.SetTip(row, Loc.Current["colors.tip." + key]);
                block.Children.Add(row);
            }
        }

        var export = new Button { Name = "ThemeExport", Content = Loc.Current["settings.themeExport"] };
        export.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var file = await Pick.SaveAsync(top.StorageProvider, new FilePickerSaveOptions { Title = Loc.Current["settings.themeExport"], DefaultExtension = "json", SuggestedFileName = "g3mstudio-theme.json" });
            if (file?.TryGetLocalPath() is not { } path) return;
            try
            {
                await File.WriteAllTextAsync(path, ThemeFile.Write(_store.Current.Colors));
                await Pick.DeliverAsync(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ToolTip.SetTip(export, e.Message);
                ToolTip.SetIsOpen(export, true);
            }
        };
        var import = new Button { Name = "ThemeImport", Content = Loc.Current["settings.themeImport"] };
        import.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var files = await Pick.FilesAsync(top.StorageProvider, new FilePickerOpenOptions { Title = Loc.Current["settings.themeImport"], AllowMultiple = false });
            if (files is not [{ } picked, ..] || picked.TryGetLocalPath() is not { } path) return;
            try
            {
                var colors = ThemeFile.ReadFile(path);
                _store.Update(x => x with { Colors = colors });
                Content = Build(); // the boxes show the imported colors
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _themeMessage = Loc.Current.Format("settings.themeBad", ("reason", e.Message));
                Content = Build();
            }
        };
        block.Children.Add(new WrapPanel { ItemSpacing = 8, Children = { export, import } });
        block.Children.Add(new TextBlock { Name = "ThemeNote", Text = _themeMessage, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        block.Tag = string.Join(' ', labels);
        return block;
    }

    /// <summary>Fonts of the user's own: add a font file, remove one.</summary>
    private StackPanel FontFiles()
    {
        var note = new TextBlock { Name = "FontNote", Text = _fontMessage, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        var add = new Button { Name = "AddFont", Content = Loc.Current["settings.addFont"] };
        add.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var files = await Pick.FilesAsync(top.StorageProvider, new FilePickerOpenOptions { AllowMultiple = true, FileTypeFilter = [new FilePickerFileType(Loc.Current["settings.fontFiles"]) { Patterns = UserFonts.FilePatterns }] });
            foreach (var path in files.Select(f => f.TryGetLocalPath()).OfType<string>()) AddFont(path);
        };
        var list = new StackPanel { Spacing = 2 };
        foreach (var family in _userFonts.Families.Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var remove = new Button { Name = "RemoveFont_" + family, Content = Loc.Current["settings.removeFont"] };
            remove.Click += (_, _) => RemoveFont(family);
            DockPanel.SetDock(remove, Avalonia.Controls.Dock.Right);
            list.Children.Add(new DockPanel { Children = { remove, new TextBlock { Text = family, VerticalAlignment = VerticalAlignment.Center } } });
        }

        return new StackPanel { Spacing = 4, Tag = Loc.Current["settings.addFont"], Children = { add, note, list } };
    }

    /// <summary>Adds one font file and picks its first family; a file that is no font leaves a note.</summary>
    public void AddFont(string path)
    {
        var added = _userFonts.Add(path);
        _fontMessage = added.Count == 0 ? Loc.Current.Format("settings.notAFont", ("file", Path.GetFileName(path))) : "";
        if (added.Count > 0) _store.Update(x => x with { FontFamily = added[0] });
        Content = Build();
    }

    private void RemoveFont(string family)
    {
        _userFonts.Remove(family);
        if (_store.Current.FontFamily == family) _store.Update(x => x with { FontFamily = "" });
        Content = Build();
    }
}
