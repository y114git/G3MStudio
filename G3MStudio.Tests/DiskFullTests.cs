using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class DiskFullTests
{
    private static readonly int FullCode = OperatingSystem.IsWindows() ? 112 : 28;

    [Fact]
    public void OnlyAnIoErrorOfAFullDriveCounts()
    {
        Assert.True(DiskFull.Is(new IOException("No space left on device", FullCode)));
        Assert.False(DiskFull.Is(new IOException("in use", OperatingSystem.IsWindows() ? 32 : 11)));
        Assert.True(DiskFull.Is(DiskFull.Error("Not enough free space to save"))); // the check before a save is reported as a full drive, not as a fault
        Assert.False(DiskFull.Is(new InvalidOperationException()));
    }

    [Fact]
    public void FreeSpaceIsReadFromTheDeepestMountThatHoldsTheFile()
    {
        var s = Path.DirectorySeparatorChar;
        string[] roots = [$"{s}", $"{s}storage{s}emulated", $"{s}storage{s}emulated2", $"{s}data"];
        Assert.Equal($"{s}storage{s}emulated", DiskFull.MountOf($"{s}storage{s}emulated{s}0{s}Download{s}game.apk", roots)); // not the root, and not a sibling with a longer name
        Assert.Equal($"{s}", DiskFull.MountOf($"{s}home{s}game.win", roots));
    }
}
