using System.IO.Compression;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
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
    public Task AnotherWindowsJournalKeepsTheEntryClosed() => HeadlessApp.Run(async () =>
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
            Assert.True(File.Exists(local)); // its journal still holds the edit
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
    public Task UndeliveredEditsComeBackWhateverBecameOfTheArchive() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 1), "data.win", token);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            var service = window.Workspaces;
            await window.OpenAsync(zip);
            var (local, recent) = (service.Current!.Path, service.Current.Archive!.Source);
            service.Current.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
            service.Close();

            // The archive is gone: the entry still opens from the recent list, and Save As writes it.
            File.Move(zip, zip + ".away");
            Assert.True(await window.OpenRememberedAsync(recent, 0, null));
            Assert.Equal(1, service.Current!.RecoveredEdits);
            Assert.False((await service.Current.SaveAsync(new SavePipeline(service.UserData), cancellationToken: token)).Saved);
            Assert.True((await service.Current.SaveCopyAsync(new SavePipeline(service.UserData), dir.File("copy.win"), cancellationToken: token)).Saved);
            service.Close();

            // Another archive under the same name: the folder opens as it is, and a save asks first.
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
                await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 2), "data.win", token);
            await window.OpenAsync(zip);
            Assert.Equal(local, service.Current!.Path);
            var item = Assert.Single(service.Current.Data.GameObjects);
            Assert.Equal("obj_one", item.Name.Content);
            var refused = await service.Current.SaveUnattendedAsync(new SavePipeline(service.UserData), token);
            Assert.Equal(SaveFailure.ChangedOnDisk, refused.Failure);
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
        var gzip = dir.File("data.win.gz");
        await using (var writer = new GZipStream(File.Create(gzip), CompressionMode.Compress))
        await using (var sample = File.OpenRead(TestData.WriteSample(dir, objects: 1)))
            await sample.CopyToAsync(writer, TestContext.Current.CancellationToken);
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            foreach (var (archive, path) in new[] { (zip, $"{zip}({word})/data.win"), (gzip, gzip) })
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
            await File.WriteAllTextAsync(Path.Join(folder, "game.log"), "run", token);
            var runtime = dir.File("g3mstudio_runtime.json");
            await File.WriteAllTextAsync(runtime, "settings", token);
            var included = new IncludedFiles(workspace.Path) { Archive = workspace.Archive };
            Assert.Single(included.Add([runtime]).Added);
            workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_one"));
            Assert.True((await workspace.SaveAsync(new SavePipeline(window.Workspaces.UserData), cancellationToken: token)).Saved);

            await using var saved = await ZipFile.OpenReadAsync(zip, token);
            Assert.Equal(7, saved.GetEntry("bin/lang/en.json")!.Length);
            Assert.NotNull(saved.GetEntry("bin/data.yydebug"));
            Assert.Null(saved.GetEntry("bin/data.win.bak"));
            Assert.Null(saved.GetEntry("bin/game.log"));
            Assert.NotNull(saved.GetEntry("bin/g3mstudio_runtime.json"));
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    // A ZIP with a data file and a text file beside it, opened the way the window does it: a kept folder first, else a fresh extraction.
    private sealed class Packed : IDisposable
    {
        private readonly TempDir _dir = new();

        public Packed()
        {
            var data = _dir.File("in");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Join(data, "data.win"), "original");
            File.WriteAllText(Path.Join(data, "lang.json"), "{}");
            ZipFile.CreateFromDirectory(data, Zip);
            UserData = new UserData(_dir.File("home"));
        }

        public string Zip => _dir.File("game.zip");
        public UserData UserData { get; }
        public Func<string, Task<string?>>? WriteBack { get; set; }
        public ArchiveEntry Entry => new(Path.Join(Zip, "data.win"), Zip, () => Task.FromResult<string?>(null), WriteBack: path => WriteBack?.Invoke(path) ?? Task.FromResult<string?>(null));
        public string Folder => ArchiveDocument.HomeOf(UserData, Entry);

        public ArchiveDocument Open()
        {
            if (ArchiveDocument.Keep(UserData, Entry) is { } kept) return kept;
            var stamp = ArchiveDocument.StampOfFile(Zip);
            using var files = new G3MLib.Packages.ArchivePaths();
            return ArchiveDocument.Keep(UserData, Entry, files.Input(Entry.Source), stamp)!;
        }

        public string Text(string entry)
        {
            using var archive = ZipFile.OpenRead(Zip);
            using var reader = new StreamReader(archive.GetEntry(entry)!.Open());
            return reader.ReadToEnd();
        }

        public void Dispose() => _dir.Dispose();
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("changed")]
    [InlineData("writeBack")]
    [InlineData("record")]
    public async Task ADeliveryThatFailsAtAnyStepKeepsTheFolderUntilOneArrives(string step)
    {
        using var packed = new Packed();
        var record = Path.Join(packed.Folder, "archive.json");
        using (var document = packed.Open())
        {
            await File.WriteAllTextAsync(document.Local, "edited", TestContext.Current.CancellationToken);
            var (before, zip) = (await File.ReadAllTextAsync(record, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(packed.Zip, TestContext.Current.CancellationToken));
            switch (step)
            {
                case "gone": File.Delete(packed.Zip); break;
                case "changed": File.SetLastWriteTimeUtc(packed.Zip, DateTime.UtcNow.AddMinutes(-5)); break;
                case "writeBack": packed.WriteBack = _ => Task.FromResult<string?>("app.pickWriteBackFailed"); break;
                default:
                    packed.WriteBack = _ => { File.Delete(record); Directory.CreateDirectory(record); return Task.FromResult<string?>(null); };
                    break;
            }

            Assert.NotNull(await document.PushAsync(null));
            Assert.True(document.Unsent);
            packed.WriteBack = null;
            if (step == "gone") await File.WriteAllBytesAsync(packed.Zip, zip, TestContext.Current.CancellationToken);
            if (step == "record")
            {
                Directory.Delete(record);
                await File.WriteAllTextAsync(record, before, TestContext.Current.CancellationToken);
            }
        }

        Assert.True(File.Exists(record));
        using (var back = packed.Open())
        {
            Assert.True(back.Recovered);
            Assert.Equal("edited", await File.ReadAllTextAsync(back.Local, TestContext.Current.CancellationToken));
            back.OutsideChange()?.Invoke();
            Assert.Null(await back.PushAsync(null));
            Assert.False(back.Unsent);
        }

        Assert.Equal("edited", packed.Text("data.win"));
        Assert.False(Directory.Exists(packed.Folder));
    }

    [Fact]
    public async Task AfterTheAppEndsAHalfExtractionIsRedoneAndAChangeIsKept()
    {
        using var packed = new Packed();
        var half = packed.Open();
        await File.WriteAllTextAsync(half.Local, "half", TestContext.Current.CancellationToken);
        File.Delete(Path.Join(packed.Folder, "archive.json")); // the record is written last
        half.Abandon();
        using var document = packed.Open();
        Assert.False(document.Recovered);
        Assert.Equal("original", await File.ReadAllTextAsync(document.Local, TestContext.Current.CancellationToken));

        await File.WriteAllTextAsync(document.Local, "edited", TestContext.Current.CancellationToken);
        document.Abandon();
        using var back = packed.Open();
        Assert.True(back.Recovered);
        Assert.Equal("edited", await File.ReadAllTextAsync(back.Local, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AChangedArchiveStopsARawWriteBeforeReplacement()
    {
        using var packed = new Packed();
        using var document = packed.Open();
        File.SetLastWriteTimeUtc(packed.Zip, DateTime.UtcNow.AddMinutes(-2));
        await Assert.ThrowsAsync<IOException>(document.PrepareAsync);
        Assert.False(document.Pending());
    }

    [Fact]
    public async Task AReplaceAfterATextEditSurvivesJournalReplay()
    {
        using var dir = new TempDir();
        var source = TestData.WriteSample(dir, objects: 1);
        var zip = dir.File("game.zip");
        await using (var files = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            await files.CreateEntryFromFileAsync(source, "data.win", TestContext.Current.CancellationToken);
            files.CreateEntry("lang.json");
        }

        var home = new UserData(dir.File("home"));
        var service = new WorkspaceService(home, RecentFiles.Load(home));
        var entry = new ArchiveEntry(Path.Join(zip, "data.win"), zip, () => Task.FromResult<string?>(null));
        using var inputs = new G3MLib.Packages.ArchivePaths();
        var document = ArchiveDocument.Keep(home, entry, inputs.Input(entry.Source), ArchiveDocument.StampOfFile(zip))!;
        var first = await service.OpenAsync(document.Local, document, null, TestContext.Current.CancellationToken);
        var text = Path.Join(Path.GetDirectoryName(first.Path), "lang.json");
        first.Edit(new IncludedTextCommand(first.Path, "lang.json", "B", true));
        first.History.Undo();
        first.History.Redo();
        await File.WriteAllTextAsync(text, "C", TestContext.Current.CancellationToken);
        service.Close();
        await first.Released;
        var back = ArchiveDocument.Keep(home, entry)!;
        var second = await service.OpenAsync(back.Local, back, null, TestContext.Current.CancellationToken);
        Assert.Equal("C", await File.ReadAllTextAsync(text, TestContext.Current.CancellationToken));
        second.History.Undo();
        Assert.Empty(await File.ReadAllTextAsync(text, TestContext.Current.CancellationToken));

        // Without its record every file of the folder counts, also after another one is added.
        await File.WriteAllTextAsync(text, "D", TestContext.Current.CancellationToken);
        service.Close();
        await second.Released;
        File.Delete(Path.Join(ArchiveDocument.HomeOf(home, entry), "archive.json"));
        using var lost = ArchiveDocument.Keep(home, entry, inputs.Input(entry.Source), ArchiveDocument.StampOfFile(zip))!;
        Assert.True(lost.Recovered);
        var added = Path.Join(Path.GetDirectoryName(lost.Local), "new.txt");
        lost.Include(added);
        await File.WriteAllTextAsync(added, "N", TestContext.Current.CancellationToken);
        lost.OutsideChange()?.Invoke();
        Assert.Null(await lost.PushAsync(null));
        await using var written = await ZipFile.OpenReadAsync(zip, TestContext.Current.CancellationToken);
        Assert.Equal(1, written.GetEntry("lang.json")!.Length);
        Assert.Equal(1, written.GetEntry("new.txt")!.Length);
    }

    [Fact]
    public async Task AnUnreadableRecordDoesNotDiscardPendingFiles()
    {
        using var packed = new Packed();
        using (var document = packed.Open()) await File.WriteAllTextAsync(document.Local, "pending", TestContext.Current.CancellationToken);
        using (var held = new FileStream(Path.Join(packed.Folder, "archive.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => packed.Open().Dispose());
        using var back = packed.Open();
        Assert.Equal("pending", await File.ReadAllTextAsync(back.Local, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EntryNamesKeepTheirCaseEvenOnACaseInsensitiveDrive()
    {
        using var packed = new Packed();
        string Home(string name) => ArchiveDocument.HomeOf(packed.UserData, new ArchiveEntry(Path.Join(packed.Zip, name, "data.win"), packed.Zip, () => Task.FromResult<string?>(null)));
        Assert.NotEqual(Home("A"), Home("a"));
    }

    [Fact]
    public async Task AnotherProcessCannotStartExtractingUntilTheLastHoldEnds()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var packed = new Packed();
        var path = packed.Folder + ".lock";
        async Task<int> OpenInAnotherProcess()
        {
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.Environment["ARCHIVE_LOCK"] = path;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("try { [IO.File]::Open($env:ARCHIVE_LOCK, 'Open', 'Write', 'None').Dispose() } catch [IO.IOException] { exit 1 }");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return process.ExitCode;
        }

        using var inputs = new G3MLib.Packages.ArchivePaths();
        using (var document = await ArchiveDocument.ExtractAsync(packed.UserData, packed.Entry, ArchiveDocument.StampOfFile(packed.Zip), async () =>
        {
            Assert.Equal(1, await OpenInAnotherProcess());
            return inputs.Input(packed.Entry.Source);
        }, TestContext.Current.CancellationToken))
        {
            Assert.Equal(1, await OpenInAnotherProcess());
            using var shared = await ArchiveDocument.ExtractAsync(packed.UserData, packed.Entry, "", () => throw new InvalidOperationException(), TestContext.Current.CancellationToken);
            Assert.Equal(document.Local, shared.Local);
        }
        Assert.Equal(0, await OpenInAnotherProcess());
    }

    [Fact]
    public async Task ASecondOpenSharesTheFolderAndAnotherProcessIsRefused()
    {
        using var packed = new Packed();
        using (var first = packed.Open())
        {
            await File.WriteAllTextAsync(first.Local, "typed", TestContext.Current.CancellationToken);
            using var second = packed.Open();
            Assert.False(second.Recovered);
            Assert.Equal("typed", await File.ReadAllTextAsync(second.Local, TestContext.Current.CancellationToken));
            Assert.Null(await second.PushAsync(null));
            Assert.False(first.Unsent);
        }

        using var held = new FileStream(packed.Folder + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        Assert.Throws<DataFileInUseException>(() => packed.Open().Dispose());
    }

    [Fact]
    public async Task ADiscardDuringADeliveryDropsTheFolderAfterIt()
    {
        using var packed = new Packed();
        var document = packed.Open();
        await File.WriteAllTextAsync(document.Local, "dropped", TestContext.Current.CancellationToken);
        packed.WriteBack = _ =>
        {
            document.Discarding = true;
            document.Dispose();
            Assert.True(File.Exists(document.Local));
            return Task.FromResult<string?>("app.pickWriteBackFailed");
        };

        Assert.NotNull(await document.PushAsync(null));
        Assert.False(Directory.Exists(packed.Folder));
    }

    [Fact]
    public async Task WhatIsWrittenWhileADeliveryRunsStaysUndelivered()
    {
        using var packed = new Packed();
        using (var document = packed.Open())
        {
            var text = Path.Join(Path.GetDirectoryName(document.Local), "lang.json");
            await File.WriteAllTextAsync(text, "first", TestContext.Current.CancellationToken);
            packed.WriteBack = async _ =>
            {
                await File.WriteAllTextAsync(text, "second one", TestContext.Current.CancellationToken);
                return null;
            };
            Assert.Null(await document.PushAsync(null));
            Assert.True(document.Unsent);
        }

        Assert.Equal("first", packed.Text("lang.json"));
        Assert.True(Directory.Exists(packed.Folder));
    }

    [Fact]
    public async Task AnIncludedRenameWaitsForDeliveryBeforeTouchingTheFolder()
    {
        var token = TestContext.Current.CancellationToken;
        using var packed = new Packed();
        using var document = packed.Open();
        var files = new IncludedFiles(document.Local) { Archive = document };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        packed.WriteBack = async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            return null;
        };

        var delivery = document.PushAsync(null);
        Task<string> rename;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            rename = files.RenameAsync("lang.json", "new/lang.json", null, true);
            Assert.False(rename.IsCompleted);
            Assert.True(File.Exists(files.Resolve("lang.json")));
            Assert.False(Directory.Exists(Path.GetDirectoryName(files.Resolve("new/lang.json"))));
        }
        finally
        {
            release.SetResult();
        }

        Assert.Null(await delivery);
        Assert.Equal("new/lang.json", await rename);
        Assert.True(document.Pending());
        Assert.Equal("{}", packed.Text("lang.json"));
    }

    [Fact]
    public async Task OpenDataAndNamesReservedByStudioCannotBeEdited()
    {
        using var packed = new Packed();
        using var source = new TempDir();
        using var document = packed.Open();
        var files = new IncludedFiles(document.Local) { Archive = document };
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.DeleteAsync("data.win", null, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.RenameAsync("data.win", "other.win", null, true));
        var own = source.File("data.win.corrupt");
        var note = source.File("note.txt");
        var unique = source.File("x.g3mnew");
        foreach (var file in (string[])[own, note, unique])
            await File.WriteAllTextAsync(file, "x", TestContext.Current.CancellationToken);
        var (added, _, failed) = files.Add([note, own, unique]);
        Assert.Equal(["note.txt"], added);
        Assert.Equal(["data.win.corrupt", "x.g3mnew"], failed);
        await files.DeleteAsync("note.txt", null, true); // added here and not in the archive yet
    }

    [Fact]
    public async Task RenamesAndDeletionsComeBackAfterAnInterruptionAndReachTheArchive()
    {
        var token = TestContext.Current.CancellationToken;
        using var packed = new Packed();
        await using (var zip = await ZipFile.OpenAsync(packed.Zip, ZipArchiveMode.Update, token))
        {
            await using var writer = new StreamWriter(await zip.CreateEntry("extra.txt").OpenAsync(token));
            await writer.WriteAsync("extra".AsMemory(), token);
        }

        using (var document = packed.Open())
        {
            var files = new IncludedFiles(document.Local) { Archive = document };
            await Assert.ThrowsAsync<InvalidOperationException>(() => files.RenameAsync("lang.json", "EXTRA.TXT", null, true));
            Assert.Equal("new/lang.json", await files.RenameAsync("lang.json", "new/lang.json", null, true));
            Assert.Equal("Extra.txt", await files.RenameAsync("extra.txt", "Extra.txt", null, true));
            Assert.Equal("extra.txt", await files.RenameAsync("Extra.txt", "extra.txt", null, true));
            Assert.Equal("Extra.txt", await files.RenameAsync("extra.txt", "Extra.txt", null, true));
            Assert.Equal("{}", packed.Text("lang.json"));
            Assert.True(document.Pending());
            document.Abandon();
        }

        using (var recovered = packed.Open())
        {
            Assert.True(recovered.Recovered);
            Assert.True(recovered.Unsent);
            var files = new IncludedFiles(recovered.Local, packed.UserData) { Archive = recovered };
            Assert.Equal(["Extra.txt", "new/lang.json"], files.Scan().Files.Select(file => file.Path));
            await files.DeleteAsync("new/lang.json", null, true);
            Assert.Single(Directory.GetFiles(packed.UserData.Combine("trash"), "lang.json", SearchOption.AllDirectories));
            Assert.Null(await recovered.PushAsync(null));
            Assert.False(recovered.Pending());
            Assert.False(recovered.Unsent);
        }

        await using var result = await ZipFile.OpenReadAsync(packed.Zip, token);
        Assert.Equal(["Extra.txt", "data.win"], result.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        Assert.Equal("extra", packed.Text("Extra.txt"));
    }

    [Fact]
    public async Task AnApkOpenedAsAnArchiveExposesAndSavesFilesOutsideAssets()
    {
        var token = TestContext.Current.CancellationToken;
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        await using (var zip = await ZipFile.OpenAsync(apk, ZipArchiveMode.Create, token))
        {
            zip.CreateEntry("assets/game.droid");
            zip.CreateEntry("AndroidManifest.xml");
            zip.CreateEntry("classes2.dex");
        }

        var home = new UserData(dir.File("home"));
        var entry = new ArchiveEntry(Path.Join(apk, "assets", "game.droid"), apk,
            () => Task.FromResult<string?>(G3MLib.Packages.ApkPackage.SigningPem(dir.File("local.pem"))));
        using var inputs = new G3MLib.Packages.ArchivePaths();
        var (local, root) = inputs.InputWithPackageRoot(entry.Source);
        using var document = await ArchiveDocument.ExtractAsync(home, entry, ArchiveDocument.StampOfFile(apk),
            () => Task.FromResult(local), token, () => root);
        var included = new IncludedFiles(document.Local) { Archive = document };
        Assert.Empty(included.Scan().Files);
        Assert.Equal(Path.Join(apk, "assets"), included.Shown);
        var package = Assert.IsType<IncludedFiles>(included.PackageFiles());
        Assert.Equal(apk, package.Shown);
        Assert.True(package.IsApkRuntimeFile("AndroidManifest.xml"));
        Assert.True(package.IsApkRuntimeFile("classes2.dex"));
        Assert.False(package.IsApkRuntimeFile("assets/classes2.dex"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => package.DeleteAsync("assets/game.droid", null, true));
        await package.DeleteAsync("classes2.dex", null, true);
        await package.RenameAsync("AndroidManifest.xml", "original/AndroidManifest.xml", null, true);
        Assert.True(document.Pending());
        Assert.Null(await document.PushAsync(null));

        await using var saved = await ZipFile.OpenReadAsync(apk, token);
        Assert.NotNull(saved.GetEntry("assets/game.droid"));
        Assert.NotNull(saved.GetEntry("original/AndroidManifest.xml"));
        Assert.NotNull(saved.GetEntry("META-INF/CERT.RSA"));
        Assert.Null(saved.GetEntry("AndroidManifest.xml"));
        Assert.Null(saved.GetEntry("classes2.dex"));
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
    public Task TheWindowAsksForAnExportOnlyAndKeepsItUntilDiscard() => HeadlessApp.Run(async () =>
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
            var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.AskClose = _ =>
            {
                asked.TrySetResult();
                return Task.FromResult(CloseChoice.Cancel);
            };
            window.Close();
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.True(window.IsVisible);
            window.Workspaces.Close();
            await window.OpenAsync(zip);
            Assert.True(window.Workspaces.Current!.IsDirty);
            Assert.True(File.Exists(export));
            window.AskClose = _ => Task.FromResult(CloseChoice.Discard);
            Assert.True(await window.ConfirmCloseAsync());
            window.Workspaces.Close();
            await window.OpenAsync(zip);
            Assert.False(File.Exists(export));
            Assert.False(window.Workspaces.Current!.IsDirty);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
        }
    });

    [Fact]
    public Task DiscardWaitsUntilTheNextFileCanOpen() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
            await archive.CreateEntryFromFileAsync(TestData.WriteSample(dir, objects: 1), "data.win", token);
        var window = TabsWorkspaceTests.NewWindow(dir);
        var service = window.Workspaces;
        try
        {
            await window.OpenAsync(zip);
            var current = service.Current!;
            current.Edit(new RenameResourceCommand("objects", "obj_0", "obj_a"));
            window.AskClose = _ => Task.FromResult(CloseChoice.Discard);
            var damaged = dir.File("broken.win");
            await File.WriteAllTextAsync(damaged, "broken", token);
            await window.OpenAsync(damaged);
            Assert.Same(current, service.Current);
            Assert.False(current.JournalSuspended);
            Assert.False(current.Archive!.Discarding);
            current.Edit(new RenameResourceCommand("objects", "obj_a", "obj_b"));
            service.Close();
            await window.OpenAsync(zip);
            Assert.Equal("obj_b", service.Current!.Data.GameObjects[0].Name.Content);
        }
        finally
        {
            service.Close();
            window.Close();
        }
    });

    [Fact]
    public Task AnUnsentExportDoesNotOverwriteTheProjectAndSaveAsCanLeaveIt() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        var original = TestData.WriteSample(dir, objects: 1);
        await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
            await archive.CreateEntryFromFileAsync(original, "data.win", token);
        var window = TabsWorkspaceTests.NewWindow(dir);
        var service = window.Workspaces;
        try
        {
            await window.OpenAsync(zip);
            var first = service.Current!;
            var link = await service.Projects.EnableAsync(first, dir.File("projects"), cancellationToken: token);
            await File.WriteAllTextAsync(first.Path + ".offsetmap.txt", "map", token);
            service.Close();
            await window.OpenAsync(zip);
            var back = service.Current!;
            Assert.False(back.Project!.HasPendingWrite);
            Assert.Equal(1, back.Project.NotSynced);
            back.Edit(new RenameResourceCommand("objects", "obj_0", "obj_new"));
            File.Delete(zip);
            Assert.True(await window.SaveToAsync(dir.File("loose.win"), move: true));
            Assert.Null(service.Current!.Project);
            Assert.Equal("obj_new", service.Current.Data.GameObjects[0].Name.Content);
            Assert.Equal(link.Record.ArchiveSource, service.Projects.Registry.Get(link.Record.Id)!.ArchiveSource);
            service.Close();
            await window.OpenAsync(original);
            Assert.Equal(link.Record.Id, service.Current!.Project!.Record.Id);
            Assert.Null(service.Current.Project.Record.ArchiveSource);
        }
        finally
        {
            service.Close();
            window.Close();
        }
    });

    [Theory]
    [InlineData("")]
    [InlineData("game/")]
    public async Task AStoredAudioGroupPathGoesWithAnUneditedCopy(string folder)
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var zip = dir.File("game.zip");
        using var data = TestData.Create(1);
        using var main = new GameMakerAudioGroup { Name = data.Strings.MakeString("default"), Path = data.Strings.MakeString("") };
        using var music = new GameMakerAudioGroup { Name = data.Strings.MakeString("music"), Path = data.Strings.MakeString("audio/music.dat") };
        data.AudioGroups.Add(main);
        data.AudioGroups.Add(music);
        await using (var files = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create, token))
        {
            await files.CreateEntryFromFileAsync(TestData.Write(dir.File("source.win"), data), folder + "data.win", token);
            await using var group = await files.CreateEntry(folder + "audio/music.dat").OpenAsync(token);
            await group.WriteAsync("music"u8.ToArray(), token);
        }

        var home = new UserData(dir.File("home"));
        var service = new WorkspaceService(home, RecentFiles.Load(home));
        var entry = new ArchiveEntry(Path.Join(zip, folder, "data.win"), zip, () => Task.FromResult<string?>(null));
        using var inputs = new G3MLib.Packages.ArchivePaths();
        using var archive = ArchiveDocument.Keep(home, entry, inputs.Input(entry.Source), ArchiveDocument.StampOfFile(zip))!;
        using var workspace = await service.OpenAsync(archive.Local, archive, null, token);
        Assert.Contains(Path.Join("audio", "music.dat"), archive.Companions(workspace.ExternalAudio));
        Assert.True((await workspace.SaveCopyAsync(new SavePipeline(home), dir.File("copy.win"), cancellationToken: token)).Saved);
        Assert.Equal("music", await File.ReadAllTextAsync(dir.File("audio/music.dat"), token));
    }

    [Fact]
    public Task SaveAsFromATarAsksOnceForEveryFileItWouldReplace() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var tar = dir.File("game.tar");
        var file = dir.File("lang.json");
        var group = dir.File("audiogroup1.dat");
        await File.WriteAllTextAsync(file, "original", token);
        await File.WriteAllTextAsync(group, "another game", token);
        await using (var writer = new System.Formats.Tar.TarWriter(File.Create(tar)))
        {
            await writer.WriteEntryAsync(TestData.WriteSample(dir), "data.win", token);
            await writer.WriteEntryAsync(file, "lang.json", token);
            await writer.WriteEntryAsync(group, "audiogroup1.dat", token);
        }
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            await window.OpenAsync(tar);
            var workspace = window.Workspaces.Current!;
            var edit = Path.Join(Path.GetDirectoryName(workspace.Path), "lang.json");
            await File.WriteAllTextAsync(edit, "edited", token);
            var pipeline = new SavePipeline(window.Workspaces.UserData);
            IReadOnlyList<string> named = [];
            var answer = false;
            workspace.ConfirmReplaceFiles = files =>
            {
                named = files;
                return Task.FromResult(answer);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.SaveCopyAsync(pipeline, dir.File("copy.win"), cancellationToken: token));
            Assert.Equal([group, file], named.Order(StringComparer.Ordinal));
            Assert.False(File.Exists(dir.File("copy.win")));
            await File.WriteAllTextAsync(dir.File("copy.win"), "another game", token);
            Assert.Equal("original", await File.ReadAllTextAsync(file, token));
            answer = true;
            Assert.True((await workspace.SaveCopyAsync(pipeline, dir.File("copy.win"), cancellationToken: token)).Saved);
            Assert.Contains(dir.File("copy.win"), named);
            Assert.Equal("edited", await File.ReadAllTextAsync(file, token));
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
        var entry = new ArchiveEntry(Path.Join(apk, "assets", "game.droid"), apk, () => throw new System.Security.Cryptography.CryptographicException());
        using var document = ArchiveDocument.Keep(new UserData(dir.File("data")), entry, extracted, ArchiveDocument.StampOfFile(apk))!;

        Assert.NotNull(await document.PushAsync(null));
    }
}
