using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using G3MLib.Packages;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Settings;

public sealed partial class SettingsPage
{
    private List<string> FontChoices()
    {
        var fonts = new List<string> { "" };
        fonts.AddRange(FontManager.Current.SystemFonts.Select(f => f.Name).Concat(_userFonts.Families).Distinct().Order(StringComparer.CurrentCultureIgnoreCase));
        return fonts;
    }

    private Control[] AppearanceSection(AppSettings s)
    {
        var languages = Loc.Current.Languages.OrderBy(l => l.Key, StringComparer.Ordinal).ToList();
        var language = new ComboBox { Name = "Language", ItemsSource = languages.Select(l => l.Value).ToList(), SelectedIndex = languages.FindIndex(l => l.Key == s.Language), MinWidth = Wide(15) };
        language.SelectionChanged += (_, _) => { if (!_building && language.SelectedIndex >= 0) _store.Update(x => x with { Language = languages[language.SelectedIndex].Key }); };

        var fonts = FontChoices();
        var family = new ComboBox { Name = "FontFamily", ItemsSource = fonts.Select(f => f.Length == 0 ? Loc.Current["settings.default"] : f).ToList(), SelectedIndex = Math.Max(0, fonts.IndexOf(s.FontFamily)), MinWidth = Wide(15) };
        family.SelectionChanged += (_, _) => { if (!_building && family.SelectedIndex >= 0) _store.Update(x => x with { FontFamily = fonts[family.SelectedIndex] }); };

        var weight = new ComboBox { Name = "FontWeight", ItemsSource = Weights.Select(w => w.Length == 0 ? Loc.Current["settings.default"] : Loc.Current["settings.fontWeightName." + w]).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(Weights, s.FontWeight)), MinWidth = Wide(15) };
        weight.SelectionChanged += (_, _) => { if (!_building && weight.SelectedIndex >= 0) _store.Update(x => x with { FontWeight = Weights[weight.SelectedIndex] }); };

