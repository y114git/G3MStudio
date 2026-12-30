using G3MLib.DataFile;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class SavePipelineTests
{
    private static SavePipeline Pipeline(TempDir dir, int backups = 3, Action<SaveStep, string>? hook = null) =>
        new(new UserData(dir.File("user")), backups) { Hook = hook, LockRetries = 1, LockRetryDelay = TimeSpan.FromMilliseconds(10) };

    private static void AssertValidFile(string path, int objects)
    {
        using var stream = File.OpenRead(path);
        using var back = GameMakerIO.Read(stream);
        Assert.Equal(objects, back.GameObjects.Count);
    }

    // Links need a privilege on Windows (developer mode or an elevated user); without it the check cannot be set up here.
    private static void Link(string link, string to)
    {
        try { File.CreateSymbolicLink(link, to); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { Assert.Skip("Symbolic links cannot be created here: " + e.Message); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALinkUnderTheTempNameOrTheTargetNameIsReplacedNotWrittenThrough(bool linkIsTemp)
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        var victim = dir.File("victim.bin");
        await File.WriteAllTextAsync(victim, "keep", TestContext.Current.CancellationToken);
        if (linkIsTemp) Link(target + SavePipeline.NextSuffix, victim);
        else
        {
            File.Delete(target);
            Link(target, victim);
        }

        using var data = TestData.Create(5);
        var result = await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Saved);
        Assert.Equal("keep", await File.ReadAllTextAsync(victim, TestContext.Current.CancellationToken));
        AssertValidFile(target, 5);
    }

    [Fact]
    public async Task ASaveWhoseWindowThreadIsGoneStillEndsAndLetsTheNextOneRun()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(2);
        using var writing = new ManualResetEventSlim();
        SaveFromADeadLoop(Pipeline(dir, hook: (step, _) => { if (step == SaveStep.Writing) writing.Set(); }), data, dir.File("one.win"));
        Assert.True(writing.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        var second = await Pipeline(dir).SaveAsync(data, dir.File("two.win"), cancellationToken: TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(second.Saved);
        AssertValidFile(dir.File("one.win"), 2);
    }

    private static void SaveFromADeadLoop(SavePipeline pipeline, GameMakerData data, string target)
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DeadLoop());
        try { _ = pipeline.SaveAsync(data, target); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    // The loop of a window that ended: what is posted to it never runs.
    private sealed class DeadLoop : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    [Fact]
    public async Task ATemporaryModelChangeForACopyWaitsForARunningSaveAndIsUndone()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var data = TestData.Create(2);
        using var firstWritten = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = true;
        var pipeline = Pipeline(dir, hook: (step, _) =>
        {
            if (step != SaveStep.Written || !first) return;
            first = false;
            firstWritten.Set();
            release.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        });
        var changed = false;
        var undone = false;

        var one = Task.Run(() => pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(firstWritten.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "the first save never reached the write step");
        var two = Task.Run(() => pipeline.SaveAsync(data, dir.File("copy.win"), cancellationToken: TestContext.Current.CancellationToken, changeModel: () =>
        {
            changed = true;
            return Task.FromResult<Action?>(() => undone = true);
        }), TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(changed); // the real save is still writing: the copy must not touch the model yet
        release.Set();

        Assert.True((await one).Saved);
        Assert.True((await two).Saved);
        data.Dispose();
        Assert.True(changed);
        Assert.True(undone);
    }

    [Fact]
    public async Task ASecondSaveWaitsForTheFirstInsteadOfTakingItsTempFile()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var data = TestData.Create(4);
        using var firstWritten = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = true;
        var pipeline = Pipeline(dir, hook: (step, _) =>
        {
            if (step != SaveStep.Written || !first) return;
            first = false;
            firstWritten.Set();
            release.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        });

        var one = Task.Run(() => pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(firstWritten.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "the first save never reached the write step");
        var two = Task.Run(() => pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(two.IsCompleted);
        release.Set();

        Assert.True((await one).Saved);
        Assert.True((await two).Saved);
        data.Dispose();
        AssertValidFile(target, 4);
        Assert.False(File.Exists(target + SavePipeline.NextSuffix));
    }

    [Fact]
    public async Task SaveReplacesTheTargetAndLeavesNoTempFile()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        using var data = TestData.Create(5);

        var result = await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Saved);
        AssertValidFile(target, 5);
        Assert.False(File.Exists(target + SavePipeline.NextSuffix));
    }

    [Fact]
    public async Task SaveRotatesAtMostTheConfiguredNumberOfBackupsNewestFirst()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var pipeline = Pipeline(dir, backups: 2);
        for (var objects = 2; objects <= 5; objects++)
        {
            using var data = TestData.Create(objects);
            Assert.True((await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        }

        AssertValidFile(target, 5);
        AssertValidFile(pipeline.BackupSlot(target, 1), 4);
        AssertValidFile(pipeline.BackupSlot(target, 2), 3);
        Assert.False(File.Exists(pipeline.BackupSlot(target, 3)));
    }

    [Fact]
    public async Task MoreThanThreeBackupsAreKeptNewestFirst()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var pipeline = Pipeline(dir, backups: 6);
        for (var objects = 2; objects <= 9; objects++)
        {
            using var data = TestData.Create(objects);
            Assert.True((await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        }

        for (var slot = 1; slot <= 6; slot++) AssertValidFile(pipeline.BackupSlot(target, slot), 9 - slot);
        Assert.False(File.Exists(pipeline.BackupSlot(target, 7)));
    }

    [Fact]
    public async Task LoweringTheCountRemovesTheExtraBackups()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        for (var objects = 2; objects <= 6; objects++)
        {
            using var data = TestData.Create(objects);
            Assert.True((await Pipeline(dir, backups: 5).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        }

        using var last = TestData.Create(7);
        var small = Pipeline(dir, backups: 2);
        Assert.True((await small.SaveAsync(last, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);

        AssertValidFile(small.BackupSlot(target, 1), 6);
        AssertValidFile(small.BackupSlot(target, 2), 5);
        for (var slot = 3; slot <= 5; slot++) Assert.False(File.Exists(small.BackupSlot(target, slot)));
    }

    [Fact]
    public async Task LoweringTheCountRemovesExtraBackupsAboveAMissingSlot()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        for (var objects = 2; objects <= 6; objects++)
        {
            using var data = TestData.Create(objects);
            Assert.True((await Pipeline(dir, backups: 5).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        }

        var small = Pipeline(dir, backups: 2);
        File.Delete(small.BackupSlot(target, 3)); // deleted by hand: slots 4 and 5 are still there
        using var last = TestData.Create(7);
        Assert.True((await small.SaveAsync(last, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);

        for (var slot = 3; slot <= 5; slot++) Assert.False(File.Exists(small.BackupSlot(target, slot)));
        Assert.True(File.Exists(small.BackupSlot(target, 2)));
    }

    [Fact]
    public void TheBackupCountIsClampedToTheSettingsRange()
    {
        using var dir = new TempDir();
        Assert.Equal(AppSettings.MaxBackups, Pipeline(dir, backups: 99999).BackupCount);
        Assert.Equal(1, Pipeline(dir, backups: 0).BackupCount);
        Assert.Equal(40, Pipeline(dir, backups: 40).BackupCount);
        Assert.Equal(100, Pipeline(dir, backups: 150).BackupCount); // every backup is a full copy, so the range stops at 100
    }

    [Fact]
    public async Task SaveToANewPathWritesWithoutBackup()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(2);
        var target = dir.File("new.win");
        var pipeline = Pipeline(dir);

        Assert.True((await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        AssertValidFile(target, 2);
        Assert.False(File.Exists(pipeline.BackupSlot(target, 1)));
    }

    [Fact]
    public async Task ABrokenWriteIsRefusedAndTheTargetIsUntouched()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        var before = await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken);
        using var data = TestData.Create(5);
        var pipeline = Pipeline(dir, hook: (step, next) =>
        {
            if (step == SaveStep.Written) File.WriteAllBytes(next, File.ReadAllBytes(next)[..200]);
        });

        var result = await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Saved);
        Assert.Equal(SaveFailure.ValidationFailed, result.Failure);
        Assert.Equal(before, (await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken)));
        Assert.False(File.Exists(target + SavePipeline.NextSuffix));
    }

    [Fact]
    public async Task CancelWhileWritingKeepsTheTargetAndRemovesTheTempFile()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        var before = await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken);
        using var data = TestData.Create(5);
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Pipeline(dir, hook: (step, _) => { if (step == SaveStep.Writing) cts.Cancel(); }).SaveAsync(data, target, cancellationToken: cts.Token));

        Assert.Equal(before, (await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken)));
        Assert.False(File.Exists(target + SavePipeline.NextSuffix));
    }

    [Theory]
    [InlineData(SaveStep.Writing)]
    [InlineData(SaveStep.Written)]
    [InlineData(SaveStep.Validated)]
    [InlineData(SaveStep.BackupRotated)]
    [InlineData(SaveStep.BackedUp)]
    [InlineData(SaveStep.Replaced)]
    public async Task AKillAtAnyStepLeavesTheOldOrTheNewValidFile(SaveStep killAt)
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        var before = await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken);
        using var data = TestData.Create(5);
        var killing = Pipeline(dir, hook: (step, _) => { if (step == killAt) throw new SaveInterruptedException(); });

        await Assert.ThrowsAsync<SaveInterruptedException>(() => killing.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken));

        if (killAt != SaveStep.Replaced) Assert.Equal(before, (await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken)));
        AssertValidFile(target, killAt == SaveStep.Replaced ? 5 : 3);

        // The next save starts from whatever the kill left behind and completes.
        var again = await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(again.Saved, again.Message);
        AssertValidFile(target, 5);
        Assert.False(File.Exists(target + SavePipeline.NextSuffix));
    }

    [Fact]
    public async Task ABackupFolderThatCannotBeUsedCostsTheBackupNotTheSave()
    {
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        using var data = TestData.Create(5);
        var pipeline = Pipeline(dir);
        await File.WriteAllTextAsync(dir.File("user/backups"), "x", TestContext.Current.CancellationToken); // a file where the backup folder belongs

        var result = await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Saved);
        Assert.NotNull(result.BackupFailure);
        AssertValidFile(target, 5);
    }

    [Fact]
    public async Task AReadOnlyTargetIsReportedAsReadOnlyNotLocked()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix rename ignores the flag of the target.
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        using var data = TestData.Create(5);
        File.SetAttributes(target, FileAttributes.ReadOnly);
        try
        {
            var result = await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Saved);
            Assert.Equal(SaveFailure.ReadOnly, result.Failure);
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task ALockedTargetIsRetriedThenReportedWithItsHolderAndTheEditsStay()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix rename ignores open handles, so there is no lock to hit.
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 3);
        var before = await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken);
        using var data = TestData.Create(5);

        SaveResult result;
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            result = await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Saved);
        Assert.Equal(SaveFailure.Locked, result.Failure);
        Assert.False(string.IsNullOrEmpty(result.Holder));
        Assert.Equal(before, (await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken)));
        Assert.Equal(5, data.GameObjects.Count);

        Assert.True((await Pipeline(dir).SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
    }

    [Fact]
    public async Task FailedSavesLeaveTheBackupSlotsAsTheyWere()
    {
        if (!OperatingSystem.IsWindows()) return; // needs a lock on the target
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var pipeline = Pipeline(dir);
        for (var objects = 2; objects <= 4; objects++)
        {
            using var data = TestData.Create(objects);
            Assert.True((await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
        }

        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            for (var attempt = 0; attempt < 4; attempt++)
            {
                using var data = TestData.Create(9);
                Assert.False((await pipeline.SaveAsync(data, target, cancellationToken: TestContext.Current.CancellationToken)).Saved);
            }

        AssertValidFile(pipeline.BackupSlot(target, 1), 3);
        AssertValidFile(pipeline.BackupSlot(target, 2), 2);
        AssertValidFile(pipeline.BackupSlot(target, 3), 1);
        Assert.False(File.Exists(pipeline.BackupSlot(target, 1) + ".part"));
    }

    [Fact]
    public async Task AGroupFileThatCannotBeReplacedPutsTheOnesAlreadyReplacedBack()
    {
        if (!OperatingSystem.IsWindows()) return; // needs a lock on the second file
        using var dir = new TempDir();
        var target = TestData.WriteSample(dir, objects: 1);
        var (first, second) = (dir.File("audiogroup1.dat"), dir.File("audiogroup2.dat"));
        await File.WriteAllBytesAsync(first, [1, 2, 3], TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(second, [4, 5, 6], TestContext.Current.CancellationToken);
        var pipeline = Pipeline(dir);
        SidecarWrite[] sidecars = [new(first, temp => File.WriteAllBytes(temp, [9, 9])), new(second, temp => File.WriteAllBytes(temp, [8, 8]))];

        SaveResult result;
        using (new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var data = TestData.Create(3)) result = await pipeline.SaveAsync(data, target, sidecars: sidecars, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Saved);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(first, TestContext.Current.CancellationToken));
        Assert.Equal([4, 5, 6], await File.ReadAllBytesAsync(second, TestContext.Current.CancellationToken));
        AssertValidFile(target, 1);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.g3mnew"));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part", SearchOption.AllDirectories));
    }
}
