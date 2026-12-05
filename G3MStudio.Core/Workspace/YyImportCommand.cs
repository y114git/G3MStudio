using System.Text.Json;
using G3MLib.DataFile;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Interop;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Imports GameMaker IDE assets (.yy) of sounds, scripts, objects and rooms through the library. The asset folders travel as a ZIP in the arguments (like
/// <see cref="CopyResourcesCommand"/>), so the import replays without the source files. Undo puts the lists and the replaced items back. Sprites are not read
/// here: the library's sprite reader repacks every texture page, which cannot be undone, so their pictures come in through the frame commands.
/// </summary>
public sealed class YyImportCommand : EditCommand
{
    public const string Name = "yyImport";

    private static readonly string[] Order = ["sounds", "scripts", "objects", "rooms"];

    private readonly byte[] _package;
    private ModelSnapshot? _snapshot;
    private ShallowMemento? _memento;
    private List<EditCodeCommand.Snapshot> _code = [];

    public YyImportCommand(byte[] package, IReadOnlyList<CopyStep> steps)
    {
        (_package, Steps) = (package, steps);
        Args = new Dictionary<string, string>
        {
            ["package"] = Convert.ToBase64String(package),
            ["steps"] = JsonSerializer.Serialize(steps),
        };
    }

    /// <summary>What the import adds or replaces.</summary>
    public IReadOnlyList<CopyStep> Steps { get; }

    /// <summary>What the library left out the last time the command ran, such as room layers of a type it cannot read.</summary>
    public IReadOnlyList<string> Skipped { get; private set; } = [];

    public override string Kind => Name;

    public override string Editor => "explorer";

    public override IReadOnlyDictionary<string, string> Args { get; }

    public override IReadOnlyList<ProjectTouch>? Touches => null;

    public static YyImportCommand FromArgs(IReadOnlyDictionary<string, string> a) =>
        new(Convert.FromBase64String(a["package"]), JsonSerializer.Deserialize<List<CopyStep>>(a["steps"]) ?? []);

    /// <summary>The command for the items; each item's folder (its .yy and the files beside it) is packed under <c>type/name</c>.</summary>
    public static YyImportCommand Build(IReadOnlyList<(ImportItem Item, string Name, bool Replace)> items, bool allowLarge)
    {
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-yy-").FullName;
        try
        {
            foreach (var (item, name, _) in items)
            {
                var target = Path.Combine(scratch, item.Type, name);
                Directory.CreateDirectory(target);
                var source = Path.GetDirectoryName(item.Yy) ?? throw new InvalidOperationException($"{item.Name} has no .yy folder.");
                // The files beside the .yy only: a project folder holds other assets in the folders around it.
                foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file) == Path.GetFileName(item.Yy) ? name + ".yy" : Path.GetFileName(file)), true);
            }

            return new YyImportCommand(CopyPackage.Zip(scratch, allowLarge), [.. items.Select(i => new CopyStep(i.Item.Type, i.Name, i.Replace))]);
        }
        finally
        {
            CopyPackage.TryDelete(scratch);
        }
    }

    public override void Apply(GameMakerData data)
    {
        foreach (var step in Steps)
        {
            if (step.Replace && !CopyPlanner.Exists(data, step.Type, step.Name)) throw new InvalidOperationException($"'{step.Name}' to replace was not found in the target.");
            if (!step.Replace && CopyPlanner.NameTaken(data, step.Type, step.Name)) throw new InvalidOperationException($"The target already has something named '{step.Name}'.");
        }

        var snapshot = new ModelSnapshot(data);
        var (memento, codeBefore) = Remember(data);
        var folder = Directory.CreateTempSubdirectory("g3mstudio-yy-").FullName;
        var skipped = new List<string>();
        try
        {
            CopyPackage.Unzip(_package, folder);
            var group = new CodeImportGroup(data);
            foreach (var (macro, value) in MacroRegistry.Of(data).Table()) group.Macros[macro] = value;
            foreach (var type in Order)
                foreach (var step in Steps.Where(s => s.Type == type))
                {
                    var yy = Path.Combine(folder, type, step.Name, step.Name + ".yy");
                    switch (type)
                    {
                        case "sounds": YySound.Read(yy, data); break;
                        case "scripts": YyScript.Read(yy, group); break;
                        case "objects": YyObject.Read(yy, group); break;
                        default: YyRoom.Read(yy, group, skipped); break;
                    }
                }

            if (Steps.Any(s => s.Type != "sounds"))
            {
                var result = group.Import(throwOnFailedCompile: false);
                if (!result.Successful) throw new InvalidOperationException("The code could not be compiled in the target: " + result.PrintAllErrors(true));
            }
        }
        catch (Exception e) when (e is NotSupportedException or JsonException or IOException or UnauthorizedAccessException)
        {
            snapshot.Restore();
            memento.Restore();
            foreach (var code in codeBefore) code.Restore();
            throw new InvalidDataException(e.Message, e);
        }
        catch
        {
            snapshot.Restore();
            memento.Restore();
            foreach (var code in codeBefore) code.Restore();
            throw;
        }
        finally
        {
            CopyPackage.TryDelete(folder);
        }

        (_snapshot, _memento, _code, Skipped) = (snapshot, memento, codeBefore, skipped);
    }

    public override void Revert(GameMakerData data)
    {
        if (_snapshot is null || _memento is null) throw new InvalidOperationException("The import was never applied.");
        _snapshot.Restore();
        _memento.Restore();
        foreach (var code in _code) code.Restore();
    }

    // The items the import changes in place: the ones it replaces and the code entries that belong to them.
    private (ShallowMemento, List<EditCodeCommand.Snapshot>) Remember(GameMakerData data)
    {
        var memento = new ShallowMemento();
        var code = new List<EditCodeCommand.Snapshot>();
        foreach (var step in Steps.Where(s => s.Replace))
        {
            memento.Capture(ResourceTypes.Find(data, ResourceTypes.KeyOf(step.Type, step.Name)), 3);
            if (step.Type == "sounds") memento.Capture(data.Sounds.ByName(step.Name)?.AudioFile, 1);
            string[] prefixes = step.Type switch
            {
                "scripts" => ["gml_Script_" + step.Name, "gml_GlobalScript_" + step.Name],
                "objects" => [$"gml_Object_{step.Name}_"],
                "rooms" => [$"gml_Room_{step.Name}_", $"gml_RoomCC_{step.Name}_"],
                _ => [],
            };
            foreach (var entry in data.Code.Where(c => c?.Name?.Content is { } n && prefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))))
            {
                memento.Capture(entry, 2);
                // The compiler rewrites an existing entry in place, with the function entries under it; the code edit's snapshot keeps all of that.
                if (entry.ParentEntry is null) code.Add(new EditCodeCommand.Snapshot(data, entry));
            }
        }

        return (memento, code);
    }
}
