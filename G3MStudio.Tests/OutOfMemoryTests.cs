using G3MLib.DataFile;
using G3MStudio.Core.Notifications;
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
