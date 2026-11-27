using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class RecentScriptsTests
{
    [Fact]
    public void TheNewestScriptComesFirstAndARepeatMovesToTheFront()
    {
        using var dir = new TempDir();
        var list = RecentScripts.Load(new UserData(dir.File("user")));
        list.Add(dir.File("a.csx"));
        list.Add(dir.File("b.csx"));
        list.Add(dir.File("a.csx"));
        Assert.Equal([Path.GetFullPath(dir.File("a.csx")), Path.GetFullPath(dir.File("b.csx"))], list.Paths);
    }

    [Fact]
    public void ThereAreAtMostTenAndTheyComeBackAfterARestart()
    {
        using var dir = new TempDir();
        var data = new UserData(dir.File("user"));
        var list = RecentScripts.Load(data);
        for (var i = 0; i < 15; i++) list.Add(dir.File($"s{i}.csx"));
        Assert.Equal(RecentScripts.Max, list.Paths.Count);
        Assert.Equal(Path.GetFullPath(dir.File("s14.csx")), RecentScripts.Load(data).Paths[0]);
        Assert.Equal(list.Paths, RecentScripts.Load(data).Paths);
    }

    [Fact]
    public void RemoveAndClearEmptyTheListAndADamagedFileStartsEmpty()
    {
        using var dir = new TempDir();
        var data = new UserData(dir.File("user"));
        var list = RecentScripts.Load(data);
        list.Add(dir.File("a.csx"));
        list.Add(dir.File("b.csx"));
        list.Remove(Path.GetFullPath(dir.File("a.csx")));
        Assert.Single(list.Paths);
        list.Clear();
        Assert.Empty(RecentScripts.Load(data).Paths);
        File.WriteAllText(data.Combine("recent-scripts.json"), "{ not json");
        Assert.Empty(RecentScripts.Load(data).Paths);
    }
}
