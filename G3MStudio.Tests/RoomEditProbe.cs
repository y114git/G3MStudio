using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Rooms;

#pragma warning disable CA2000, CA1849, CA2025 // windows and models made for a measurement only

namespace G3MStudio.Tests;

/// <summary>
/// Times the commands of the room editor on one room, the way the canvas issues them: the edit itself (history, notifications, the rebuild of the picture) and
/// the work that follows on the UI thread until the room is drawn again. Shared by the budget test (generated room) and the local real-file profile.
/// </summary>
internal sealed class RoomEditProbe(Workspace workspace, GameMakerRoom room, RoomPreview preview)
{
    private readonly string _name = room.Name.Content ?? "";

    public Dictionary<string, double> Results { get; } = [];


    /// <summary>Runs the action, then the jobs that follow it (the room rebuild is posted back to the UI thread) until the room is ready, then a render tick. Returns milliseconds.</summary>
    public double Time(string label, Action action, int repeat = 5)
    {
        var times = new List<double>();
        var edits = new List<double>();
        for (var i = 0; i < repeat; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            edits.Add(watch.Elapsed.TotalMilliseconds);
            WaitReady();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        // The edit call is the work of the UI thread: the command, the notifications and the change to the draw list (a whole rebuild runs inside it too).
        // What follows in the jobs is the headless software draw of the frame, which the real window does on its render thread.
        Results[label + " [edit call]"] = edits.Order().ElementAt(edits.Count / 2);
        var median = times.Order().ElementAt(times.Count / 2);
        Results[label] = median;
        return median;
    }

    private void WaitReady()
    {
        Dispatcher.UIThread.RunJobs();
        var guard = Stopwatch.StartNew();
        while (!preview.Ready.IsCompleted && guard.Elapsed.TotalSeconds < 60)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(0);
        }

    }

    private IEnumerable<GameMakerRoom.GameObject> Instances => RoomInstanceCommand.Lists(room).SelectMany(l => l).DistinctBy(i => i.InstanceID);

