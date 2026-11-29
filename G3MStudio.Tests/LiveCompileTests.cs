using G3MLib.DataFile;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class LiveCompileTests
{
    private const string Entry = "gml_Script_probe";

    private static async Task<Workspace> Open(TempDir dir, byte? major)
    {
        var workspace = await CodeIntelUiTests.Open(dir);
        if (major is { } m) workspace.Data.GeneralInfo.Major = m; // a generated file cannot be written as GameMaker Studio 1, so the open model is changed
        return workspace;
    }

    [Fact]
    public async Task ASemanticErrorShowsBeforeApplyAndTheDataStaysAsItWas()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, null);
        var code = workspace.Data.Code.ByName(Entry)!;
        var (instructions, strings, entries) = (code.Instructions.Count, workspace.Data.Strings.Count, workspace.Data.Code.Count);
        var errors = LiveCompile.Check(workspace, Entry, "break;", CancellationToken.None);
        Assert.NotNull(errors);
        Assert.Contains(errors, d => d.Message.Contains("Break", StringComparison.Ordinal));
        Assert.Empty(LiveCompile.Check(workspace, Entry, "var a = 1; a += 2;", CancellationToken.None)!);
        Assert.Equal((instructions, strings, entries), (code.Instructions.Count, workspace.Data.Strings.Count, workspace.Data.Code.Count));
        Assert.Equal(0, workspace.History.Version);
    }

    [Fact]
    public async Task CodeThatIsValidInGameMakerStudio1ShowsNoError()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, 1);
        Assert.False(workspace.Gms2OrLater);
        Assert.Empty(LiveCompile.Check(workspace, Entry, "var i;\nfor (i = 0; i < 3; i += 1) { x = i; }\nreturn x;", CancellationToken.None)!);
    }

    [Fact]
    public async Task ACancelledCheckThrowsAndAnUnknownEntryIsLeftToTheParser()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, null);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => LiveCompile.Check(workspace, Entry, "x = 1;", cancelled.Token));
        Assert.Null(LiveCompile.Check(workspace, "gml_Script_missing", "x = 1;", CancellationToken.None));
    }

    [Fact]
    public async Task TheLiveCheckOfATabShowsACompileErrorBeforeApplyWithoutEditingTheData()
    {
        await CodeIntelUiTests.WithTab(async (tab, workspace, _) =>
        {
            var version = workspace.History.Version;
            await tab.CheckLiveAsync();
            Assert.Contains(workspace.Problems.All, p => p.Source == Entry && p.Message.Contains("Break", StringComparison.Ordinal));
            Assert.Equal(version, workspace.History.Version);
        }, "break; ");
    }

    [Fact]
    public async Task ACheckStaysFastOnTheSameData()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, null);
        LiveCompile.Check(workspace, Entry, "x = 1;", CancellationToken.None); // the first run builds the context
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) LiveCompile.Check(workspace, Entry, "var a = 1; repeat (3) { a += 2; } return a;", CancellationToken.None);
        Budget.AssertUnder(watch.Elapsed.TotalMilliseconds / 20, 50, "live compile check");
    }
}
