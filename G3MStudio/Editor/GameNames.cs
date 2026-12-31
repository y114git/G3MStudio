using System.Globalization;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Models;
using G3MStudio.Core.GmlDocs;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Editor;

/// <summary>
/// Every name of the open file for the reference panel: the functions, variables, macros, enums and resources of the game, then the built-in names
/// the bundled reference has no page for (each constant of a group with its value, undocumented functions and variables).
/// </summary>
public static class GameNames
{
    private const string Global = "global.";

    private sealed record Cache(int Version, string Language, object? Symbols, object Functions, IReadOnlyList<RefEntry> Names, IReadOnlyList<RefEntry> All);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, Cache> Caches = [];

    /// <summary>The names, read once per state of the file, the language and the symbol index (<see cref="GmlProjectSymbols.Ready"/> tells when macros and enums are in).</summary>
    public static IReadOnlyList<RefEntry> All(Workspace workspace)
    {
        var (version, language, symbols, functions) = (workspace.History.Version, Loc.Current.Language, GmlProjectSymbols.All(workspace), GameFunctions.All(workspace));
        var current = Caches.TryGetValue(workspace, out var known) && known.Version == version && known.Language == language && ReferenceEquals(known.Symbols, symbols) ? known : null;
        if (current is not null && ReferenceEquals(current.Functions, functions)) return current.All;
        // A script read in the background changes only the functions, so the rest is kept.
        var names = current?.Names ?? [.. Variables(workspace, symbols), .. Declared(symbols), .. Assets(workspace), .. BuiltIn(workspace)];
        var next = new Cache(version, language, symbols, functions, names, [.. functions, .. names]);
        Caches.AddOrUpdate(workspace, next);
        return next.All;
    }

    /// <summary>The name without what it is reached through: hp of global.hp, Fire of Element.Fire.</summary>
    public static string Bare(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static RefEntry Entry(string name, RefKind kind, string summary = "", string? where = null) => new(name, kind, GameFunctions.Category, summary, [], "") { Game = true, Where = where };

    private static string CodeKey(ProjectSymbol symbol) => ResourceTypes.KeyOf("code", symbol.Entry);

    // The variables the file lists (locals left out), then those only made by name in code (variable_instance_set and the like).
    private static IEnumerable<RefEntry> Variables(Workspace workspace, IReadOnlyDictionary<string, ProjectSymbol[]>? symbols)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var known = GmlNames.For(workspace);
        using (workspace.Lock.Read())
        {
            foreach (var variable in workspace.Data.Variables ?? [])
            {
                if (variable?.Name?.Content is not { } name || variable.InstanceType == GameMakerInstruction.InstanceType.Local || variable.VarID == (int)GameMakerInstruction.InstanceType.Builtin) continue;
                if (name.StartsWith("gml_", StringComparison.Ordinal) || name.StartsWith("___struct___", StringComparison.Ordinal) || !GmlSymbols.IsValidName(name)) continue;
                if (variable.InstanceType == GameMakerInstruction.InstanceType.Global) names.Add(Global + name);
                else if (known(name) is null) names.Add(name);
            }
        }

        foreach (var symbol in symbols?.Values.SelectMany(s => s) ?? [])
        {
            if (symbol.Kind == "variable") names.Add(symbol.Name);
            else if (symbol.Kind.StartsWith("global", StringComparison.Ordinal)) names.Add(Global + symbol.Name);
        }

        return names.Select(name =>
        {
            var kind = name.StartsWith(Global, StringComparison.Ordinal) ? "global" : "variable";
            var declared = symbols?.GetValueOrDefault(Bare(name))?.FirstOrDefault(s => s.Kind.StartsWith(kind, StringComparison.Ordinal));
            return Entry(name, RefKind.Variable, declared?.Preview ?? "", declared is null ? null : CodeKey(declared));
        });
    }

    private static IEnumerable<RefEntry> Declared(IReadOnlyDictionary<string, ProjectSymbol[]>? symbols) =>
        (symbols?.Values.Select(s => s.FirstOrDefault(x => x.Kind is "macro" or "enum" or "member")).OfType<ProjectSymbol>() ?? [])
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .Select(s => Entry(s.Name, s.Kind == "macro" ? RefKind.Macro : RefKind.Enum, s.Preview, CodeKey(s)));

    private static IEnumerable<RefEntry> Assets(Workspace workspace) =>
        GmlNames.Assets(workspace).OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => Entry(a.Name, RefKind.Asset, Loc.Current["explorer.type." + ResourceTypes.SplitKey(a.Key)?.Type], a.Key));

    private static List<RefEntry> BuiltIn(Workspace workspace)
    {
        var reference = GmlNames.Reference;
        var known = GmlNames.For(workspace);
        BuiltinList list;
        using (workspace.Lock.Read()) list = new BuiltinList(workspace.Data);
        var found = new Dictionary<string, RefEntry>(StringComparer.Ordinal);
        void Add(string name, RefKind kind, Func<RefEntry, RefEntry> fill)
        {
            var near = reference.Find(name);
            if (near?.Name == name || known(name)?.StartsWith("Builtin", StringComparison.Ordinal) != true || !GmlSymbols.IsValidName(name) || name.StartsWith("gml_", StringComparison.Ordinal)) return;
            // A constant takes the text and the page of its group (vk_left of vk_*).
            found.TryAdd(name, fill(kind == RefKind.Constant && near is not null ? near with { Name = name } : new RefEntry(name, kind, GmlReference.Other, "", [], "")));
        }

        foreach (var (name, value) in list.Constants) Add(name, RefKind.Constant, e => e with { Returns = value.ToString(CultureInfo.InvariantCulture) });
        foreach (var (name, info) in list.InstanceVars.Concat(list.GlobalVars).Concat(list.GlobalArrayVars)) Add(name, RefKind.Variable, e => e with { ReadOnly = !info.CanSet });
        foreach (var info in list.Functions.Values)
        {
            Add(info.Name, RefKind.Function, e =>
            {
                var hint = Signature.FromCounts(info.Name, info.MinArguments, info.MaxArguments);
                var parameters = hint.Parameters.Select((p, i) => new RefParam(p, "", "", i >= hint.Required, false));
                return e with { Parameters = [.. parameters, .. hint.Variadic ? [new RefParam("", "", "", false, true)] : Array.Empty<RefParam>()] };
            });
        }

        return [.. found.Values];
    }
}
