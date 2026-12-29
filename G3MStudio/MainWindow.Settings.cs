using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using G3MLib.Analyzer.Decompiler;
using G3MStudio.Commands;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Fonts;
using G3MStudio.Localization;
using G3MStudio.Panels;
using G3MStudio.Settings;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>The Settings page (a page over the work area, not a dialog) and Go to Resource.</summary>
public partial class MainWindow
{
    private ProjectSettings _appliedProject = new();

    public UserFonts Fonts => field ??= new UserFonts(Workspaces.UserData.Combine("fonts"));

    /// <summary>Hooks to static events and slots that this window must let go of when it closes, or a closed window stays in memory.</summary>
    private void FollowStatics()
    {
        // Loc is static, so the handler must go when the window does.
        void OnLanguageTexts(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Loc.Current.Language)) return;
            UpdateTexts();
            Docking.RetitleTabs();
            RefreshMenuTips();
            RebuildEditors();
        }

        Loc.Current.PropertyChanged += OnLanguageTexts;
        Closed += (_, _) => Loc.Current.PropertyChanged -= OnLanguageTexts;
        void ApplyCrashReports()
        {
            var current = Workspaces.Settings.Current;
            if (!FailureReport.IsInstallId(current.InstallId))
            {
                Workspaces.Settings.Update(x => x with { InstallId = FailureReport.NewInstallId() }, notify: false);
                current = Workspaces.Settings.Current;
            }

            // nothing is sent before the start page was shown and closed, so a first start sends nothing until then
            CrashReporting.Apply(CrashReporting.ShouldReport(current), usage: current.UsageStats, installId: current.InstallId);
            CrashReporting.Describe("ui-language", Loc.Current.Language);
            CrashReporting.Describe("ui-scale", current.UiScale == 0 ? "auto" : current.UiScale.ToString(System.Globalization.CultureInfo.InvariantCulture));
            CrashReporting.Describe("display-scale", RenderScaling.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            CrashReporting.Describe("theme", Application.Current?.ActualThemeVariant.Key?.ToString() ?? "unknown");
            CrashReporting.Describe("memory-limit", current.MemoryLimitMb == 0 ? "none" : FailureReport.SizeRange(current.MemoryLimitMb * 1048576L));
            Telemetry.Note("language", Loc.Current.Language);
            Telemetry.Note("theme", Application.Current?.ActualThemeVariant.Key?.ToString() ?? "unknown");
            Telemetry.Note("scale", current.UiScale == 0 ? "auto" : current.UiScale.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Telemetry.Note("undo-limit", FailureReport.SizeRange(current.UndoLimitMb * 1048576L));
            Telemetry.Note("screen", ScreenClass());
        }
        string ScreenClass() => Screens.Primary?.Bounds.Width switch { null => "unknown", < 1280 => "<1280", < 1920 => "1280-1919", < 2560 => "1920-2559", _ => "2560+" };
        Workspaces.Settings.Changed += ApplyCrashReports;
        ApplyCrashReports();
        Closed += (_, _) => Workspaces.Settings.Changed -= ApplyCrashReports;
        // The transparency colours of Settings > Image also colour the grid behind pictures in the resource tabs.
        static IBrush? Paint(string text) => Core.Workspace.Rgba.Parse(text) is { } c ? new SolidColorBrush(Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B)) : null;
        void ApplyChequer()
        {
            var image = Workspaces.Settings.Current.Image;
            (G3MStudio.Editor.Chequer.Light, G3MStudio.Editor.Chequer.Dark) = (Paint(image.CheckerLight), Paint(image.CheckerDark));
            G3MStudio.Editor.SheetNav.PanButton = image.SheetPanButton;
        }

        ApplyChequer();
        Workspaces.Settings.Changed += ApplyChequer;
        Closed += (_, _) => Workspaces.Settings.Changed -= ApplyChequer;
        // A static slot: clear it when this window closes, unless a newer window took it over.
        var riskyEdit = G3MStudio.Editor.PathView.RiskyEdit = EditOrForceAsync;
        Closed += (_, _) => { if (G3MStudio.Editor.PathView.RiskyEdit == riskyEdit) G3MStudio.Editor.PathView.RiskyEdit = null; };
        // The visualizer toggle of the players is a setting that only new players read; a static slot, cleared when this window closes unless a newer window took it over.
        Action<bool> rememberVisualizer = on => Workspaces.Settings.Update(x => x with { Audio = x.Audio with { Visualizer = on } }, notify: false);
        G3MStudio.Editor.AudioTransport.RememberVisualizer = rememberVisualizer;
        Closed += (_, _) => { if (G3MStudio.Editor.AudioTransport.RememberVisualizer == rememberVisualizer) G3MStudio.Editor.AudioTransport.RememberVisualizer = null; };
        Action<double> rememberWaveformHeight = height => Workspaces.Settings.Update(x => x with { Audio = x.Audio with { WaveformHeight = (int)Math.Round(height) } }, notify: false);
        G3MStudio.Editor.AudioTransport.RememberWaveformHeight = rememberWaveformHeight;
        Closed += (_, _) => { if (G3MStudio.Editor.AudioTransport.RememberWaveformHeight == rememberWaveformHeight) G3MStudio.Editor.AudioTransport.RememberWaveformHeight = null; };
        G3MStudio.Editor.SpriteFramesView.RiskyEdit = riskyEdit;
        Closed += (_, _) => { if (G3MStudio.Editor.SpriteFramesView.RiskyEdit == riskyEdit) G3MStudio.Editor.SpriteFramesView.RiskyEdit = null; };
    }

    private void InitSettings()
    {
        // Language chosen by a command or the palette is a setting too. Loc is static, so the handler must go when the window does.
        void OnLanguage(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Loc.Current.Language)) Workspaces.Settings.Update(s => s with { Language = Loc.Current.Language });
        }

        Fonts.LoadAll();
        DialogSizing.Hook(Workspaces.Settings);
        Editor.FitOptionsPanel.Hook(Workspaces.Settings);
        Editor.ResizeChoices.Hook(Workspaces.Settings);
        _appliedProject = Workspaces.Settings.Current.Project;
        Workspaces.Settings.Changed += ApplySettings;
        Editor.EditorOptions.ZoomRequested += ZoomCode;
        Closed += (_, _) => Editor.EditorOptions.ZoomRequested -= ZoomCode;
        Opened += (_, _) => RestoreWindowPlacement();
        Opened += (_, _) => ReportUpdateResult();
        Opened += (_, _) => Workspaces.Settings.Watch(); // an edit of settings.json from outside is applied live while the window is open
        Loc.Current.PropertyChanged += OnLanguage;
        Closed += (_, _) =>
        {
            Workspaces.Settings.Changed -= ApplySettings;
            Workspaces.Settings.Unwatch();
            Loc.Current.PropertyChanged -= OnLanguage;
        };
        ApplySettings();
    }

    /// <summary>Puts the stored settings on screen: language, interface scale, font.</summary>
    private readonly HashSet<string> _reportedClashes = [];

    private ResourceHealth? _health;
    private bool _hideUndecompilable, _hideBroken;
    private AppSettings _childSettings = new();

    // The Explorer hides what the settings ask for; the decompiler is tried in the background, and the list is built again as failures turn up.
    private void UpdateHiding()
    {
        var settings = _childSettings;
        var dims = settings.ExplorerAnonymousFunctions == EntryVisibility.Dim || settings.ExplorerStructConstructors == EntryVisibility.Dim || settings.ExplorerInnerFunctions == EntryVisibility.Dim;
        var hidesChildren = settings.ExplorerAnonymousFunctions == EntryVisibility.Hide || settings.ExplorerStructConstructors == EntryVisibility.Hide || settings.ExplorerInnerFunctions == EntryVisibility.Hide;
        var dimsNow = Explorer.Model.DimItem is not null;
        Explorer.Model.DimItem = dims ? item => ChildEntries.VisibilityOf(item, settings) == EntryVisibility.Dim : null;
        if (!_hideUndecompilable && !_hideBroken && !hidesChildren || Workspaces.Current is not { } workspace)
        {
            Explorer.Model.HideItem = null;
            if (dims || dimsNow) Explorer.Model.RebuildRows(); // the gray rows follow the settings even when nothing is left out
            return;
        }

        if (_health is null)
        {
            var health = _health = new ResourceHealth();
            health.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_health, health)) Explorer.Model.RebuildRows(); });
        }

        var current = _health;
        if (_hideUndecompilable) current.Start(workspace);
        Explorer.Model.HideItem = item => _hideUndecompilable && current.Hides(item) || _hideBroken && ResourceHealth.IsBroken(item) || ChildEntries.VisibilityOf(item, settings) == EntryVisibility.Hide;
    }

    // What the last ApplySettings saw, so a change of one setting does not apply them all again (and reload every code tab for the decompiler).
    private AppSettings? _appliedSettings;
    private int _shortcutCommands;
    private WeakReference<Workspace>? _decompilerFor; // weak: a closed file must stay collectable

    /// <summary>Applies the interface scale: again when the text size of the phone changes under the automatic one.</summary>
    internal void ApplyScale()
    {
        ZoomFactor = UiSizing.Effective(Workspaces.Settings.Current.UiScale, DialogSizing.ScreenOf(this)) / 100.0;
        ZoomHost.LayoutTransform = new ScaleTransform(ZoomFactor, ZoomFactor);
        // 840 x 460 at 100%, grown with the scale but never past the screen: the menu bar and the tab buttons need 840 before the last menu is cut off.
        var screen = DialogSizing.ScreenOf(this);
        var (maxWidth, maxHeight) = screen.Scaling > 0 ? (screen.PixelWidth / screen.Scaling, screen.PixelHeight / screen.Scaling) : (double.PositiveInfinity, double.PositiveInfinity);
        MinWidth = Math.Min(840 * ZoomFactor, maxWidth);
        MinHeight = Math.Min(460 * ZoomFactor, maxHeight);
    }

    private void ApplySettings()
    {
        var s = Workspaces.Settings.Current;
        var before = _appliedSettings;
        _appliedSettings = s;
        bool Changed<T>(Func<AppSettings, T> pick) => before is null || !EqualityComparer<T>.Default.Equals(pick(before), pick(s));
        if (s.Language != Loc.Current.Language && Loc.Current.Languages.ContainsKey(s.Language)) Loc.Current.SetLanguage(s.Language);
        G3MStudio.Theme.Motion.Set(s.ChosenAnimations);
        Editor.UiMotion.Set(G3MStudio.Theme.Motion.Level == Core.Settings.MotionPolicy.Off);
        if (Changed(x => x.Density))
        {
            Classes.Set("touch", s.Density == UiSizing.Touch);
            Docking.MinPanelWidth = UiSizing.MinPanelWidth(s.Density);
        }

        if (Changed(x => x.UiScale)) ApplyScale();

        if (s.FontFamily.Length > 0) FontFamily = Fonts.Resolve(s.FontFamily) ?? new FontFamily(s.FontFamily); else ClearValue(FontFamilyProperty);
        if (Enum.TryParse<FontWeight>(s.FontWeight, out var weight)) FontWeight = weight; else ClearValue(FontWeightProperty);
        if (Changed(x => (x.EditorTabIcons, x.HideEditorTabs, x.EditorTabs, x.TabButtons)))
        {
            Docking.SetTabIcons(s.EditorTabIcons);
            Docking.SetTabsHidden(s.HideEditorTabs);
            Docking.SetTabList(s.EditorTabs switch { Core.Settings.EditorTabsPlace.Left => Dock.Model.Core.DocumentTabLayout.Left, Core.Settings.EditorTabsPlace.Right => Dock.Model.Core.DocumentTabLayout.Right, _ => Dock.Model.Core.DocumentTabLayout.Top }, s.EditorTabListWidth);
            TabButtons.IsVisible = s.TabButtons != Core.Settings.TabButtonsPlace.Hidden;
            DockPanel.SetDock(TabButtons, s.TabButtons == Core.Settings.TabButtonsPlace.MenuRight ? Avalonia.Controls.Dock.Right : Avalonia.Controls.Dock.Left);
        }

        if (Changed(x => x.Colors)) { ApplyColors(s.Colors); Docking.RefreshTabIcons(); }
        if (Changed(x => (x.Sizes, x.Density))) ApplySizes(s.Sizes, s.Density);
        if (Changed(x => x.Overrides) || Changed(x => x.Colors) || Changed(x => (x.Sizes, x.Density))) ApplyOverrides(s.Overrides); // colors and sizes may reset what an override set
        ApplyBodyFont(s);
        G3MStudio.Theme.HelpText.Level = s.HelpLevel;
        G3MStudio.Theme.FluentForwards.Apply();
        // A file opened since the last round takes the saved decompiler settings too; a code tab reloads only when they differ.
        if (Changed(x => x.Decompiler) || !(_decompilerFor is not null && _decompilerFor.TryGetTarget(out var applied) ? ReferenceEquals(applied, Workspaces.Current) : Workspaces.Current is null))
            ApplyDecompiler(s.Decompiler);

        ApplyMemoryLimit(s.MemoryLimitMb);
        MemoryText.IsVisible = s.ShowUsage && (!Core.Commands.AppCommands.Mobile || ClientSize.Width >= UiSizing.PortraitBelow);
        EditHistory.DefaultByteLimit = s.UndoLimitMb * 1024L * 1024L;
        _textures.Budget = s.CacheLimitMb * 1048576L;
        CodeSearch.CacheCapChars = s.CacheLimitMb * 125_000L; // an eighth of the limit in characters, the text being two bytes each
        Explorer.Model.ShowNulls = s.ShowNullEntries;
        G3MStudio.Explorer.HoverCards.Enabled = s.HoverPreviews;
        (Explorer.Model.DefaultFolderView, Explorer.Model.ShowCounts, Explorer.Model.FoldersOpen, Explorer.Model.TypesFolded) = (s.ExplorerFolderView, s.ExplorerShowCounts, s.ExplorerFoldersOpen, s.ExplorerTypesFolded);
        (Explorer.Model.OpenDataOnSearch, Explorer.Model.HideData) = (s.ExplorerOpenDataOnSearch, s.ExplorerHideData);
        Explorer.OptionsFolded = s.ExplorerOptionsFolded;
        Explorer.ThumbnailSize = s.ExplorerThumbnailSize;
        if (Changed(x => x.SpritePreviewFirstVisible))
        {
            SpritePreview.FirstVisible = s.SpritePreviewFirstVisible;
            _thumbs?.Clear();
            Explorer.RefreshPictures(null);
        }

        Explorer.SetZoom(s.ExplorerZoom);
        (_hideUndecompilable, _hideBroken, _childSettings) = (s.ExplorerHideUndecompilable, s.ExplorerHideBroken, s);
        UpdateHiding();
        Editor.RoomOptions.Set(s.RoomGridOverride, Math.Clamp(s.RoomGridWidth, 1, 1024), Math.Clamp(s.RoomGridHeight, 1, 1024));
        Editor.RoomOptions.SetAutoTile(s.AutoTile);
        Editor.EditorOptions.Set(s.CodeFontSize, s.CodeWordWrap, s.CodeLineNumbers, s.CodeFontFamily.Length > 0 ? Fonts.Resolve(s.CodeFontFamily) ?? new FontFamily(s.CodeFontFamily) : null, s.CodeAutoComplete, s.CodeIndentGuides);
        Editor.EditorOptions.SetLayout(s.CodeTabWidth, s.CodeBracketColors, s.CodeLigatures, s.CodeLiveCheck);
        Editor.EditorOptions.SetHoverDelay(s.CodeHoverDelayMs);
        Editor.EditorOptions.SetNavigation(s.CodeNavigate, s.CodeNavigatePreview, s.CodeNavigateUnderline, s.CodeNavigateStrings, s.CodeNavigateNumbers);
        Explorer.AllowReorder = s.ExplorerAllowReorder;
        _search.Configure(Math.Clamp(s.SearchContextLines, 0, 3), Math.Max(100, s.SearchMaxResults), s.SearchLive);
        Editor.EditorOptions.SetAssetNumbers(s.CodeAssetNumbers, s.CodeAssetNumberTypes);
        Editor.EditorOptions.SetLintOff(s.CodeLintOff);
        UpdateAnalysis(Workspaces.Current);
        Editor.EditorOptions.SetFavourites(s.FavouriteFunctions);
        if (_layerAutosave is { } autosave) autosave.Enabled = s.Image.LayerAutosave;
        ApplyShortcuts(s, Changed(x => (x.Shortcuts, x.ShortcutAliases)));
        // The defaults for new projects also change the open one, but only when the defaults themselves changed.
        if (s.Project != _appliedProject)
        {
            _appliedProject = s.Project;
            Workspaces.Current?.Project?.UpdateSettings(s.Project);
        }
    }

    /// <summary>Puts the chosen shortcuts on the commands and warns once about each gesture two commands share.</summary>
    private void ApplyShortcuts(AppSettings s, bool shortcutsChanged)
    {
        // A shortcut is looked at again only when the shortcuts changed or a plugin brought new commands: it is a loop over every command.
        var commands = Registry.All.ToList();
        if (shortcutsChanged || commands.Count != _shortcutCommands)
            foreach (var command in commands)
            {
                Registry.SetShortcut(command.Id, s.Shortcuts.TryGetValue(command.Id, out var shortcut) ? (shortcut.Length == 0 ? null : shortcut) : Registry.DefaultShortcut(command.Id));
                Registry.SetAliases(command.Id, s.ShortcutAliases.TryGetValue(command.Id, out var aliases) ? [.. aliases.Where(a => Shortcuts.Parse(a) is not null || MouseGestures.Is(a))] : Registry.DefaultAliases(command.Id));
            }
        _shortcutCommands = commands.Count;
        foreach (var (user, other, gesture) in Registry.OverrideClashes())
        {
            if (_reportedClashes.Add($"{user.Id}|{other.Id}|{gesture}"))
            {
                var otherIsDefault = Core.Commands.GestureComparer.Instance.Equals(Registry.DefaultShortcut(other.Id), gesture) && !Registry.IsOverridden(other.Id);
                Notify(NotificationLevel.Warning, Loc.Current.Format(otherIsDefault ? "settings.shortcutClash" : "settings.shortcutClashUser", ("shortcut", gesture), ("user", Loc.Current["cmd." + user.Id]), ("other", Loc.Current["cmd." + other.Id])));
            }
        }
    }

    /// <summary>The open Settings page, or null.</summary>
    public SettingsPage? OpenSettings => SettingsHost.Child as SettingsPage;

    public void ShowSettings() => ShowSettings(0);

    /// <summary>Opens Settings on a page (an index of <see cref="Core.Commands.AppCommands.SettingsPages"/>).</summary>
    public void ShowSettings(int section)
    {
        SettingsHost.Child = new SettingsPage(Workspaces.Settings, Workspaces.Projects.Registry, Registry, Fonts, CloseSettings, () => DialogSizing.ScreenOf(this)) { Name = "SettingsPage", DataFile = () => Workspaces.Current?.Path };
        if (section > 0 && SettingsHost.Child is SettingsPage page) page.ShowSection(section);
        SettingsHost.IsVisible = true;
    }

    internal void CloseSettings()
    {
        SettingsHost.IsVisible = false;
        SettingsHost.Child = null;
    }

    /// <summary>The panel control of a given type; tests read what the panels show.</summary>
    public T GetPanel<T>() where T : Control => (T)(Control)(typeof(T) == typeof(ProblemsPanel) ? _problems : typeof(T) == typeof(OutputPanel) ? _output : _git);

}

