using System.IO.Compression;
using G3MStudio.Core.Workspace;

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
}