    public void Run()
    {
        var all = Instances.ToList();
        var one = all[all.Count / 2];
        var many = all.Where((_, i) => i % Math.Max(1, all.Count / 50) == 0).Take(50).ToList();
        var view = preview.View;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int dx = 0;

        Time("move one instance", () => workspace.Edit(new RoomInstanceCommand(_name, RoomInstanceCommand.Move, one.InstanceID, one.X + 3, one.Y + 2)));
        Time("move 50 instances", () => workspace.Edit(new GroupCommand([.. many.Select(i => new RoomInstanceCommand(_name, RoomInstanceCommand.Move, i.InstanceID, i.X + 2, i.Y + 1))])));
        Time("rescale one", () => workspace.Edit(new GroupCommand([
            new RoomInstanceCommand(_name, RoomInstanceCommand.Set, one.InstanceID, objectName: "scalex") { Value = (1.1f + (dx += 1) / 100f).ToString("R", inv) },
            new RoomInstanceCommand(_name, RoomInstanceCommand.Set, one.InstanceID, objectName: "scaley") { Value = (1.1f + dx / 100f).ToString("R", inv) }])));
        Time("rotate one", () => workspace.Edit(new RoomInstanceCommand(_name, RoomInstanceCommand.Set, one.InstanceID, objectName: "rotation") { Value = (10 + dx++).ToString(inv) }));
        Time("flip one", () => workspace.Edit(new RoomInstanceCommand(_name, RoomInstanceCommand.FlipX, one.InstanceID)));
        Time("delete one", () =>
        {
            var victim = Instances.Last();
            workspace.Edit(new RoomInstanceCommand(_name, RoomInstanceCommand.Delete, victim.InstanceID));
        });
        var objectName = one.ObjectDefinition!.Name.Content!;
        Time("add one", () => workspace.Edit(new RoomInstanceCommand(_name, RoomInstanceCommand.Add, 0, 40, 40, objectName)));
        Time("undo", workspace.Undo);
        Time("redo", workspace.Redo);

        if (room.Layers?.FirstOrDefault(l => l.TilesData?.TileData is { Length: > 0 }) is { } tiles)
        {
            var rows = tiles.TilesData.TileData;
            var tile = 0u;
            for (var y = 0; y < rows.Length && tile == 0; y++) tile = rows[y].FirstOrDefault(t => t != 0);
            var step = 0;
            Time("paint 20 tiles", () => workspace.Edit(new RoomTilesCommand(_name, tiles.LayerId, [.. Enumerable.Range(0, 20).Select(i => (i, step % 2, tile))])));
            step++;
            Time("erase 20 tiles", () => workspace.Edit(new RoomTilesCommand(_name, tiles.LayerId, [.. Enumerable.Range(0, 20).Select(i => (i, 3, 0u))])));
        }

        if (room.Layers?.FirstOrDefault() is { } layer)
        {
            Time("layer depth", () => workspace.Edit(new RoomLayerCommand(_name, RoomLayerCommand.Depth, layer.LayerId, (layer.LayerDepth + 1).ToString(inv))));
            Time("layer visibility", () => workspace.Edit(new RoomLayerCommand(_name, RoomLayerCommand.Visible, layer.LayerId, layer.IsVisible ? "0" : "1")), 2);
        }

        // Per pointer move while dragging: hit test, then a frame.
        var at = new Point(one.X + 4, one.Y + 4);
        Time("hit test", () => { for (var i = 0; i < 20; i++) view.HitTest(at); }, 3);
        Results["hit test"] /= 20;
        var tick = 0;
        Time("drag frame (offset change + render)", () =>
        {
            view.Offset = new Point(tick += 7, tick);
            Dispatcher.UIThread.RunJobs();
        });
        Time("frame (record and headless raster)", () => AvaloniaHeadlessPlatform.ForceRenderTimerTick());
        Time("zoom", () => view.ZoomAt(new Point(300, 200), tick++ % 2 == 0 ? 1.1 : 1 / 1.1));
        Time("select one (inspector shows it)", () => view.Select([one]));
        Time("select 50", () => view.Select(many.Cast<object>()));
        view.Select([]);
    }

    /// <summary>Times every History.Changed handler alone (the stages of one edit: model notify, owners, cameras, room rebuild, ...).</summary>
    public void Stages(Action<string> log)
    {
        var field = typeof(EditHistory).GetField("Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var handler in ((Delegate)field.GetValue(workspace.History)!).GetInvocationList())
        {
            var watch = Stopwatch.StartNew();
            ((Action)handler)();
            var ran = watch.Elapsed.TotalMilliseconds;
            WaitReady();
            log($"  stage {handler.Method.DeclaringType?.Name}.{handler.Method.Name}: {ran:F1} ms, with the rebuild {watch.Elapsed.TotalMilliseconds:F1} ms");
        }
    }

    public static async Task<Dictionary<string, double>> Profile(Workspace workspace, GameMakerRoom room, Action<string>? log = null)
    {
        var results = new Dictionary<string, double>();
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            var watch = Stopwatch.StartNew();
            var preview = new RoomPreview(room, textures, workspace);
            await preview.Ready;
            results["open room (first build)"] = watch.Elapsed.TotalMilliseconds;
            // The Inspector hosts the side panel in the app; here it sits beside the canvas so its updates are part of the cost.
            var host = new DockPanel();
            if (preview.SidePanel is { } side)
            {
                DockPanel.SetDock(side, Avalonia.Controls.Dock.Right);
                side.Width = 320;
                host.Children.Add(side);
            }

            host.Children.Add(preview);
            var window = new Window { Width = 1280, Height = 800, Content = host };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var probe = new RoomEditProbe(workspace, room, preview);
            probe.Run();
            foreach (var pair in probe.Results) results[pair.Key] = pair.Value;
            if (log is not null) probe.Stages(log);
            window.Close();
        });
        foreach (var pair in results) log?.Invoke($"  {pair.Key}: {pair.Value:F1} ms");
        return results;
    }
}
