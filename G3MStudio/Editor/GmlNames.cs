using G3MLib.DataFile.Compiler;
using G3MStudio.Core.GmlDocs;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Editor;

/// <summary>Tells the colorizer what a GML name stands for, from GameMaker's built-in names and the resources of the open data file.</summary>
public static class GmlNames
{
    /// <summary>The built-in names the compiler accepts for the GameMaker version of the data, plus the functions the data already calls (UTMT-CODE-15).</summary>
    public static Dictionary<string, string> BuiltinFor(G3MLib.DataFile.GameMakerData data)
    {
        var list = new BuiltinList(data);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in list.InstanceVars.Keys.Concat(list.GlobalVars.Keys).Concat(list.GlobalArrayVars.Keys)) names[name] = "Variable";
        foreach (var name in list.Constants.Keys) names[name] = "Constant";
        foreach (var name in list.Functions.Keys) names[name] = "Function";
        return names;
    }

    /// <summary>Adds every documented function, variable and constant the compiler list lacks (newer GML functions), so completion offers all the GML Reference names.</summary>
    private static Dictionary<string, string> WithReference(Dictionary<string, string> names)
    {
        foreach (var entry in GmlReference.Default.Entries)
        {
            if (!entry.Game && !entry.Name.EndsWith('*')) names.TryAdd(entry.Name, entry.Kind.ToString());
        }

        return names;
    }

    /// <summary>The names of one data file read in one pass: what each is (for the colors), where it leads (for Go to Definition) and the list to complete from.</summary>
    private sealed record Table(int Version, Dictionary<string, string> Own, Dictionary<string, string> Definitions, List<KeyValuePair<string, string>> All, Dictionary<string, string> Builtin, string GameVersion, int Nicks, Dictionary<string, string> Aliases);

    // One table per workspace, rebuilt when the edit history has moved (any edit, undo or bulk change), so every code tab shares one walk of the file.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, Table> Tables = [];

    private static Table TableOf(Workspace workspace)
    {
        Tables.TryGetValue(workspace, out var known);
        if (known is not null && known.Version == workspace.History.Version && known.Nicks == workspace.Nicknames.Version) return known;
        var (own, definitions) = (new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
        string version;
        Dictionary<string, string> builtin;
        using (workspace.Lock.Read())
        {
            var info = workspace.Data.GeneralInfo;
            version = $"{info?.Major}.{info?.Minor}.{info?.Release}.{info?.Build}";
            // shortcut: functions the data starts calling after the first read are not added until the game version changes or the file is reopened.
            builtin = known is not null && known.GameVersion == version ? known.Builtin : WithReference(BuiltinFor(workspace.Data));
            foreach (var type in ResourceTypes.All.Where(t => !t.IsData && t.Key != "general"))
            {
                foreach (var item in type.Items(workspace.Data) ?? [])
                {
                    if (ResourceTypes.NameOf(item) is not { Length: > 0 } name) continue;
                    // The script the compiler makes for a function of a global script is called by the plain name; the gml_Script_ spelling is no callable name.
                    if (PlainFunctionName(item) is { } plain)
                    {
                        if (IsCallable(plain) && own.TryAdd(plain, "Function") && (item as G3MLib.DataFile.Models.GameMakerScript)?.Code?.ParentEntry?.Name?.Content is { } owner) definitions[plain] = ResourceTypes.KeyOf("code", owner);
                        continue;
                    }

                    own[name] = type.Key == "scripts" ? "Function" : "Asset";
                    definitions[name] = item is G3MLib.DataFile.Models.GameMakerScript { Code: { } scriptCode } && (scriptCode.ParentEntry ?? scriptCode).Name.Content is { Length: > 0 } code ? ResourceTypes.KeyOf("code", code) : ResourceTypes.KeyOf(type.Key, name);
                }
            }
        }

        // A nickname that is one word also names its resource in code views (hover, Go to Definition, Find Usages, rename); it never becomes a completion or a colour of its own.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, nick) in workspace.Nicknames.All)
            if (Nicknames.IsWord(nick) && !own.ContainsKey(nick) && !builtin.ContainsKey(nick) && ResourceTypes.SplitKey(key) is var (_, real) && own.ContainsKey(real)) aliases[nick] = real;
        var table = new Table(workspace.History.Version, own, definitions, [.. builtin.Where(b => !own.ContainsKey(b.Key)).Concat(own)], builtin, version, workspace.Nicknames.Version, aliases);
        Tables.AddOrUpdate(workspace, table);
        return table;
    }

    /// <summary>The name after gml_Script_ when the item is the script the compiler generated for a function of a global script; null for any other item.</summary>
    public static string? PlainFunctionName(object item)
    {
        const string prefix = "gml_Script_";
        if (item is not G3MLib.DataFile.Models.GameMakerScript { Code.ParentEntry.Name.Content: { } parent, Name.Content: { } name } || !name.StartsWith(prefix, StringComparison.Ordinal)
            || !parent.StartsWith("gml_GlobalScript_", StringComparison.Ordinal)) return null;
        return name[prefix.Length..];
    }

    // The compiler names anonymous functions anon_..., struct constructors ___struct___N_... and nested functions name@parent: none is called by that name.
    private static bool IsCallable(string plain) => plain.Length > 0 && !plain.StartsWith("anon_", StringComparison.Ordinal) && !plain.StartsWith("___struct___", StringComparison.Ordinal) && !plain.Contains('@', StringComparison.Ordinal);

    /// <summary>A lookup for the names of one data file: scripts are functions, every other resource is an asset, then the built-in names. It follows renames and new resources.</summary>
    public static Func<string, string?> For(Workspace workspace) =>
        name => TableOf(workspace).Own.TryGetValue(name, out var found) ? found : TableOf(workspace).Builtin.GetValueOrDefault(name) is { } kind ? "Builtin" + kind : null;

    /// <summary>Every name the editor can complete: the resources of the file, then the built-in names (a resource wins when both have the name).</summary>
    public static Func<IReadOnlyList<KeyValuePair<string, string>>> Completions(Workspace workspace) => () => TableOf(workspace).All;

    /// <summary>Where a name leads: the Explorer key of the resource of the open file that has it (a script leads to its code). Built-in names lead nowhere.</summary>
    public static Func<string, string?> Definitions(Workspace workspace) => name => TableOf(workspace).Definitions.GetValueOrDefault(Real(workspace, name));

    /// <summary>The key of the resource a hover card describes: like <see cref="Definitions"/>, but a script stays the script instead of leading to its code.</summary>
    public static string? CardKey(Workspace workspace, string name) => IsGameFunction(workspace, Real(workspace, name)) ? ResourceTypes.KeyOf("scripts", Real(workspace, name)) : Definitions(workspace)(name);

    /// <summary>The real name of a resource for a word that is its nickname; any other word comes back as it is.</summary>
    public static string Real(Workspace workspace, string word) => TableOf(workspace).Aliases.GetValueOrDefault(word, word);

    /// <summary>The nicknames that are one word, each with the resource name it stands for; completion lists them and inserts the name.</summary>
    public static IReadOnlyDictionary<string, string> Aliases(Workspace workspace) => TableOf(workspace).Aliases;

    /// <summary>Whether the name is a script of the open file (a game function), not a built-in one.</summary>
    public static bool IsGameFunction(Workspace workspace, string name) => TableOf(workspace).Own.GetValueOrDefault(name) == "Function";

    /// <summary>The resources code can name (scripts left out), each with its Explorer key.</summary>
    public static IEnumerable<(string Name, string Key)> Assets(Workspace workspace)
    {
        var table = TableOf(workspace);
        return table.Own.Where(o => o.Value == "Asset").Select(o => (o.Key, table.Definitions[o.Key]));
    }

    /// <summary>The script names in alphabetical order, as the Game functions list shows them.</summary>
    public static IEnumerable<string> GameFunctionNames(Workspace workspace) => TableOf(workspace).Own.Where(o => o.Value == "Function").Select(o => o.Key).Order(StringComparer.Ordinal);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, Dictionary<string, Signature>> Signatures = [];

    /// <summary>The call hint of a function: a script of the file (its parameters read from its code) or a built-in one, from the compiler's list (argument counts).</summary>
    public static Signature? SignatureOf(Workspace workspace, string name)
    {
        if (IsGameFunction(workspace, name)) return GameFunctions.SignatureOf(workspace, name);
        if (!Signatures.TryGetValue(workspace, out var table))
        {
            table = [];
            using (workspace.Lock.Read())
                foreach (var f in new BuiltinList(workspace.Data).Functions.Values) table[f.Name] = Signature.FromCounts(f.Name, f.MinArguments, f.MaxArguments);
            // The documented parameter names replace argument0, argument1 ... and cover functions only the data file knows.
            foreach (var entry in Reference.Entries.Where(e => e.Kind == RefKind.Function)) table[entry.Name] = Signature.FromReference(entry);
            Signatures.AddOrUpdate(workspace, table);
        }

        // The cached hint holds the English texts; the documentation is looked up again in the language shown now.
        return table.GetValueOrDefault(name) is { Doc: { } doc } hint ? hint with { Doc = Reference.Find(doc.Name) ?? doc } : table.GetValueOrDefault(name);
    }

    private sealed class ObjectCache
    {
        public int Version = -1;
        public readonly Dictionary<string, ObjectInfo?> Items = new(StringComparer.Ordinal);
    }

    // The variables the Create code of an object chain assigns, and for each the first Create entry that assigns it.
    private sealed record ObjectInfo(IReadOnlyList<string> Variables, Dictionary<string, string> Entries);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, ObjectCache> ObjectCaches = [];

    /// <summary>The variables the Create code of an object assigns, its parents included, or null when the name is no object of the file. Read once per object and edit step.</summary>
    public static Func<string, IReadOnlyList<string>?> ObjectVariables(Workspace workspace) => name => ObjectOf(workspace, name)?.Variables;

    /// <summary>The Create code entry of the object (or of a parent) that assigns the instance variable, or null. Read once per object and edit step, with <see cref="ObjectVariables"/>.</summary>
    public static string? VariableEntry(Workspace workspace, string objectName, string variable) => ObjectOf(workspace, objectName)?.Entries.GetValueOrDefault(variable);

    private static ObjectInfo? ObjectOf(Workspace workspace, string name)
    {
        var cache = ObjectCaches.GetOrCreateValue(workspace);
        lock (cache)
        {
            if (cache.Version != workspace.History.Version)
            {
                cache.Items.Clear();
                cache.Version = workspace.History.Version;
            }

            if (!cache.Items.TryGetValue(name, out var known)) cache.Items[name] = known = ReadObject(workspace, name);
            return known;
        }
    }

    private static ObjectInfo? ReadObject(Workspace workspace, string name)
    {
        using var read = workspace.Lock.Read();
        if (workspace.Data.GameObjects.FirstOrDefault(o => o?.Name?.Content == name) is not { } obj) return null;
        var context = workspace.DecompileContext();
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var code in CreateEntries(obj))
        {
            try
            {
                foreach (var variable in GmlMembers.AssignedNames(CodeText.Read(workspace, code, context), workspace.Gms2OrLater)) entries.TryAdd(variable, code);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // An entry that does not decompile adds nothing.
            }
        }

        return new ObjectInfo([.. entries.Keys.Order(StringComparer.Ordinal)], entries);
    }

    // The Create code entries of an object and then of its parents.
    private static IEnumerable<string> CreateEntries(G3MLib.DataFile.Models.GameMakerGameObject obj)
    {
        var visited = new HashSet<G3MLib.DataFile.Models.GameMakerGameObject>();
        for (var o = obj; o is not null && visited.Add(o); o = o.ParentId)
        {
            if (o.Events.Count == 0) continue;
            foreach (var code in o.Events[0].SelectMany(e => e.Actions).Select(a => a.CodeId?.Name?.Content).OfType<string>()) yield return code;
        }
    }

    private static readonly string[] EventWords = ["Create", "Destroy", "Alarm", "Step", "Collision", "Keyboard", "KeyPress", "KeyRelease", "Mouse", "Other", "Draw", "Gesture", "PreCreate", "CleanUp", "Async"];

    /// <summary>The object that owns a code entry named gml_Object_name_Event_n, or null for any other entry.</summary>
    public static string? OwnerObject(string entry, Func<string, IReadOnlyList<string>?> objectVariables)
    {
        const string prefix = "gml_Object_";
        if (!entry.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var rest = entry[prefix.Length..];
        for (var k = rest.IndexOf('_', StringComparison.Ordinal); k > 0; k = rest.IndexOf('_', k + 1))
            if (EventWords.Any(w => rest.AsSpan(k + 1).StartsWith(w, StringComparison.Ordinal)) && objectVariables(rest[..k]) is not null) return rest[..k];
        return null;
    }

    public static GmlReference Reference => GmlReference.Default.For(Loc.Current.Language);

    /// <summary>The name (letters, digits and underscores) that touches the offset, or null when the offset is not on one.</summary>
    public static string? WordAt(string text, int offset)
    {
        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        if (offset < 0 || offset > text.Length) return null;
        int start = offset, end = offset;
        while (start > 0 && Word(text[start - 1])) start--;
        while (end < text.Length && Word(text[end])) end++;
        return end > start && !char.IsDigit(text[start]) ? text[start..end] : null;
    }
}
