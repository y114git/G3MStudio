using System.Xml.Linq;

namespace G3MStudio.Tests;

public sealed class AndroidProjectTests
{
    [Fact]
    public void TheAndroidBuildLeavesOutHiddenFoldersAndDesktopProbes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "G3MStudio.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var shared = XDocument.Load(Path.Combine(dir.FullName, "G3MStudio.Android", "G3MStudio.Android.csproj"))
            .Descendants().Where(e => e.Name.LocalName is "Compile" or "AvaloniaXaml" && ((string?)e.Attribute("Include"))?.StartsWith("$(Shared)**", StringComparison.Ordinal) == true)
            .ToDictionary(e => e.Name.LocalName, e => ((string?)e.Attribute("Exclude") ?? "").Split(';'));

        Assert.All(shared.Values, excluded => Assert.Contains("$(Shared).*\\**", excluded));
        Assert.Contains("$(Shared)SentryCheck.cs", shared["Compile"]);
        Assert.Contains("$(Shared)MainWindow.MemoryProbe.cs", shared["Compile"]);
    }
}
