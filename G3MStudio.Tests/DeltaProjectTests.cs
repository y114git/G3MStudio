using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class DeltaProjectTests
{
    private static string Code(GameMakerData data) => CodeText.Decompile(data, "gml_Script_probe");

    private static async Task<G3MProject> Project(ProjectLink link) => await G3MProjectService.OpenAsync(link.ProjectFile, null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task OnlyWhatChangedIsWrittenAndBuildingOverTheOriginalGivesTheMod()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var original = dir.File("original.win");
        File.Copy(path, original);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);

        // An untouched game gives an empty project in delta mode, based on the game's own file.
        Assert.True(link.IsDelta);
        var empty = await Project(link);
        Assert.Equal("delta", empty.Mode);
        Assert.Empty(empty.Resources);
        Assert.True(DeltaProject.HasOriginal(session.UserData, link.Record.Id));

        workspace.Edit(new RenameResourceCommand("objects", "obj_2", "obj_b"));
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);

        var project = await Project(link);
        Assert.Contains(project.Resources, r => r.Type == "GameObjects" && r.Name.StartsWith("obj_b", StringComparison.Ordinal));
        Assert.Contains(project.Resources, r => r.Type == "CodeEntries" && r.Name == "gml_Script_probe");
        Assert.DoesNotContain(project.Resources, r => r.Name.StartsWith("obj_1", StringComparison.Ordinal) || r.Name.StartsWith("obj_0", StringComparison.Ordinal));
        // The base stays the game's own file after a sync, so the mod builds over it.
        var originalIdentity = await DataFileIdentity.ComputeAsync(original, ct);
        Assert.Equal(originalIdentity.Md5, project.BaseFile.Md5, ignoreCase: true);

        var built = dir.File("built.win");
        G3MProjectService.Build(link.ProjectFile, original, built);
        using var data = await GameMakerIO.ReadAsync(built, cancellationToken: ct);
        Assert.NotNull(data.GameObjects.ByName("obj_b"));
        Assert.Null(data.GameObjects.ByName("obj_2"));
        Assert.NotNull(data.GameObjects.ByName("obj_1"));
        Assert.Contains("return 2", Code(data), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoringAnEmptyDeltaSnapshotRebuildsFromTheOriginal()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var workspace = await session.Open(path);
        var originalCode = Code(workspace.Data);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);
        var empty = await link.WithSnapshotsAsync(store => link.TakeSnapshot(store, store.List(), "Original"));

        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);
        var current = await link.WithSnapshotsAsync(store => link.ReadSnapshotState(store.List()));
        var changes = SnapshotStore.Differences(empty, current);
        Assert.Contains(changes, change => change.After?.Name == "gml_Script_probe");

        Assert.True(await link.RestoreSnapshotAsync(empty, current, changes, "Before restore"));
        Assert.True((await link.BringInFolderAsync(session.Pipeline, ct))?.Saved);
        using var restored = await GameMakerIO.ReadAsync(path, cancellationToken: ct);
        Assert.Equal(originalCode, Code(restored));
    }

    [Fact]
    public async Task ALostDataFileIsRebuiltFromTheKeptOriginalAndASharedProjectBuildsIntoAFreshGameFile()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var fresh = dir.File("teammate/data.win");
        Directory.CreateDirectory(dir.File("teammate"));
        File.Copy(path, fresh);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);
        var record = link.Record;
        session.Service.Close();

        // The data file is lost: the build starts from the kept original, not from a backup.
        File.Delete(path);
        await session.Service.Projects.RebuildAsync(record, cancellationToken: ct);
        using (var rebuilt = await GameMakerIO.ReadAsync(path, cancellationToken: ct))
            Assert.Contains("return 2", Code(rebuilt), StringComparison.Ordinal);

        // A teammate opens the shared folder on their own copy of the game: the copy is kept as the original and gets the changes.
        var other = new ProjectService(new UserData(dir.File("teammate-user")));
        var shared = other.Link(link.Folder, record.Name, await DataFileIdentity.ComputeAsync(fresh, ct));
        Assert.True(shared.Delta);
        Assert.True(other.NeedsOriginal(shared));
        await other.ApplyDeltaAsync(shared, ct);
        Assert.False(other.NeedsOriginal(shared));
        using var applied = await GameMakerIO.ReadAsync(fresh, cancellationToken: ct);
        Assert.Contains("return 2", Code(applied), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChangeThatNamesNoResourceIsFoundByComparingWithTheOriginal()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var original = dir.File("original.win");
        File.Copy(path, original);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);

        // A string edit names no resource: the whole write compares the model with the kept original.
        var index = workspace.Data.Strings.ToList().FindIndex(s => s?.Content == "obj_1");
        workspace.Edit(new EditStringCommand(index, "obj_renamed"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);

        var project = await Project(link);
        Assert.Contains(project.Resources, r => r.Type == "Strings");
        Assert.DoesNotContain(project.Resources, r => r.Name == "obj_0");
        var built = dir.File("built.win");
        G3MProjectService.Build(link.ProjectFile, original, built);
        using var data = await GameMakerIO.ReadAsync(built, cancellationToken: ct);
        Assert.Contains(data.Strings, s => s?.Content == "obj_renamed");
    }

    [Fact]
    public async Task AGameUpdateBecomesTheNewOriginalAndTheChangesAreBuiltOverIt()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);
        session.Service.Close();

        // The game is updated: a new object and another code text in the game's own file.
        using (var update = TestData.Create(4, true)) TestData.Write(path, update);
        var updated = await DataFileIdentity.ComputeAsync(path, ct);
        var again = await session.Open(path);
        Assert.True(again.Project!.DataFileChanged);

        // The merge compares changes with changes, so the game's untouched resources never land in the project.
        var plan = await again.Project.PlanMergeAsync(cancellationToken: ct);
        Assert.DoesNotContain(plan.Conflicts, c => c.Name == "obj_3");

        Assert.True((await again.Project.OverwriteDataFileAsync(session.Pipeline, ct)).Saved);
        var ported = await session.Open(path);
        Assert.NotNull(ported.Data.GameObjects.ByName("obj_3"));
        Assert.Contains("return 2", Code(ported.Data), StringComparison.Ordinal);
        var project = await G3MProjectService.OpenAsync(ported.Project!.ProjectFile, null, ct);
        Assert.Equal(updated.Md5, project.BaseFile.Md5, ignoreCase: true);
        Assert.DoesNotContain(project.Resources, r => r.Name == "obj_3");
    }

    [Fact]
    public async Task BringInFolderRebasesADeltaProjectOntoAnUpdatedGameFile()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, dir.File("projects"), cancellationToken: ct);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.True((await link.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);
        session.Service.Close();

        using (var update = TestData.Create(4, true)) TestData.Write(path, update);
        var updated = await DataFileIdentity.ComputeAsync(path, ct);
        var again = await session.Open(path);
        Assert.True(again.Project!.DataFileChanged);

        Assert.True((await again.Project.BringInFolderAsync(session.Pipeline, ct))!.Saved);
        var ported = await session.Open(path);
        Assert.False(ported.Project!.DataFileChanged);
        Assert.NotNull(ported.Data.GameObjects.ByName("obj_3"));
        Assert.Contains("return 2", Code(ported.Data), StringComparison.Ordinal);

        // A later full comparison compares against the updated game file, so obj_3 stays out of the mod.
        var index = ported.Data.Strings.ToList().FindIndex(s => s?.Content == "obj_1");
        ported.Edit(new EditStringCommand(index, "obj_renamed"));
        Assert.True((await ported.Project.SyncAsync(session.Pipeline, cancellationToken: ct)).Saved);
        var project = await Project(ported.Project);
        Assert.Equal(updated.Md5, project.BaseFile.Md5, ignoreCase: true);
        Assert.DoesNotContain(project.Resources, r => r.Name == "obj_3");
    }

    [Fact]
    public async Task AUtmtProjectConvertsToADeltaProject()
    {
        using var f = new UtmtImportTests.Fixture();
        var ct = TestContext.Current.CancellationToken;
        var report = await f.Importer.ImportAsync(f.Request(git: false) with { Delta = true }, cancellationToken: ct);

        var project = await G3MProjectService.OpenAsync(report.ProjectFile, null, ct);
        Assert.Equal("delta", project.Mode);
        Assert.Contains(project.OfType("Sprites"), r => r.Name == "mod_sprites");
        Assert.Contains(project.OfType("CodeEntries"), r => r.Name == "gml_Script_mod_scripts");
        Assert.DoesNotContain(project.Resources, r => r.Name == "obj_0");
        var baseIdentity = await DataFileIdentity.ComputeAsync(f.BaseFile, ct);
        Assert.Equal(baseIdentity.Md5, project.BaseFile.Md5, ignoreCase: true);
        var record = f.Projects.Registry.Find(await DataFileIdentity.ComputeAsync(report.DataFile, ct));
        Assert.True(record?.Delta);
        Assert.True(DeltaProject.HasOriginal(f.UserData, record!.Id));

        // Built over the game's own file, the changes give the same mod as the converted data file.
        var built = f.Dir.File("built.win");
        G3MProjectService.Build(report.ProjectFile, f.BaseFile, built);
        using var data = await GameMakerIO.ReadAsync(built, cancellationToken: ct);
        Assert.Contains(data.Sprites, s => s.Name.Content == "mod_sprites");
        Assert.Contains(data.GameObjects, s => s.Name.Content == "obj_0");
    }

    [Fact]
    public async Task AGameWithAnAudioGroupFileConvertsToDeltaWithNoDifference()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(dir.File("game"));
        var path = dir.File("game/data.win");
