using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Files that miss whole sections or hold empty slots: every tab, every command and every basic edit must work or refuse with a message, never crash.</summary>
public sealed class OddFileSweepTests
{
    public const string Yyc = "a game without code", Group = "an audio group file", Gaps = "empty slots in every list";

    // A game compiled to machine code has no code, variable or function section, and nothing points at code.
    private static string Write(TempDir dir, string kind)
    {
        var path = dir.File(kind == Group ? "audiogroup1.dat" : "data.win");
        if (kind == Group)
        {
            ExternalAudioTests.WriteGroup(path, WavEdit.Silence(1), WavEdit.Silence(1));
            return path;
        }

        using var data = CopyResourcesTests.Source();
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.New(data, "rooms", "rm_a"));
        if (kind == Yyc)
        {
            foreach (var script in data.Scripts) script.Code = null;
            foreach (var action in data.GameObjects.SelectMany(o => o.Events).SelectMany(e => e).SelectMany(e => e.Actions)) action.CodeId = null;
            data.GlobalInitScripts?.Clear();
            foreach (var chunk in new[] { "CODE", "VARI", "FUNC" }) data.FORM.Chunks.Remove(chunk);
        }

        return TestData.Write(path, data);
    }

    private static readonly string[] Lists = ["sprites", "tileSets", "sounds", "paths", "scripts", "shaders", "fonts", "timelines", "objects", "rooms", "sequences", "animationCurves", "particleSystems", "code", "embeddedAudio", "audioGroups", "textureGroups"];

    private static void MakeGaps(Workspace workspace)
    {
        using (workspace.Lock.Write())
            foreach (var type in ResourceTypes.All.Where(t => Lists.Contains(t.Key)))
                if (type.List?.Invoke(workspace.Data) is { Count: > 0 } list) list.Insert(0, null);
    }

    [Theory]
    [InlineData(Yyc)]
    [InlineData(Group)]
    [InlineData(Gaps)]
    public async Task EveryTabCommandAndEditSurvives(string kind)
    {
        using var dir = new TempDir();
        using var probe = new SweepProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var path = Write(dir, kind);
        await HeadlessApp.Run(async () =>
        {
            var window = CommandSweep.NewWindow(dir, true);
            try
            {
                await window.OpenAsync(path);
                var workspace = window.Workspaces.Current!;
                if (kind == Gaps) MakeGaps(workspace);
                foreach (var type in ResourceTypes.All)
                {
                    if (type.Items(workspace.Data)?.FirstOrDefault(i => ResourceTypes.NameOf(i).Length > 0) is not { } first) continue;
                    probe.Where = $"{kind}: tab {type.Key}";
                    CommandSweep.Step(probe, "open", () => window.Docking.OpenTab(type.Key == "code" ? "code" : "resource", ResourceTypes.KeyOf(type.Key, ResourceTypes.NameOf(first)), false));
                    await CommandSweep.Pump(5);
                }

                await CommandSweep.Run(window, probe, kind, false, cancel: cts.Token);
                probe.Where = kind + ": memory";
                CommandSweep.Step(probe, "idle pages", () => PagePixels.Idle(workspace.Data, TimeSpan.Zero, 0));
                foreach (var edit in Edits(workspace.Data))
                {
                    probe.Where = $"{kind}: edit {edit.Kind} {string.Join(' ', edit.Args.Values.Take(3).Select(v => v.Length > 20 ? v[..20] : v))}";
                    var done = 0;
                    CommandSweep.Step(probe, "do", () => { try { done = workspace.Edit(edit) ? 1 : 0; } catch (InvalidOperationException) { } });
                    if (done == 1) CommandSweep.Step(probe, "undo", workspace.Undo);
                    await CommandSweep.Pump();
                }

                SweepProbe.Flush();
            }
            finally
            {
                window.Close();
            }
        });
        Assert.True(probe.Errors.Count == 0, string.Join("\n---\n", probe.Errors.Distinct()));
    }

    private static IEnumerable<EditCommand> Edits(GameMakerData data)
    {
        foreach (var type in ResourceListCommand.Creatable) yield return new ResourceListCommand(type, ResourceListCommand.New, "new_" + type);
        foreach (var type in ResourceTypes.All.Where(t => ResourceListCommand.Deletable.Contains(t.Key)))
            if (type.Items(data)?.FirstOrDefault(i => ResourceTypes.NameOf(i).Length > 0) is { } first) yield return new ResourceListCommand(type.Key, ResourceListCommand.Delete, ResourceTypes.NameOf(first));
        foreach (var type in ResourceTypes.All.Where(t => ResourceDuplicate.All.Contains(t.Key)))
            if (type.Items(data)?.Select(ResourceTypes.NameOf).FirstOrDefault(n => n.Length > 0) is { } source) yield return ResourceDuplicate.Build(type.Key, source, "copy_" + type.Key);
        if (data.GameObjects?.Select(o => o?.Name?.Content).FirstOrDefault(n => n is not null) is { } owner)
        {
            yield return new ObjectEventCommand(owner, ObjectEventCommand.Add, (uint)EventType.Destroy, 0);
            yield return new ObjectEventCommand(owner, ObjectEventCommand.Remove, (uint)EventType.Create, 0);
        }

        if (data.EmbeddedAudio?.Select(a => a?.Name?.Content).FirstOrDefault(n => n is not null) is { } audio) yield return new ReplaceEmbeddedAudioCommand(audio, WavEdit.Silence(2));
        yield return new GroupListCommand(true, GroupListCommand.New, "", "audiogroup_new");
    }

    [Fact]
    public async Task AScriptThatLeavesAnEmptyFrameSlotDoesNotMakeAFileNobodyCanRead()
    {
        using var dir = new TempDir();
        var service = new WorkspaceService(new UserData(dir.File("user")), RecentFiles.Load(new UserData(dir.File("user"))));
        await service.OpenAsync(Write(dir, ""), cancellationToken: TestContext.Current.CancellationToken);
        var workspace = Assert.IsType<Workspace>(service.Current);
        await workspace.ApplyBulkAsync(() => workspace.Data.Sprites.First(s => s is not null).Textures.Add(null!));
        Assert.DoesNotContain(null, workspace.Data.Sprites.First(s => s is not null).Textures);
        var saved = await workspace.SaveAsync(new SavePipeline(new UserData(dir.File("user"))), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(saved.Saved, saved.Message);
        service.Close();
    }

    [Fact]
    public async Task AnUndoDropsTheEditItsOwnEventsSetOff()
    {
        using var dir = new TempDir();
        var service = new WorkspaceService(new UserData(dir.File("user")), RecentFiles.Load(new UserData(dir.File("user"))));
        await service.OpenAsync(Write(dir, ""), cancellationToken: TestContext.Current.CancellationToken);
        var workspace = Assert.IsType<Workspace>(service.Current);
        workspace.Edit(ResourceTemplates.New(workspace.Data, "objects", "obj_new"));
        bool? nested = null;
        void OnChanged() => nested = workspace.Edit(ResourceTemplates.New(workspace.Data, "objects", "obj_nested")); // a text box that loses the focus because its view goes
        workspace.History.Changed += OnChanged;
        workspace.Undo();
        workspace.History.Changed -= OnChanged;
        Assert.False(nested);
        Assert.True(workspace.History.CanRedo);
        Assert.DoesNotContain(workspace.Data.GameObjects, o => o?.Name?.Content is "obj_new" or "obj_nested");
        service.Close();
    }

    [Fact]
    public async Task AFileThatClosesWhileAReadHoldsTheModelIsReleasedAfterTheRead()
    {
        using var dir = new TempDir();
        var service = new WorkspaceService(new UserData(dir.File("user")), RecentFiles.Load(new UserData(dir.File("user"))));
        await service.OpenAsync(Write(dir, ""), cancellationToken: TestContext.Current.CancellationToken);
        var workspace = Assert.IsType<Workspace>(service.Current);
        using var reading = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var read = Task.Run(() =>
        {
            using (workspace.Lock.Read())
            {
                reading.Set();
                done.Wait(TestContext.Current.CancellationToken);
                return workspace.Data.Sprites.Count;
            }
        }, TestContext.Current.CancellationToken);
        reading.Wait(TestContext.Current.CancellationToken);
        service.Close();
        Assert.False(workspace.Released.IsCompleted);
        done.Set();
        Assert.True(await read > 0);
        await workspace.Released.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
