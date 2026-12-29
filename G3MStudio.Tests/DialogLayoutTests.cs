using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>
/// Every dialog at 100% interface scale in all seven languages and at 200% in English, Russian and Japanese, at its own size and squeezed to its minimum size: the primary button stays
/// in view outside any scrolling area, every control is inside the window or reachable by scrolling, and no label is cut, no caption of a button included. Pictures go to G3MSTUDIO_SHOTS.
/// </summary>
public sealed class DialogLayoutTests
{
    [Theory]
    [InlineData(100, "en")]
    [InlineData(100, "ru")]
    [InlineData(200, "en")]
    [InlineData(200, "ru")]
    [InlineData(200, "ja")]
    [InlineData(100, "es")]
    [InlineData(100, "ja")]
    [InlineData(100, "ko")]
    [InlineData(100, "zh_cn")]
    [InlineData(100, "zh_tw")]
    public Task EveryDialogKeepsItsButtonsInViewAndItsContentReachable(int scale, string language) => Check(scale, language, 0, 0);

    /// <summary>What the safe area of a phone leaves a page, held upright and on its side.</summary>
    [Theory]
    [InlineData("en", 360, 700)]
    [InlineData("en", 740, 300)]
    [InlineData("ru", 360, 700)]
    [InlineData("ru", 740, 300)]
    [InlineData("ja", 360, 700)]
    public Task EveryDialogFitsAPhone(string language, int width, int height) => Check(100, language, width, height);

