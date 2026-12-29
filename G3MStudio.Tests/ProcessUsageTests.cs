using System.Diagnostics;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ProcessUsageTests
{
    [Fact]
    public void OneBusyCoreTakesAQuarterOfFour()
    {
        var sample = new ProcessUsage(Stopwatch.Frequency * 2, TimeSpan.FromSeconds(2));
        Assert.Equal(25, sample.PercentSince(default, 4));
        Assert.Equal(100, sample.PercentSince(default, 1));
        Assert.Equal(0, sample.PercentSince(sample, 1));
    }

    [Fact]
    public void TheCurrentProcessHasResidentMemory() => Assert.True(ProcessUsage.MemoryBytes() > 0);
}
