using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

public sealed partial class LocalizationTests
{
    private static readonly string[] SourceFolders = ["G3MStudio", "G3MStudio.Core", "G3MStudio.Android"];

    [Fact]
    public void SettingTheLanguageInUseWakesNoBinding()
    {
        var loc = Localizer.LoadEmbedded();
        var raised = 0;
        loc.PropertyChanged += (_, _) => raised++;
        loc.SetLanguage(loc.Language);
        Assert.Equal(0, raised);
        loc.SetLanguage("ru");
        Assert.NotEqual(0, raised);
    }

    private static readonly string LanguagesDir = Path.Combine(RepoRoot(), "G3MStudio.Core", "Languages");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "G3MStudio.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("G3MStudio.slnx not found above the test output folder.");
    }

    private static Dictionary<string, Dictionary<string, string>> LoadAll() =>
        Directory.GetFiles(LanguagesDir, "lang_*.json").ToDictionary(
            f => Path.GetFileNameWithoutExtension(f)["lang_".Length..],
            f => { using var s = File.OpenRead(f); return Localizer.Flatten(s); });

    private static bool IsString(string key) => !key.StartsWith("metadata.", StringComparison.Ordinal);

    private static readonly string[] LayerKeyParts = [.. new[] { "depth", "xoffset", "yoffset", "hspeed", "vspeed" }.Select(k => "layerProp." + k), .. new[] { "addInstances", "addAssets", "addBackground", "addTiles", "addPath", "addEffect", "addUi" }.Select(k => "layerKind." + k)];

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    [Fact]
    [Trait("Category", "Startup")]
    public void EveryLanguageHasExactlyTheEnglishKeys()
    {
        var all = LoadAll();
        var english = all["en"].Keys.Where(IsString).ToHashSet();
        foreach (var (code, strings) in all)
        {
            var keys = strings.Keys.Where(IsString).ToHashSet();
            Assert.True(english.SetEquals(keys),
                $"{code}: missing [{string.Join(", ", english.Except(keys))}] extra [{string.Join(", ", keys.Except(english))}]");
            Assert.True(strings.ContainsKey("metadata.language_name"), $"{code}: metadata.language_name");
        }
    }

    [Fact]
    public void EveryResourceTypeHasASingularNameInEveryLanguage()
    {
        foreach (var (code, strings) in LoadAll())
            Assert.All(ResourceTypes.All, t => Assert.True(strings.TryGetValue("explorer.typeOne." + t.Key, out var one) && one.Length > 0, $"{code}: explorer.typeOne.{t.Key}")); // else a hover card shows the plural, "Tile Sets, ID 0"
    }

    [Fact]
    public void PlaceholdersMatchEnglish()
    {
        var all = LoadAll();
        foreach (var (code, strings) in all)
        {
            foreach (var (key, text) in strings.Where(p => IsString(p.Key)))
            {
                var expected = Placeholder().Matches(all["en"][key]).Select(m => m.Value).Order();
                var actual = Placeholder().Matches(text).Select(m => m.Value).Order();
                Assert.True(expected.SequenceEqual(actual), $"{code}:{key} placeholders differ from English");
            }
        }
    }

    // A key counts as used when its text appears as a literal in a source file or XAML, or is derived from a command id.
    [Fact]
    public void EveryKeyIsUsedAndEveryUsedKeyExists()
    {
        var english = LoadAll()["en"].Keys.Where(IsString).ToHashSet();
        var sources = SourceFolders
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(RepoRoot(), d), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText).ToList();
        var text = string.Join("\n", sources);

        var xamlKeys = TrUse().Matches(text).Select(m => m.Groups[1].Value).ToHashSet();
        var commandIds = AppCommands.Create(new FakeShell()).All.Select(c => c.Id).ToHashSet();
        // A literal that is a command id (Registry.Execute("project.sync")) is not a text key.
        var literals = KeyLiteral().Matches(text).Select(m => m.Groups[1].Value).Where(k => !k.EndsWith('.') && !k.EndsWith(".json", StringComparison.Ordinal) && !k.EndsWith(".exe", StringComparison.Ordinal) && !commandIds.Contains(k)).Concat(xamlKeys).ToHashSet();
        var derived = AppCommands.Create(new FakeShell()).All.Select(c => AppCommands.TitleKey(c.Id)).ToHashSet();
        var triggers = Enum.GetNames<Core.Projects.Trigger>().Select(n => "project.trigger." + n);
        var (modelFields, modelChoices, modelFlags) = ModelKeys.Model();
        var labels = modelFields.Select(f => "properties.label." + f).Concat(modelChoices.Concat(modelFlags).Select(f => "properties.choice." + f)).Concat(["properties.special"]).Concat(Enum.GetNames<G3MLib.DataFile.Models.EventType>().Select(n => "events.type." + n)).Concat(["events.alarm"]).Concat(ModelKeys.Subtypes().Select(n => "events.sub." + n));
        var kinds = EditCommand.Kinds.Select(k => "history.kind." + k);
        var types = ResourceTypes.All.Select(t => "explorer.type." + t.Key).Append("explorer.type." + ExplorerModel.DataGroup).Append("explorer.type.backgrounds").Concat(ResourceTypes.All.Select(t => "explorer.typeOne." + t.Key));
        var tools = Enum.GetNames<Rooms.RoomTool>().Select(n => "rooms.tool." + n).Concat(TourWindow.Steps.SelectMany(s => new[] { "tour." + s.Key + ".title", "tour." + s.Key + ".text" }));
        var painterKeys = Enum.GetNames<Editor.ImageTool>().SelectMany(n => new[] { "image.tool." + n, "image.hint." + n }).Concat(Enum.GetNames<Editor.ShapeStyle>().Select(n => "image.style." + n)).Concat(Enum.GetNames<Core.Workspace.BrushShape>().Select(n => "image.shape." + n)).Concat(Enum.GetNames<Core.Workspace.LayerBlend>().Select(n => "image.blend." + n));
        var searchKeys = G3MStudio.Editor.SearchPanelTexts.Keys;
        var dockKeys = G3MStudio.Docking.DockTexts.Keys.Select(k => "dock." + k);
        var layerKeys = LayerKeyParts.Select(k => "rooms." + k).Concat(Enum.GetNames<Core.Plugins.PluginState>().Select(n => "plugins.state." + n)).Concat(OutlineKinds.Select(k => "code.outlineKind." + k)).Concat(Core.Settings.Prompts.All.Select(p => Core.Settings.Prompts.TitleKey(p.Id))).Concat(Enum.GetNames<Core.Settings.PromptChoice>().Select(n => "prompts.choice." + n)).Concat(Enum.GetNames<Core.Settings.RunOptionsLocation>().Select(n => "live.location." + n)).Concat(Enum.GetNames<Core.Settings.CompatMode>().Select(n => "compat.mode." + n)).Concat(Enum.GetNames<Core.Settings.TabButtonsPlace>().Select(n => "settings.tabButtonsName." + n).Concat(Enum.GetNames<Core.Settings.EditorTabsPlace>().Select(n => "settings.editorTabsName." + n))).Concat(Enum.GetNames<Core.Settings.HelpLevel>().Select(n => "settings.helpTextName." + n)).Concat(Enum.GetNames<Core.Settings.OrientationPolicy>().Select(n => "settings.orientationName." + n)).Concat(AppCommands.TransferModes.Select(id => "transfer.about." + id[(id.IndexOf('.', StringComparison.Ordinal) + 1)..]));
        var submenus = AppCommands.Menus.SelectMany(m => m.Ids.Select(id => AppCommands.Submenu(m.TitleKey, id)).OfType<string>()).Distinct().Select(group => "menu.sub." + group).Concat(ThemeColors.Editable.Select(k => "colors." + k)).Concat(ThemeColors.Editable.Select(k => "colors.tip." + k)).Concat(ThemeColors.Groups.Select(g => g.Group)).Concat(ThemeSizes.All.Select(a => "settings.size." + a.Key)).Concat(["settings.size.CodeFont"]).Concat(UiSizing.Densities.Select(d => "settings.densityName." + d)).Concat(G3MStudio.Settings.SettingsPage.Weights.Where(w => w.Length > 0).Select(w => "settings.fontWeightName." + w)).Concat(Core.Settings.MotionPolicy.Levels.Append("System").Select(l => "settings.animationsName." + l)).Concat(Core.Workspace.DecompilerOptions.Fields.SelectMany(f => new[] { "settings.decompilerOptions." + f.Name, "settings.decompilerOptions." + f.Name + "Tip" }));
        var organizeKeys = OrganizeSuffixes.Select(k => "organize." + k).Concat(Enum.GetNames<Core.Workspace.RenameMode>().Select(n => "organize.mode." + n.ToLowerInvariant()));
        var uiKeys = new G3MLib.DataFile.Models.IGameMakerUINodeData[] { new G3MLib.DataFile.Models.GameMakerUILayer(), new G3MLib.DataFile.Models.GameMakerUIFlexPanel(), new G3MLib.DataFile.Models.GameMakerUITextItemInstance() }.SelectMany(Core.Workspace.UiLayerProps.For).SelectMany(p => new[] { "uiLayer.prop." + p.Name, "uiLayer.group." + p.Group });
        var lintRules = G3MStudio.Editor.GmlLint.Rules.Select(r => "settings.lintRule." + r);
        var definitions = english.Where(k => k.StartsWith("settings.define.", StringComparison.Ordinal)); // read as a group by the settings page
        var used = literals.Concat(definitions).Concat(lintRules).Concat(organizeKeys).Concat(uiKeys).Concat(derived).Concat(submenus).Concat(triggers).Concat(types).Concat(kinds).Concat(labels).Concat(tools).Concat(painterKeys).Concat(searchKeys).Concat(dockKeys).Concat(layerKeys).ToHashSet();
        used.UnionWith(english.Where(k => k.EndsWith("Touch", StringComparison.Ordinal) && used.Contains(k[..^5]))); // read in place of their base key on a touch screen

        Assert.True(english.IsSubsetOf(used), $"unused keys: {string.Join(", ", english.Except(used))}");
        Assert.True(used.All(english.Contains), $"unknown keys: {string.Join(", ", used.Except(english))}");
    }

    [Fact]
    public void ATouchScreenReadsTheTouchTwinOfAKeyWhenThereIsOne()
    {
        static Localizer Load(bool touch) => new([("en", new MemoryStream("{\"a\":{\"hint\":\"Click\",\"hintTouch\":\"Tap\",\"plain\":\"Same\"}}"u8.ToArray()))]) { Touch = touch };
        Assert.Equal(("Tap", "Same"), (Load(true)["a.hint"], Load(true)["a.plain"]));
        Assert.Equal("Click", Load(false)["a.hint"]);
    }

    private static readonly string[] OutlineKinds = ["function", "enum", "macro", "region"];

    // Keys the organize code builds from a name, so no literal shows them.
    private static readonly string[] OrganizeSuffixes = ["name.empty", "name.taken", "colour.none", "colour.red", "colour.orange", "colour.yellow", "colour.green", "colour.teal", "colour.blue", "colour.purple", "colour.pink", "problem.pattern", "problem.empty", "problem.invalid", "problem.duplicate", "problem.taken"];

    [GeneratedRegex("\"((?:chunks|app|common|debug|object|painter|image|pages|memory|roomOrder|audio|synth|record|dock|hex|disassembly|tilesets|entryScripts|textureItem|tileSet|autoTile|uiLayer|warnings|status|menu|cmd|palette|openEditors|start|explorer|editor|editors|save|saveText|notify|prompt|prompts|modBase|history|rename|code|codeText|project|quick|settings|layouts|onboarding|startup|lostFile|link|links|tour|git|properties|about|search|usages|help|transfer|mods|sprites|run|update|sounds|rooms|textures|integrity|plugins|pluginsText|strings|fonts|paths|timelines|particles|scripts|sequences|inspector|panel|empty|copyTo|importFrom|risky|roomEditor|output|live|compat|organize|reference|view|included|why|hoverCard|dead|privacy|feedback|diagnostics|importText|utmtText|replaceSize|mobile|apk|apkText)\\.[A-Za-z.]+)\"")]
    private static partial Regex KeyLiteral();

    [GeneratedRegex(@"\{loc:Tr ([A-Za-z.]+)\}")]
    private static partial Regex TrUse();

    [Fact]
    public async Task SwitchingLanguageRelabelsTheWindow()
    {
        await HeadlessApp.Run(() =>
        {
            var loc = Loc.Current;
            loc.SetLanguage("en");
            var window = new MainWindow();
            window.Show();
            try
            {
                List<string> texts() => [.. window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];
                Assert.Contains("Open a game data file to start.", texts());

                loc.SetLanguage("ru");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("Откройте файл данных игры, чтобы начать.", texts());
                Assert.DoesNotContain("Open a game data file to start.", texts());
            }
            finally
            {
                loc.SetLanguage("en");
                window.Close();
            }
        });
    }

    [Fact]
    public void MissingKeyFallsBackToEnglishThenToTheKey()
    {
        var loc = Localizer.LoadEmbedded();
        loc.SetLanguage("ru");
        Assert.Equal("no.such.key", loc["no.such.key"]);
    }

    [Fact]
    public void NoValueIsEmpty()
    {
        foreach (var (code, strings) in LoadAll())
            foreach (var (key, text) in strings.Where(p => IsString(p.Key)))
                Assert.False(string.IsNullOrWhiteSpace(text), $"{code}:{key} is empty");
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<!Visual )(?<!GameMaker )(?<!GameMaker 2 )Studio(?![A-Za-z0-9])|Студи[яиюей]|Estudio|スタジオ|스튜디오|工作室")]
    private static partial Regex BareAppName();

    // The app is always called G3MStudio, never "Studio" alone and never a translated name.
    [Fact]
    public void TheAppNameIsNeverBareOrTranslated()
    {
        foreach (var (code, strings) in LoadAll())
            foreach (var (key, text) in strings.Where(p => IsString(p.Key)))
                Assert.False(BareAppName().IsMatch(text), $"{code}:{key} names the app without G3MStudio: {text}");
    }
}
