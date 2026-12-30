using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>A UTMT project used as it is, through the window: opening, starting, outside changes and the edits it cannot store.</summary>
public sealed class UtmtWindowTests
{
    private const string Entry = "gml_Script_mod_scripts";
    private static readonly string[] Added = ["added", "later"];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Code(UtmtImportTests.Fixture f) => Path.Combine(f.Project, "code", Entry + ".gml");

    private static string Output(UtmtImportTests.Fixture f) => Path.GetFullPath(f.Dir.File("work/data.win"));

    private static async Task Settle(Func<bool> done, MainWindow window)
    {
        for (var i = 0; i < 2000 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, Token);
        }

        Assert.True(done(), "did not settle: " + string.Join(" | ", window.OwnedWindows.Select(w => w.Title).Concat(window.Notifications.History.Select(n => n.Text))));
    }

    private static T Named<T>(Window window, string name) where T : Control
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
    }

    private static void Click(Window window, string name) => Named<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task Opened(UtmtImportTests.Fixture f, Func<MainWindow, ProjectLink, Task> test) => HeadlessApp.Run(async () =>
    {
        var window = TabsWorkspaceTests.NewWindow(f.Dir);
        try
        {
            window.UtmtAsker = _ => Task.FromResult<UtmtImportRequest?>(new(f.Main, f.BaseFile, Output(f), false, Keep: true));
            await window.OpenUtmtProjectAsync(f.Project);
            var link = window.Workspaces.Current?.Project;
            Assert.True(link is { IsUtmt: true }, string.Join(" | ", window.OwnedWindows.Select(w => w.Title).Concat(window.Notifications.History.Select(n => n.Text))));
            await test(window, link);
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task KeepingBuildsTheDataFileAndTheNextTimeNothingIsAsked()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, _) =>
        {
            Assert.Equal(Output(f), window.Workspaces.Current!.Path);
            Assert.False(Directory.Exists(f.Out)); // nothing was converted
            Assert.True(window.Registry.IsEnabled(window.Registry.Get("project.pending")));

            window.UtmtAsker = _ => throw new InvalidOperationException("asked again");
            await window.CloseWorkspaceAsync();
            await window.OpenProjectAsync(f.Main);
            Assert.True(window.Workspaces.Current?.Project is { IsUtmt: true });

            // Closed as a project only: the open file gets it back.
            window.CloseProject();
            Assert.Null(window.Workspaces.Current!.Project);
            await window.OpenProjectAsync(f.Project);
            Assert.True(window.Workspaces.Current.Project is { IsUtmt: true });

            // The data file is gone: it is built again.
            await window.CloseWorkspaceAsync();
            File.Delete(Output(f));
            await window.OpenProjectAsync(f.Project);
            Assert.True(window.Workspaces.Current?.Project is { IsUtmt: true });
        });
    }

    [Fact]
    public async Task OfTwoProjectsForOneDataFileOnlyTheOpenedOneOwnsIt()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, first) =>
        {
            window.CloseProject();
            var projects = window.Workspaces.Projects;
            var second = await projects.CreateUtmtAsync(f.Dir.File("second"), "Second", f.BaseFile, Output(f), true, cancellationToken: Token);
            await window.OpenAsync(Output(f));
            Assert.Equal(second.Id, window.Workspaces.Current!.Project!.Record.Id);
            var opening = window.OpenProjectAsync(f.Main);
            await Settle(() => window.Workspaces.Current?.Project?.Record.Id == first.Record.Id, window);
            Assert.True(window.Workspaces.Current!.Project!.DataFileChanged); // the other project wrote it
            Assert.Equal(first.Record.Id, Assert.Single(projects.Registry.Projects, p => !p.Archived).Id);
            foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close();
            await opening;
        });
    }

    [Fact]
    public async Task ARebuildThatFailsLeavesTheDataFileToItsProject()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, first) =>
        {
            window.CloseProject();
            var projects = window.Workspaces.Projects;
            var second = await projects.CreateUtmtAsync(f.Dir.File("second"), "Second", f.BaseFile, Output(f), true, cancellationToken: Token);
            File.Delete(Output(f));
            var main = await File.ReadAllTextAsync(f.Main, Token);
            await File.WriteAllTextAsync(f.Main, main.TrimEnd()[..^1] + ",\"PostImportScripts\":[\"gone.csx\"]}", Token);
            await window.OpenProjectAsync(f.Main);
            Assert.Equal(second.Id, projects.Registry.FindByPath(Output(f))?.Id);
            await File.WriteAllTextAsync(f.Main, main, Token);
            await window.OpenProjectAsync(f.Main);
            Assert.Equal(first.Record.Id, Assert.Single(projects.Registry.Projects, p => !p.Archived).Id);
        });
    }

    [Fact]
    public async Task AFileInTheWayIsReplacedOnlyAfterAYes()
    {
        using var f = new UtmtImportTests.Fixture();
        Directory.CreateDirectory(Path.GetDirectoryName(Output(f))!);
        await File.WriteAllTextAsync(Output(f), "mine", Token);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(f.Dir);
            try
            {
                window.UtmtAsker = _ => Task.FromResult<UtmtImportRequest?>(new(f.Main, f.BaseFile, Output(f), false, Keep: true));
                window.Confirmer = (_, _) => Task.FromResult(false);
                await window.OpenUtmtProjectAsync(f.Project);
                Assert.Equal("mine", await File.ReadAllTextAsync(Output(f), Token));
                Assert.Null(window.Workspaces.Current);
                window.Confirmer = (_, _) => Task.FromResult(true);
                await window.OpenUtmtProjectAsync(f.Project);
                Assert.True(window.Workspaces.Current?.Project is { IsUtmt: true });
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheThirdKindStartsAUtmtProjectForTheOpenFile()
    {
        using var f = new UtmtImportTests.Fixture();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(f.Dir);
            try
            {
                await window.OpenAsync(f.BaseFile);
                Assert.True(window.Registry.Execute("project.new"));
                Dispatcher.UIThread.RunJobs();
                var dialog = window.OwnedWindows.Single();
                Named<TextBox>(dialog, "Folder").Text = f.Dir.File("projects");
                Named<RadioButton>(dialog, "KindUtmt").IsChecked = true;
                Click(dialog, "Ok");
                await Settle(() => window.Workspaces.Current?.Project is { IsUtmt: true }, window);
                var link = window.Workspaces.Current!.Project!;
                Assert.Equal(Path.GetFullPath(f.BaseFile), window.Workspaces.Current.Path);
                Assert.True(File.Exists(Path.Combine(link.Folder, "project.json")));
                window.Workspaces.Current.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "added"));
                Assert.Equal(1, await link.SaveToProjectAsync(Token));
                Assert.True(File.Exists(Path.Combine(link.Folder, "objects", "added.json")));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheOpenDialogChangesItsFieldsWithTheKindAndRemembersIt()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var owner = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                ProjectKind? remembered = null;
                var asked = ProjectDialogs.AskUtmtAsync(owner, UtmtImportUiTests.SampleInfo("Mod"), @"C:\out", true, new(Remember: k => remembered = k));
                var dialog = owner.OwnedWindows.Single();
                Assert.True(Named<RadioButton>(dialog, "KindDelta").IsChecked);
                Assert.False(Named<TextBox>(dialog, "Output").IsEffectivelyVisible);
                Named<RadioButton>(dialog, "KindUtmt").IsChecked = true;
                Assert.True(Named<TextBox>(dialog, "Output").IsEffectivelyVisible);
                Assert.False(Named<TextBox>(dialog, "Destination").IsEffectivelyVisible);
                Assert.False(Named<CheckBox>(dialog, "Git").IsEffectivelyVisible);
                Named<TextBox>(dialog, "DataFile").Text = @"C:\game\game.unx";
                Assert.Equal(Path.Combine(@"C:\out", Path.GetFileName(@"C:\game\game.unx")), Named<TextBox>(dialog, "Output").Text);
                Named<TextBox>(dialog, "Output").Text = @"C:\game\mine.unx";
                Named<TextBox>(dialog, "DataFile").Text = @"C:\game\data.win";
                Assert.Equal(@"C:\game\mine.unx", Named<TextBox>(dialog, "Output").Text); // what the user typed stays
                Click(dialog, "Ok"); // its scripts are not allowed yet
                Assert.Equal(Loc.Current["utmtText.consent"], Named<TextBlock>(dialog, "Error").Text);
                Named<CheckBox>(dialog, "Scripts").IsChecked = true;
                Named<CheckBox>(dialog, "RememberKind").IsChecked = true;
                Click(dialog, "Ok");
                Assert.Equal(new UtmtImportRequest(@"C:\mods\one\project.json", @"C:\game\data.win", @"C:\game\mine.unx", false, true, Keep: true), await asked);
                Assert.Equal(ProjectKind.Utmt, remembered);

                var keep = ProjectDialogs.AskUtmtAsync(owner, UtmtImportUiTests.SampleInfo("Mod"), @"C:\out", true, new(ProjectKind.Utmt, Ask: false));
                dialog = owner.OwnedWindows.Single();
                Assert.True(Named<TextBox>(dialog, "Output").IsEffectivelyVisible);
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<RadioButton>(), r => r.IsEffectivelyVisible);
                dialog.Close();
                Assert.Null(await keep);

                var full = ProjectDialogs.AskUtmtAsync(owner, UtmtImportUiTests.SampleInfo("Mod"), @"C:\out", true, new(ProjectKind.Full, Ask: false));
                dialog = owner.OwnedWindows.Single();
                Assert.True(Named<TextBox>(dialog, "Destination").IsEffectivelyVisible);
                Named<TextBox>(dialog, "DataFile").Text = @"C:\game\data.win";
                Named<CheckBox>(dialog, "Scripts").IsChecked = true;
                Click(dialog, "Ok");
                Assert.True(await full is { Keep: false, Delta: false });
            }
            finally { owner.Close(); }
        });
    }

    [Fact]
    public async Task OutsideChangesAreLoadedOnRequestOrByThemselvesAsTheSettingSays()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, link) =>
        {
            await File.WriteAllTextAsync(Code(f), "return 9;", Token);
            await Settle(() => window.Notifications.Active.Any(n => n.ActionLabel == Loc.Current["project.utmt.load"]), window);
            Assert.Same(link, window.Workspaces.Current!.Project); // nothing is taken in before the answer
            window.Notifications.Active.Single(n => n.ActionLabel == Loc.Current["project.utmt.load"]).Action!();
            await Settle(() => window.Workspaces.Current?.Project is { } p && p != link && !window.Progress.IsVisible, window);
            Assert.Equal("return 9;", window.Workspaces.Current!.Project!.GetCodeSource(Entry));

            link = window.Workspaces.Current.Project;
            link.UpdateSettings(link.Settings with { OutsideChanges = OutsideChanges.Reload });
            await File.WriteAllTextAsync(Code(f), "return 10;", Token);
            await Settle(() => window.Workspaces.Current?.Project is { } p && p != link && !window.Progress.IsVisible, window);
            Assert.Equal("return 10;", window.Workspaces.Current!.Project!.GetCodeSource(Entry));
        });
    }

    [Theory]
    [InlineData("KeepMine", "return 42;")]
    [InlineData("TakeFolder", "return 9;")]
    public async Task AFileChangedOnBothSidesAsksWhichOneStays(string answer, string expected)
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, _) =>
        {
            window.Confirmer = (_, _) => Task.FromResult(true);
            window.Workspaces.Current!.Edit(new EditCodeCommand(Entry, "return 42;"));
            await File.WriteAllTextAsync(Code(f), "return 9;", Token);
            window.ResolveExternalChange();
            await Settle(() => window.OwnedWindows.Count == 1, window);
            var dialog = window.OwnedWindows.Single();
            Assert.Contains(Entry, Named<TextBlock>(dialog, "Files").Text, StringComparison.Ordinal);
            var name = window.Workspaces.Current.Name;
            var end = answer == "KeepMine" ? Loc.Current["project.nothingOutside"] : Loc.Current.Format("project.merged", ("name", name));
            Click(dialog, answer);
            await Settle(() => window.Notifications.History.Any(n => n.Text == end), window);
            Assert.Equal(expected, window.Workspaces.Current.Project!.GetCodeSource(Entry));
            Assert.Equal(expected, await File.ReadAllTextAsync(Code(f), Token));
        });
    }

    [Fact]
    public async Task AnEditTheProjectCannotStoreIsToldOnceAndListed()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, link) =>
        {
            var name = window.Workspaces.Current!.Data.GameObjects[0].Name.Content!; // of the game, not of the project
            window.Workspaces.Current.Edit(new ResourceListCommand("objects", ResourceListCommand.Delete, name));
            await Settle(() => window.Notifications.Active.Any(n => n.ActionLabel == Loc.Current["project.utmt.hideWarning"]), window);
            var list = new UtmtAssetsWindow(link);
            list.Show(window);
            await Settle(() => Named<TextBlock>(list, "UnsupportedAssets").Text is { Length: > 0 }, window);
            Assert.Contains(name, Named<TextBlock>(list, "UnsupportedAssets").Text, StringComparison.Ordinal);
            list.Close();
            window.Notifications.Active.Single(n => n.ActionLabel == Loc.Current["project.utmt.hideWarning"]).Action!();
            Assert.True(window.Workspaces.Settings.Current.HideUtmtUnsupportedWarning);
        });
    }

    [Fact]
    public async Task OnlyMarkedAssetsAreWrittenFromTheList()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, link) =>
        {
            var empty = new UtmtAssetsWindow(link);
            empty.Show(window);
            await Settle(() => Named<TextBlock>(empty, "PendingMessage").Text == Loc.Current["project.pending.none"], window);
            Assert.False(Named<ListBox>(empty, "PendingAssets").IsVisible);
            empty.Close();
            link.UpdateSettings(link.Settings with { Marked = true });
            foreach (var name in Added) window.Workspaces.Current!.Edit(new ResourceListCommand("objects", ResourceListCommand.New, name));
            Assert.Contains(window.ResourceMenuFor("objects:added"), i => i.Name == "MarkAsset");
            var list = new UtmtAssetsWindow(link);
            list.Show(window);
            await Settle(() => Named<ListBox>(list, "PendingAssets").ItemCount == 2, window);
            Assert.True(Named<ListBox>(list, "PendingAssets").IsVisible);
            list.UpdateLayout();
            list.GetVisualDescendants().OfType<CheckBox>().Single(c => ((string)c.Content!).EndsWith("added", StringComparison.Ordinal)).IsChecked = true;
            Click(list, "WriteNow");
            await Settle(() => Named<ListBox>(list, "PendingAssets").ItemCount == 1, window);
            Assert.True(File.Exists(Path.Combine(f.Project, "objects", "added.json")));
            Assert.False(File.Exists(Path.Combine(f.Project, "objects", "later.json")));
            list.Close();
        });
    }

    [Fact]
    public async Task ChangeProjectTypeContinuesAProjectAsAUtmtProject()
    {
        using var f = new UtmtImportTests.Fixture();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(f.Dir);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Output(f))!);
                File.Copy(f.BaseFile, Output(f));
                await window.OpenAsync(Output(f));
                var old = await window.Workspaces.Projects.EnableAsync(window.Workspaces.Current!, f.Dir.File("projects"), cancellationToken: Token);
                Assert.Equal(0, await old.ConvertToDeltaAsync(f.BaseFile, new SavePipeline(window.Workspaces.UserData), Token)); // keeps the original, so no file is asked for
                window.Workspaces.Current!.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "mine"));
                window.Confirmer = (_, _) => Task.FromResult(true);
                Assert.True(window.Registry.Execute("project.convert"));
                await Settle(() => window.OwnedWindows.Count == 1, window);
                var dialog = window.OwnedWindows[0];
                Named<ListBox>(dialog, "ChoiceList").SelectedIndex = 1;
                Click(dialog, "Ok");
                await Settle(() => window.Workspaces.Current?.Project is { IsUtmt: true, HasPendingWrite: false, IsBusy: false }, window);
                var link = window.Workspaces.Current!.Project!;
                Assert.Equal(Path.Combine(f.Dir.File("projects"), old.Record.Name.Replace(' ', '_') + "-utmt"), link.Folder);
                Assert.True(File.Exists(Path.Combine(link.Folder, "objects", "mine.json")));
                Assert.True(File.Exists(old.ProjectFile));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ConvertingTheOpenProjectMakesANewOneAndLeavesTheFolderAlone()
    {
        using var f = new UtmtImportTests.Fixture();
        await Opened(f, async (window, _) =>
        {
            window.Workspaces.Current!.Edit(new EditCodeCommand(Entry, "return 42;"));
            window.UtmtAsker = _ => Task.FromResult<UtmtImportRequest?>(f.Request(git: false));
            UtmtImportReport? report = null;
            window.UtmtReporter = r => Task.FromResult((report = r) is null);
            Assert.True(window.Registry.Execute("project.convert"));
            await Settle(() => report is not null, window);
            Assert.True(window.Workspaces.Current.Project is { IsUtmt: true }); // still open as it was
            Assert.Contains(Directory.EnumerateFiles(f.Out, "*.gml", SearchOption.AllDirectories), p => File.ReadAllText(p).Contains("return 42;", StringComparison.Ordinal));
            Assert.Equal("return 42;", await File.ReadAllTextAsync(Code(f), Token)); // the edit was written before
            Assert.True(File.Exists(f.Main));
        });
    }
}