public sealed partial class MainWindow
{
    /// <summary>Puts the decompiler settings into the open data file; a code tab shows them the next time its text is made.</summary>
    private void ApplyDecompiler(IReadOnlyDictionary<string, string> saved)
    {
        if (Workspaces.Current is { } now) _decompilerFor = new WeakReference<Workspace>(now);
        if (Workspaces.Current is not { Data.ToolInfo.DecompilerSettings: DecompileSettings target } workspace) return;
        DecompilerOptions.Apply(target, saved);
        workspace.DecompilerChanged();
    }

    private void ZoomCode(int size) => Workspaces.Settings.Update(x => x with { CodeFontSize = size });

    private PixelPoint _normalPosition;
    private PixelSize _normalSize;

    private static bool IsPortrait(Size size) => size.Width < Math.Max(size.Height, UiSizing.PortraitBelow);

    // The side docks fold before the layout: laid out at the new width first, their least widths would be noted as the shares they had. They open after it (SizeChanged),
    // since the dock panel first arranges them at the width it had.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Core.Commands.AppCommands.Mobile && availableSize.Width >= 1 && double.IsFinite(availableSize.Height) && IsPortrait(availableSize)) Docking.FitPortrait(true, width: availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Puts the window back where it was closed, when the setting is on and that place is still on a screen (a removed monitor must not hide the window).</summary>
    private void RestoreWindowPlacement()
    {
        PositionChanged += (_, _) => { if (WindowState == WindowState.Normal) _normalPosition = Position; };
        SizeChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal) _normalSize = PixelSize.FromSize(ClientSize, DesktopScaling);
            if (!Core.Commands.AppCommands.Mobile || e.NewSize.Width <= 0) return;
            Docking.FitPortrait(IsPortrait(e.NewSize), width: e.NewSize.Width);
            MemoryText.IsVisible = Workspaces.Settings.Current.ShowUsage && e.NewSize.Width >= UiSizing.PortraitBelow; // the status itself needs the room of a narrow bar
            AssetIdText.MaxWidth = e.NewSize.Width >= UiSizing.PortraitBelow ? double.PositiveInfinity : 0; // the inspector shows the ID too
        };
        _normalPosition = Position;
        _normalSize = PixelSize.FromSize(ClientSize, DesktopScaling);
        ScalingChanged += (_, _) => KeepOnScreen(); // moved to a smaller or denser screen
        if (Workspaces.Settings.Current is not { RememberWindow: true, Window: { } saved }) { UseDefaultSize(); return; }
        if (!UiSizing.MostlyVisible(saved.X, saved.Y, saved.Width, saved.Height, WorkAreas())) { UseDefaultSize(); return; }
        Position = new PixelPoint(saved.X, saved.Y);
        if (saved.Width > 300 && saved.Height > 200) ClientSize = new Size(saved.Width / DesktopScaling, saved.Height / DesktopScaling);
        KeepOnScreen();
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    private List<(int X, int Y, int Width, int Height)> WorkAreas() => [.. Screens.All.Select(s => (s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height))];

    /// <summary>A normal window never reaches past the work area it is on: a size saved on a larger screen, or a move to a smaller one, would push the right dock out of view.</summary>
    internal void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal) return;
        var scale = DesktopScaling;
        var frame = FrameSize ?? ClientSize;
        var (x, y, width, height) = UiSizing.FitToArea(Position.X, Position.Y, (int)Math.Ceiling(frame.Width * scale), (int)Math.Ceiling(frame.Height * scale), WorkAreas());
        var client = new Size(Math.Max(0, width / scale - (frame.Width - ClientSize.Width)), Math.Max(0, height / scale - (frame.Height - ClientSize.Height)));
        if (client.Width < ClientSize.Width - 0.5 || client.Height < ClientSize.Height - 0.5) ClientSize = new Size(Math.Min(client.Width, ClientSize.Width), Math.Min(client.Height, ClientSize.Height));
        if (new PixelPoint(x, y) != Position) Position = new PixelPoint(x, y);
    }

    /// <summary>A first start (or a lost screen) opens at 85% of the work area, centered, so the same layout fits a laptop and a 4K screen.</summary>
    private void UseDefaultSize()
    {
        if (Width != 1100 || Height != 700) return; // the size in MainWindow.axaml; a size set since then stands
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var area = screen.WorkingArea;
        var (width, height) = UiSizing.WindowSize(area.Width, area.Height, screen.Scaling);
        (Width, Height) = (width, height);
        Position = new PixelPoint(area.X + (int)((area.Width - width * screen.Scaling) / 2), area.Y + (int)((area.Height - height * screen.Scaling) / 2));
    }

    private void SaveWindowPlacement()
    {
        if (!Workspaces.Settings.Current.RememberWindow || WindowState == WindowState.Minimized) return;
        var normal = WindowState == WindowState.Normal;
        var placement = new WindowPlacement(normal ? Position.X : _normalPosition.X, normal ? Position.Y : _normalPosition.Y, normal ? (int)(ClientSize.Width * DesktopScaling) : _normalSize.Width, normal ? (int)(ClientSize.Height * DesktopScaling) : _normalSize.Height, WindowState == WindowState.Maximized);
        Workspaces.Settings.Update(x => x with { Window = placement });
    }
}