        var showNulls = new CheckBox { Name = "ShowNullEntries", Tag = Loc.Current["settings.showNullEntries"], Content = Loc.Current["settings.showNullEntries"], IsChecked = s.ShowNullEntries };
        showNulls.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { ShowNullEntries = showNulls.IsChecked == true }); };

        var hoverPreviews = new CheckBox { Name = "HoverPreviews", Tag = Loc.Current["settings.hoverPreviews"], Content = Loc.Current["settings.hoverPreviews"], IsChecked = s.HoverPreviews };
        hoverPreviews.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { HoverPreviews = hoverPreviews.IsChecked == true }); };

        var levels = Core.Settings.MotionPolicy.Levels;
        // Item 0 is the unchosen state (the OS decides); the levels follow it.
        var animations = new ComboBox { Name = "Animations", ItemsSource = levels.Select(l => Loc.Current["settings.animationsName." + l]).Prepend($"{Loc.Current["settings.animationsName.System"]} ({Loc.Current["settings.animationsName." + Core.Settings.MotionPolicy.Resolve("", Motion.OsReducesMotion())]})").ToList(), SelectedIndex = s.ChosenAnimations.Length == 0 ? 0 : Array.IndexOf(levels, s.ChosenAnimations) + 1, MinWidth = Wide(15) };
        animations.SelectionChanged += (_, _) => { if (!_building && animations.SelectedIndex >= 0) _store.Update(x => x with { Animations = animations.SelectedIndex == 0 ? "" : levels[animations.SelectedIndex - 1], ReduceMotion = false }); };

        var places = Enum.GetValues<TabButtonsPlace>();
        var tabButtons = new ComboBox { Name = "TabButtons", ItemsSource = places.Select(p => Loc.Current["settings.tabButtonsName." + p]).ToList(), SelectedIndex = Array.IndexOf(places, s.TabButtons), MinWidth = Wide(15) };
        tabButtons.SelectionChanged += (_, _) => { if (!_building && tabButtons.SelectedIndex >= 0) _store.Update(x => x with { TabButtons = places[tabButtons.SelectedIndex] }); };

        var tabPlaces = Enum.GetValues<EditorTabsPlace>();
        var editorTabs = new ComboBox { Name = "EditorTabs", ItemsSource = tabPlaces.Select(p => Loc.Current["settings.editorTabsName." + p]).ToList(), SelectedIndex = Array.IndexOf(tabPlaces, s.EditorTabs), MinWidth = Wide(15) };
        editorTabs.SelectionChanged += (_, _) => { if (!_building && editorTabs.SelectedIndex >= 0) _store.Update(x => x with { EditorTabs = tabPlaces[editorTabs.SelectedIndex] }); };

        var tabIcons = new CheckBox { Name = "EditorTabIcons", Tag = Loc.Current["settings.editorTabIcons"], Content = Loc.Current["settings.editorTabIcons"], IsChecked = s.EditorTabIcons };
        tabIcons.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { EditorTabIcons = tabIcons.IsChecked == true }); };

        var hideTabs = new CheckBox { Name = "HideEditorTabs", Tag = Loc.Current["settings.hideEditorTabs"], Content = Loc.Current["settings.hideEditorTabs"], IsChecked = s.HideEditorTabs };
        hideTabs.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { HideEditorTabs = hideTabs.IsChecked == true }); };

        var helpLevels = Enum.GetValues<HelpLevel>();
        var helpText = new ComboBox { Name = "HelpText", ItemsSource = helpLevels.Select(l => Loc.Current["settings.helpTextName." + l]).ToList(), SelectedIndex = Array.IndexOf(helpLevels, s.HelpLevel), MinWidth = Wide(15) };
        ToolTip.SetTip(helpText, Loc.Current["settings.helpTextTip"]);
        helpText.SelectionChanged += (_, _) => { if (!_building && helpText.SelectedIndex >= 0) _store.Update(x => x with { HelpLevel = helpLevels[helpText.SelectedIndex] }); };

        var sizePanel = new StackPanel { Spacing = Mods.ModsUi.Space(3), Tag = Loc.Current["settings.sizes"] };
        sizePanel.Children.Add(SubHeading("settings.sizes"));
        foreach (var (sizeKey, min, max, _) in ThemeSizes.All)
        {
            var key = sizeKey;
            sizePanel.Children.Add(Row("settings.size." + key, Number("Size_" + key, min, max, 1, ThemeSizes.Value(s.Sizes, s.Density, key), (x, n) => x with { Sizes = new Dictionary<string, int>(x.Sizes) { [key] = n } }), new TextBlock { Text = key == "Space.Scale" ? "%" : Loc.Current["settings.pixelUnit"], VerticalAlignment = VerticalAlignment.Center }));
        }

        return
        [
            Heading("settings.appearance"),
            Row("settings.language", language),
            .. ScaleRows(s),
            DensityRow(s),
            .. (Core.Commands.AppCommands.Mobile ? [OrientationRow(s)] : Array.Empty<Control>()),
            Row("settings.fontFamily", family),
            Row("settings.fontWeight", weight),
            sizePanel,
            Row("settings.animations", animations),
            Row("settings.tabButtons", tabButtons),
            Row("settings.editorTabs", editorTabs),
            Row("settings.editorTabListWidth", Number("EditorTabListWidth", 80, 400, 10, s.EditorTabListWidth, (x, n) => x with { EditorTabListWidth = n }), new TextBlock { Text = Loc.Current["settings.pixelUnit"], VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }),
            tabIcons,
            hideTabs,
            Row("settings.helpText", helpText),
            hoverPreviews,
            showNulls,
            .. ExplorerSection(s),
            FontFiles(),
        ];
    }

    /// <summary>The interface scale: Auto (computed from the screen) or a percent. Either applies to the window at once, so the page itself is the preview.</summary>
    private Control[] ScaleRows(AppSettings s)
    {
        var screen = _screen();
        var values = new List<int>();
        var box = new ComboBox { Name = "UiScale", MinWidth = Wide(15) };
        var info = new TextBlock { Name = "UiScaleInfo", Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail };
        // Item 0 is Auto; a saved value outside the presets (Ctrl+wheel writes any percent) shows in its sorted place.
        void Fill(int scale)
        {
            values.Clear();
            values.Add(0);
            values.AddRange(ScalePresets.Append(scale).Where(v => v > 0).Distinct().Order());
            var was = _building; // Build() holds the flag while it makes the page
            _building = true;
            box.ItemsSource = values.Select(v => v == 0 ? Loc.Current["settings.scaleAuto"] : v + " %").ToList();
            box.SelectedIndex = values.IndexOf(scale);
            _building = was;
            info.Text = ScaleInfo(scale, screen);
        }

        Fill(s.UiScale);
        box.SelectionChanged += (_, _) =>
        {
            if (_building || box.SelectedIndex < 0) return;
            _store.Update(x => x with { UiScale = values[box.SelectedIndex] });
            info.Text = ScaleInfo(_store.Current.UiScale, screen);
            // The extra item of a value outside the presets goes once another one is chosen; the list is rebuilt after this handler, not while the drop-down closes.
            if (values.Any(v => v > 0 && !ScalePresets.Contains(v) && v != _store.Current.UiScale)) Dispatcher.UIThread.Post(() => Fill(_store.Current.UiScale));
        };
        // Ctrl+wheel and Ctrl+0 change the scale while the page is open.
        void Follow() { if (values[Math.Max(box.SelectedIndex, 0)] != _store.Current.UiScale) Fill(_store.Current.UiScale); }
        box.AttachedToVisualTree += (_, _) => _store.Changed += Follow;
        box.DetachedFromVisualTree += (_, _) => _store.Changed -= Follow;
        return [Row("settings.scale", box), info];
    }

    internal static readonly int[] ScalePresets = [50, 60, 70, 75, 80, 90, 100, 110, 125, 150, 175, 200];

    private static string ScaleInfo(int uiScale, ScreenInfo screen) => Loc.Current.Format("settings.scaleInfo", ("percent", UiSizing.Effective(uiScale, screen)));

    private StackPanel DensityRow(AppSettings s)
    {
        var density = new ComboBox { Name = "Density", ItemsSource = UiSizing.Densities.Select(d => Loc.Current["settings.densityName." + d]).ToList(), SelectedIndex = Array.IndexOf(UiSizing.Densities, UiSizing.NormalDensity(s.Density)), MinWidth = Wide(15) };
        density.SelectionChanged += (_, _) =>
        {
            if (_building || density.SelectedIndex < 0) return;
            _store.Update(x => x with { Density = UiSizing.Densities[density.SelectedIndex] });
            Content = Build(); // the size boxes below show the values of the new density
        };
        return Row("settings.density", density);
    }

    private StackPanel OrientationRow(AppSettings s)
    {
        var policies = Enum.GetValues<OrientationPolicy>();
        var box = new ComboBox { Name = "Orientation", ItemsSource = policies.Select(p => Loc.Current["settings.orientationName." + p]).ToList(), SelectedIndex = Array.IndexOf(policies, s.Orientation), MinWidth = Wide(15) };
        box.SelectionChanged += (_, _) => { if (!_building && box.SelectedIndex >= 0) _store.Update(x => x with { Orientation = policies[box.SelectedIndex] }); };
        return Row("settings.orientation", box);
    }

    private Control[] ColorsSection()
    {
        return
        [
            Heading("settings.colors"),
            Colors(),
        ];
    }

    private Control[] EditorSection(AppSettings s)
    {
        var fonts = FontChoices();
        var codeFamily = new ComboBox { Name = "CodeFontFamily", ItemsSource = fonts.Select(f => f.Length == 0 ? Loc.Current["settings.default"] : f).ToList(), SelectedIndex = Math.Max(0, fonts.IndexOf(s.CodeFontFamily)), MinWidth = Wide(15) };
        codeFamily.SelectionChanged += (_, _) => { if (!_building && codeFamily.SelectedIndex >= 0) _store.Update(x => x with { CodeFontFamily = fonts[codeFamily.SelectedIndex] }); };

        var codeWrap = new CheckBox { Name = "CodeWordWrap", Tag = Loc.Current["settings.codeWordWrap"], Content = Loc.Current["settings.codeWordWrap"], IsChecked = s.CodeWordWrap };
        codeWrap.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeWordWrap = codeWrap.IsChecked == true }); };
        var codeNumbers = new CheckBox { Name = "CodeLineNumbers", Tag = Loc.Current["settings.codeLineNumbers"], Content = Loc.Current["settings.codeLineNumbers"], IsChecked = s.CodeLineNumbers };
        codeNumbers.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeLineNumbers = codeNumbers.IsChecked == true }); };

        var codeComplete = new CheckBox { Name = "CodeAutoComplete", Tag = Loc.Current["settings.codeAutoComplete"], Content = Loc.Current["settings.codeAutoComplete"], IsChecked = s.CodeAutoComplete };
        codeComplete.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeAutoComplete = codeComplete.IsChecked == true }); };

        var codeGuides = new CheckBox { Name = "CodeIndentGuides", Tag = Loc.Current["settings.codeIndentGuides"], Content = Loc.Current["settings.codeIndentGuides"], IsChecked = s.CodeIndentGuides };
        codeGuides.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeIndentGuides = codeGuides.IsChecked == true }); };

        var codeBrackets = new CheckBox { Name = "CodeBracketColors", Tag = Loc.Current["settings.codeBracketColors"], Content = Loc.Current["settings.codeBracketColors"], IsChecked = s.CodeBracketColors };
        codeBrackets.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeBracketColors = codeBrackets.IsChecked == true }); };

        var codeLigatures = new CheckBox { Name = "CodeLigatures", Tag = Loc.Current["settings.codeLigatures"], Content = Loc.Current["settings.codeLigatures"], IsChecked = s.CodeLigatures };
        codeLigatures.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeLigatures = codeLigatures.IsChecked == true }); };

        var codeLive = new CheckBox { Name = "CodeLiveCheck", Tag = Loc.Current["settings.codeLiveCheck"], Content = Loc.Current["settings.codeLiveCheck"], IsChecked = s.CodeLiveCheck };
        codeLive.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeLiveCheck = codeLive.IsChecked == true }); };
        var codeAnalyze = new CheckBox { Name = "CodeAnalyzeOnOpen", Tag = Loc.Current["settings.codeAnalyzeOnOpen"], Content = Loc.Current["settings.codeAnalyzeOnOpen"], IsChecked = s.CodeAnalyzeOnOpen };
        codeAnalyze.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeAnalyzeOnOpen = codeAnalyze.IsChecked == true }); };

        // One box per code check; a cleared box hides that check's findings in every code tab.
        var lintRules = new WrapPanel { Tag = Loc.Current["settings.codeChecks"], ItemSpacing = 12, LineSpacing = 4 };
        foreach (var rule in Editor.GmlLint.Rules)
        {
            var code = rule;
            var box = new CheckBox { Name = "CodeLint_" + code, Tag = Loc.Current["settings.lintRule." + code], Content = Loc.Current["settings.lintRule." + code], IsChecked = !s.CodeLintOff.Contains(code) };
            var meaning = "settings.define.lintRule." + code;
            Avalonia.Controls.ToolTip.SetTip(box, Loc.Current.Has(meaning) ? $"{Loc.Current[meaning]} ({code})" : code);
            box.IsCheckedChanged += (_, _) =>
            {
                if (_building) return;
                _store.Update(x => x with { CodeLintOff = [.. Editor.GmlLint.Rules.Where(r => r == code ? box.IsChecked != true : x.CodeLintOff.Contains(r))] });
            };
            lintRules.Children.Add(box);
        }

        var newGlobal = new CheckBox { Name = "NewScriptGlobal", Tag = Loc.Current["settings.newScriptGlobal"], Content = Loc.Current["settings.newScriptGlobal"], IsChecked = s.NewScriptGlobal };
        newGlobal.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { NewScriptGlobal = newGlobal.IsChecked == true }); };

        var assetModes = new[] { AssetNumberMode.Off, AssetNumberMode.Manual, AssetNumberMode.Auto };
        var assetMode = new ComboBox
        {
            Name = "CodeAssetNumbers",
            ItemsSource = new[] { Loc.Current["settings.codeAssetNumbersOff"], Loc.Current["settings.codeAssetNumbersManual"], Loc.Current["settings.codeAssetNumbersAuto"] },
            SelectedIndex = Math.Max(0, Array.IndexOf(assetModes, s.CodeAssetNumbers)),
            MinWidth = Wide(15),
        };
        assetMode.SelectionChanged += (_, _) => { if (!_building && assetMode.SelectedIndex >= 0) _store.Update(x => x with { CodeAssetNumbers = assetModes[assetMode.SelectedIndex] }); };
        var assetGame = new CheckBox { Name = "CodeAssetNumbersGameFunctions", Tag = Loc.Current["settings.codeAssetNumbersGame"], Content = Loc.Current["settings.codeAssetNumbersGame"], IsChecked = s.CodeAssetNumbersGameFunctions };
        assetGame.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeAssetNumbersGameFunctions = assetGame.IsChecked == true }); };
        var assetTypes = new WrapPanel { Tag = Loc.Current["settings.codeAssetNumberTypes"], ItemSpacing = 12, LineSpacing = 4 };
        foreach (var type in AssetNumberTypes.All)
        {
            var key = type;
            var box = new CheckBox { Name = "CodeAssetNumberType_" + key, Content = Loc.Current["explorer.type." + key], IsChecked = s.CodeAssetNumberTypes.Contains(key) };
            box.IsCheckedChanged += (_, _) =>
            {
                if (_building) return;
                _store.Update(x => x with { CodeAssetNumberTypes = [.. AssetNumberTypes.All.Where(t => t == key ? box.IsChecked == true : x.CodeAssetNumberTypes.Contains(t))] });
            };
            assetTypes.Children.Add(box);
        }

        var navModes = new[] { CodeNavigation.CtrlClick, CodeNavigation.Click, CodeNavigation.Off };
        var navigate = new ComboBox
        {
            Name = "CodeNavigate",
            ItemsSource = new[] { Loc.Current["settings.codeNavigateCtrl"], Loc.Current["settings.codeNavigateClick"], Loc.Current["settings.codeNavigateOff"] },
            SelectedIndex = Math.Max(0, Array.IndexOf(navModes, s.CodeNavigate)),
            MinWidth = Wide(15),
        };
        navigate.SelectionChanged += (_, _) => { if (!_building && navigate.SelectedIndex >= 0) _store.Update(x => x with { CodeNavigate = navModes[navigate.SelectedIndex] }); };
        var navigatePreview = new CheckBox { Name = "CodeNavigatePreview", Tag = Loc.Current["settings.codeNavigatePreview"], Content = Loc.Current["settings.codeNavigatePreview"], IsChecked = s.CodeNavigatePreview };
        navigatePreview.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeNavigatePreview = navigatePreview.IsChecked == true }); };
        var navigateUnderline = new CheckBox { Name = "CodeNavigateUnderline", Tag = Loc.Current["settings.codeNavigateUnderline"], Content = Loc.Current["settings.codeNavigateUnderline"], IsChecked = s.CodeNavigateUnderline };
        navigateUnderline.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeNavigateUnderline = navigateUnderline.IsChecked == true }); };
        var navigateStrings = new CheckBox { Name = "CodeNavigateStrings", Tag = Loc.Current["settings.codeNavigateStrings"], Content = Loc.Current["settings.codeNavigateStrings"], IsChecked = s.CodeNavigateStrings };
        navigateStrings.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CodeNavigateStrings = navigateStrings.IsChecked == true }); };
        var numberModes = new[] { NumberNavigation.Any, NumberNavigation.Expected, NumberNavigation.Off };
        var navigateNumbers = new ComboBox
        {
            Name = "CodeNavigateNumbers",
            ItemsSource = new[] { Loc.Current["settings.codeNavigateNumbersAny"], Loc.Current["settings.codeNavigateNumbersExpected"], Loc.Current["settings.codeNavigateNumbersOff"] },
            SelectedIndex = Math.Max(0, Array.IndexOf(numberModes, s.CodeNavigateNumbers)),
            MinWidth = Wide(15),
        };
        navigateNumbers.SelectionChanged += (_, _) => { if (!_building && navigateNumbers.SelectedIndex >= 0) _store.Update(x => x with { CodeNavigateNumbers = numberModes[navigateNumbers.SelectedIndex] }); };

        var searchLive = new CheckBox { Name = "SearchLive", Tag = Loc.Current["settings.searchLive"], Content = Loc.Current["settings.searchLive"], IsChecked = s.SearchLive };
        searchLive.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { SearchLive = searchLive.IsChecked == true }); };

        return
        [
            Heading("settings.editor"),
            Row("settings.codeFontFamily", codeFamily),
            Row("settings.codeFontSize", Number("CodeFontSize", 8, 32, 1, s.CodeFontSize, (x, n) => x with { CodeFontSize = n }), new TextBlock { Text = Loc.Current["settings.pixelUnit"], VerticalAlignment = VerticalAlignment.Center }),
            codeWrap,
            codeNumbers,
            codeComplete,
            codeGuides,
            codeBrackets,
            codeLigatures,
            codeLive,
            codeAnalyze,
            Row("settings.codeChecks", lintRules),
            newGlobal,
            Row("settings.codeAssetNumbers", assetMode),
            assetGame,
            Row("settings.codeAssetNumberTypes", assetTypes),
            Row("settings.codeTabWidth", Number("CodeTabWidth", 2, 8, 1, s.CodeTabWidth, (x, n) => x with { CodeTabWidth = n })),
            Row("settings.codeHoverDelay", Number("CodeHoverDelay", Editor.EditorOptions.MinHoverDelayMs, Editor.EditorOptions.MaxHoverDelayMs, 100, s.CodeHoverDelayMs, (x, n) => x with { CodeHoverDelayMs = n }), new TextBlock { Text = Loc.Current["settings.msUnit"], VerticalAlignment = VerticalAlignment.Center }),
            Row("settings.codeNavigate", navigate),
            navigatePreview,
            navigateUnderline,
            navigateStrings,
            Row("settings.codeNavigateNumbers", navigateNumbers),
            searchLive,
            Row("settings.searchContextLines", Number("SearchContextLines", 0, 3, 1, s.SearchContextLines, (x, n) => x with { SearchContextLines = n })),
            Row("settings.searchMaxResults", Number("SearchMaxResults", 500, 100_000, 500, s.SearchMaxResults, (x, n) => x with { SearchMaxResults = n })),
        ];
    }

    private Control[] RoomsSection(AppSettings s)
    {
        var gridOverride = new CheckBox { Name = "RoomGridOverride", Tag = Loc.Current["settings.roomGridOverride"], Content = Loc.Current["settings.roomGridOverride"], IsChecked = s.RoomGridOverride };
        gridOverride.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { RoomGridOverride = gridOverride.IsChecked == true }); };

        return
        [
            Heading("settings.rooms"),
            gridOverride,
            Row("settings.roomGridSize", Number("RoomGridWidth", 1, 1024, 1, s.RoomGridWidth, (x, n) => x with { RoomGridWidth = n }), Number("RoomGridHeight", 1, 1024, 1, s.RoomGridHeight, (x, n) => x with { RoomGridHeight = n })),
            Heading("settings.autoTile"),
            AutoTileCheck("AutoTileOutside", "settings.autoTileOutside", s.AutoTile.OutsideIsTerrain, (o, v) => o with { OutsideIsTerrain = v }),
            AutoTileCheck("AutoTileStart", "settings.autoTileStart", s.AutoTile.StartOn, (o, v) => o with { StartOn = v }),
            Row("settings.autoTileLayout", Number("AutoTileLayoutDefault", 0, 2, 1, (int)s.AutoTile.DefaultLayout, (x, n) => x with { AutoTile = x.AutoTile with { DefaultLayout = (Core.Workspace.AutoTileLayout)n } })),
        ];
    }

    private CheckBox AutoTileCheck(string name, string key, bool value, Func<AutoTileOptions, bool, AutoTileOptions> set)
    {
        var box = new CheckBox { Name = name, Tag = Loc.Current[key], Content = Loc.Current[key], IsChecked = value };
        box.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { AutoTile = set(x.AutoTile, box.IsChecked == true) }); };
        return box;
    }

    private Control[] DecompilerSection(AppSettings s)
    {
        var decompiler = new StackPanel { Name = "DecompilerSettings", Spacing = Mods.ModsUi.Space(3) };
        foreach (var row in DecompilerRows(s)) decompiler.Children.Add(row);

        return
        [
            Heading("settings.decompiler"),
            new TextBlock { Text = Loc.Current["settings.decompilerNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Hint, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            decompiler,
        ];
    }

    private Control[] FilesSection(AppSettings s)
    {
        var ask = new CheckBox { Name = "AskOnClose", Tag = Loc.Current["settings.askOnClose"], Content = Loc.Current["settings.askOnClose"], IsChecked = s.AskOnClose };
        ask.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { AskOnClose = ask.IsChecked == true }); };

        var rememberWindow = new CheckBox { Name = "RememberWindow", Tag = Loc.Current["settings.rememberWindow"], Content = Loc.Current["settings.rememberWindow"], IsChecked = s.RememberWindow };
        rememberWindow.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { RememberWindow = rememberWindow.IsChecked == true }); };

        var prereleases = new CheckBox { Name = "UpdatePrereleases", Tag = Loc.Current["settings.updatePrereleases"], Content = Loc.Current["settings.updatePrereleases"], IsChecked = s.UpdatePrereleases };
        prereleases.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { UpdatePrereleases = prereleases.IsChecked == true }); };

        var places = G3MStudio.Core.Links.Places.Real(_store.UserData);
        var assocState = new TextBlock { Name = "AssociationMessage", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        string AssocText() => G3MStudio.Core.Links.FileAssociations.Registered(places) is { Count: > 0 } now ? Loc.Current.Format("settings.assocNow", ("types", string.Join(" ", now))) : Loc.Current.Format("settings.assocNone", ("button", Loc.Current["settings.assocStop"]));
        assocState.Text = G3MStudio.Core.Links.FileAssociations.Supported ? AssocText() : Loc.Current["settings.assocWindows"];
        var useStudio = new Button { Name = "AssociateFiles", Content = Loc.Current["settings.assocUse"], IsEnabled = G3MStudio.Core.Links.FileAssociations.Supported };
        var dropStudio = new Button { Name = "DissociateFiles", Content = Loc.Current["settings.assocStop"], IsEnabled = G3MStudio.Core.Links.FileAssociations.Supported };
        useStudio.Click += (_, _) =>
        {
            var error = G3MStudio.Core.Links.FileAssociations.TryRegister(Environment.ProcessPath ?? "", places);
            assocState.Text = error is null ? AssocText() : Loc.Current["settings.linksFailed"] + ": " + error;
        };
        dropStudio.Click += (_, _) =>
        {
            var error = G3MStudio.Core.Links.FileAssociations.TryRemove(places);
            assocState.Text = error is null ? AssocText() : Loc.Current["settings.linksFailed"] + ": " + error;
        };
        var startup = Modes("StartupMode", Enum.GetValues<StartupMode>(), ["settings.startupRestore", "settings.startupHome", "settings.startupAsk"], s.Startup, (x, m) => x with { Startup = m });
        var mismatch = Modes("HashMismatch", Enum.GetValues<MismatchPolicy>(), ["settings.mismatchAsk", "settings.mismatchKeep", "settings.mismatchFresh", "settings.mismatchRefuse"], s.HashMismatch, (x, m) => x with { HashMismatch = m });
        var lostSearch = new CheckBox { Name = "LostFileSearch", Tag = Loc.Current["settings.lostSearch"], Content = Loc.Current["settings.lostSearch"], IsChecked = s.LostFileSearch };
        lostSearch.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { LostFileSearch = lostSearch.IsChecked == true }); };
        var lostAuto = new CheckBox { Name = "LostFileAutoUse", Tag = Loc.Current["settings.lostAuto"], Content = Loc.Current["settings.lostAuto"], IsChecked = s.LostFileAutoUse };
        lostAuto.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { LostFileAutoUse = lostAuto.IsChecked == true }); };
        var lostForget = new CheckBox { Name = "LostFileForgetOld", Tag = Loc.Current["settings.lostForget"], Content = Loc.Current["settings.lostForget"], IsChecked = s.LostFileForgetOld };
        lostForget.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { LostFileForgetOld = lostForget.IsChecked == true }); };
        var location = new TextBox { Name = "Location", Text = _registry.RememberedRoot ?? "", MinWidth = Wide(22.5) };
        location.TextChanged += (_, _) => { if (!_building && !string.IsNullOrWhiteSpace(location.Text)) _registry.RememberRoot(location.Text.Trim()); };
        var browse = new Button { Content = Loc.Current["project.location.browse"] };
        browse.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var folders = await Pick.FoldersAsync(top.StorageProvider, new FolderPickerOpenOptions());
            if (folders is [{ } folder, ..] && Pick.FolderPath(folder) is { } picked) location.Text = picked;
        };

        var replaceSize = Modes("ReplaceSize", Enum.GetValues<ReplaceSizePolicy>(), ["settings.replaceSizeAsk", "settings.replaceSizeStretch", "settings.replaceSizeKeep", "settings.replaceSizeOwn"], s.ReplaceSize, (x, m) => x with { ReplaceSize = m });
        var sizeCollision = Modes("SizeCollision", Enum.GetValues<SizeCollisionPolicy>(), ["settings.replaceSizeAsk", "replaceSize.keepCollision", "replaceSize.fitCollision"], s.SizeCollision, (x, m) => x with { SizeCollision = m });
        ToolTip.SetTip(sizeCollision, Loc.Current["replaceSize.collisionTip"]);
        var sizeAnchor = Modes("SizeAnchor", Enum.GetValues<SizeAnchor>(), ["replaceSize.bottomCenter", "replaceSize.center", "replaceSize.topLeft"], s.SizeAnchor, (x, m) => x with { SizeAnchor = m });
        ToolTip.SetTip(sizeAnchor, Loc.Current["replaceSize.anchorTip"]);
        var backups = Number("Backups", 1, AppSettings.MaxBackups, 1, s.BackupCount, (x, n) => x with { BackupCount = n });
        ToolTip.SetTip(backups, Loc.Current["settings.backupsTip"]);
        var game = DataFile() is { } data && Core.Packages.ApkPackage.FolderOf(data) is { } unpacked ? Core.Packages.ApkPackage.GameId(unpacked) : null;
        var options = s.SigningFor(game);
        void Change(Func<ApkOptions, ApkOptions> edit)
        {
            if (!_building) _store.Update(x => x.WithSigning(game, edit(x.SigningFor(game))));
        }
        var apkKey = new TextBox { Name = "ApkKeyPath", Text = options.Path, MinWidth = Wide(22.5) };
        apkKey.TextChanged += (_, _) => { Change(o => o with { Path = (apkKey.Text ?? "").Trim(), SkipWarning = false }); };
        ToolTip.SetTip(apkKey, Loc.Current["settings.apkKeyTip"]);
        var apkAlias = new TextBox { Name = "ApkKeyAlias", Text = options.Alias, MinWidth = Wide(10) };
        apkAlias.TextChanged += (_, _) => { Change(o => o with { Alias = (apkAlias.Text ?? "").Trim(), SkipWarning = false }); };
        ToolTip.SetTip(apkAlias, Loc.Current["settings.apkAliasTip"]);
        var apkKeyBrowse = new Button { Name = "ApkKeyBrowse", Content = Loc.Current["compat.browse"] };
        apkKeyBrowse.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var picked = await Pick.FilesAsync(storage, new FilePickerOpenOptions { AllowMultiple = false });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) apkKey.Text = path;
        };
        var apkKeyNew = new Button { Name = "ApkKeyNew", Content = Loc.Current["settings.apkKeyNew"] };
        apkKeyNew.Click += async (_, _) =>
        {
            if (this.FindAncestorOfType<Window>(true) is not { } window) return;
            var target = await Pick.SaveAsync(window.StorageProvider, new FilePickerSaveOptions { Title = Loc.Current["settings.apkKeyNew"], SuggestedFileName = "signing", DefaultExtension = "p12", FileTypeChoices = [new FilePickerFileType("PKCS#12") { Patterns = ["*.p12"] }] });
            if (target?.TryGetLocalPath() is not { } path) return;
            var password = await ProjectDialogs.AskTextAsync(window, Loc.Current["apk.passwordTitle"], Loc.Current.Format("apk.newPasswordLabel", ("name", Path.GetFileName(path))), "", false, secret: true);
            if (string.IsNullOrEmpty(password)) return;
            try
            {
                await Task.Run(() => ApkPackage.CreateKey(path, password));
                await Pick.DeliverAsync(path);
                (apkKey.Text, apkAlias.Text) = (path, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ToolTip.SetTip(apkKeyNew, ex.Message);
                ToolTip.SetIsOpen(apkKeyNew, true);
            }
        };
        ToolTip.SetTip(apkKeyNew, Loc.Current["settings.apkKeyNewTip"]);
        var apkSuffix = new TextBox { Name = "ApkPackageSuffix", Text = options.Suffix, MinWidth = Wide(10) };
        apkSuffix.TextChanged += (_, _) => { Change(o => o with { Suffix = (apkSuffix.Text ?? "").Trim() }); };
        ToolTip.SetTip(apkSuffix, Loc.Current["settings.apkSuffixTip"]);
        Control Field(string key, string text, Func<Core.Packages.ApkEdits, string, Core.Packages.ApkEdits> edit)
        {
            var box = new TextBox { Text = text, MinWidth = Wide(10) };
            box.TextChanged += (_, _) => Change(o => o with { Edits = edit(o.Edits, (box.Text ?? "").Trim()) });
            return Row(key, box);
        }
        Control[] details = game is null ? [] :
        [
            Field("settings.apkPackage", options.Edits.Package, (e, v) => e with { Package = v }),
            Field("settings.apkLabel", options.Edits.Label, (e, v) => e with { Label = v }),
            Field("settings.apkVersion", options.Edits.Version, (e, v) => e with { Version = v }),
            Row("settings.apkCode", Number("ApkVersionCode", 0, 2_100_000_000, 1, options.Edits.Code ?? 0,
                (x, n) => { var o = x.SigningFor(game); return x.WithSigning(game, o with { Edits = o.Edits with { Code = n == 0 ? null : n } }); })),
        ];
        var checkBeforeSave = new CheckBox { Name = "CheckBeforeSave", Tag = Loc.Current["settings.checkBeforeSave"], Content = Loc.Current["settings.checkBeforeSave"], IsChecked = s.CheckBeforeSave };
        checkBeforeSave.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { CheckBeforeSave = checkBeforeSave.IsChecked == true }); };

        Control[] access = [];
