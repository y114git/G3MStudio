using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ProjectTests
{
    private sealed class Session(TempDir dir)
    {
        public UserData UserData { get; } = new(dir.File("user"));

        public WorkspaceService Service { get; private set; } = null!;

        public string Root => dir.File("projects");

        public SavePipeline Pipeline => new(UserData);

        public async Task<Workspace> Open(string path)
        {
            Service?.Close();
            Service = new WorkspaceService(UserData, RecentFiles.Load(UserData));
            return await Service.OpenAsync(path);
        }

        public async Task<(Workspace Workspace, ProjectLink Link)> Enabled(string path)
        {
            var workspace = await Open(path);
            var link = await Service.Projects.EnableAsync(workspace, Root, remember: true);
            return (workspace, link);
        }
    }

    private static EditCodeCommand Code(string text) => new("gml_Script_probe", text);

    private static string Gml(ProjectLink link) => File.ReadAllText(Path.Combine(link.Folder, "code", "gml_Script_probe", "gml_Script_probe.gml"));

    private static Task<G3MProject> OpenProject(ProjectLink link) => G3MProjectService.OpenAsync(link.ProjectFile);

    [Fact]
    public async Task EnableExportsEveryResourceInTheBackgroundAndQueuesEditsMadeMeanwhile()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var workspace = await session.Open(path);
        var counts = new System.Collections.Concurrent.ConcurrentQueue<BatchProgress>(); // reports arrive from parallel workers
        using var held = new ManualResetEventSlim(); // keeps the export running until the edits below are made, however fast the machine is
        Assert.True(session.Service.Projects.Registry.NeedsLocationQuestion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Service.Projects.EnableAsync(workspace, cancellationToken: TestContext.Current.CancellationToken));

#pragma warning disable CA2025 // awaited below, before the workspace goes
        var enabling = session.Service.Projects.EnableAsync(workspace, session.Root, remember: true, new SyncProgress<BatchProgress>(c =>
        {
            counts.Enqueue(c);
            held.Wait(TimeSpan.FromSeconds(30));
        }), cancellationToken: TestContext.Current.CancellationToken);
#pragma warning restore CA2025
        Assert.False(workspace.Edit(Code("return 5;")));
        Assert.False(workspace.Edit(new RenameResourceCommand("objects", "obj_9", "x")));
        Assert.Empty(workspace.History.Items);
        var failed = new List<EditCommand>();
        workspace.QueuedEditFailed += (c, _) => failed.Add(c);
        held.Set();
        var link = await enabling;

        Assert.Same(link, workspace.Project);
        Assert.Single(workspace.History.Items);
        Assert.Single(failed);
        Assert.Equal(ProjectState.NotSynced, link.State);
        var project = await OpenProject(link);
        Assert.Equal("full", project.Mode);
        Assert.Equal(path, Path.GetFullPath(path));
        Assert.Contains(project.Resources, r => r.Type == "CodeEntries" && r.Name == "gml_Script_probe");
        Assert.Equal(3, project.OfType("GameObjects").Count());
        Assert.StartsWith(session.Root, link.Folder, StringComparison.Ordinal);
        Assert.False(session.Service.Projects.Registry.NeedsLocationQuestion);
        Assert.Equal(session.Root, session.Service.Projects.Registry.RememberedRoot);
        Assert.Contains("return 1", Gml(link), StringComparison.Ordinal);
        Assert.NotEmpty(counts);
        Assert.Contains(counts, c => c.Total > 0 && c.Done == c.Total); // reports from parallel workers and phases arrive in no fixed order
    }

    [Fact]
    public async Task CancellingTheFirstExportRemovesTheProjectAndLetsEditsRunAgain()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var workspace = await session.Open(TestData.WriteSample(dir, objects: 3, withCode: true));
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.Service.Projects.EnableAsync(
            workspace, session.Root, progress: new SyncProgress<BatchProgress>(_ => cancel.Cancel()), cancellationToken: cancel.Token));

        Assert.Null(workspace.Project);
        Assert.Empty(session.Service.Projects.Registry.Projects);
        Assert.Empty(Directory.GetFileSystemEntries(session.Root));
        Assert.True(workspace.Edit(Code("return 7;")));
    }

    [Fact]
    public async Task AutosaveWritesOnlyTheChangedResourcesAndKeepsTheProjectFileInStep()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, objects: 3, withCode: true));
        var room = Path.Combine(link.Folder, "rooms", "room0", "room.json");
        File.SetLastWriteTimeUtc(room, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var before = await OpenProject(link);

        workspace.Edit(Code("return 2;"));
        Assert.True(link.HasPendingWrite);
        var written = await link.SaveToProjectAsync(TestContext.Current.CancellationToken);

        Assert.InRange(written, 1, 4);
        Assert.False(link.HasPendingWrite);
        Assert.Contains("return 2", Gml(link), StringComparison.Ordinal);
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(room));
        var after = await OpenProject(link);
        Assert.Equal(before.Resources.Count, after.Resources.Count);
        Assert.NotEqual(before.Find("code/gml_Script_probe").Hash, after.Find("code/gml_Script_probe").Hash);
        Assert.Equal(before.Find("rooms/room0").Hash, after.Find("rooms/room0").Hash);

        // The written project is what a fresh export of the model gives.
        using var fresh = new TempDir();
        var export = G3MProjectService.Export(workspace.Data, fresh.File("p"), null, new G3MProjectOptions { Name = link.Record.Name }, cancellationToken: TestContext.Current.CancellationToken);
        var reference = await G3MProjectService.OpenAsync(export.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.All(reference.Resources, r => Assert.Equal(r.Hash, after.Find(r.Path)?.Hash));
        Assert.Empty(Directory.GetDirectories(link.Folder, ".staging-*"));
    }

    [Fact]
    public async Task AProjectFileHeldForAMomentIsWrittenOnceItIsFree()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file does not stop its replacement
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, objects: 1, withCode: true));
        workspace.Edit(Code("return 2;"));
        var scanner = new FileStream(link.ProjectFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        var saving = link.SaveToProjectAsync(TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(saving.IsCompleted);
        await scanner.DisposeAsync();
        Assert.NotEqual(0, await saving);
        Assert.Equal("return 2;", Gml(link).Trim());
        Assert.False(link.HasPendingWrite);
    }

    [Fact]
    public async Task NewAndDeletedResourcesReachTheProjectWithTheAudioNumbersOfTheOtherSounds()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, objects: 1, withCode: true));
        foreach (var name in new[] { "snd_a", "snd_b", "snd_c" }) workspace.Edit(new ResourceListCommand("sounds", ResourceListCommand.New, name));
        await link.SaveToProjectAsync(TestContext.Current.CancellationToken);
        Assert.Contains((await OpenProject(link)).OfType("Sounds"), r => r.Name.StartsWith("snd_c", StringComparison.Ordinal));

        workspace.Edit(new ResourceListCommand("sounds", ResourceListCommand.Delete, "snd_a"));
        await link.SaveToProjectAsync(TestContext.Current.CancellationToken);
        workspace.Edit(new ResourceListCommand("scripts", ResourceListCommand.New, "scr_listed")); // written by name: the script and its code entry
        await link.SaveToProjectAsync(TestContext.Current.CancellationToken);

        // The project equals a fresh export: snd_a is gone, and snd_b and snd_c carry their new audio numbers
        var after = await OpenProject(link);
        using var fresh = new TempDir();
        var reference = await G3MProjectService.OpenAsync(G3MProjectService.Export(workspace.Data, fresh.File("p"), null, new G3MProjectOptions { Name = link.Record.Name }, cancellationToken: TestContext.Current.CancellationToken).Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(reference.Resources.Count, after.Resources.Count);
        Assert.All(reference.Resources, r => Assert.Equal(r.Hash, after.Find(r.Path)?.Hash));
    }

    [Fact]
    public async Task ARenameRefreshesTheProjectAndRemovesTheOldResourceFolders()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, objects: 3, withCode: true));
        var room = Path.Combine(link.Folder, "rooms", "room0", "room.json");
        File.SetLastWriteTimeUtc(room, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        workspace.Edit(new RenameResourceCommand("objects", "obj_0", "obj_a"));
        var written = await link.SaveToProjectAsync(TestContext.Current.CancellationToken);

        Assert.True(written >= 1);
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(room));
        var project = await OpenProject(link);
        Assert.Contains(project.OfType("GameObjects"), r => r.Name.StartsWith("obj_a", StringComparison.Ordinal));
        Assert.DoesNotContain(project.OfType("GameObjects"), r => r.Name.StartsWith("obj_0", StringComparison.Ordinal));
        Assert.Empty(Directory.GetDirectories(Path.Combine(link.Folder, "objects"), "obj_0*"));
        Assert.Contains("obj_a", project.ResourceOrder["GameObjects"]);
    }

    [Fact]
    public async Task ARenameWritesOnlyTheRenamedAndReferencingResourcesAndEqualsAFreshExport()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        using (var data = TestData.Create(3, withCode: true))
        {
            data.Rooms[0].GameObjects.Add(new GameMakerRoom.GameObject { ObjectDefinition = data.GameObjects.ByName("obj_0") });
            TestData.Write(dir.File("data.win"), data);
        }

        var (workspace, link) = await session.Enabled(dir.File("data.win"));
        workspace.Edit(Code("return obj_0;"));
        await link.SaveToProjectAsync(TestContext.Current.CancellationToken);
        var other = Directory.GetDirectories(Path.Combine(link.Folder, "objects"), "obj_1*").Single();
        foreach (var file in Directory.EnumerateFiles(other)) File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var before = await OpenProject(link);

        workspace.Edit(new RenameResourceCommand("objects", "obj_0", "obj_a"));
        var written = await link.SaveToProjectAsync(TestContext.Current.CancellationToken);

        Assert.InRange(written, 3, before.Resources.Count - 3);
        var after = await OpenProject(link);
        Assert.NotEqual(before.Find("rooms/room0").Hash, after.Find("rooms/room0").Hash);
        Assert.NotEqual(before.Find("code/gml_Script_probe").Hash, after.Find("code/gml_Script_probe").Hash);
        Assert.Contains("obj_a", (await File.ReadAllTextAsync(Path.Combine(link.Folder, "rooms", "room0", "room.json"), TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        Assert.All(Directory.EnumerateFiles(other), f => Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(f)));
        using var fresh = new TempDir();
        var reference = await G3MProjectService.OpenAsync(G3MProjectService.Export(workspace.Data, fresh.File("p"), null, new G3MProjectOptions { Name = link.Record.Name }, cancellationToken: TestContext.Current.CancellationToken).Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(reference.Resources.Count, after.Resources.Count);
        Assert.All(reference.Resources, r => Assert.Equal(r.Hash, after.Find(r.Path)?.Hash));

        workspace.Undo();
        await link.SaveToProjectAsync(TestContext.Current.CancellationToken);
        var undone = await OpenProject(link);
        Assert.Equal(before.Resources.Count, undone.Resources.Count);
        Assert.All(before.Resources, r => Assert.Equal(r.Hash, undone.Find(r.Path)?.Hash));
    }

    [Fact]
    public async Task SyncWritesTheDataFileAndTakesAContentAddressedSnapshotEachTime()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var (workspace, link) = await session.Enabled(path);

        workspace.Edit(Code("return 2;"));
        Assert.Equal(1, link.NotSynced);
        var first = await link.SyncAsync(session.Pipeline, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(first.Saved);
        Assert.Equal(ProjectState.Synced, link.State);
        var store = link.Snapshots;
        var snapshots = store.List();
        Assert.Single(snapshots);
        var project = await OpenProject(link);
        Assert.Equal(workspace.Identity.Md5, project.BaseFile.Md5);
        Assert.Equal(workspace.Identity, link.Record.Synced);
        var blobs = Directory.GetDirectories(Path.Combine(dir.File("user"), "projects", link.Record.Id, "objects")).Length;
        Assert.Equal(project.Resources.Select(r => r.Hash).Distinct().Count(), blobs);

        workspace.Edit(Code("return 3;"));
        await link.SyncAsync(session.Pipeline, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, store.List().Count);
        var blobsAfter = Directory.GetDirectories(Path.Combine(dir.File("user"), "projects", link.Record.Id, "objects")).Length;
        Assert.InRange(blobsAfter - blobs, 1, 4);

        var changed = SnapshotStore.Compare(store.List()[0], await OpenProject(link));
        Assert.Contains("code/gml_Script_probe", changed);
        Assert.DoesNotContain("rooms/room0", changed);
        var before = store.List()[0];
        var current = await link.WithSnapshotsAsync(s => link.ReadSnapshotState(s.List()));
        Assert.True(await link.RestoreSnapshotAsync(before, current, SnapshotStore.Differences(before, current), "Before restore"));
        Assert.Contains("return 2", Gml(link), StringComparison.Ordinal);
        var undo = Assert.Single(store.List(), s => s.Named);
        Assert.True(await link.FolderMayHaveChangedAsync(TestContext.Current.CancellationToken));
        Assert.True(await link.FolderChangedAsync(TestContext.Current.CancellationToken));
        Assert.True((await link.BringInFolderAsync(session.Pipeline, TestContext.Current.CancellationToken))?.Saved);
        Assert.False(await link.FolderChangedAsync(TestContext.Current.CancellationToken));
        current = await link.WithSnapshotsAsync(s => link.ReadSnapshotState(s.List()));
        Assert.True(await link.RestoreSnapshotAsync(undo, current, SnapshotStore.Differences(undo, current), "Before restore"));
        Assert.Contains("return 3", Gml(link), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReopenedDataFileFindsItsProjectByPathAndByIdentityAndSeesExternalChanges()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var (workspace, link) = await session.Enabled(path);
        workspace.Edit(Code("return 2;"));
        await link.SyncAsync(session.Pipeline, cancellationToken: TestContext.Current.CancellationToken);
        workspace.Edit(Code("return 3;"));
        session.Service.Close();

        var again = await session.Open(path);
        Assert.NotNull(again.Project);
        Assert.False(again.Project.DataFileChanged);
        Assert.Equal(1, again.RecoveredEdits);
        Assert.True(again.Project.HasPendingWrite);
        Assert.Equal(link.Folder, again.Project.Folder);

        // A copy of the synced file at another path is the same game: the project follows it.
        session.Service.Close();
        var copy = dir.File("copy.win");
        File.Copy(path, copy);
        var other = await session.Open(copy);
        Assert.Equal(link.Folder, other.Project?.Folder);
        Assert.Equal(Path.GetFullPath(copy), other.Project!.Record.Synced.Path);

        // Patched by another tool: the file no longer matches the last sync.
        session.Service.Close();
        using (var patched = TestData.Create(5, withCode: true)) TestData.Write(copy, patched);
        var changed = await session.Open(copy);
        Assert.NotNull(changed.Project);
        Assert.True(changed.Project.DataFileChanged);
        Assert.Equal(ProjectState.DataFileChanged, changed.Project.State);
    }

    [Fact]
    public async Task AnAutosyncThatFindsTheFileChangedAsksNothingAndWaits()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 2, withCode: true);
        var (workspace, link) = await session.Enabled(path);
        var asked = 0;
        workspace.ConfirmOverwriteChanged = () => { asked++; return Task.FromResult(false); };
        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, Trigger.AfterDelay, 5));
        workspace.Edit(Code("return 7;"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(1)); // another program wrote the file

        await link.TickAsync(DateTimeOffset.Now.AddSeconds(2), session.Pipeline);
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(8), session.Pipeline);
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(30), session.Pipeline);

        Assert.Equal(0, asked);
        Assert.True(link.DataFileChanged);
        Assert.Equal(ProjectState.DataFileChanged, link.State);
    }

    [Fact]
    public async Task AutosaveAndAutosyncAreSeparateSettingsWithTheirOwnTriggers()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, objects: 2, withCode: true));

        workspace.Edit(Code("return 2;"));
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(1), session.Pipeline);
        Assert.True(link.HasPendingWrite);
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(3), session.Pipeline);
        Assert.False(link.HasPendingWrite);
        Assert.Equal(1, link.NotSynced);

        // Default autosync is On Save: Save writes the project and the data file.
        workspace.Edit(Code("return 3;"));
        Assert.True((await link.SaveAsync(session.Pipeline, cancellationToken: TestContext.Current.CancellationToken))!.Saved);
        Assert.Equal(0, link.NotSynced);

        link.UpdateSettings(new ProjectSettings(Trigger.OnSave, 2, Trigger.Off, 30));
        workspace.Edit(Code("return 4;"));
        Assert.Null(await link.SaveAsync(session.Pipeline, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(link.HasPendingWrite);
        Assert.Equal(1, link.NotSynced);
        Assert.Equal(ProjectState.NotSynced, link.State);
        await link.TickAsync(DateTimeOffset.Now.AddMinutes(10), session.Pipeline);
        Assert.Equal(1, link.NotSynced);

        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, Trigger.OnFocusLoss, 30));
        workspace.Edit(Code("return 5;"));
        await link.TickAsync(DateTimeOffset.Now.AddMinutes(10), session.Pipeline);
        Assert.True(link.HasPendingWrite);
        await link.FocusLostAsync(session.Pipeline);
        Assert.Equal(0, link.NotSynced);
        Assert.False(link.HasPendingWrite);

        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, Trigger.AfterDelay, 5));
        workspace.Edit(Code("return 6;"));
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(2), session.Pipeline);
        Assert.Equal(1, link.NotSynced);
        await link.TickAsync(DateTimeOffset.Now.AddSeconds(8), session.Pipeline);
        Assert.Equal(0, link.NotSynced);
        Assert.Equal(workspace.Identity, link.Record.Synced);
        Assert.Equal(link.Record, session.Service.Projects.Registry.Get(link.Record.Id));
    }

    [Fact]
    public async Task ALockedDataFileIsReportedByAutosyncAndRetriedAfterAPause()
    {
        if (!OperatingSystem.IsWindows()) return; // needs a lock on the data file
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 2, withCode: true);
        var (workspace, link) = await session.Enabled(path);
        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, Trigger.AfterDelay, 5));
        workspace.Edit(Code("return 7;"));
        var now = DateTimeOffset.Now.AddSeconds(10);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => link.TickAsync(now, session.Pipeline));
            await link.TickAsync(now.AddSeconds(1), session.Pipeline); // inside the pause: nothing is tried, nothing is reported
        }

        await link.TickAsync(now.AddMinutes(10), session.Pipeline);
        Assert.Equal(0, link.NotSynced);
    }

    [Theory]
    [InlineData(RelocateMode.Move)]
    [InlineData(RelocateMode.Copy)]
    [InlineData(RelocateMode.Recreate)]
    public async Task ChangingTheDataFileLocationSyncsFirstThenMovesCopiesOrRecreates(RelocateMode mode)
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var (workspace, link) = await session.Enabled(path);
        workspace.Edit(Code("return 9;"));
        workspace.Nicknames.Set("objects:obj_0", "Hero");
        workspace.Locks.Set("objects:obj_1", true);
        var target = dir.File(Path.Combine("elsewhere", "game.win"));

        await link.RelocateAsync(target, mode, session.Pipeline, TestContext.Current.CancellationToken);

        // The per-file stores follow the file, and the open workspace writes to the new place.
        Assert.Equal("Hero", new Nicknames(session.UserData, target).Of("objects:obj_0"));
        Assert.True(new ResourceLocks(session.UserData, target).IsLocked("objects:obj_1"));
        workspace.Nicknames.Set("objects:obj_0", "Hero 2");
        Assert.Equal("Hero 2", new Nicknames(session.UserData, target).Of("objects:obj_0"));

        Assert.Equal(Path.GetFullPath(target), workspace.Path);
        Assert.Equal(mode != RelocateMode.Move, File.Exists(path));
        Assert.Equal(0, link.NotSynced);
        Assert.Equal(Path.GetFullPath(target), link.Record.Synced.Path);
        using (var moved = (await GameMakerIO.ReadAsync(File.OpenRead(target), cancellationToken: TestContext.Current.CancellationToken))) Assert.Contains("return 9", CodeText.Decompile(moved, "gml_Script_probe"), StringComparison.Ordinal);
        if (mode == RelocateMode.Recreate) Assert.Contains("return 9", (await File.ReadAllTextAsync(Path.Combine(link.Folder, "code", "gml_Script_probe", "gml_Script_probe.gml"), TestContext.Current.CancellationToken)), StringComparison.Ordinal);

        // Nothing relies on the old location: edits journal under the new path and the project is found there.
        workspace.Edit(Code("return 10;"));
        session.Service.Close();
        var again = await session.Open(target);
        Assert.Equal(1, again.RecoveredEdits);
        Assert.Equal(link.Folder, again.Project?.Folder);
        await Assert.ThrowsAsync<IOException>(() => again.Project!.RelocateAsync(target, RelocateMode.Copy, session.Pipeline, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AProjectInTheParentFolderIsOfferedOnlyWhenItWasMadeForTheDataFile()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(dir.File("build"));
        var otherGame = await session.Open(TestData.WriteSample(dir, "other.win", objects: 5));
        var other = (await session.Service.Projects.EnableAsync(otherGame, dir.File("projects-other"), cancellationToken: ct)).ProjectFile;
        var game = TestData.WriteSample(dir, "data.win", objects: 3);
        File.Move(game, dir.File("build/data.win"));
        var workspace = await session.Open(dir.File("build/data.win"));
        var made = (await session.Service.Projects.EnableAsync(workspace, dir.File("projects-made"), cancellationToken: ct)).ProjectFile;
        session.Service.Projects.Disable(workspace);
        foreach (var record in session.Service.Projects.Registry.Projects.ToList()) session.Service.Projects.Registry.Remove(record.Id); // as on another computer: nothing is registered

        File.Copy(other, dir.File("unrelated.g3mproj"));
        Assert.Null(await session.Service.Projects.FindClosedAsync(workspace, ct)); // another game's project in the parent folder is not offered
        File.Copy(made, dir.File("made.g3mproj"));
        Assert.Equal(dir.File("made.g3mproj"), await session.Service.Projects.FindClosedAsync(workspace, ct)); // its base file has the name of the data file
    }

    [Fact]
    public async Task DisableKeepsTheProjectArchivedOrDeletesItAndTheOfferComesOnce()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var path = TestData.WriteSample(dir, withCode: true);
        var workspace = await session.Open(path);
        Assert.True(session.Service.Projects.ShouldOffer(workspace));
        Assert.False(session.Service.Projects.ShouldOffer(workspace));
        var link = await session.Service.Projects.EnableAsync(workspace, session.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(session.Service.Projects.ShouldOffer(workspace));

        session.Service.Projects.Disable(workspace);
        Assert.Null(workspace.Project);
        Assert.True(Directory.Exists(link.Folder));
        Assert.True(session.Service.Projects.Registry.Get(link.Record.Id)!.Archived);
        Assert.Null(session.Service.Projects.Registry.Find(workspace.Identity));
        session.Service.Close();
        Assert.Null((await session.Open(path)).Project);

        var second = await session.Service.Projects.EnableAsync(session.Service.Current!, session.Root, cancellationToken: TestContext.Current.CancellationToken);
        await session.Service.Projects.DisableAndDeleteAsync(session.Service.Current!);
        Assert.False(Directory.Exists(second.Folder));
        Assert.Null(session.Service.Projects.Registry.Get(second.Record.Id));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ClosingAProjectWorkspaceSavesToTheProjectFirstAndPromptsWithSync()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (workspace, link) = await session.Enabled(TestData.WriteSample(dir, withCode: true));
        workspace.Edit(Code("return 8;"));
        ClosePrompt? asked = null;

        Assert.False(await CloseGuard.ConfirmAsync(workspace, p => { asked = p; return Task.FromResult(CloseChoice.Cancel); }, _ => Task.FromResult(true)));
        Assert.True(asked!.ProjectMode);
        Assert.False(link.HasPendingWrite);
        Assert.Contains("return 8", Gml(link), StringComparison.Ordinal);
        Assert.True(await CloseGuard.ConfirmAsync(workspace, _ => Task.FromResult(CloseChoice.Save), async w => (await w.Project!.SyncAsync(session.Pipeline)).Saved));
        Assert.Equal(0, link.NotSynced);
    }

    [Fact]
    public async Task AProjectFileThatCannotBeReadDoesNotKeepTheAppOpen()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var workspace = await session.Open(TestData.WriteSample(dir, objects: 2, withCode: true));
        var link = await session.Service.Projects.EnableDeltaAsync(workspace, null, session.Root, cancellationToken: TestContext.Current.CancellationToken);
        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, Trigger.Off, 30));
        workspace.Edit(new EditStringCommand(0, "changed")); // names no resources, so the next write reads the project file
        await File.WriteAllTextAsync(link.ProjectFile, "{", TestContext.Current.CancellationToken);

        Assert.True(await CloseGuard.ConfirmAsync(workspace, _ => Task.FromResult(CloseChoice.DoItLater), _ => Task.FromResult(true)));
        session.Service.Close();
    }

    [Fact]
    public async Task TheRegistrySurvivesARestartAndADamagedFileReadsAsEmpty()
    {
        using var dir = new TempDir();
        var session = new Session(dir);
        var (_, link) = await session.Enabled(TestData.WriteSample(dir, withCode: true));
        var loaded = ProjectRegistry.Load(session.UserData);
        Assert.Equal(link.Record, loaded.Get(link.Record.Id));
        Assert.Equal(session.Root, loaded.RememberedRoot);

        Directory.Delete(session.Root, true);
        Assert.True(ProjectRegistry.Load(session.UserData).NeedsLocationQuestion);
        await File.WriteAllTextAsync(session.UserData.Combine("projects.json"), "{ broken", TestContext.Current.CancellationToken);
        Assert.Empty(ProjectRegistry.Load(session.UserData).Projects);
    }
    [Theory]
    [InlineData("My Game.", "My_Game")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.win", "_nul.win")]
    [InlineData("data.win", "data.win")]
    [InlineData("", "project")]
    public void AProjectFolderNameIsSafeOnEverySystem(string name, string expected) => Assert.Equal(expected, ProjectService.SafeName(name));

    [Fact]
    public void AVeryLongNameIsCutShort() => Assert.True(ProjectService.SafeName(new string('a', 200)).Length <= 60);
}
