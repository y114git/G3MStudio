using G3MLib.DataFile;
using Avalonia.LogicalTree;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class StringUseTests
{
    [Fact]
    public async Task AResourceNameStringHasAtLeastOneUseAndAnUnusedStringHasNone()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);

        var name = workspace.Data.GameObjects[0].Name;
        Assert.True(await UsageSearch.CountAsync(workspace, name, TestContext.Current.CancellationToken) >= 1);
        using var lonely = new G3MLib.DataFile.Models.GameMakerString("nobody uses this");
        Assert.Equal(0, await UsageSearch.CountAsync(workspace, lonely, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AResourceNameIsListedAsAName()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        await HeadlessApp.Run(() =>
        {
            var window = new StringsWindow(workspace);
            var list = window.GetLogicalDescendants().OfType<Avalonia.Controls.ListBox>().Single(l => l.Name == "StringList");
            var rows = list.Items.Select(i => i?.ToString() ?? "").ToList();
            Assert.Contains(rows, r => r.Contains("[" + Localization.Loc.Current["strings.kindName"] + "]", StringComparison.Ordinal) && r.EndsWith("obj_0", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task OnceTheIndexIsBuiltAStringIsLabelledByHowItIsUsed()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        workspace.Data.Strings.MakeString("zzz_nothing_uses_this", out _);
        await HeadlessApp.Run(async () =>
        {
            var window = new StringsWindow(workspace);
            var list = window.GetLogicalDescendants().OfType<Avalonia.Controls.ListBox>().Single(l => l.Name == "StringList");
            var unused = "[" + Localization.Loc.Current["strings.kindUnused"] + "]";
            for (var wait = 0; wait < 100 && !list.Items.Any(i => i?.ToString()?.Contains(unused, StringComparison.Ordinal) == true); wait++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            var rows = list.Items.Select(i => i?.ToString() ?? "").ToList();
            Assert.Contains(rows, r => r.Contains(unused, StringComparison.Ordinal) && r.EndsWith("zzz_nothing_uses_this", StringComparison.Ordinal));
            Assert.Contains(rows, r => r.Contains("[" + Localization.Loc.Current["strings.kindName"] + "]", StringComparison.Ordinal) && r.EndsWith("obj_0", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task TheInspectorShowsTheSelectedResourceAndItsUses()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        await HeadlessApp.Run(async () =>
        {
            var panel = new Panels.InspectorPanel(() => { });
            var texts = panel.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().ToDictionary(t => t.Name ?? "");
            Assert.Equal(Localization.Loc.Current["inspector.none"], texts["InspectorName"].Text);
            await panel.ShowAsync(workspace, "objects:obj_0");
            Assert.Equal("obj_0", texts["InspectorName"].Text);
            Assert.Equal(Localization.Loc.Current["explorer.type.objects"] + ", ID 0", texts["InspectorType"].Text);
            // No reference index yet: the count waits for the button, so a selection does not build the index of the whole file.
            var count = panel.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().Single(b => b.Name == "InspectorCountUses");
            Assert.True(count.IsVisible);
            Assert.True(string.IsNullOrEmpty(texts["InspectorUses"].Text));
            Assert.False(ReferenceCache.Of(workspace.Data).IsBuilt);
            count.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await CommandSweep.Until(() => !string.IsNullOrEmpty(texts["InspectorUses"].Text));
            Assert.False(count.IsVisible);
            // With the index built, the next selection counts at once.
            await panel.ShowAsync(workspace, "objects:obj_1");
            Assert.False(count.IsVisible);
            Assert.False(string.IsNullOrEmpty(texts["InspectorUses"].Text));
            await panel.ShowAsync(workspace, null);
            Assert.Equal(Localization.Loc.Current["inspector.none"], texts["InspectorName"].Text);
        });
    }

    [Fact]
    public async Task GmlNamesAreClassifiedFromTheBuiltinsAndTheOpenFile()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        var classify = Editor.GmlNames.For(workspace);
        Assert.Equal("BuiltinFunction", classify("show_debug_message"));
        Assert.Equal("Asset", classify("obj_0"));
        Assert.Equal("BuiltinConstant", classify("pi"));
        Assert.Null(classify("my_local_variable"));
    }
}
