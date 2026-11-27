using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class LastFolderTests
{
    [Fact]
    public void TheFolderOfAPickedFileIsKeptAcrossARestartAndAPickedFolderIsKeptItself()
    {
        using var dir = new TempDir();
        var data = new UserData(dir.File("user"));
        Assert.Null(new LastFolder(data).Current);

        var mods = Directory.CreateDirectory(dir.File("mods")).FullName;
        var last = new LastFolder(data);
        last.Remember(Path.Combine(mods, "a.win"));
        Assert.Equal(mods, new LastFolder(data).Current);

        var other = Directory.CreateDirectory(dir.File("other")).FullName;
        last.Remember(other);
        Assert.Equal(other, new LastFolder(data).Current);
    }

    [Fact]
    public void AnEmptyOrMissingPathChangesNothingAndAFolderThatIsGoneIsNotOffered()
    {
        using var dir = new TempDir();
        var last = new LastFolder(new UserData(dir.File("user")));
        var mods = Directory.CreateDirectory(dir.File("mods")).FullName;
        last.Remember(Path.Combine(mods, "a.win"));
        last.Remember(null);
        last.Remember("");
        last.Remember(dir.File("nowhere/a.win"));
        Assert.Equal(mods, last.Current);

        Directory.Delete(mods);
        Assert.Null(last.Current);
    }
}
