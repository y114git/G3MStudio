using G3MStudio.Mods;
using G3MStudio.Theme;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Fonts;
using G3MStudio.Localization;

namespace G3MStudio.Settings;

/// <summary>
/// The Settings page (design/settings.md): a page in the window, not a dialog. Every control writes its setting at once; the window applies it.
/// The controls are named so tests can find them.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    internal static readonly string[] Weights = ["", "Normal", "Medium", "SemiBold", "Bold"];

    private readonly SettingsStore _store;
    private readonly ProjectRegistry _registry;
    private readonly CommandRegistry _commands;
    private readonly UserFonts _userFonts;
    private string _fontMessage = "";
    private string _themeMessage = "";
    private string _search = "";
    private readonly Action _close;
    private readonly Func<ScreenInfo> _screen;
    /// <summary>The data file of the open workspace, for options saved per data file; null when none is open.</summary>
    public Func<string?> DataFile { get; init; } = () => null;

    /// <summary>Builds every category at once, as the page did before categories were built when chosen. The test host sets it, since many tests look for a control in any category.</summary>
    internal static bool BuildAllUpFront { get; set; }

    private bool _building;
    private int _section;

    public SettingsPage(SettingsStore store, ProjectRegistry registry, CommandRegistry commands, UserFonts userFonts, Action close, Func<ScreenInfo>? screen = null)
    {
        (_store, _registry, _commands, _userFonts, _close) = (store, registry, commands, userFonts, close);
        _screen = screen ?? (() => default);
        Content = Build();
        // The labels follow the language; the page is built again when it changes.
        void Rebuild(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Loc.Current.Language)) Content = Build();
        }

        AttachedToVisualTree += (_, _) => Loc.Current.PropertyChanged += Rebuild;
        DetachedFromVisualTree += (_, _) => Loc.Current.PropertyChanged -= Rebuild;
    }

    /// <summary>Shows the page of a settings section (an index of the headings, in order).</summary>
    public void ShowSection(int index)
    {
        _section = index;
        Content = Build();
        if (Content is Control built) G3MStudio.Theme.Motion.Enter(built);
    }

    /// <summary>A width in steps of the spacing scale (16 px at 100%), so boxes follow the size settings.</summary>
    private static double Wide(double steps) => ModsUi.Space(4) * steps;

    // A long category name in another language is cut with an ellipsis and carries its full text as a tip, so the list never grows past its cap.
    private static readonly Avalonia.Controls.Templates.FuncDataTemplate<string> NavLabel = new((name, _) =>
    {
        var label = new MiddleEllipsisTextBlock { FullText = name };
        ToolTip.SetTip(label, name);
        return label;
    });

    private static TextBlock Heading(string key) => new TextBlock { Text = Loc.Current[key], Margin = new Thickness(0, ModsUi.Space(3), 0, 0), Classes = { "accent" } }.TextSize("FontSize.Title");

    /// <summary>A group inside a section: semibold text with a line above it, so it does not read as one more note. Not "accent": that class marks the sections.</summary>
    /// <summary>
    /// A setting named with a term shows what the term means when the pointer rests on its name (settings.define.* in the language file),
    /// wherever its category puts the name: the label of a row or the text of a check box. A control with a tip of its own keeps it.
    /// </summary>
    private static void Define(IEnumerable<Control> controls)
    {
        const string prefix = "settings.define.";
        var meanings = new Dictionary<string, string>();
        foreach (var key in Loc.Current.KeysUnder(prefix)) meanings.TryAdd(Loc.Current["settings." + key[prefix.Length..]], Loc.Current[key]);
        foreach (var control in controls.SelectMany(c => c.GetLogicalDescendants().OfType<Control>().Prepend(c)))
        {
            var name = control switch { CheckBox { Content: string text } => text, TextBlock { Text: { } text } => text, _ => null };
            if (name is not null && ToolTip.GetTip(control) is null && meanings.TryGetValue(name, out var meaning)) ToolTip.SetTip(control, meaning);
        }
    }

    private static Border SubHeading(string key)
    {
        var rule = new Border { Padding = new Thickness(0, ModsUi.Space(2), 0, 0), Margin = new Thickness(0, 8, 0, 0), Child = new TextBlock { Text = Loc.Current[key], FontWeight = Avalonia.Media.FontWeight.SemiBold } };
        rule.Bind(Border.BorderBrushProperty, rule.GetResourceObservable("Border.Subtle"));
        return rule.BindSize(Border.BorderThicknessProperty, "Border.Top");
    }

    private static StackPanel Row(string labelKey, params Control[] controls)
    {
        var line = new WrapPanel { ItemSpacing = ModsUi.Space(2) };
        foreach (var control in controls) line.Children.Add(control);
        return new StackPanel { Spacing = ModsUi.Space(1), Tag = Loc.Current[labelKey], Children = { new TextBlock { Text = Loc.Current[labelKey], TextWrapping = Avalonia.Media.TextWrapping.Wrap }, line } };
    }

    private const string SectionHidden = "sectionHidden", SelfHidden = "selfHidden";

    /// <summary>A row that hides itself (a note that applies only sometimes) goes through here, so the search filter does not show it again.</summary>
    private static void SetSelfHidden(Control control, bool hidden)
    {
        control.Classes.Set(SelfHidden, hidden);
        SyncVisible(control);
    }

    private static void SyncVisible(Control control) => control.IsVisible = !control.Classes.Contains(SectionHidden) && !control.Classes.Contains(SelfHidden);

    /// <summary>
    /// Settings search: a row shows when its label contains the text, a whole section shows when its heading does.
    /// In the shortcuts section the commands are the rows: those whose name or keys contain the text stay.
    /// Children after the title and the search box belong to the heading before them.
    /// </summary>
    private static bool Filter(StackPanel page, string text, int selected)
    {
        text = text.Trim();
        var found = false;
        var sections = new List<(TextBlock Heading, List<Control> Items)>();
        foreach (var child in page.Children)
        {
            if (child is TextBlock { Text: not null } heading && heading.Classes.Contains("accent")) sections.Add((heading, []));
            else if (sections.Count > 0) sections[^1].Items.Add(child);
        }

        for (var index = 0; index < sections.Count; index++)
        {
            var (heading, items) = sections[index];
            // Without a search only the chosen section shows; a search looks in all of them.
            var headingHit = text.Length == 0 ? index == selected : (heading.Text ?? "").Contains(text, StringComparison.CurrentCultureIgnoreCase);
            var any = headingHit;
            foreach (var item in items)
            {
                bool shown;
                if (item is ShortcutsEditor keys) shown = keys.Narrow(headingHit ? "" : text) && (headingHit || text.Length > 0);
                else shown = headingHit || text.Length > 0 && item.Tag is string label && label.Contains(text, StringComparison.CurrentCultureIgnoreCase);
                item.Classes.Set(SectionHidden, !shown);
                SyncVisible(item);
                any |= shown;
            }

            heading.IsVisible = any;
            found |= any;
        }

        return found;
    }

    private ComboBox Triggers(string name, Trigger value, Func<AppSettings, Trigger, AppSettings> set)
    {
        var triggers = Enum.GetValues<Trigger>();
        var box = new ComboBox { Name = name, ItemsSource = triggers.Select(t => Loc.Current["project.trigger." + t]).ToList(), SelectedIndex = Array.IndexOf(triggers, value), MinWidth = Wide(15) };
        box.SelectionChanged += (_, _) => { if (!_building && box.SelectedIndex >= 0) _store.Update(x => set(x, triggers[box.SelectedIndex])); };
        return box;
    }

    private NumericUpDown Number(string name, int min, int max, int step, int value, Func<AppSettings, int, AppSettings> set)
    {
        var box = new NumericUpDown { Name = name, Minimum = min, Maximum = max, Increment = step, Value = value, FormatString = "0", Width = Wide(9) };
        box.ValueChanged += (_, e) => { if (!_building && e.NewValue is { } n) _store.Update(x => set(x, (int)n)); };
        return box;
    }

    private DockPanel Header()
    {
        var close = new Button { Name = "SettingsClose", Content = Loc.Current["settings.close"], HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => _close();
        DockPanel.SetDock(close, Avalonia.Controls.Dock.Right);

        // The defaults come from a new AppSettings, one reset per page in the order of AllSettingsPages.
        var d = new AppSettings();
        Func<AppSettings, AppSettings>[] resets =
        [
            x => x with { UiScale = d.UiScale, FontFamily = d.FontFamily, FontWeight = d.FontWeight, Density = d.Density, Orientation = d.Orientation, HelpLevel = d.HelpLevel, ReduceMotion = d.ReduceMotion, Animations = d.Animations, ShowNullEntries = d.ShowNullEntries, HoverPreviews = d.HoverPreviews, EditorTabs = d.EditorTabs, EditorTabListWidth = d.EditorTabListWidth, EditorTabIcons = d.EditorTabIcons, HideEditorTabs = d.HideEditorTabs, Sizes = d.Sizes, ExplorerFolderView = d.ExplorerFolderView, ExplorerShowCounts = d.ExplorerShowCounts, ExplorerFoldersOpen = d.ExplorerFoldersOpen, ExplorerTypesFolded = d.ExplorerTypesFolded, ExplorerHideUndecompilable = d.ExplorerHideUndecompilable, ExplorerHideBroken = d.ExplorerHideBroken, ExplorerAnonymousFunctions = d.ExplorerAnonymousFunctions, ExplorerStructConstructors = d.ExplorerStructConstructors, ExplorerInnerFunctions = d.ExplorerInnerFunctions, ExplorerOpenDataOnSearch = d.ExplorerOpenDataOnSearch, ExplorerHideData = d.ExplorerHideData, ExplorerAllowReorder = d.ExplorerAllowReorder, ExplorerSortOrder = d.ExplorerSortOrder, SpritePreviewFirstVisible = d.SpritePreviewFirstVisible },
            x => x with { Colors = d.Colors },
            x => x with { CodeFontSize = d.CodeFontSize, CodeFontFamily = d.CodeFontFamily, NewScriptGlobal = d.NewScriptGlobal, CodeWordWrap = d.CodeWordWrap, CodeLineNumbers = d.CodeLineNumbers, CodeAutoComplete = d.CodeAutoComplete, CodeIndentGuides = d.CodeIndentGuides, CodeTabWidth = d.CodeTabWidth, CodeBracketColors = d.CodeBracketColors, CodeLigatures = d.CodeLigatures, CodeLiveCheck = d.CodeLiveCheck, CodeAnalyzeOnOpen = d.CodeAnalyzeOnOpen, CodeLintOff = d.CodeLintOff, CodeAssetNumbers = d.CodeAssetNumbers, CodeAssetNumbersGameFunctions = d.CodeAssetNumbersGameFunctions, CodeAssetNumberTypes = d.CodeAssetNumberTypes, CodeHoverDelayMs = d.CodeHoverDelayMs, CodeNavigate = d.CodeNavigate, CodeNavigatePreview = d.CodeNavigatePreview, CodeNavigateUnderline = d.CodeNavigateUnderline, CodeNavigateStrings = d.CodeNavigateStrings, CodeNavigateNumbers = d.CodeNavigateNumbers, SearchLive = d.SearchLive, SearchContextLines = d.SearchContextLines, SearchMaxResults = d.SearchMaxResults },
            x => x with { Image = d.Image },
            x => x with { Audio = d.Audio },
            x => x with { Diff = d.Diff },
            x => x with { RoomGridOverride = d.RoomGridOverride, RoomGridWidth = d.RoomGridWidth, RoomGridHeight = d.RoomGridHeight },
            x => x with { AutoTile = d.AutoTile },
            x => x with { Decompiler = d.Decompiler },
            x => x with { BackupCount = d.BackupCount, ApkKeyPath = d.ApkKeyPath, ApkKeyAlias = d.ApkKeyAlias, ApkPackageSuffix = d.ApkPackageSuffix, ApkGames = d.ApkGames, CheckBeforeSave = d.CheckBeforeSave, ReplaceSize = d.ReplaceSize, SizeCollision = d.SizeCollision, SizeAnchor = d.SizeAnchor, AskOnClose = d.AskOnClose, RememberWindow = d.RememberWindow, UpdatePrereleases = d.UpdatePrereleases },
            x => x with { Project = d.Project, NewProjectKind = d.NewProjectKind, GitName = d.GitName, GitEmail = d.GitEmail, OpenUtmt = d.OpenUtmt, HideUtmtUnsupportedWarning = d.HideUtmtUnsupportedWarning },
            x => x with { RuntimeFolders = d.RuntimeFolders, RunRunner = d.RunRunner, RunArguments = d.RunArguments, RunDebugOutput = d.RunDebugOutput, RunWorkingDir = d.RunWorkingDir, RunLinks = d.RunLinks, RunEnvironment = d.RunEnvironment, RunCompat = d.RunCompat, RunCompatProgram = d.RunCompatProgram, RunWinePrefix = d.RunWinePrefix, RunCompatCommand = d.RunCompatCommand, RunSaveInPlace = d.RunSaveInPlace, RunAutoRestart = d.RunAutoRestart, RunStopSeconds = d.RunStopSeconds, WarnTempRun = d.WarnTempRun, RunOptionsLocation = d.RunOptionsLocation, ActiveRunProfile = d.ActiveRunProfile },
            x => x with { Overrides = d.Overrides, MemoryLimitMb = d.MemoryLimitMb, ShowUsage = d.ShowUsage, UndoLimitMb = d.UndoLimitMb, AskRiskyActions = d.AskRiskyActions, AllowUnsafeSilently = d.AllowUnsafeSilently },
            x => x with { CrashReports = d.CrashReports, UsageStats = d.UsageStats },
            Prompts.ResetAll,
            x => x with { Mods = d.Mods },
            x => x with { ModBaseEnabled = d.ModBaseEnabled, ModBaseMaxMb = d.ModBaseMaxMb },
            x => x with { Shortcuts = d.Shortcuts },
        ];
        var restore = new Button { Name = "SettingsRestoreDefaults", Content = Loc.Current["settings.restore"], Margin = new Thickness(0, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(restore, Loc.Current["settings.restoreTip"]);
        restore.Click += (_, _) =>
        {
            var pages = Core.Commands.AppCommands.SettingsPages;
            _store.Update(resets[Array.IndexOf(Core.Commands.AppCommands.AllSettingsPages, pages[Math.Clamp(_section, 0, pages.Length - 1)])]);
            Content = Build();
        };
        DockPanel.SetDock(restore, Avalonia.Controls.Dock.Right);

        return new DockPanel { Children = { close, restore, new TextBlock { Text = Loc.Current["settings.title"], Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }.TextSize("FontSize.Display") } };
    }

    /// <summary>Moves the focus to the first input of the first row the search left visible.</summary>
    internal static void FocusFirstSetting(StackPanel page)
    {
        foreach (var row in page.Children.Where(c => c.IsVisible && c is not TextBlock))
        {
            var input = row.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c.Focusable && c.IsVisible && c.IsEnabled);
            if (input is null) continue;
            input.Focus();
            return;
        }
    }

    // A category builds its controls when it is chosen (or a search needs them), not up front: all of them together take half a second.
    private (string[] Headings, Func<IEnumerable<Control>> Build)[] Builders(AppSettings s) =>
        [.. AllBuilders(s).Where(b => Core.Commands.AppCommands.SettingsPages.Contains(b.Headings[0]["settings.".Length..]))];

    private (string[] Headings, Func<IEnumerable<Control>> Build)[] AllBuilders(AppSettings s) =>
        [
        (["settings.appearance"], () => AppearanceSection(s)), (["settings.colors"], ColorsSection), (["settings.editor"], () => EditorSection(s)),
        (["settings.image"], () => ImageSection(s)), (["settings.sound"], () => SoundSection(s)), (["settings.diff"], () => DiffSection(s)),
        (["settings.rooms", "settings.autoTile"], () => RoomsSection(s)), (["settings.decompiler"], () => DecompilerSection(s)), (["settings.files"], () => FilesSection(s)),
        (["settings.projects"], () => ProjectsSection(s)), (["settings.run"], () => RunSection(s)), (["settings.advanced"], AdvancedSection),
        (["settings.privacy"], () => PrivacySection(s)), (["settings.prompts"], () => PromptsSection(s)), (["settings.mods", "settings.modBase"], () => [.. ModsSection(s), .. ModBaseSection(s)]), (["settings.shortcuts"], ShortcutsSection),
    ];

    private (TextBox Search, Button Clear) SearchBox()
    {
        var search = new TextBox { Name = "SettingsSearch", Text = _search, PlaceholderText = Loc.Current["settings.search"] };
        Avalonia.Automation.AutomationProperties.SetName(search, Loc.Current["settings.search"]);
        var clear = new Button { Name = "SettingsSearchClear", Content = G3MStudio.Theme.GlyphIcons.Close(), Classes = { "icon" }, MinWidth = 24, MinHeight = 24, Width = 24, Height = 24, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = _search.Length > 0 }.Labeled("settings.searchClear");
        clear.Click += (_, _) =>
        {
            search.Text = "";
            search.Focus();
        };
        search.InnerRightContent = clear;
        return (search, clear);
    }

    private DockPanel Build()
    {
        _building = true;
        var s = _store.Current;
        var (search, clear) = SearchBox();
        var page = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(24, 0, 24, 24), Spacing = Mods.ModsUi.Space(3) };
        // Title, close button and search stay above the scrolled settings.
        var pinned = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(24, 0, 24, 12), Spacing = Mods.ModsUi.Space(3), Children = { Header(), search } };
        var builders = Builders(s);
        var built = new bool[builders.Length];
        var holders = builders.Select(b => (List<Control>)[.. b.Headings.Select(h => (Control)Heading(h))]).ToArray();
        foreach (var holder in holders) page.Children.AddRange(holder);

        // Swaps the headings of a category for its real controls, which start with the same headings.
        void EnsureBuilt(int builder)
        {
            if (built[builder]) return;
            built[builder] = true;
            var at = page.Children.IndexOf(holders[builder][0]);
            foreach (var holder in holders[builder]) page.Children.Remove(holder);
            // Setting the first values of the controls must not count as a change of a setting.
            var was = _building;
            _building = true;
            try
            {
                var controls = builders[builder].Build();
                Define(controls);
                page.Children.InsertRange(at, controls);
            }
            finally { _building = was; }
        }

        void EnsureShown(string text, int heading)
        {
            // A search looks in every category; without one only the chosen heading is needed (the rooms category owns two headings).
            var owner = 0;
            for (var seen = 0; owner < builders.Length - 1 && seen + builders[owner].Headings.Length <= heading; owner++) seen += builders[owner].Headings.Length;
            for (var i = 0; i < builders.Length; i++)
                if (BuildAllUpFront || text.Trim().Length > 0 || i == owner) EnsureBuilt(i);
        }

        EnsureShown(_search, Math.Max(0, _section));
        // The categories are the headings of the page, listed on the left.
        var nav = new ListBox { Name = "SettingsNav", MinWidth = Wide(9), MaxWidth = Wide(12.5), BorderThickness = new Thickness(0), Margin = new Thickness(16, 0, 0, 0), Background = Avalonia.Media.Brushes.Transparent, ItemTemplate = NavLabel, ItemsSource = page.Children.OfType<TextBlock>().Where(t => t.Classes.Contains("accent")).Select(t => t.Text).ToList(), SelectedIndex = Math.Max(0, _section) };
        Avalonia.Automation.AutomationProperties.SetName(nav, Loc.Current["settings.nav"]);
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedIndex < 0) return; // cleared on purpose while a search finds nothing
            _section = nav.SelectedIndex;
            EnsureShown(search.Text ?? "", _section);
            Filter(page, search.Text ?? "", _section);
        };
        var nothing = new StackPanel { Name = "SettingsNothing", Spacing = 4, IsVisible = false, Children = { new TextBlock { Text = Loc.Current["settings.nothing"] }, new TextBlock { Text = Loc.Current["settings.nothingHint"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Hint } } };
        page.Children.Insert(0, nothing);
        void Refresh()
        {
            var text = _search = search.Text ?? "";
            clear.IsVisible = text.Length > 0;
            EnsureShown(text, _section);
            var found = Filter(page, text, _section);
            nothing.IsVisible = text.Trim().Length > 0 && !found;
            nav.SelectedIndex = nothing.IsVisible ? -1 : _section; // no category stays lit when the search hides all of them
            MarkNav();
        }

        // During a search the categories without a match are dimmed, so the list shows where the hits are.
        void MarkNav()
        {
            var hits = page.Children.OfType<TextBlock>().Where(t => t.Classes.Contains("accent")).Select(t => t.IsVisible).ToList();
            var searching = (search.Text ?? "").Trim().Length > 0;
            for (var i = 0; i < hits.Count; i++)
                if (nav.ContainerFromIndex(i) is { } item) item.Opacity = !searching || hits[i] ? 1 : 0.4;
        }

        nav.ContainerPrepared += (_, _) => MarkNav();

        search.TextChanged += (_, _) => Refresh();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            FocusFirstSetting(page);
        };
        Filter(page, _search, Math.Max(0, _section));
        _building = false;
        return Layout(nav, pinned, page);
    }

    private static DockPanel Layout(ListBox nav, StackPanel pinned, StackPanel page)
    {
        // Navigation and page sit together in the middle of a wide window, not at its two edges.
        var layout = new DockPanel { Margin = new Thickness(0, 24, 0, 0), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Stretch };
        DockPanel.SetDock(nav, Avalonia.Controls.Dock.Left);
        layout.Children.Add(nav);
        DockPanel.SetDock(pinned, Avalonia.Controls.Dock.Top);
        layout.Children.Add(pinned);
        layout.Children.Add(new ScrollViewer { Content = page });
        // A narrow page (a phone in portrait) lists the categories in one row under the search, scrolled sideways, so the settings keep the width.
        var (column, row) = (nav.ItemsPanel, new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }));
        var (header, search) = ((DockPanel)pinned.Children[0], pinned.Children[1]);
        var fields = page.GetLogicalDescendants().OfType<TextBox>().Where(b => b.MinWidth >= Wide(22.5)).ToList();
        layout.SizeChanged += (_, e) =>
        {
            // A long field gives way on a page narrower than it, less the scroll bar and the margins.
            foreach (var field in fields) field.MinWidth = Math.Min(Wide(22.5), e.NewSize.Width - 32);

            // A phone on its side: the search takes the place of the title, or the two rows would leave half of the page to the settings. The margin changes with it, so it counts: the page would switch back and forth.
            var low = e.NewSize.Height + layout.Margin.Top < UiSizing.OnePageBelow && e.NewSize.Width >= NarrowWidth;
            if (low != header.Children.Contains(search))
            {
                (low ? pinned : (Panel)header).Children.Remove(search);
                (low ? header : (Panel)pinned).Children.Add(search);
                search.Margin = new Thickness(0, 0, low ? 8 : 0, 0);
                layout.Margin = new Thickness(0, low ? 8 : 24, 0, 0);
            }

            var narrow = e.NewSize.Width < NarrowWidth;
            header.Children[2].IsVisible = !low && !narrow; // beside the two buttons a longer language would cut it
            if (narrow == (DockPanel.GetDock(nav) == Avalonia.Controls.Dock.Top)) return;
            layout.Children.Remove(nav);
            layout.Children.Insert(narrow ? 1 : 0, nav);
            DockPanel.SetDock(nav, narrow ? Avalonia.Controls.Dock.Top : Avalonia.Controls.Dock.Left);
            nav.ItemsPanel = narrow ? row : column;
            nav.MaxWidth = narrow ? double.PositiveInfinity : Wide(12.5);
            nav.Margin = narrow ? new Thickness(16, 0, 16, 8) : new Thickness(16, 0, 0, 0);
            ScrollViewer.SetHorizontalScrollBarVisibility(nav, narrow ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(nav, narrow ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        };
        return layout;
    }

    /// <summary>Below this width the categories go from the left side to a row above the settings.</summary>
    internal const double NarrowWidth = 600;
}