#if MOBILE
        // Where a user who said "Not now" at start gives the access later.
        if (!Mobile.Device.HasFileAccess())
        {
            var allow = new Button { Name = "AllowFileAccess", Tag = Loc.Current["mobile.storageTitle"], Content = Loc.Current["mobile.storageTitle"] };
            allow.Click += (_, _) => Mobile.Device.RequestFileAccess();
            access = [allow];
        }
#endif

        return
        [
            Heading("settings.files"),
            .. access,
            Row("settings.backups", backups),
            checkBeforeSave,
            Row("settings.replaceSize", replaceSize),
            Row("settings.sizeCollision", sizeCollision),
            Row("settings.sizeAnchor", sizeAnchor),
            ask,
            .. Core.Commands.AppCommands.Mobile ? [] : new Control[] { rememberWindow }, // a phone app has no window to place
            prereleases,
            Row("settings.startupMode", startup),
            lostSearch,
            lostAuto,
            Row("settings.mismatchPolicy", mismatch),
            lostForget,
            new StackPanel { Spacing = 4, Tag = Loc.Current["settings.assocUse"], Children = { new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { useStudio, dropStudio } }, assocState } },
            Row("settings.location", location, browse),
            Row("settings.apkKey", apkKey, apkKeyBrowse, apkKeyNew),
            Row("settings.apkAlias", apkAlias),
            Row("settings.apkSuffix", apkSuffix),
            .. details,
        ];
    }

    // One combo box over the values of an enum, each with the language key of its label.
    internal static Control SettingsFileAction(bool mobile, string path)
    {
        if (mobile) return new TextBlock { Text = Loc.Current["settings.privateFile"], TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        var openFile = new Button { Name = "OpenSettingsFile", Content = Loc.Current["settings.openFile"] };
        openFile.Click += async (_, _) =>
        {
            if (openFile.FindAncestorOfType<MainWindow>() is not { } window || TopLevel.GetTopLevel(openFile) is not { } top) return;
            try
            {
                using var file = await top.StorageProvider.TryGetFileFromPathAsync(path);
                if (file is not null && await top.Launcher.LaunchFileAsync(file)) return;
                window.Notify(Core.Notifications.NotificationLevel.Warning, Loc.Current.Format("settings.fileUnavailable", ("path", path)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                window.Notify(Core.Notifications.NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", path), ("reason", e.Message)));
            }
        };
        return openFile;
    }

    private Control[] AdvancedSection()
    {
        var s = _store.Current;
        var askRisky = new CheckBox { Name = "AskRiskyActions", Tag = Loc.Current["settings.askRisky"], Content = Loc.Current["settings.askRisky"], IsChecked = s.AskRiskyActions };
        askRisky.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { AskRiskyActions = askRisky.IsChecked == true }); };
        var unsafeSilently = new CheckBox { Name = "AllowUnsafeSilently", Tag = Loc.Current["settings.unsafeSilently"], Content = Loc.Current["settings.unsafeSilently"], IsChecked = s.AllowUnsafeSilently };
        unsafeSilently.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { AllowUnsafeSilently = unsafeSilently.IsChecked == true }); };

        var pluginsOn = new CheckBox { Name = "PluginsEnabled", Tag = Loc.Current["settings.pluginsEnabled"], Content = Loc.Current["settings.pluginsEnabled"], IsChecked = s.PluginsEnabled };
        pluginsOn.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { PluginsEnabled = pluginsOn.IsChecked == true }); };
        var pluginsReload = new CheckBox { Name = "PluginsHotReload", Tag = Loc.Current["settings.pluginsHotReload"], Content = Loc.Current["settings.pluginsHotReload"], IsChecked = s.PluginsHotReload };
        pluginsReload.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { PluginsHotReload = pluginsReload.IsChecked == true }); };

        return
        [
            Heading("settings.advanced"),
            new TextBlock { Text = Loc.Current["settings.advancedNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            askRisky,
            unsafeSilently,
            new TextBlock { Text = Loc.Current["settings.riskyNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            pluginsOn,
            pluginsReload,
            .. MemoryControls(_store.Current),
            Row("settings.undoLimit", Number("UndoLimitMb", 16, 1_048_576, 64, s.UndoLimitMb, (x, n) => x with { UndoLimitMb = n }), new TextBlock { Text = Loc.Current["settings.mbUnit"], VerticalAlignment = VerticalAlignment.Center }),
            new TextBlock { Text = Loc.Current["settings.undoNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            Row("settings.cacheLimit", Number("CacheLimitMb", 16, 65_536, 64, s.CacheLimitMb, (x, n) => x with { CacheLimitMb = n }), new TextBlock { Text = Loc.Current["settings.mbUnit"], VerticalAlignment = VerticalAlignment.Center }),
            new TextBlock { Text = Loc.Current["settings.cacheNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            SettingsFileAction(Core.Commands.AppCommands.Mobile, _store.FilePath),
        ];
    }

    private Control[] PrivacySection(AppSettings s)
    {
        var crash = new CheckBox { Name = "CrashReports", Tag = Loc.Current["settings.crashReports"], Content = Loc.Current["settings.crashReports"], IsChecked = s.CrashReports };
        var usage = new CheckBox { Name = "UsageStats", Tag = Loc.Current["settings.usageStats"], Content = Loc.Current["settings.usageStats"], IsChecked = s.UsageStats, IsEnabled = s.CrashReports };
        crash.IsCheckedChanged += (_, _) =>
        {
            usage.IsEnabled = crash.IsChecked == true;
            if (!_building) _store.Update(x => x with { CrashReports = crash.IsChecked == true });
        };
        usage.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { UsageStats = usage.IsChecked == true }); };
        var sent = new Button { Name = "WhatIsSent", Content = Loc.Current["privacy.button"], HorizontalAlignment = HorizontalAlignment.Left };
        sent.Click += (_, _) => { if (this.FindAncestorOfType<Window>(true) is { } owner) PrivacyInfoWindow.Open(owner); };
        var id = new SelectableTextBlock { Name = "InstallId", Text = Loc.Current["settings.installId"] + ": " + s.InstallId, TextWrapping = TextWrapping.Wrap };
        var reset = new Button { Name = "ResetInstallId", Content = Loc.Current["settings.resetInstallId"], HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) =>
        {
            var next = G3MStudio.Core.Settings.FailureReport.NewInstallId();
            _store.Update(x => x with { InstallId = next });
            id.Text = Loc.Current["settings.installId"] + ": " + next;
        };

        return
        [
            Heading("settings.privacy"),
            crash,
            usage,
            new TextBlock { Text = Loc.Current["settings.crashNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            sent,
            id,
            reset,
            new TextBlock { Text = Loc.Current["settings.installIdNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
        ];
    }

    private Control[] ShortcutsSection()
    {
        return
        [
            Heading("settings.shortcuts"),
            new ShortcutsEditor(_commands, _store),
        ];
    }
}