#pragma warning disable CA2000 // the data model owns what is added to it
        using (var data = TestData.Create(1))
        {
            data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("audiogroup_default"), Path = data.Strings.MakeString("") });
            data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("ag_music"), Path = data.Strings.MakeString("audiogroup1.dat") });
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_ext"), AudioGroup = data.AudioGroups[1], AudioID = 0, AudioLength = 1 });
            TestData.Write(path, data);
        }
#pragma warning restore CA2000

        ExternalAudioTests.WriteGroup(dir.File("game/audiogroup1.dat"), [1, 2, 3, 4]);
        var session = new ProjectMergeTests.Session(dir);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableAsync(workspace, dir.File("projects"), cancellationToken: ct);
        Assert.Equal(0, await link.ConvertToDeltaAsync(path, session.Pipeline, ct));
        Assert.True(link.IsDelta);
    }

    [Fact]
    public async Task AFullProjectConvertsToDeltaAndBackKeepingTheMod()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var session = new ProjectMergeTests.Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var original = dir.File("original.win");
        File.Copy(path, original);
        var workspace = await session.Open(path);
        var link = await session.Service.Projects.EnableAsync(workspace, dir.File("projects"), cancellationToken: ct);
        Directory.CreateDirectory(Path.Combine(link.Folder, ".git"));
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        workspace.Edit(new RenameResourceCommand("objects", "obj_2", "obj_b"));

        // Unsynced edits are synced first; only the changes stay in the folder, and the Git folder is left alone.
        Assert.Equal(0, await link.ConvertToDeltaAsync(original, session.Pipeline, ct));
        var delta = await Project(link);
        Assert.True(link.IsDelta);
        Assert.Equal("delta", delta.Mode);
        Assert.Contains(delta.Resources, r => r.Type == "CodeEntries" && r.Name == "gml_Script_probe");
        Assert.DoesNotContain(delta.Resources, r => r.Name.StartsWith("obj_0", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(link.Folder, ".convert-new")) || Directory.Exists(Path.Combine(link.Folder, ".convert-old")));
        Assert.True(Directory.Exists(Path.Combine(link.Folder, ".git")));
        Assert.True(DeltaProject.HasOriginal(session.UserData, link.Record.Id));
        var built = dir.File("built.win");
        G3MProjectService.Build(link.ProjectFile, original, built);
        using (var data = await GameMakerIO.ReadAsync(built, cancellationToken: ct))
        {
            Assert.Contains("return 2", Code(data), StringComparison.Ordinal);
            Assert.NotNull(data.GameObjects.ByName("obj_b"));
            Assert.Null(data.GameObjects.ByName("obj_2"));
        }

        // Back to full: every resource is in the folder again and the kept original is gone.
        await link.ConvertToFullAsync(session.Pipeline, ct);
        var full = await Project(link);
        Assert.False(link.IsDelta);
        Assert.Equal("full", full.Mode);
        Assert.Contains(full.Resources, r => r.Name.StartsWith("obj_0", StringComparison.Ordinal));
        Assert.False(DeltaProject.HasOriginal(session.UserData, link.Record.Id));
        Assert.False(session.Service.Projects.Registry.Get(link.Record.Id)!.Delta);
    }
}
