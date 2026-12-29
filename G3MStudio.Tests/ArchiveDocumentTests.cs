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
    public Task AChangedArchiveIsNotOverwritten() => HeadlessApp.Run(async () =>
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
            workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
            File.SetLastWriteTimeUtc(zip, File.GetLastWriteTimeUtc(zip).AddMinutes(-1));
            var result = await workspace.SaveAsync(new SavePipeline(window.Workspaces.UserData), cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Saved);
            Assert.True(workspace.IsDirty);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });
}
