using System.Security.Cryptography;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class WorkspaceTests
{
    private sealed class Recorder : IProgress<GameMakerProgress>
    {
        public readonly List<GameMakerProgress> Items = [];
        public Action<GameMakerProgress>? OnReport;

        public void Report(GameMakerProgress value)
        {
            Items.Add(value);
            OnReport?.Invoke(value);
        }
    }

    private static WorkspaceService NewService(TempDir dir)
    {
        var userData = new UserData(dir.File("user"));
        return new WorkspaceService(userData, RecentFiles.Load(userData));
    }

    [Fact]
    public async Task ClosingTheFileDuringABackgroundReadReleasesTheModelAfterTheRead()
    {
        var (workspace, dir) = await EditorButtonTests.OpenAsync();
        using (dir)
        {
            using var started = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            var read = workspace.ReadInBackground(data =>
            {
                started.Set();
                go.Wait(TestContext.Current.CancellationToken);
                return data.Sprites.Count;
            }, TestContext.Current.CancellationToken);
            started.Wait(TestContext.Current.CancellationToken);

            workspace.Dispose(); // as a close during the check before saving
            Assert.False(workspace.Released.IsCompleted);
            go.Set();

            Assert.True(await read > 0);
            await workspace.Released.WaitAsync(TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<OperationCanceledException>(() => workspace.ReadInBackground(data => 0, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task AFileClosedDuringABackgroundJobOpensAgainOnceTheJobEndsAfterAnotherFileWasOpen()
    {
        using var dir = new TempDir();
        var session = new ProjectMergeTests.Session(dir);
        var first = TestData.WriteSample(dir);
        var second = TestData.WriteSample(dir, "other.win");
        var workspace = await session.Open(first);
        using var started = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var read = workspace.ReadInBackground(data =>
        {
            started.Set();
            go.Wait(TestContext.Current.CancellationToken);
            return data.Sprites.Count;
        }, TestContext.Current.CancellationToken);
        started.Wait(TestContext.Current.CancellationToken);

        await session.Open(second); // closes the first file while its job still holds the journal
        var again = session.Open(first);
        // The small file reads in milliseconds; the open must then wait for the job instead of reporting the file as open elsewhere.
        await Task.WhenAny(again, Task.Delay(1000, TestContext.Current.CancellationToken));
        Assert.False(again.IsCompleted);
        go.Set();
        await read;
        Assert.Equal(Path.GetFullPath(first), (await again).Path);
        session.Service.Close();
    }

    [Fact]
    public async Task AReopenWaitingForAJobOfTheClosedFileReadsTheFileThatJobSaved()
    {
        using var dir = new TempDir();
        string file;
        using (var data = TestData.Create(0)) file = TestData.Write(dir.File("data.win"), data);
        var userData = new UserData(dir.File("user"));
        var service = new WorkspaceService(userData, RecentFiles.Load(userData));
        var first = await service.OpenAsync(file, cancellationToken: TestContext.Current.CancellationToken);
        using var go = new ManualResetEventSlim();
        var job = first.ReadInBackground(_ =>
        {
            go.Wait(TestContext.Current.CancellationToken);
            return 0;
        }, TestContext.Current.CancellationToken);

        var reopen = service.OpenAsync(file, cancellationToken: TestContext.Current.CancellationToken);
        while (!first.IsClosed) await Task.Delay(10, TestContext.Current.CancellationToken); // read, closed, now waiting for the job
        using (var saved = TestData.Create(0))
        {
#pragma warning disable CA2000 // the model owns the sprite
            saved.Sprites.Add(new GameMakerSprite { Name = saved.Strings.MakeString("spr_saved") });
#pragma warning restore CA2000
            TestData.Write(file, saved); // what a save of the closed file would leave
        }

        go.Set();
        await job;
        using var second = await reopen;
        Assert.NotNull(second.Data.Sprites.ByName("spr_saved"));
    }

    [Fact]
    public async Task OpenReadsTheFileWithProgressAndIdentity()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        var service = NewService(dir);
        var progress = new Recorder();

        var workspace = await service.OpenAsync(path, progress, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Same(workspace, service.Current);
        Assert.Equal(3, workspace.Data.GameObjects.Count);
        Assert.Equal(new FileInfo(path).Length, workspace.Identity.Size);
#pragma warning disable CA5351 // the identity uses MD5 as a file fingerprint, not for security
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken))), workspace.Identity.Md5);
#pragma warning restore CA5351
        Assert.Equal(Path.GetFullPath(path), workspace.Identity.Path);
        Assert.NotEmpty(progress.Items);
        Assert.Equal(1.0, progress.Items[^1].Fraction);
        Assert.True(progress.Items.Zip(progress.Items.Skip(1)).All(p => p.First.Fraction <= p.Second.Fraction));
        service.Close();
    }

    [Fact]
    public async Task OpenRecordsTheFileInTheRecentListAndReopenKeepsOneEntry()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        var service = NewService(dir);

        await service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        await service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);

        var entry = Assert.Single(service.Recent.Entries);
        Assert.Equal(Path.GetFullPath(path), entry.Path);
        Assert.Equal("New GameMaker Game", entry.Name);
        service.Close();
    }

    [Fact]
    public async Task CancelBeforeAndDuringTheReadLeavesTheCurrentWorkspaceAlone()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        var other = TestData.WriteSample(dir, "other.win");
        var service = NewService(dir);
        var first = await service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);

        using var before = new CancellationTokenSource();
        await before.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.OpenAsync(other, null, before.Token));

        using var during = new CancellationTokenSource();
        var progress = new Recorder { OnReport = _ => during.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.OpenAsync(other, progress, during.Token));

        Assert.Same(first, service.Current);
        Assert.Single(service.Recent.Entries);
        service.Close();
    }

    [Fact]
    public async Task OpeningAMissingFileThrows()
    {
        using var dir = new TempDir();
        await Assert.ThrowsAsync<FileNotFoundException>(() => NewService(dir).OpenAsync(dir.File("nope.win"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RecentListPinsOrdersPersistsAndSurvivesADamagedFile()
    {
        using var dir = new TempDir();
        var userData = new UserData(dir.File("user"));
        var recent = RecentFiles.Load(userData);
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        recent.Add(dir.File("a.win"), "A", "1", t);
        recent.Add(dir.File("b.win"), "B", "1", t.AddDays(1));
        recent.Add(dir.File("c.win"), "C", "1", t.AddDays(2));
        recent.SetPinned(dir.File("a.win"), true);

        Assert.Equal(["A", "C", "B"], recent.Entries.Select(e => e.Name));
        Assert.Equal(["A", "C", "B"], RecentFiles.Load(userData).Entries.Select(e => e.Name));

        recent.Remove(dir.File("c.win"));
        recent.Clear();
        Assert.Equal(["A"], recent.Entries.Select(e => e.Name));

        File.WriteAllText(userData.Combine("recent.json"), "{ not json");
        Assert.Empty(RecentFiles.Load(userData).Entries);
    }

    [Fact]
    public void RecentListIsCappedAndKeepsPinnedEntries()
    {
        using var dir = new TempDir();
        var recent = RecentFiles.Load(new UserData(dir.File("user")));
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < RecentFiles.MaxUnpinned + 5; i++) recent.Add(dir.File($"{i}.win"), $"{i}", "1", t.AddMinutes(i));
        recent.SetPinned(dir.File("10.win"), true);
        recent.Add(dir.File("new.win"), "new", "1", t.AddDays(1));

        Assert.Equal(RecentFiles.MaxUnpinned + 1, recent.Entries.Count);
        Assert.Contains(recent.Entries, e => e.Name == "10" && e.Pinned);
    }
}

public sealed class FileHoldersTests
{
    [Fact]
    public void AFileHeldOpenNamesItsHolderAndAFreeFileNamesNone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the Restart Manager is part of Windows");
        using var dir = new TempDir();
        var path = dir.File("held.bin");
        File.WriteAllText(path, "x");
        Assert.Null(FileHolders.Find(path));
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(string.IsNullOrWhiteSpace(FileHolders.Find(path))); // the name Restart Manager gives depends on the test host
    }
}
