using System.IO.Compression;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

public sealed class ArchiveDocumentTests
{
    private static readonly string[] Names = ["obj_one", "obj_two"];

    [Fact]
    public Task RecentReopensTheEntryWithoutItsPasswordAndSavesBackTwice() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("game.zip");
        var data = TestData.WriteSample(dir, objects: 1);
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            await archive.CreateEntryFromFileAsync(data, "bin/data.win", TestContext.Current.CancellationToken);
            archive.CreateEntry("keep.txt");
        }

        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip + "(test/word)/bin/data.win");
            var recent = Path.Join(zip, "bin", "data.win");
            var service = window.Workspaces;
            Assert.Equal(recent, service.Settings.Current.LastSession?.Path);
            Assert.NotNull(service.Recent.Find(recent));
            service.Close();
            Assert.True(await window.OpenRememberedAsync(recent, 0, null));
            var workspace = service.Current!;
            var name = "obj_0";
            foreach (var next in Names)
            {
                workspace.History.Execute(new RenameResourceCommand("objects", name, next));
                Assert.True((await workspace.SaveAsync(new SavePipeline(service.UserData), cancellationToken: TestContext.Current.CancellationToken)).Saved);
                name = next;
            }
            service.Close();
            await window.OpenAsync(zip);
            Assert.Equal(name, service.Current!.Data.GameObjects[0].Name.Content);
            await using var saved = await ZipFile.OpenReadAsync(zip, TestContext.Current.CancellationToken);
            Assert.NotNull(saved.GetEntry("keep.txt"));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    private static void Encrypt(string zip, string data, string password)
    {
        using var stream = File.Create(zip);
        using var archive = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(stream) { Password = password };
        archive.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("data.win"));
        using var source = File.OpenRead(data);
        source.CopyTo(archive);
    }

    [Fact]
    public Task AnEncryptedZipOpensWithoutKeepingItsPasswordInTheSessionFile() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("locked.zip");
        var word = Guid.NewGuid().ToString("N");
        Encrypt(zip, TestData.WriteSample(dir, objects: 1), word);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync($"{zip}({word})/data.win");
            Assert.Single(window.Workspaces.Current!.Data.GameObjects);
            Assert.Equal(Path.Join(zip, "data.win"), window.Workspaces.Settings.Current.LastSession?.Path);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task UnsavedEditsOfAnArchiveEntryComeBackUnlessTheArchiveChanged() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("locked.zip");
        var word = Guid.NewGuid().ToString("N");
        Encrypt(zip, TestData.WriteSample(dir, objects: 1), word);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            var service = window.Workspaces;
            await window.OpenAsync($"{zip}({word})/data.win");
            var local = service.Current!.Path;
            Assert.DoesNotContain(word, local, StringComparison.Ordinal);

            // Reopening in the same window keeps the extracted file the new document reads.
            await window.OpenAsync($"{zip}({word})/data.win", askAboutUnsaved: false);
            Assert.True(File.Exists(local));
            service.Current!.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));

            // Another window has the journal: the entry does not open there and its file is left alone.
            var identity = service.Current.Identity;
            service.Close();
            Assert.False(File.Exists(local));
            using (Journal.Open(service.UserData, identity with { Md5 = "" }).Journal)
            {
                await window.OpenAsync($"{zip}({word})/data.win");
                Assert.Null(service.Current);
            }
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task TheJournalOfAnArchiveEntryReplaysOnTheSameArchiveOnly() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 1), "data.win", TestContext.Current.CancellationToken);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            var service = window.Workspaces;
            await window.OpenAsync(zip);
            var local = service.Current!.Path;
            service.Current.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));

            // A save that cannot reach the archive keeps the edits, and so does the end of the app.
            File.Move(zip, zip + ".away");
            Assert.False((await service.Current.SaveAsync(new SavePipeline(service.UserData), cancellationToken: TestContext.Current.CancellationToken)).Saved);
            service.Close();
            File.Move(zip + ".away", zip);
            await window.OpenAsync(zip);
            Assert.Equal(local, service.Current!.Path);
            Assert.Equal(1, service.Current.RecoveredEdits);

            service.Close();
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Update, TestContext.Current.CancellationToken))
            {
                archive.GetEntry("data.win")!.Delete();
                await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 2), "data.win", TestContext.Current.CancellationToken);
            }

            await window.OpenAsync(zip);
            Assert.Equal(0, service.Current!.RecoveredEdits);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task AChangedArchiveIsOverwrittenOnlyWhenTheUserSaysSo() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 1), "data.win", TestContext.Current.CancellationToken);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip);
            var workspace = window.Workspaces.Current!;
            var pipeline = new SavePipeline(window.Workspaces.UserData);
            workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Update, TestContext.Current.CancellationToken))
                archive.CreateEntry("added.txt");
            File.SetLastWriteTimeUtc(zip, File.GetLastWriteTimeUtc(zip).AddMinutes(-1));

            var unattended = await workspace.SaveUnattendedAsync(pipeline, TestContext.Current.CancellationToken);
            Assert.Equal(SaveFailure.ChangedOnDisk, unattended.Failure);
            Assert.True(workspace.IsDirty);

            workspace.ConfirmOverwriteChanged = () => Task.FromResult(true);
            Assert.True((await workspace.SaveAsync(pipeline, cancellationToken: TestContext.Current.CancellationToken)).Saved);
            await using var saved = await ZipFile.OpenReadAsync(zip, TestContext.Current.CancellationToken);
            Assert.NotNull(saved.GetEntry("added.txt"));
            Assert.NotEqual(0, saved.GetEntry("data.win")!.Length);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task AnArchiveThatCannotBeWrittenIsLeftAloneAndTheMessageNamesSaveAs() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var word = Guid.NewGuid().ToString("N");
        var zip = dir.File("locked.zip");
        Encrypt(zip, TestData.WriteSample(dir, objects: 1), word);
        var tar = dir.File("game.tar");
        await using (var writer = new System.Formats.Tar.TarWriter(File.Create(tar)))
            await writer.WriteEntryAsync(TestData.WriteSample(dir, objects: 1), "data.win", TestContext.Current.CancellationToken);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            foreach (var (archive, path) in new[] { (zip, $"{zip}({word})/data.win"), (tar, tar) })
            {
                var before = await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken);
                await window.OpenAsync(path, askAboutUnsaved: false);
                var workspace = window.Workspaces.Current!;
                workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
                var result = await workspace.SaveAsync(new SavePipeline(window.Workspaces.UserData), cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(Loc.Current.Format("app.archiveReadOnly", ("name", Path.GetFileName(archive))), result.Message);
                Assert.True(workspace.IsDirty);
                Assert.Equal(before, await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken));
                workspace.DiscardJournal();
            }
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });


    [Fact]
    public Task SavingWritesBackEveryFileOfTheEntryThatChangedOrWasAdded() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("game.zip");
        var token = TestContext.Current.CancellationToken;
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
        {
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 1), "bin/data.win", token);
            await using var text = await archive.CreateEntry("bin/lang/en.json").OpenAsync(token);
            await text.WriteAsync("{}"u8.ToArray(), token);
        }

        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip);
            var workspace = window.Workspaces.Current!;
            var folder = Path.GetDirectoryName(workspace.Path)!;
            var written = File.GetLastWriteTimeUtc(workspace.Path);
            await window.OpenAsync(zip, askAboutUnsaved: false);
            workspace = window.Workspaces.Current!;
            Assert.Equal(written, File.GetLastWriteTimeUtc(workspace.Path));

            await File.WriteAllTextAsync(Path.Join(folder, "lang", "en.json"), "{\"a\":1}", token);
            await File.WriteAllTextAsync(Path.Join(folder, "data.yydebug"), "debug", token);
            await File.WriteAllTextAsync(Path.Join(folder, "data.win.bak"), "backup", token);
            workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
            Assert.True((await workspace.SaveAsync(new SavePipeline(window.Workspaces.UserData), cancellationToken: token)).Saved);

            await using var saved = await ZipFile.OpenReadAsync(zip, token);
            Assert.Equal(7, saved.GetEntry("bin/lang/en.json")!.Length);
            Assert.NotNull(saved.GetEntry("bin/data.yydebug"));
            Assert.Null(saved.GetEntry("bin/data.win.bak"));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public async Task ClosingDuringDeliveryKeepsTheBytesWrittenAfterStaging()
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        var local = Path.Join(Directory.CreateDirectory(dir.File("copy")).FullName, "data.win");
        var json = Path.ChangeExtension(local, "json");
        await File.WriteAllTextAsync(local, "original", token);
        await File.WriteAllTextAsync(json, "aa", token);
        await ZipFile.CreateFromDirectoryAsync(dir.File("copy"), zip, token);
        var home = new UserData(dir.File("home"));
        ArchiveDocument Open() => ArchiveDocument.Keep(home, Path.Join(zip, "data.win"), zip, local, File.GetLastWriteTimeUtc(zip), () => Task.FromResult<string?>(null));
        using var document = Open();
        var changed = Path.ChangeExtension(document.Local, "json");
        var stamp = File.GetLastWriteTimeUtc(changed);
        await File.WriteAllTextAsync(changed, "bb", token);
        File.SetLastWriteTimeUtc(changed, stamp);
        Assert.True(document.Pending());
        using (var second = Open()) Assert.Equal("bb", await File.ReadAllTextAsync(changed, token));
        Assert.Null(await document.PushAsync(async _ =>
        {
            document.Dispose();
            Assert.True(File.Exists(changed));
            await File.WriteAllTextAsync(changed, "cc", token);
            return null;
        }));
        Assert.True(File.Exists(changed));
        using var recovered = Open();
        Assert.True(recovered.Recover);
        Assert.Equal("cc", await File.ReadAllTextAsync(changed, token));
        await using var saved = await ZipFile.OpenReadAsync(zip, token);
        using var reader = new StreamReader(await saved.GetEntry("data.json")!.OpenAsync(token));
        Assert.Equal("bb", await reader.ReadToEndAsync(token));
    }

    [Fact]
    public Task ReplacingAnArchiveCannotRedirectTheOnlyEntry() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var zip = dir.File("game.zip");
        var token = TestContext.Current.CancellationToken;
        var data = TestData.WriteSample(dir, objects: 1);
        async Task Pack(string folder)
        {
            File.Delete(zip);
            await using var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token);
            await archive.CreateEntryFromFileAsync(data, folder + "/data.win", token);
        }
        await Pack("a");
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip);
            var workspace = window.Workspaces.Current!;
            Assert.Equal(Path.Join(zip, "a", "data.win"), workspace.Archive!.Source);
            await Pack("b");
            workspace.ConfirmOverwriteChanged = () => Task.FromResult(true);
            var before = await File.ReadAllBytesAsync(zip, token);
            Assert.False((await workspace.SaveAsync(new SavePipeline(window.Workspaces.UserData), cancellationToken: token)).Saved);
            Assert.Equal(before, await File.ReadAllBytesAsync(zip, token));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task AnExportSurvivesCloseAndCancelledRecoveryUntilDiscard() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir), "data.win", token);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip);
            var export = window.Workspaces.Current!.Path + ".offsetmap.txt";
            await File.WriteAllTextAsync(export, "map", token);
            window.AskClose = _ => Task.FromResult(CloseChoice.Cancel);
            Assert.False(await window.ConfirmCloseAsync());
            window.Workspaces.Close();
            await window.OpenAsync(zip);
            Assert.Null(window.Workspaces.Current);
            Assert.True(File.Exists(export));
            window.AskClose = _ => Task.FromResult(CloseChoice.Discard);
            await window.OpenAsync(zip);
            Assert.NotNull(window.Workspaces.Current);
            Assert.False(File.Exists(export));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task SaveAsFromATarAsksBeforeReplacingAnIncludedFile() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var tar = dir.File("game.tar");
        var file = dir.File("lang.json");
        await File.WriteAllTextAsync(file, "original", token);
        await using (var writer = new System.Formats.Tar.TarWriter(File.Create(tar)))
        {
            await writer.WriteEntryAsync(TestData.WriteSample(dir), "data.win", token);
            await writer.WriteEntryAsync(file, "lang.json", token);
        }
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(tar);
            var workspace = window.Workspaces.Current!;
            var edit = Path.Join(Path.GetDirectoryName(workspace.Path), "lang.json");
            await File.WriteAllTextAsync(edit, "edited", token);
            var pipeline = new SavePipeline(window.Workspaces.UserData);
            workspace.ConfirmReplaceFile = _ => Task.FromResult(false);
            Assert.False((await workspace.SaveCopyAsync(pipeline, dir.File("copy.win"), cancellationToken: token)).Saved);
            Assert.Equal("original", await File.ReadAllTextAsync(file, token));
            workspace.ConfirmReplaceFile = path => Task.FromResult(path == file);
            Assert.True((await workspace.SaveCopyAsync(pipeline, dir.File("copy.win"), cancellationToken: token)).Saved);
            Assert.Equal("edited", await File.ReadAllTextAsync(file, token));
            window.AskClose = _ => Task.FromResult(CloseChoice.Discard);
            Assert.True(await window.ConfirmCloseAsync());
            Assert.Equal("original", await File.ReadAllTextAsync(edit, token));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task AFailedReadWithFreshLayoutKeepsTheOldLayout() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir), "data.win", token);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(zip);
            var identity = window.Workspaces.Current!.Identity;
            var source = window.Workspaces.Current.Archive!.Source;
            window.Workspaces.Close();
            var layout = window.Workspaces.UserData.Combine("view", UserData.KeyFor(identity.Path) + ".json");
            UserData.WriteAllTextAtomic(layout, "{}");
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Update, token))
            {
                archive.GetEntry("data.win")!.Delete();
                archive.CreateEntry("data.win");
            }
            window.LostFileAsker = _ => Task.FromResult(new LostChoice(LostChoiceKind.Open, source, false));
            Assert.False(await window.OpenRememberedAsync(source, identity.Size, identity.Md5));
            Assert.Equal("{}", await File.ReadAllTextAsync(layout, token));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public async Task AWrongKeyPasswordIsAFailedWriteNotACrash()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        var extracted = Path.Join(Directory.CreateDirectory(dir.File("out")).FullName, "game.droid");
        await File.WriteAllTextAsync(apk, "x", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(extracted, "x", TestContext.Current.CancellationToken);
        using var document = ArchiveDocument.Keep(new UserData(dir.File("data")), Path.Join(apk, "assets", "game.droid"), apk, extracted,
            File.GetLastWriteTimeUtc(apk), () => throw new System.Security.Cryptography.CryptographicException());

        Assert.NotNull(await document.PushAsync(null));
    }
}
