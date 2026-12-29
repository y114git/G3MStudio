using G3MLib.DataFile;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

#pragma warning disable CA2201 // the tests stand in for the runtime running out of memory

public sealed class OutOfMemoryTests
{
    private static OutOfMemoryException Full() => new();

    [Fact]
    public void RunningOutOfMemoryIsSeenThroughTheWrappingOfTheLibraryAndOfParallelLoops()
    {
        Assert.True(OutOfMemory.Is(Full()));
        Assert.True(OutOfMemory.Is(new InsufficientMemoryException()));
        Assert.True(OutOfMemory.Is(new AggregateException(Full(), new AggregateException(Full()))));
        Assert.True(OutOfMemory.Is(new GameMakerSerializationException("while writing", new GameMakerSerializationException("x", Full()))));
        Assert.False(OutOfMemory.Is(new AggregateException(Full(), new InvalidOperationException("a real fault"))));
        Assert.False(OutOfMemory.Is(new AggregateException()));
        Assert.False(OutOfMemory.Is(new IOException("disk")));
    }

    [Fact]
    public async Task AWrappedFailureFreesMemoryAndTriesOnceMore()
    {
        var (tries, relieved) = (0, 0);
        var result = await MemoryLimit.RetryOnOutOfMemoryAsync(() => ++tries == 1 ? Task.FromException<int>(new AggregateException(Full())) : Task.FromResult(tries), () => relieved++);
        Assert.Equal((2, 1), (result, relieved));
    }

    [Theory]
    [InlineData(Trigger.AfterDelay)]
    [InlineData(Trigger.OnFocusLoss)]
    public async Task AnAutomaticSyncThatRunsOutOfMemoryIsNotTriedAgainUntilASaveGoesThrough(Trigger trigger)
    {
        using var dir = new TempDir();
        var users = new UserData(dir.File("user"));
        var service = new WorkspaceService(users, RecentFiles.Load(users));
        var path = TestData.WriteSample(dir, objects: 2, withCode: true);
        var workspace = await service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        var link = await service.Projects.EnableAsync(workspace, dir.File("projects"), remember: true, cancellationToken: TestContext.Current.CancellationToken);
        link.UpdateSettings(new ProjectSettings(Trigger.Off, 2, trigger, 5));
        var tries = 0;
        var full = new SavePipeline(users) { Hook = (step, _) => { if (step == SaveStep.Writing) { tries++; throw Full(); } } };
        Task Automatic(SavePipeline pipeline, int minutes) =>
            trigger == Trigger.AfterDelay ? link.TickAsync(DateTimeOffset.Now.AddMinutes(minutes), pipeline) : link.FocusLostAsync(pipeline);

        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 7;"));
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => Automatic(full, 1));
        Assert.True(OutOfMemory.Is(failure));
        await Automatic(full, 60);
        await Automatic(full, 120);
        Assert.Equal(1, tries);
        Assert.Equal(1, link.NotSynced); // the edit is still there

        Assert.True((await link.SyncAsync(new SavePipeline(users), cancellationToken: TestContext.Current.CancellationToken)).Saved);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 8;"));
        await Automatic(new SavePipeline(users), 180);
        Assert.Equal(0, link.NotSynced);
        service.Close();
    }

    [Fact]
    public async Task BackgroundWorkThatRunsOutOfMemoryOnSeveralWorkersGivesOneMessage()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                Task.FromException(new AggregateException(Full(), Full(), Full())).Forget("test.memory");
                await CommandSweep.Pump(5);
                Assert.Single(window.Notifications.Active, n => n.Level == NotificationLevel.Error);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
