using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Copies of picked files that have no path: what reaches the picked file, what is kept, and what the user is told.</summary>
public sealed class PickedCopyTests : IDisposable
{
    private static readonly byte[] Old = [.. Enumerable.Range(0, 300_000).Select(i => (byte)i)];
    private static readonly byte[] New = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];

    private readonly TempDir _dir = new();
    private readonly string _root = PickedCopies.Root;

    public PickedCopyTests()
    {
        PickedCopies.Root = _dir.File("picked");
        PickedCopies.OpenBookmark = null;
    }

    public void Dispose()
    {
        PickedCopies.Forget();
        PickedCopies.OpenBookmark = null;
        PickedCopies.Root = _root;
        _dir.Dispose();
    }

    private sealed class ProcessEnd : Exception;

    // A document of another app. CutAfter stops a write after that many bytes, with Failure; Truncates tells whether opening to write cuts the old content.
    private sealed class Document(byte[] content, string address = "content://docs/1", string name = "data.win")
    {
        public byte[] Content = [.. content];
        public int? CutAfter;
        public Exception Failure = new IOException("full");
        public bool Truncates = true;

        public PickedCopies.Picked Picked => new(address, name, () => Task.FromResult<Stream>(new MemoryStream(Content, false)), OpenWrite,
            () => Task.FromResult<string?>("bookmark"), () => Task.CompletedTask);

        private Task<Stream> OpenWrite()
        {
            if (Truncates) Content = [];
            return Task.FromResult<Stream>(new Writer(this));
        }

        private sealed class Writer(Document to) : Stream
        {
            private long _at;

            public override bool CanRead => false;
            public override bool CanSeek => true;
            public override bool CanWrite => true;
            public override long Length => to.Content.Length;
            public override long Position { get => _at; set => _at = value; }

            public override void Write(byte[] buffer, int offset, int count)
            {
                var fits = to.CutAfter is { } cut ? (int)Math.Clamp(cut - _at, 0, count) : count;
                if (_at + fits > to.Content.Length) Array.Resize(ref to.Content, (int)_at + fits);
                Array.Copy(buffer, offset, to.Content, _at, fits);
                _at += fits;
                if (fits == count) return;
                to.CutAfter = null; // the next write, the restore, goes through
                throw to.Failure;
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => _at = offset;
            public override void SetLength(long value) => Array.Resize(ref to.Content, (int)value);
        }
    }

    private static async Task<string> PickAsync(Document document, byte[]? saved = null)
    {
        var copy = await PickedCopies.CopyAsync(document.Picked, read: true);
        if (saved is not null)
        {
            await Task.Delay(30, TestContext.Current.CancellationToken); // the file clock moves past the pick
            await File.WriteAllBytesAsync(copy, saved, TestContext.Current.CancellationToken);
        }

        return copy;
    }

    [Theory]
    [InlineData("game-modded.apks", "apks", null)]
    [InlineData("signing", "p12", "p12")]
    public void ASuggestedNameWithItsExtensionGetsNoSecondOne(string name, string extension, string? added)
    {
        var options = new Avalonia.Platform.Storage.FilePickerSaveOptions { SuggestedFileName = name, DefaultExtension = extension };

        Pick.NameOnce(options);

        Assert.Equal(added, options.DefaultExtension);
    }

    [Fact]
    public async Task PickingAgainComesBackToTheCopyWithUnsentChanges()
    {
        var document = new Document(Old);
        var first = await PickAsync(document, New);
        var second = await PickAsync(document);

        Assert.Equal(first, await PickedCopies.PendingCopyOfAsync(second, new UserData(_dir.File("home"))));
        await File.WriteAllTextAsync(Path.GetDirectoryName(second) + ".json", "{", TestContext.Current.CancellationToken);
        Assert.Equal("app.pickLinkLost", await PickedCopies.WriteBackAsync(second)); // a record that cannot be read never counts as written
    }

    [Fact]
    public async Task AJournalAloneKeepsTheCopyAndPickingAgainRestoresWriteAccess()
    {
        var token = TestContext.Current.CancellationToken;
        var home = new UserData(_dir.File("home"));
        var service = new WorkspaceService(home, RecentFiles.Load(home));
        var document = new Document(await File.ReadAllBytesAsync(TestData.WriteSample(_dir, objects: 1), token));
        var copy = await PickAsync(document);
        var first = await service.OpenAsync(copy, cancellationToken: token);
        first.Edit(new RenameResourceCommand("objects", "obj_0", "obj_back"));
        service.Close();
        await first.Released;
        PickedCopies.Forget();
        var record = Path.GetDirectoryName(copy) + ".json";
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(record, token))!;
        var week = DateTime.UtcNow.AddDays(-7);
        json["Settled"] = week;
        await File.WriteAllTextAsync(record, json.ToJsonString(), token);
        File.SetLastWriteTimeUtc(copy, week.AddHours(-1));
        await PickedCopies.CleanAsync(home);
        Assert.True(File.Exists(copy));
        var fresh = await PickAsync(document);
        Assert.Equal(copy, await PickedCopies.PendingCopyOfAsync(fresh, home));
        PickedCopies.Trim(copy);
        var again = await service.OpenAsync(copy, cancellationToken: token);
        Assert.Equal("obj_back", again.Data.GameObjects[0].Name.Content);
        Assert.True((await again.SaveAsync(new SavePipeline(home) { WriteBack = PickedCopies.WriteBackAsync }, cancellationToken: token)).Saved);
        Assert.Equal(await File.ReadAllBytesAsync(copy, token), document.Content);
        service.Close();
    }

    [Fact]
    public async Task APickedArchiveKeepsUnsentChangesForTheNextPickOfIt()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(_dir.File("in")).FullName;
        await File.WriteAllTextAsync(Path.Join(folder, "data.win"), "original", token);
        await System.IO.Compression.ZipFile.CreateFromDirectoryAsync(folder, _dir.File("game.zip"), token);
        var document = new Document(await File.ReadAllBytesAsync(_dir.File("game.zip"), token), name: "game.zip");
        var userData = new UserData(_dir.File("home"));
        static ArchiveEntry Entry(string copy) => new(Path.Join(copy, "data.win"), copy, () => Task.FromResult<string?>(null), PickedCopies.DocumentOf(copy), PickedCopies.WriteBackAsync, PickedCopies.ContentOf);

        var first = await PickedCopies.CopyAsync(document.Picked, read: true);
        using (var files = new G3MLib.Packages.ArchivePaths())
        using (var opened = ArchiveDocument.Keep(userData, Entry(first), files.Input(Entry(first).Source), PickedCopies.ContentOf(first))!)
        {
            await File.WriteAllTextAsync(opened.Local, "edited", token);
            document.CutAfter = 10;
            Assert.NotNull(await opened.PushAsync(null));
        }

        var second = await PickedCopies.CopyAsync(document.Picked, read: true);
        using var back = ArchiveDocument.Keep(userData, Entry(second));
        Assert.True(back!.Recovered);
        Assert.Equal("edited", await File.ReadAllTextAsync(back.Local, token));
        Assert.Equal([Path.Join(second, "data.win")], ArchiveDocument.Undelivered(userData));
        Assert.Null(await back.PushAsync(null));
        using var sent = new System.IO.Compression.ZipArchive(new MemoryStream(document.Content));
        using var reader = new StreamReader(await sent.GetEntry("data.win")!.OpenAsync(token));
        Assert.Equal("edited", await reader.ReadToEndAsync(token));
    }

    [Fact]
    public async Task AnUnboundCopyNeverCountsAsWritten()
    {
        var document = new Document(Old);
        var copy = await PickAsync(document, New);
        PickedCopies.Forget(); // the app was ended and no bookmark was taken

        Assert.Equal("app.pickLinkLost", await PickedCopies.WriteBackAsync(copy));
        Assert.True(PickedCopies.Pending(copy));
        await Assert.ThrowsAsync<IOException>(() => Pick.DeliverAsync(copy));
        Assert.Equal(Old, document.Content);
    }

    [Fact]
    public async Task ABookmarkOpensThePickedFileAgainAfterARestart()
    {
        var document = new Document(Old);
        var copy = await PickAsync(document);
        await PickedCopies.KeepAsync(copy);
        PickedCopies.Forget();
        PickedCopies.OpenBookmark = _ => Task.FromResult<PickedCopies.Picked?>(document.Picked);
        await File.WriteAllBytesAsync(copy, New, TestContext.Current.CancellationToken);

        Assert.Null(await PickedCopies.WriteBackAsync(copy));
        Assert.Equal(New, document.Content);
        Assert.False(PickedCopies.Pending(copy));
    }

    [Fact]
    public async Task AFileAnotherAppChangedIsNotOverwrittenUntilAccepted()
    {
        var document = new Document(Old);
        var copy = await PickAsync(document);
        byte[] theirs = [1, 2, 3];
        document.Content = theirs;
        var accept = await PickedCopies.ChangedAsync(copy);
        Assert.NotNull(accept);
        await File.WriteAllBytesAsync(copy, New, TestContext.Current.CancellationToken);

        Assert.Equal("app.pickWriteBackFailed", await PickedCopies.WriteBackAsync(copy));
        Assert.Equal(theirs, document.Content);
        accept();
        Assert.Null(await PickedCopies.WriteBackAsync(copy));
        Assert.Equal(New, document.Content);
        Assert.Null(await PickedCopies.ChangedAsync(copy));
    }

    [Fact]
    public async Task ASaveOverAPickedFileChangedElsewhereAsksFirst()
    {
        var userData = new UserData(_dir.File("user"));
        var document = new Document(await File.ReadAllBytesAsync(TestData.WriteSample(_dir, objects: 1), TestContext.Current.CancellationToken));
        var copy = await PickAsync(document);
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(copy, cancellationToken: TestContext.Current.CancellationToken);
        workspace.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_a"));
        var pipeline = new SavePipeline(userData) { WriteBack = PickedCopies.WriteBackAsync, OriginalChanged = PickedCopies.ChangedAsync };
        document.Content = [1, 2, 3];

        Assert.Equal(SaveFailure.ChangedOnDisk, (await workspace.SaveUnattendedAsync(pipeline, TestContext.Current.CancellationToken)).Failure);
        Assert.Equal([1, 2, 3], document.Content);
        workspace.ConfirmOverwriteChanged = () => Task.FromResult(true);
        Assert.True((await workspace.SaveAsync(pipeline, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(await File.ReadAllBytesAsync(copy, TestContext.Current.CancellationToken), document.Content);
    }

    [Fact]
    public async Task AFailedWritePutsTheOldContentBack()
    {
        var document = new Document(Old);
        var copy = await PickAsync(document, New);
        document.CutAfter = 100_000;

        Assert.Equal("app.pickWriteBackFailed", await PickedCopies.WriteBackAsync(copy));
        Assert.Equal(Old, document.Content);
        Assert.True(PickedCopies.Pending(copy));
        Assert.Null(await PickedCopies.WriteBackAsync(copy)); // the next save gets through
        Assert.Equal(New, document.Content);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteCutShortByTheEndOfTheAppIsUndoneAtTheNextStart(bool truncates)
    {
        var document = new Document(Old) { Truncates = truncates, CutAfter = 100_000, Failure = new ProcessEnd() };
        var copy = await PickAsync(document, New);
        await Assert.ThrowsAsync<ProcessEnd>(() => PickedCopies.WriteBackAsync(copy));
        Assert.NotEqual(Old, document.Content);
        PickedCopies.Forget();
        PickedCopies.OpenBookmark = _ => Task.FromResult<PickedCopies.Picked?>(document.Picked);

        Assert.Equal([("data.win", "app.pickRestored")], await PickedCopies.RecoverAsync());
        Assert.Equal(Old, document.Content);
        Assert.Equal(New, await File.ReadAllBytesAsync(copy, TestContext.Current.CancellationToken));
        Assert.True(PickedCopies.Pending(copy));
        Assert.Empty(await PickedCopies.RecoverAsync());
    }

    [Fact]
    public async Task ACutWriteThatCannotBeUndoneKeepsTheBackupAndSaysSo()
    {
        var document = new Document(Old) { CutAfter = 100_000, Failure = new ProcessEnd() };
        var copy = await PickAsync(document, New);
        await Assert.ThrowsAsync<ProcessEnd>(() => PickedCopies.WriteBackAsync(copy));
        PickedCopies.Forget(); // the permission is gone too

        Assert.Equal([("data.win", "app.pickDamaged")], await PickedCopies.RecoverAsync());
        Assert.Equal(Old, await File.ReadAllBytesAsync(Path.GetDirectoryName(copy) + ".backup", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CleanupKeepsCopiesThatHoldChangesAndFilesInUse()
    {
        var delivered = await PickAsync(new Document(Old));
        var unsent = await PickAsync(new Document(Old), New);
        var open = await PickAsync(new Document(Old));
        PickedCopies.Forget();
        var week = DateTime.UtcNow.AddDays(-7);
        foreach (var copy in new[] { delivered, unsent, open })
        {
            var record = Path.GetDirectoryName(copy) + ".json";
            var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(record, TestContext.Current.CancellationToken))!;
            json["Settled"] = week;
            await File.WriteAllTextAsync(record, json.ToJsonString(), TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(copy, copy == unsent ? week.AddHours(1) : week.AddHours(-1));
        }

        await PickedCopies.CleanAsync(new UserData(_dir.File("home")), open, null);

        Assert.False(File.Exists(delivered));
        Assert.True(File.Exists(unsent));
        Assert.True(File.Exists(open));
    }

    [Fact]
    public async Task OnlyTheOpenFileAndUnsentChangesStayHeld()
    {
        var done = await PickAsync(new Document(Old));
        var open = await PickAsync(new Document(Old));
        var unsent = await PickAsync(new Document(Old), New);

        PickedCopies.Trim(open);

        Assert.Equal("app.pickLinkLost", await PickedCopies.WriteBackAsync(done)); // no bookmark was taken for it
        Assert.Null(await PickedCopies.WriteBackAsync(open));
        Assert.Null(await PickedCopies.WriteBackAsync(unsent));
    }

    [Fact]
    public async Task TwoPicksOfOneDocumentAreOneFile()
    {
        var first = await PickAsync(new Document(Old));
        var again = await PickAsync(new Document(Old));
        var other = await PickAsync(new Document(Old, "content://docs/2"));

        Assert.True(PickedCopies.SameFile(first, again));
        Assert.False(PickedCopies.SameFile(first, other));
        Assert.False(PickedCopies.SameFile(first, _dir.File("data.win")));
    }

    [Fact]
    public async Task AnUnpackThatFailsOrIsOvertakenLeavesNothingToSend()
    {
        var token = TestContext.Current.CancellationToken;
        var apk = await PickAsync(new Document(Old));
        var part = Path.Combine(Path.GetDirectoryName(apk)!, "part");
        void Write()
        {
            Thread.Sleep(30); // the file clock moves past the pick
            File.WriteAllBytes(part, New);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => PickedCopies.UnpackAsync<bool>(apk, () => { Write(); throw new InvalidDataException(); }, token));
        Assert.False(PickedCopies.Pending(apk));

        using var go = new ManualResetEventSlim();
        var first = PickedCopies.UnpackAsync(apk, () => { Write(); go.Wait(token); return true; }, token);
        var second = PickedCopies.UnpackAsync(apk, () => { Write(); return true; }, token);
        await Task.Delay(100, token);
        go.Set();
        await Task.WhenAll(first, second);
        Assert.False(PickedCopies.Pending(apk));
    }

    [Fact]
    public async Task AUtmtBuildDeliversToItsPickedDataFile()
    {
        using var fixture = new UtmtImportTests.Fixture();
        var document = new Document(await File.ReadAllBytesAsync(fixture.BaseFile, TestContext.Current.CancellationToken));
        var copy = await PickAsync(document);
        var projects = new Core.Projects.ProjectService(fixture.UserData)
        {
            Pipeline = () => new SavePipeline(fixture.UserData) { CheckDestination = PickedCopies.CheckAsync, WriteBack = PickedCopies.WriteBackAsync },
        };
        await projects.KeepUtmtAsync(fixture.Main, fixture.BaseFile, copy, overwrite: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(await File.ReadAllBytesAsync(copy, TestContext.Current.CancellationToken), document.Content);
        Assert.False(PickedCopies.Pending(copy));
        document.Content = Old;
        Assert.Equal("save.changedRefused", await PickedCopies.CheckAsync(copy));
    }

    [Fact]
    public Task AHexPatchOfAPickedFileReachesIt() => HeadlessApp.Run(async () =>
    {
        var document = new Document(await File.ReadAllBytesAsync(TestData.WriteSample(_dir, objects: 1)));
        var copy = await PickedCopies.CopyAsync(document.Picked, read: true);
        var window = TabsWorkspaceTests.NewWindow(_dir);
        try
        {
            window.Workspaces.Settings.Update(x => x with { AskRiskyActions = false, AllowUnsafeSilently = true });
            await window.OpenAsync(copy);
            using var source = new HexSource(copy);
            var name = document.Content.AsSpan().IndexOf("obj_0"u8);
            Assert.True(source.Patch(name + 4, "9"u8.ToArray()));

            Assert.True(await window.ApplyHexPatchAsync(copy, source));

            Assert.Equal((byte)'9', document.Content[name + 4]);
            Assert.False(PickedCopies.Pending(copy));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ANewDataFileThatDidNotReachThePickedFileIsNotOpened() => HeadlessApp.Run(async () =>
    {
        var document = new Document([]) { CutAfter = 10 };
        var copy = await PickedCopies.CopyAsync(document.Picked, read: false);
        var window = TabsWorkspaceTests.NewWindow(_dir);
        try
        {
            window.FilePicker = (_, _) => Task.FromResult<string?>(copy);
            await window.NewDataFileAsync();

            Assert.Null(window.Workspaces.Current);
            Assert.Empty(document.Content);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ClosingWithoutSavingDropsTheChangesOfAPickedFile() => HeadlessApp.Run(async () =>
    {
        var document = new Document(await File.ReadAllBytesAsync(TestData.WriteSample(_dir, objects: 1)));
        var copy = await PickedCopies.CopyAsync(document.Picked, read: true);
        var window = TabsWorkspaceTests.NewWindow(_dir);
        try
        {
            await window.OpenAsync(copy);
            await Task.Delay(30);
            await File.WriteAllBytesAsync(copy, Old); // a save that never reached the picked file
            window.Workspaces.Current!.History.Execute(new RenameResourceCommand("objects", "obj_0", "obj_a"));
            window.AskClose = _ => Task.FromResult(CloseChoice.Discard);

            await window.CloseWorkspaceAsync();

            Assert.Equal(document.Content, await File.ReadAllBytesAsync(copy));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task DiscardingPutsThePickedContentBackIntoTheCopy()
    {
        var document = new Document(Old);
        var copy = await PickAsync(document, New);

        await PickedCopies.DiscardAsync(copy);

        Assert.Equal(Old, await File.ReadAllBytesAsync(copy, TestContext.Current.CancellationToken));
        Assert.False(PickedCopies.Pending(copy));
        Assert.Equal(Old, document.Content);
    }
}