    private static async Task Check(int scale, string language, int phoneWidth, int phoneHeight)
    {
        using var dir = new TempDir();
        var shots = Path.Combine(Corpus.Shots, "dialogs");
        Directory.CreateDirectory(shots);
        var problems = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            var phone = phoneWidth > 0;
            Core.Commands.AppCommands.PretendMobile = phone;
            if (phone) Core.Settings.UiSizing.FitScreen(phoneWidth, phoneHeight);
            var owner = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var file = Corpus.Files(Corpus.Fixtures).First();
                var utmt = dir.File("utmt.win");
                await owner.Workspaces.Projects.CreateUtmtAsync(dir.File("utmt"), "mod", file, utmt);
                await owner.OpenAsync(utmt);
                var workspace = owner.Workspaces.Current!;
                owner.Workspaces.Settings.Update(x => x with { UiScale = scale, Density = phone ? Core.Settings.UiSizing.Touch : x.Density });
                Loc.Current.SetLanguage(language);
                var room = workspace.Data.Rooms.OrderByDescending(r => r.GameObjects.Count).First();
                var entry = workspace.Data.Code[0].Name.Content!;
                var wide = string.Join(' ', Enumerable.Repeat("a_very_long_resource_name", 6));
                // the Advanced part of a dialog opened, so its fields are measured too
                static Window Expanded(Window window)
                {
                    foreach (var expander in window.GetLogicalDescendants().OfType<Expander>()) expander.IsExpanded = true;
                    return window;
                }

                Window Ask(Func<Task> ask)
                {
                    var before = owner.OwnedWindows.Count;
                    _ = ask();
                    return owner.OwnedWindows[before];
                }

                var cases = new (string Name, Func<Window> Make)[]
                {
                    ("ClosePrompt", () => new ClosePromptWindow(new ClosePrompt("data.win", 3, false))),
                    ("About", () => new AboutWindow()),
                    ("Layouts", () => new LayoutsWindow(() => ["Wide editor", "Debug"], _ => null, _ => { }, _ => { }, (_, _) => null)),
                    ("Onboarding", () => new OnboardingWindow([.. Loc.Current.Languages], "en", "ru", true, true, new OnboardingActions(_ => { }, _ => { }, _ => { }, _ => { }, () => { }))),
                    ("LostFile", () => new LostFileWindow(new LostRequest("C:/games/data.win", G3MStudio.Core.Workspace.LostReason.Missing, "", [new G3MStudio.Core.Workspace.Candidate("C:/games/moved/data.win", true), new G3MStudio.Core.Workspace.Candidate("C:/games/other/data.win", false)], true, true, true))),
                    ("Tour", () => new TourWindow(_ => { })),
                    ("Groups", () => new GroupsWindow(workspace, false)),
                    ("Strings", () => new StringsWindow(workspace)),
                    ("RoomOrder", () => new RoomOrderWindow(workspace)),
                    ("CreationOrder", () => new CreationOrderWindow(room, workspace)),
                    ("Hex", () => new HexViewWindow(file)),
                    ("Audio", () => new AudioEditorWindow("Edit audio", ScreenshotTests.ToneWav(), _ => { }, null, null, _ => { })),
                    ("Synth", () => new SynthWindow((_, _) => null, _ => Task.FromResult(true), "snd_player_jump", () => new G3MStudio.Core.Settings.AudioOptions(), () => "snd_generated")),
                    ("Recorder", () => new RecorderWindow((_, _) => null, _ => Task.FromResult(true), "snd_player_jump", () => new G3MStudio.Core.Settings.AudioOptions(), _ => { }, () => "snd_recorded")),
                    ("Sheet", () => new SheetImportWindow([new PixelBuffer(64, 16)], 4, (16, 16))),
                    ("Resize", () => new Editor.ResizeImageWindow((32, 32), 3, ["Default", "Other"], "Default", false)),
                    ("ResizeAdvanced", () => Expanded(new Editor.ResizeImageWindow((32, 32), 3, ["Default", "Other"], "Default", false, _ => wide, ["Texture 0", wide], 4096))),
                    ("ResizePage", () => Expanded(new Editor.ResizePageWindow("Texture 0", (64, 64), (_, _) => wide, ["Texture 0", wide], 4096))),
                    ("PackInfo", () => new Mods.PackInfoWindow(3, "Pack")),
                    ("BulkRename", () => new BulkRenameWindow([("sprites", "spr_a"), ("sprites", "spr_b")], (_, _) => false, _ => null)),
                    ("GoTo", () => new GoToWindow(_ => [], _ => Task.FromResult(""))),
                    ("Parameter", () => Ask(() => Editor.ParameterWindow.AskAsync(owner, "Rotate", [("Angle of the rotation", 90, 0, 360), ("Another long parameter name", 1, 0, 10)]))),
                    ("ProjectLocation", () => Ask(() => ProjectDialogs.AskNewProjectAsync(owner, @"C:\Users\someone\Documents\G3MStudio projects", true, false, ProjectKind.Ask))),
                    ("ProjectKind", () => Ask(() => ProjectDialogs.AskNewProjectAsync(owner, @"C:\Users\someone\Documents\G3MStudio projects", true, true, ProjectKind.Ask))),
                    ("ProjectSettings", () => Ask(() => ProjectDialogs.AskSettingsAsync(owner, new ProjectSettings()))),
                    ("ProjectMove", () => Ask(() => ProjectDialogs.AskMoveAsync(owner, @"C:\projects\one", (_, _) => Task.FromResult<string?>(null)))),
                    ("ProjectDisable", () => Ask(() => ProjectDialogs.AskDisableAsync(owner))),
                    ("ProjectSettingsUtmt", () => Ask(() => ProjectDialogs.AskSettingsAsync(owner, new ProjectSettings(), true))),
                    ("ProjectDisableUtmt", () => Ask(() => ProjectDialogs.AskDisableAsync(owner, true))),
                    ("UtmtConflict", () => Ask(() => ProjectDialogs.AskUtmtConflictAsync(owner, [.. Enumerable.Range(0, 20).Select(i => $"code/{wide}_{i}.gml")]))),
                    ("UtmtAssets", () => new UtmtAssetsWindow(workspace.Project!)),
                    ("ProjectExternal", () => Ask(() => ProjectDialogs.AskExternalChangeAsync(owner, "data.win"))),
                    ("ProjectConflicts", () => Ask(() => ProjectDialogs.AskConflictsAsync(owner, [new MergeConflict(wide, "sprites", "a"), new MergeConflict("objects/obj_b.json", "objects", "b")]))),
                    ("ProjectConfirm", () => Ask(() => ProjectDialogs.AskConfirmAsync(owner, "Confirm", wide + " " + wide))),
                    ("ProjectRemember", () => Ask(() => ProjectDialogs.AskConfirmRememberAsync(owner, "Confirm", "Do the thing?"))),
                    ("SaveData", () => Ask(() => ProjectDialogs.AskSaveAsync(owner, false))),
                    ("SaveProject", () => Ask(() => ProjectDialogs.AskSaveAsync(owner, true))),
                    ("ProjectMoment", () => Ask(() => ProjectDialogs.AskMomentCopyAsync(owner))),
                    ("ProjectText", () => Ask(() => ProjectDialogs.AskTextAsync(owner, "Text", "Enter text", "", true))),
                    ("ProjectChoice", () => Ask(() => ProjectDialogs.AskChoiceAsync(owner, "Choose", "Pick one", ["2024.1\tC:\\runtimes\\a", "2023.8\tC:\\runtimes\\b"], ["Version", "Path"], 0))),
                    ("ProjectRebuild", () => Ask(() => ProjectDialogs.AskRebuildAsync(owner, "data.win"))),
                    ("UtmtAsk", () => Ask(() => ProjectDialogs.AskUtmtAsync(owner, UtmtImportUiTests.SampleInfo(wide), @"C:\Users\someone\Documents\Mods\my mod-g3m", true))),
                    ("UtmtReport", () => Ask(() => ProjectDialogs.ShowUtmtReportAsync(owner, UtmtImportUiTests.SampleReport(wide)))),
                };
                if (phone)
                {
                    var host = new Core.Plugins.PluginHost(new UserData(dir.File("plugin-user")), new Core.Commands.CommandRegistry(), () => null, (_, _) => { });
                    var sprite = workspace.Data.Sprites[0].Name.Content!;
                    cases =
                    [
                        .. cases,
                        ("AudioGroups", () => new GroupsWindow(workspace, true)),
                        ("Plugins", () => new PluginsWindow(host, (_, _) => Task.FromResult(true))),
                        ("Repack", () => new RepackWindow([], new Core.Settings.RepackChoices(), (_, _, _, _) => new TaskCompletionSource<G3MLib.DataFile.Util.RepackPlan>().Task)),
                        ("Feedback", () => new FeedbackWindow(true, (_, _, _) => true)),
                        ("CopyTo", () => new CopyToWindow(workspace, workspace, [("sprites", sprite)])),
                        ("DeadResources", () => new DeadResourcesWindow(new Nicknames(), () => Task.FromResult<IReadOnlyList<DeadResource>>([]), _ => Task.FromResult<string?>(null))),
                        ("ImageToTiles", () => new ImageToTilesWindow(room, [], () => Task.FromResult<string?>(null))),
                        ("ImportFrom", () => new ImportFromWindow(workspace)),
                        ("DiskChanged", () => new DiskChangedWindow("data.win")),
                        ("ReplaceSize", () => new ReplaceSizeWindow(64, 48, 32, 32, true, (32, 32))),
                        ("Transfer", () => new TransferWindow()),
                        ("Privacy", () => new PrivacyInfoWindow()),
                        ("Rename", () => new RenameWindow("spr_old", _ => null)),
                        ("ImageChanges", () => new ImageChangesWindow("spr_old")),
                        ("Diff", () => new Mods.DiffWindow(owner, workspace, workspace, new Core.ModPack.DiffResult([new Core.ModPack.DiffItem("sprites", sprite, Core.ModPack.ChangeKind.Changed, "a", "b")]), new Core.Settings.DiffOptions())),
                    ];
                }

                foreach (var (name, make) in cases)
                {
                    var tag = $"{name} {scale}% {language}";
                    var dialog = make();
                    if (!dialog.IsVisible) dialog.Show(owner);
                    if (phone)
                    {
                        // As the shell shows it: a page fills the screen; one that sizes to its content is a card as wide as the screen less its margins, scrolled when it is taller.
                        var card = dialog.SizeToContent != SizeToContent.Manual;
                        (dialog.MinWidth, dialog.MinHeight, dialog.MaxWidth) = (0, 0, double.PositiveInfinity);
                        if (card) (dialog.SizeToContent, dialog.Width) = (SizeToContent.Height, phoneWidth - 42);
                        else (dialog.Width, dialog.Height) = (phoneWidth, phoneHeight);
                    }

                    await Settle();
                    problems.AddRange(Audit(dialog).Concat(LayoutAudit.CutText(dialog)).Concat(LayoutAudit.ClippedText(dialog)).Concat(LookSweepTests.FindOverlapsAndScrollbarCollisions(dialog, "")).Select(p => $"{tag}: {p}"));
                    Shoot(dialog, Path.Combine(shots, $"{name}-{scale}-{language}{(phone ? "-" + phoneWidth : "")}.png"));
                    if (phone)
                    {
                        dialog.Close();
                        await Settle();
                        continue;
                    }

                    // The smallest the dialog can be made: a window that sizes itself is limited in height, any other is set to its minimum.
                    if (dialog.SizeToContent != SizeToContent.Manual) dialog.MaxHeight = Math.Max(dialog.MinHeight, 220 * scale / 100.0);
                    else if (dialog.CanResize && dialog.MinWidth > 0 && dialog.MinHeight > 0) (dialog.Width, dialog.Height) = (dialog.MinWidth, dialog.MinHeight);
                    await Settle();
                    problems.AddRange(Audit(dialog).Concat(LayoutAudit.CutText(dialog)).Concat(LayoutAudit.ClippedText(dialog)).Concat(LookSweepTests.FindOverlapsAndScrollbarCollisions(dialog, "")).Select(p => $"{tag} (smallest): {p}"));
                    Shoot(dialog, Path.Combine(shots, $"{name}-{scale}-{language}-small.png"));
                    dialog.Close();
                    await Settle();
                }
            }
            finally
            {
                Loc.Current.SetLanguage("en");
                owner.Close();
                Core.Commands.AppCommands.PretendMobile = false;
                Core.Settings.UiSizing.ScreenFit = double.PositiveInfinity;
            }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    [Fact]
    public async Task ADeleteQuestionNamesTheVerbAndDefaultsToCancel()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var owner = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var before = owner.OwnedWindows.Count;
                var answer = ProjectDialogs.AskConfirmRememberAsync(owner, "Delete a", "Delete a?", "common.delete");
                var dialog = owner.OwnedWindows[before];
                await Settle();
                var ok = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Ok");
                var cancel = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Cancel");
                Assert.Equal(Loc.Current["common.delete"], ok.Content);
                Assert.True(ok.Classes.Contains("danger") && !ok.IsDefault);
                Assert.True(cancel.IsDefault && cancel.IsFocused);
                dialog.Close();
                Assert.False((await answer).Answer);
            }
            finally { owner.Close(); }
        });
    }

    [Fact]
    public async Task EscapeAsksBeforeItDropsWhatWasTyped()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var owner = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var rename = new RenameWindow("spr_old", _ => null);
                rename.Show(owner);
                await Settle();
                rename.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null); // nothing typed: closes at once
                await Settle();
                Assert.False(rename.IsVisible);

                var typed = new RenameWindow("spr_old", _ => null);
                typed.Show(owner);
                await Settle();
                typed.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NewName").Text = "spr_new";
                typed.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
                await Settle();
                Assert.True(typed.IsVisible); // kept open, with the question on top
                var question = typed.OwnedWindows.Single();
                Assert.Equal(Loc.Current["common.discardTitle"], question.Title);
                question.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "KeepEditing").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle();
                Assert.True(typed.IsVisible);
                typed.Close();
            }
            finally { owner.Close(); }
        });
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Shoot(Window window, string path)
    {
        if (window.Bounds.Width < 1 || window.Bounds.Height < 1) return;
        using var target = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
        target.Render(window);
        target.Save(path, new PngBitmapEncoderOptions());
    }

    private static readonly Type[] Targets = [typeof(Button), typeof(TextBox), typeof(ComboBox), typeof(NumericUpDown), typeof(CheckBox), typeof(RadioButton), typeof(ToggleButton), typeof(Slider), typeof(ListBox), typeof(TabControl)];

    private static Rect Where(Control control, Visual window) => control.TransformToVisual(window) is { } matrix ? new Rect(default, control.Bounds.Size).TransformToAABB(matrix) : default;

    /// <summary>What is wrong with a window as it stands: a primary button that is not fully in view or sits in a scrolling area, a control that is outside the window or its scroll area with nothing to scroll, text cut without an ellipsis.</summary>
    internal static IEnumerable<string> Audit(Window window)
    {
        var client = new Rect(default, window.Bounds.Size).Inflate(1);
        foreach (var visual in window.GetVisualDescendants().OfType<Control>())
        {
            if (!visual.IsEffectivelyVisible || visual.Bounds.Width < 1 || visual.Bounds.Height < 1) continue;
            var label = $"{visual.GetType().Name} '{visual.Name}'";
            var rect = Where(visual, window);
            if (visual is Button { IsDefault: true } || visual is Button button && button.Classes.Contains("primary") || visual is WrapPanel { Name: "DialogActions" })
            {
                if (!client.Contains(rect)) yield return $"{label} is not fully in the window ({rect} in {window.Bounds.Size})";
                if (visual.GetVisualAncestors().OfType<ScrollViewer>().Any()) yield return $"{label} sits inside a scrolling area";
            }

            if (Targets.Any(t => t.IsInstanceOfType(visual)))
            {
                var inside = client;
                var scrollers = visual.GetVisualAncestors().OfType<ScrollViewer>().ToList();
                foreach (var scroller in scrollers) inside = inside.Intersect(Where(scroller, window).Inflate(1));
                if (!inside.Contains(rect) && !scrollers.Any(s => CanScroll(s, rect, Where(s, window))))
                    yield return $"{label} is outside the window or its scroll area at {rect} and nothing scrolls to it";
            }

            if (visual is TextBlock { TextTrimming: var trimming, TextWrapping: Avalonia.Media.TextWrapping.NoWrap, Text: { Length: > 0 } text } block && trimming == Avalonia.Media.TextTrimming.None && !visual.GetVisualAncestors().OfType<ScrollViewer>().Any(s => s.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled))
            {
                var probe = new TextBlock { Text = text, FontSize = block.FontSize, FontFamily = block.FontFamily, FontWeight = block.FontWeight, FontStyle = block.FontStyle };
                probe.Measure(Size.Infinity);
                if (block.Bounds.Width + 1 < probe.DesiredSize.Width) yield return $"{label} '{text}' is cut: {block.Bounds.Width:0} of {probe.DesiredSize.Width:0} px";
            }
        }
    }

    // The scroll viewer can bring the rectangle into view when it has more content than room on the axis where the rectangle is cut and does not forbid scrolling there.
    private static bool CanScroll(ScrollViewer scroller, Rect rect, Rect viewport)
    {
        var verticalCut = rect.Top < viewport.Top - 1 || rect.Bottom > viewport.Bottom + 1;
        var horizontalCut = rect.Left < viewport.Left - 1 || rect.Right > viewport.Right + 1;
        return (!verticalCut || scroller.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && scroller.Extent.Height > scroller.Viewport.Height + 1)
            && (!horizontalCut || scroller.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && scroller.Extent.Width > scroller.Viewport.Width + 1);
    }
}
