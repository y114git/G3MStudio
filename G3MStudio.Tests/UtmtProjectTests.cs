using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class UtmtProjectTests
{
    private const string Entry = "gml_Script_mod_scripts";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Session : IDisposable
    {
        public UtmtImportTests.Fixture Fixture { get; } = new();
        public WorkspaceService Service { get; }
        public string Output => Fixture.Dir.File("out/data.win");
        public string Code => Path.Combine(Fixture.Project, "code", Entry + ".gml");

        public Session() => Service = new(Fixture.UserData, RecentFiles.Load(Fixture.UserData));

        public async Task<Workspace> Open()
        {
            await Service.Projects.KeepUtmtAsync(Fixture.Main, Fixture.BaseFile, Output, cancellationToken: Token);
            return await Service.OpenAsync(Output, cancellationToken: Token);
        }

        public void Dispose()
        {
            Service.Close();
            Fixture.Dispose();
        }
    }

    [Fact]
    public async Task CodeKeepsTypedTextAndReplaysOnce()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var original = await File.ReadAllTextAsync(session.Code, Token);
        const string text = "// first\r\nreturn 8;\r\n\r\n";
        const string second = "// second\nreturn 8;";
        var link = workspace.Project!;
        workspace.Edit(new EditCodeCommand(Entry, text));
        workspace.Edit(new EditCodeCommand(Entry, second));
        workspace.Undo();
        Assert.Equal(text, link.GetCodeSource(Entry));
        workspace.Redo();
        Assert.Equal(second, link.GetCodeSource(Entry));
        Assert.NotNull(Record.Exception(() => workspace.Edit(new EditCodeCommand(Entry, "return ("))));
        Assert.Equal(second, link.GetCodeSource(Entry));
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.Equal(second, await File.ReadAllTextAsync(session.Code, Token));
        session.Service.Close();
        workspace = await session.Open();
        Assert.Equal(2, workspace.RecoveredEdits);
        Assert.Equal(second, workspace.Project!.GetCodeSource(Entry));
        workspace.Undo();
        Assert.Equal(text, workspace.Project.GetCodeSource(Entry));
        workspace.Redo();
        Assert.Equal(0, await workspace.Project.SaveToProjectAsync(Token));
        Assert.True((await workspace.Project.SyncAsync(new SavePipeline(session.Fixture.UserData), cancellationToken: Token)).Saved);
        session.Service.Close();
        workspace = await session.Open();
        Assert.Equal(0, workspace.RecoveredEdits);
        Assert.Equal(second, workspace.Project!.GetCodeSource(Entry));
        workspace.Edit(new EditAssemblyCommand(Entry, CodeText.Disassemble(workspace.Data, Entry)));
        Assert.Null(workspace.Project.GetCodeSource(Entry));
        workspace.Undo();
        Assert.Equal(second, workspace.Project.GetCodeSource(Entry));
        await workspace.ApplyBulkAsync(() => new EditCodeCommand(Entry, "return 42;").Apply(workspace.Data));
        Assert.Null(workspace.Project.GetCodeSource(Entry));
    }

    [Fact]
    public async Task RecoveryDoesNotBringBackTextThatAnotherEditMadeStale()
    {
        using var session = new Session();
        var workspace = await session.Open();
        workspace.Edit(new EditCodeCommand(Entry, "return \"before\";"));
        workspace.Edit(new EditStringCommand(workspace.Data.Strings.IndexOf(workspace.Data.Strings.First(s => s.Content == "before")), "after"));
        Assert.Null(workspace.Project!.GetCodeSource(Entry));
        session.Service.Close();
        workspace = await session.Open();
        Assert.Equal(2, workspace.RecoveredEdits);
        Assert.Null(workspace.Project!.GetCodeSource(Entry));
        workspace.Edit(new EditCodeCommand(Entry, "return 9;"));
        session.Service.Close();
        workspace = await session.Open();
        workspace.Undo();
        Assert.Null(workspace.Project!.GetCodeSource(Entry));
    }

    [Theory]
    [InlineData(OutsideChanges.Ask)]
    [InlineData(OutsideChanges.Reload)]
    [InlineData(OutsideChanges.Ignore)]
    public async Task OutsideEditRequiresAnAnswer(OutsideChanges policy)
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        link.UpdateSettings(link.Settings with { OutsideChanges = policy });
        workspace.Edit(new EditCodeCommand(Entry, "return 42;"));
        await File.WriteAllTextAsync(session.Code, "return 9;", Token);
        Assert.Equal(policy != OutsideChanges.Ignore, await link.FolderMayHaveChangedAsync(Token));
        Assert.True(await link.FolderChangedAsync(Token)); // Resolve finds it with every setting
        Assert.False(link.CanReloadUtmtAutomatically);
        await Assert.ThrowsAsync<IOException>(() => link.SaveToProjectAsync(Token));
        Assert.Equal("return 9;", await File.ReadAllTextAsync(session.Code, Token));
        Assert.True(link.HasUtmtConflict);
        Assert.Equal(1, await link.OverwriteUtmtAsync(Token));
        Assert.Equal("return 42;", await File.ReadAllTextAsync(session.Code, Token));
    }

    [Fact]
    public async Task NewProjectWritesOnlyMarkedAssets()
    {
        using var session = new Session();
        var f = session.Fixture;
        var record = await session.Service.Projects.CreateUtmtAsync(f.Dir.File("new"), "Mod", f.BaseFile, session.Output, cancellationToken: Token);
        Assert.DoesNotContain("G3M", await File.ReadAllTextAsync(record.ProjectFile, Token), StringComparison.Ordinal);
        var workspace = await session.Service.OpenAsync(session.Output, cancellationToken: Token);
        var link = workspace.Project!;
        link.UpdateSettings(link.Settings with { Marked = true });
        foreach (var name in new[] { "added", "later" }) workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.New, name));
        link.Mark(new("GameObject", "added"));
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.True(File.Exists(Path.Combine(record.Folder, "objects", "added.json")));
        Assert.False(File.Exists(Path.Combine(record.Folder, "objects", "later.json")));
        Assert.Equal("later", Assert.Single(await link.PendingAssetsAsync(Token)).Name);
    }

    [Fact]
    public async Task StudioActionsCannotChangeTheProject()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        var before = Files(link.Folder);
        var pipeline = new SavePipeline(session.Fixture.UserData);
        Assert.Throws<InvalidOperationException>(() => link.Snapshots);
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.ConvertToFullAsync(pipeline, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.ConvertToDeltaAsync(session.Fixture.BaseFile, pipeline, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.PlanMergeAsync(cancellationToken: Token));
        Assert.Same(link, workspace.Project);
        Assert.Equal(before, Files(link.Folder));
        await session.Service.Projects.DisableAndDeleteAsync(workspace);
        Assert.Null(session.Service.Projects.Registry.Get(link.Record.Id));
        Assert.Equal(before, Files(link.Folder));
    }

    [Fact]
    public async Task AClosedProjectIsFoundAgainAndAnOutsideDataFileCanBeTakenIn()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var pipeline = new SavePipeline(session.Fixture.UserData);
        session.Service.Projects.Disable(workspace);
        Assert.Equal(session.Fixture.Main, await session.Service.Projects.FindClosedAsync(workspace, Token));
        // Another program changes the data file: here the same editor without the project.
        workspace.Edit(new EditCodeCommand(Entry, "return 42;"));
        Assert.True((await workspace.SaveAsync(pipeline, cancellationToken: Token)).Saved);
        session.Service.Close();
        workspace = await session.Open();
        var link = workspace.Project!;
        Assert.True(link.DataFileChanged);
        await link.AdoptDataFileAsync(Token);
        session.Service.Close();
        workspace = await session.Open();
        link = workspace.Project!;
        Assert.False(link.DataFileChanged);
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.Contains("42", await File.ReadAllTextAsync(session.Code, Token), StringComparison.Ordinal);
        Assert.False(link.Record.Writing);
        Assert.Contains(link.UnsupportedEdits, a => a.Type == "Data");
    }

    [Fact]
    public async Task AFailedStartLeavesNothingBehindAndReplacingAsksFirst()
    {
        using var session = new Session();
        var f = session.Fixture;
        var folder = f.Dir.File("new");
        await File.WriteAllTextAsync(Directory.CreateDirectory(f.Dir.File("out")).FullName + "/data.win", "mine", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Service.Projects.CreateUtmtAsync(folder, "Mod", f.BaseFile, session.Output, cancellationToken: Token));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(session.Service.Projects.Registry.Projects);
        Assert.Equal("mine", await File.ReadAllTextAsync(session.Output, Token));
        await session.Service.Projects.CreateUtmtAsync(folder, "Mod", f.BaseFile, session.Output, overwrite: true, cancellationToken: Token);
        Assert.NotNull((await session.Service.OpenAsync(session.Output, cancellationToken: Token)).Project);
    }

    private static string[] Files(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => path + Convert.ToBase64String(File.ReadAllBytes(path)))];

    [Fact]
    public async Task CustomLayoutChangesOnlyTheEditedObject()
    {
        using var session = new Session();
        var f = session.Fixture;
        var original = Path.Combine(f.Project, "objects", "mod_objects.json");
        var custom = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Project, "custom", "nested")).FullName, "file.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(original, Token))!;
        json["DataName"] = "mod_objects";
        json["OverrideOrder"] = 17;
        await File.WriteAllTextAsync(custom, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\r\n") + "\r\n", Encoding.UTF8, Token);
        File.Delete(original);
        await File.WriteAllTextAsync(session.Code, "// bare\nreturn 7;\n", Token);
        var before = Files(f.Project);
        var workspace = await session.Open();
        var item = workspace.Data.GameObjects.Single(o => o.Name.Content == "mod_objects");
        workspace.Edit(new SetPropertyCommand("objects", "mod_objects", "Visible", item.Visible ? "false" : "true"));
        Assert.Equal(1, await workspace.Project!.SaveToProjectAsync(Token));
        var changed = Assert.Single(Files(f.Project).Except(before));
        Assert.StartsWith(custom, changed, StringComparison.Ordinal);
        var bytes = await File.ReadAllBytesAsync(custom, Token);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        var text = await File.ReadAllTextAsync(custom, Token);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(17, JsonNode.Parse(text)!["OverrideOrder"]!.GetValue<int>());
        using var rebuilt = await GameMakerIO.ReadAsync(f.BaseFile, NoProgress.Instance, Token);
        var context = ProjectContext.CreateWithDirectories(Path.GetDirectoryName(f.BaseFile)!, Directory.CreateDirectory(f.Dir.File("check")).FullName, f.Main);
        context.AllowScripts = false;
        context.Import(rebuilt, new GameFileNoOpBackup());
        Assert.Equal(item.Visible, rebuilt.GameObjects.Single(o => o.Name.Content == "mod_objects").Visible);
    }

    [Fact]
    public async Task FailedSecondWriteRestoresTheFirst()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var folder = session.Fixture.Project;
        var before = Files(folder);
        foreach (var name in new[] { "obj_0", "mod_objects" })
        {
            var item = workspace.Data.GameObjects.Single(o => o.Name.Content == name);
            workspace.Edit(new SetPropertyCommand("objects", name, "Visible", item.Visible ? "false" : "true"));
        }
        var locked = Path.Combine(folder, "objects", "mod_objects.json");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => workspace.Project!.SaveToProjectAsync(Token));
        Assert.Equal(before, Files(folder));
        File.SetAttributes(locked, FileAttributes.Normal);
        Assert.Equal(2, await workspace.Project!.SaveToProjectAsync(Token));
    }

    [Fact]
    public async Task RemovedOverridesAndUnsupportedEditsStaySeparate()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        workspace.Edit(new RenameResourceCommand("objects", "mod_objects", "renamed"));
        await link.SaveToProjectAsync(Token);
        Assert.False(File.Exists(Path.Combine(link.Folder, "objects", "mod_objects.json")));
        Assert.True(File.Exists(Path.Combine(link.Folder, "objects", "renamed.json")));
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.Delete, "renamed"));
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.Delete, "obj_0"));
        workspace.Edit(ResourceTemplates.New(workspace.Data, "particleSystems", "new_particles"));
        await link.SaveToProjectAsync(Token);
        Assert.False(File.Exists(Path.Combine(link.Folder, "objects", "renamed.json")));
        Assert.False(File.Exists(Path.Combine(link.Folder, "particlesystems", "new_particles.json")));
        Assert.Contains(new UtmtAsset("GameObject", "obj_0"), link.UnsupportedEdits);
        Assert.Contains(new UtmtAsset("ParticleSystem", "new_particles"), link.UnsupportedEdits);
    }

    [Fact]
    public async Task IntegerKeyframesLeaveThePublishedSequenceUntouched()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        var before = Files(link.Folder);
        var data = workspace.Data;
        var sequence = data.Sequences.Single(s => s.Name.Content == "mod_sequences");
        await workspace.ApplyBulkAsync(() => sequence.Tracks.Add(new GameMakerSequence.Track
        {
            Name = data.Strings.MakeString("value"),
            ModelName = data.Strings.MakeString("GMIntTrack"),
            Tags = [],
            OwnedResources = [],
            Tracks = [],
            Keyframes = new GameMakerSequence.IntKeyframes { List = [] }
        }));
        Assert.Equal(0, await link.SaveToProjectAsync(Token));
        Assert.Contains(new UtmtAsset("Sequence", "mod_sequences"), link.UnsupportedEdits);
        Assert.Equal(before, Files(link.Folder));
    }

    [Fact]
    public async Task ScriptConsentCoversOnlyTheReviewedBytes()
    {
        using var session = new Session();
        var f = session.Fixture;
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(f.Main, Token))!;
        manifest["PreImportScripts"] = new JsonArray("run.csx");
        await File.WriteAllTextAsync(f.Main, manifest.ToJsonString(), Token);
        var script = Path.Combine(f.Project, "run.csx");
        await File.WriteAllTextAsync(script, "// first", Token);
        var consent = UtmtProjectImporter.Inspect(f.Main).ScriptHash;
        await Assert.ThrowsAsync<InvalidOperationException>(session.Open);
        await File.WriteAllTextAsync(script, "// second", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Service.Projects.KeepUtmtAsync(f.Main, f.BaseFile, session.Output, consent, cancellationToken: Token));
        Assert.False(File.Exists(session.Output));
        await Assert.ThrowsAsync<UtmtImportException>(() => f.Importer.ImportAsync(new(f.Main, f.BaseFile, f.Out, false, true, ScriptHash: consent), cancellationToken: Token));
        Assert.False(Directory.Exists(f.Out));
        await Assert.ThrowsAsync<UtmtImportException>(() => f.Importer.ImportAsync(new(f.Main, f.BaseFile, f.Out, false, true), cancellationToken: Token));
        await f.Importer.ImportAsync(new(f.Main, f.BaseFile, f.Out, false, true, ScriptHash: UtmtProjectImporter.Inspect(f.Main).ScriptHash), cancellationToken: Token);
        await File.WriteAllTextAsync(script, "// the files are free again", Token);
        manifest["Patches"] = new JsonArray(new JsonObject { ["PatchPath"] = "../outside.gmpatch" });
        await File.WriteAllTextAsync(f.Main, manifest.ToJsonString(), Token);
        Assert.NotNull(UtmtProjectImporter.Inspect(f.Main).ScriptHash); // files outside the folder do not turn the check off
    }

    [Fact]
    public void OlderSettingsAndRegistryKeepTheirDefaults()
    {
        using var dir = new TempDir();
        var user = new UserData(dir.Path);
        File.WriteAllText(dir.File("settings.json"), """{"project":{"autoSaveSeconds":8},"newProjectKind":"Delta"}""");
        File.WriteAllText(dir.File("projects.json"), """{"Projects":[{"Id":"old","Name":"old","Folder":"mod","Delta":true,"Settings":{}}],"Offered":[]}""");
        using var store = new SettingsStore(user);
        Assert.Equal(ProjectKind.Ask, store.Current.OpenUtmt);
        Assert.Equal(8, store.Current.Project.AutoSaveSeconds);
        Assert.Equal(ProjectKind.Delta, store.Current.NewProjectKind);
        var record = Assert.Single(ProjectRegistry.Load(user).Projects);
        Assert.Equal(ProjectKind.Delta, record.Kind);
        Assert.Equal(OutsideChanges.Ask, record.Settings.OutsideChanges);
        Assert.False(record.Settings.Marked);
    }

    [Fact]
    public async Task OrderAndCountersAreReportedAndExcludedFoldersAreNotWritten()
    {
        using var session = new Session();
        var f = session.Fixture;
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(f.Main, Token))!;
        manifest["ExcludeDirectories"] = new JsonArray("objects");
        await File.WriteAllTextAsync(f.Main, manifest.ToJsonString(), Token);
        var workspace = await session.Open();
        var link = workspace.Project!;
        var before = Files(link.Folder);
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "obj_new"));
        workspace.Edit(new VariableCountsCommand(5, 6, 7));
        await link.SaveToProjectAsync(Token);
        Assert.Contains(new UtmtAsset("GameObject", "obj_new"), link.UnsupportedEdits);
        Assert.Contains(new UtmtAsset("Data", ""), link.UnsupportedEdits);
        Assert.Equal(before, Files(link.Folder));
    }

    [Fact]
    public async Task AnotherProgramsDataFileIsNotReplacedUnasked()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        link.UpdateSettings(link.Settings with { OutsideChanges = OutsideChanges.Reload });
        Assert.True(link.CanReloadUtmtAutomatically);
        File.SetLastWriteTimeUtc(session.Output, DateTime.UtcNow.AddMinutes(1));
        Assert.True(link.DataFileChanged);
        Assert.False(link.CanReloadUtmtAutomatically);
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.ReloadUtmtAsync(session.Service, cancellationToken: Token));
    }

    [Fact]
    public async Task FilesOfTheProjectBesideTheDataFileNeedAReloadByHand()
    {
        using var session = new Session();
        var f = session.Fixture;
        var workspace = await session.Open();
        workspace.Project!.UpdateSettings(workspace.Project.Settings with { OutsideChanges = OutsideChanges.Reload });
        Assert.True(workspace.Project.CanReloadUtmtAutomatically);
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(f.Main, Token))!;
        await File.WriteAllTextAsync(Path.Combine(f.Project, "game.dll"), "x", Token);
        manifest["ExternalFiles"] = new JsonArray(new JsonObject { ["Source"] = "game.dll", ["Destination"] = "game.dll" });
        await File.WriteAllTextAsync(f.Main, manifest.ToJsonString(), Token);
        Assert.False(workspace.Project.CanReloadUtmtAutomatically);
    }

    [Fact]
    public async Task EditsMadeWhileTheProjectWasClosedAreWrittenAfterwards()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var closed = workspace.Project!;
        session.Service.Projects.Disable(workspace);
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "obj_between"));
        Assert.False(closed.HasPendingWrite); // the closed project follows nothing any more
        session.Service.Projects.Registry.Put(closed.Record with { Archived = false });
        var link = session.Service.Projects.Attach(workspace)!;
        Assert.Contains(new UtmtAsset("GameObject", "obj_between"), await link.PendingAssetsAsync(Token));
        await link.SaveToProjectAsync(Token);
        Assert.True(File.Exists(Path.Combine(link.Folder, "objects", "obj_between.json")));
    }

    [Fact]
    public async Task AnEditMadeDuringAReloadIsKept()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var reload = workspace.Project!.ReloadUtmtAsync(session.Service, cancellationToken: Token);
        workspace.Edit(new EditCodeCommand(Entry, "return 42;"));
        workspace = await reload;
        Assert.Equal("return 42;", workspace.Project!.GetCodeSource(Entry));
        Assert.True(workspace.IsDirty);
    }

    [Fact]
    public void AWriteThatFailsHalfwayPutsBackWhatItChangedAndLeavesOtherFiles()
    {
        using var dir = new TempDir();
        var folder = Directory.CreateDirectory(dir.File("mod")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.gml"), "old");
        File.WriteAllText(Path.Combine(folder, "a.gml.tmp"), "mine");
        Directory.CreateDirectory(Path.Combine(folder, "b.gml"));
        var expected = new Dictionary<string, string> { ["a.gml"] = UtmtFolder.Hash("old"u8.ToArray()) };
        var changes = new Dictionary<string, byte[]?> { ["a.gml"] = "new"u8.ToArray(), ["b.gml"] = "new"u8.ToArray() };
        Assert.NotNull(Record.Exception(() => UtmtFolder.Publish(folder, dir.File("history"), changes, expected, () => { })));
        Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "a.gml")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "a.gml.tmp")));
        Assert.True(Directory.Exists(Path.Combine(folder, "b.gml")));
        Assert.Equal(3, Directory.EnumerateFileSystemEntries(folder).Count());
        Assert.Equal(Path.GetPathRoot(folder), UtmtFolder.Prefix(Path.GetPathRoot(folder)!));
    }

    [Fact]
    public async Task ReloadUsesTheKeptOriginal()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var pages = workspace.Data.EmbeddedTextures.Count;
        Assert.Equal(await File.ReadAllTextAsync(session.Code, Token), workspace.Project!.GetCodeSource(Entry));
        for (var i = 0; i < 2; i++)
        {
            workspace = await workspace.Project!.ReloadUtmtAsync(session.Service, cancellationToken: Token);
            Assert.Equal(pages, workspace.Data.EmbeddedTextures.Count);
        }
    }

    [Fact]
    public async Task AnUnrelatedOutsideChangeDoesNotStopASave()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        var other = Path.Combine(link.Folder, "objects", "mod_objects.json");
        var text = await File.ReadAllTextAsync(other, Token) + " ";
        await File.WriteAllTextAsync(other, text, Token);
        workspace.Edit(new EditCodeCommand(Entry, "return 42;"));
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.Equal(text, await File.ReadAllTextAsync(other, Token));
        Assert.True(await link.FolderChangedAsync(Token));

        // The file already holds what would be written, as after a crash between two files: nothing to ask.
        await File.WriteAllTextAsync(session.Code, "return 43;", Token);
        workspace.Edit(new EditCodeCommand(Entry, "return 43;"));
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.False(link.HasUtmtConflict);
    }

    [Fact]
    public async Task EveryStorableTypeIsWrittenAndThenUnchanged()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        foreach (var type in new[] { "sprites", "sounds", "fonts", "paths", "rooms", "shaders", "animationCurves", "sequences", "scripts" })
            workspace.Edit(ResourceTemplates.New(workspace.Data, type, "new_" + type));
        await link.SaveToProjectAsync(Token);
        Assert.DoesNotContain(link.UnsupportedEdits, a => a.Name.StartsWith("new_", StringComparison.Ordinal));
        Assert.False(await link.FolderChangedAsync(Token));
        var before = Files(link.Folder);
        workspace.Edit(new EditStringCommand(0, workspace.Data.Strings[0].Content + "!"));
        workspace.Undo();
        await link.SaveToProjectAsync(Token);
        Assert.Equal(before, Files(link.Folder));
        workspace = await link.ReloadUtmtAsync(session.Service, discard: true, cancellationToken: Token);
        Assert.Contains(workspace.Data.Rooms, r => r.Name.Content == "new_rooms");
        Assert.Contains(workspace.Data.Sprites, r => r.Name.Content == "new_sprites");
    }

    [Fact]
    public async Task CodeLinkedToANewFunctionKeepsItsText()
    {
        using var session = new Session();
        var workspace = await session.Open();
        const string text = "// mine\nreturn late_function();";
        workspace.Edit(new EditCodeCommand(Entry, text));
        workspace.Edit(ResourceTemplates.New(workspace.Data, "scripts", "late_function"));
        var code = workspace.Data.Scripts.Single(s => s.Name.Content == "late_function").Code!.Name!.Content ?? "";
        workspace.Edit(new EditCodeCommand(code, "return 5;"));
        Assert.Equal(text, workspace.Project!.GetCodeSource(Entry));
        workspace.Undo();
        Assert.Equal(text, workspace.Project.GetCodeSource(Entry));
    }

    [Fact]
    public async Task EditsWithoutAPlaceAreKeptInMindUntilAReload()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        link.UpdateSettings(link.Settings with { OutsideChanges = OutsideChanges.Reload });
        Assert.True(link.CanReloadUtmtAutomatically);
        workspace.Edit(ResourceTemplates.New(workspace.Data, "timelines", "new_timeline"));
        Assert.True((await link.SyncAsync(new SavePipeline(session.Fixture.UserData), cancellationToken: Token)).Saved);
        session.Service.Close();
        workspace = await session.Open();
        link = workspace.Project!;
        Assert.Contains(link.UnsupportedEdits, a => a.Type == "Timelines");
        Assert.False(link.CanReloadUtmtAutomatically);
        await Assert.ThrowsAsync<InvalidOperationException>(() => link.ReloadUtmtAsync(session.Service, cancellationToken: Token));
        workspace = await link.ReloadUtmtAsync(session.Service, discard: true, cancellationToken: Token);
        Assert.Empty(workspace.Project!.UnsupportedEdits);
    }

    [Fact]
    public async Task UnmarkedEditsWaitAndFollowTheSetting()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var link = workspace.Project!;
        var original = await File.ReadAllTextAsync(session.Code, Token);
        link.UpdateSettings(link.Settings with { Marked = true });
        workspace.Edit(new EditCodeCommand(Entry, "return 42;"));
        Assert.Equal(0, await link.SaveToProjectAsync(Token));
        Assert.False(link.HasPendingWrite);
        Assert.Equal(original, await File.ReadAllTextAsync(session.Code, Token));
        Assert.Equal(Entry, Assert.Single(await link.PendingAssetsAsync(Token)).Name);
        link.UpdateSettings(link.Settings with { Marked = false });
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.Equal("return 42;", await File.ReadAllTextAsync(session.Code, Token));
        link.Mark(new("GameObject", "obj_0")); // unchanged, but wanted in the project
        Assert.Equal(1, await link.SaveToProjectAsync(Token));
        Assert.True(File.Exists(Path.Combine(link.Folder, "objects", "obj_0.json")));
    }

    [Fact]
    public async Task ALostStateOpensTheDataFileWithoutTheProject()
    {
        using var session = new Session();
        var workspace = await session.Open();
        var state = session.Fixture.UserData.Combine("projects", workspace.Project!.Record.Id, "utmt.json");
        session.Service.Close();
        File.Delete(state);
        workspace = await session.Open();
        Assert.Null(workspace.Project);
        Assert.NotNull(session.Service.Projects.AttachFailure);
        session.Service.Close();
        await session.Service.Projects.KeepUtmtAsync(session.Fixture.Main, session.Fixture.BaseFile, session.Output, overwrite: true, cancellationToken: Token);
        Assert.NotNull((await session.Service.OpenAsync(session.Output, cancellationToken: Token)).Project);
    }

    [Fact]
    public async Task SubProjectScriptsNeedConsentAndBrokenFilesAreNamed()
    {
        using var session = new Session();
        var f = session.Fixture;
        var sub = Directory.CreateDirectory(Path.Combine(f.Project, ".sub")).FullName;
        await File.WriteAllTextAsync(Path.Combine(sub, "sub.json"), """{"Name":"s","PreImportScripts":["run.csx"]}""", Token);
        await File.WriteAllTextAsync(Path.Combine(sub, "run.csx"), "// x", Token);
        Assert.Null(UtmtProjectImporter.Inspect(f.Main).ScriptHash);
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(f.Main, Token))!;
        manifest["SubProjects"] = new JsonArray(".sub/sub.json");
        await File.WriteAllTextAsync(f.Main, manifest.ToJsonString(), Token);
        var info = UtmtProjectImporter.Inspect(f.Main);
        Assert.NotNull(info.ScriptHash);
        Assert.EndsWith("run.csx", Assert.Single(info.Scripts), StringComparison.Ordinal); // the question names it
        await File.WriteAllTextAsync(Path.Combine(f.Project, "objects", "mod_objects.json"), "<<<<<<< ours", Token);
        var error = Assert.Throws<InvalidOperationException>(() => UtmtFolder.Read(f.Main));
        Assert.Contains("mod_objects.json", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARoomKeepsItsInstanceIdsAndEffectsWhenItIsBuiltAgain()
    {
        using var session = new Session();
        var f = session.Fixture;
        using (var game = await GameMakerIO.ReadAsync(f.BaseFile, cancellationToken: Token))
        {
            var room = game.Rooms.ByName("room0");
            var instances = Enumerable.Range(1, 4).Select(i => new GameMakerRoom.GameObject { InstanceID = (uint)(100000 + i), ObjectDefinition = game.GameObjects[0], X = i, Y = i }).ToList();
            foreach (var instance in instances) room.GameObjects.Add(instance);
#pragma warning disable CA2000 // the room owns them
            GameMakerRoom.Layer Layer(string name, GameMakerRoom.LayerType type, GameMakerRoom.Layer.LayerData content, bool effect) => new() { LayerId = effect ? 1u : 2u, LayerName = game.Strings.MakeString(name), LayerType = type, ParentRoom = room, Data = content, EffectEnabled = effect, EffectType = game.Strings.MakeString("_filter_" + name), EffectProperties = [new() { Name = game.Strings.MakeString("amount"), Value = game.Strings.MakeString("3") }] };
#pragma warning restore CA2000
            room.Layers.Add(Layer("on", GameMakerRoom.LayerType.Instances, new GameMakerRoom.Layer.LayerInstancesData { Instances = [.. instances] }, true));
            room.Layers.Add(Layer("off", GameMakerRoom.LayerType.Background, new GameMakerRoom.Layer.LayerBackgroundData(), false));
            var own = Layer("own", GameMakerRoom.LayerType.Effect, new GameMakerRoom.Layer.LayerEffectData(), true);
            own.LayerId = 3;
            room.Layers.Add(own);
            game.GeneralInfo.LastObj = 100010;
            TestData.Write(f.BaseFile, game);
        }

        File.Delete(Path.Combine(f.Project, "rooms", "room0.json")); // the project has not changed this room yet
        var workspace = await session.Open();
        workspace.Edit(new SetPropertyCommand("rooms", "room0", "Width", "777"));
        workspace.Edit(new RoomInstanceCommand("room0", RoomInstanceCommand.Move, 100003, 50, 60));
        workspace.Edit(new RoomLayerCommand("room0", RoomLayerCommand.Rename, 2, "renamed"));
        await workspace.Project!.SaveToProjectAsync(Token);
        workspace = await workspace.Project.ReloadUtmtAsync(session.Service, null, true, Token);
        var built = workspace.Data.Rooms.ByName("room0");
        Assert.Equal(777u, built.Width);
        Assert.Equal([(100001u, 1), (100002u, 2), (100003u, 50), (100004u, 4)], built.GameObjects.Select(i => (i.InstanceID, i.X)));
        Assert.Equal([(true, "_filter_on"), (false, "_filter_off"), (true, "_filter_own")], built.Layers.Select(l => (l.EffectEnabled, l.EffectType.Content)));
        Assert.All(built.Layers, l => Assert.Equal("3", Assert.Single(l.EffectProperties).Value.Content));
    }

    [Fact]
    public async Task SoundsWithAudioOnlyBesideTheGameAreWrittenAndBuiltAgain()
    {
        using var session = new Session();
        await AddOutsideSounds(session.Fixture.BaseFile);
        var game = Path.GetDirectoryName(session.Fixture.BaseFile)!;
        var tone = new PcmAudio([.. Enumerable.Repeat(0.25f, 8000)], 1, 8000);
        var audio = AudioCodec.Encode(tone, "ogg");
        ExternalAudioTests.WriteGroup(Path.Combine(game, "audiogroup1.dat"), audio);
        await File.WriteAllBytesAsync(Path.Combine(game, "tune.ogg"), audio, Token);
        var workspace = await session.Open();
        var link = workspace.Project!;
        foreach (var name in new[] { "snd_group", "snd_stream" }) workspace.Edit(new SetPropertyCommand("sounds", name, nameof(GameMakerSound.Volume), "0.5"));
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "added"));
        Assert.Equal(3, await link.SaveToProjectAsync(Token));
        Assert.Empty(link.UnsupportedEdits);
        foreach (var name in new[] { "snd_group", "snd_stream" }) Assert.NotEmpty(Directory.GetFiles(session.Fixture.Project, name + ".ogg", SearchOption.AllDirectories));
        workspace = await link.ReloadUtmtAsync(session.Service, discard: true, cancellationToken: Token);
        Assert.All(workspace.Data.Sounds.Where(s => s.Name.Content is "snd_group" or "snd_stream"), s => Assert.Equal(0.5f, s.Volume));
        Assert.Empty(await workspace.Project!.PendingAssetsAsync(Token));
    }

    [Fact]
    public async Task ReplacedGroupAudioIsInTheProjectWhenTheSyncEnds()
    {
        using var session = new Session();
        await AddOutsideSounds(session.Fixture.BaseFile);
        static byte[] Tone(float level) => AudioCodec.Encode(new PcmAudio([.. Enumerable.Repeat(level, 8000)], 1, 8000), "ogg");
        ExternalAudioTests.WriteGroup(Path.Combine(Path.GetDirectoryName(session.Fixture.BaseFile)!, "audiogroup1.dat"), Tone(0.25f));
        Directory.CreateDirectory(Path.GetDirectoryName(session.Output)!);
        ExternalAudioTests.WriteGroup(Path.Combine(Path.GetDirectoryName(session.Output)!, "audiogroup1.dat"), Tone(0.25f));
        var workspace = await session.Open();
        var link = workspace.Project!;
        var replaced = Tone(0.75f);
        workspace.Edit(new ReplaceAudioCommand("snd_group", replaced));
        Assert.True((await link.SyncAsync(new SavePipeline(session.Fixture.UserData), cancellationToken: Token)).Saved);
        Assert.False(link.HasPendingWrite);
        Assert.Equal(replaced, await File.ReadAllBytesAsync(Directory.GetFiles(link.Folder, "snd_group.ogg", SearchOption.AllDirectories).Single(), Token));

        // Somewhere else the replaced audio comes along, not the one of the game.
        await link.RelocateAsync(session.Fixture.Dir.File("moved/data.win"), RelocateMode.Copy, new SavePipeline(session.Fixture.UserData), Token);
        Assert.Empty(await link.PendingAssetsAsync(Token));
        Assert.Equal(replaced, workspace.ExternalAudio.Load(workspace.Data.Sounds.Single(s => s.Name.Content == "snd_group")));
    }

    private static async Task AddOutsideSounds(string file)
    {
#pragma warning disable CA2000 // the data model owns what is added to it
        using var data = await GameMakerIO.ReadAsync(file, cancellationToken: Token);
        var group = new GameMakerAudioGroup { Name = data.Strings.MakeString("ag_music"), Path = data.Strings.MakeString("audiogroup1.dat") };
        data.AudioGroups.Add(group);
        data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_group"), File = data.Strings.MakeString("snd_group.ogg"), Type = data.Strings.MakeString(".ogg"), AudioGroup = group, GroupID = 1, AudioID = 0, AudioLength = 1, Volume = 1, Flags = GameMakerSound.AudioEntryFlags.IsCompressed | GameMakerSound.AudioEntryFlags.Regular });
        data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_stream"), File = data.Strings.MakeString("tune.ogg"), Type = data.Strings.MakeString(".ogg"), AudioID = -1, AudioLength = 1, Volume = 1, Flags = GameMakerSound.AudioEntryFlags.Regular });
        TestData.Write(file, data);
#pragma warning restore CA2000
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASoundWithAMissingAudioGroupIsReported(bool compareAll)
    {
        using var session = new Session();
        await AddOutsideSounds(session.Fixture.BaseFile);
        var workspace = await session.Open();
        var link = workspace.Project!;
        Assert.Empty(await link.PendingAssetsAsync(Token));
        var sound = workspace.Data.Sounds.Single(s => s.Name.Content == "snd_group");
        if (compareAll) await workspace.ApplyBulkAsync(() => sound.Volume = 0.5f);
        else workspace.Edit(new SetPropertyCommand("sounds", "snd_group", nameof(GameMakerSound.Volume), "0.5"));
        Assert.Equal(0, await link.SaveToProjectAsync(Token));
        Assert.Contains(new UtmtAsset("Sound", "snd_group"), link.UnsupportedEdits);
    }
}
