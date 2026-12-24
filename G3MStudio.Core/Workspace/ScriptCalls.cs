using System.Text.RegularExpressions;
using G3MLib.Analyzer.Compiler;
using G3MLib.Analyzer.Decompiler;
using G3MLib.DataFile;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Decompiler;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Calls of the functions a global script declares (GameMaker 2.3 and later). The function "name" is the script gml_Script_name; the script resource "name" is only the code that
/// declares it, so a call linked to the resource runs that code and returns 0. The decompiled text of both calls is the same.
/// </summary>
public static partial class ScriptCalls
{
    private const string FunctionPrefix = "gml_Script_";
    private const string GlobalPrefix = "gml_GlobalScript_";

    /// <summary>Whether scripts of this game hold functions; before 2.3 a script is the function body itself.</summary>
    public static bool HasFunctions(GameMakerData data) => data.IsVersionAtLeast(2, 3);

    /// <summary>An import that changes only the code it is given. A G3MLib newer than 1.1.10 also links the earlier calls itself, which undo would not put back: <see cref="Relink"/> does it here.</summary>
    internal static CodeImportGroup ImportGroup(GameMakerData data) => new(data)
    {
#if G3MLIB_SOURCE
        RelinkScriptCalls = false,
#endif
    };

    /// <summary>The named functions the text declares outside any other function. Empty for text the parser refuses.</summary>
    public static IReadOnlyCollection<string> DeclaredFunctions(GameMakerData data, string text)
    {
        if (!HasFunctions(data)) return [];
        var group = new CompileGroup(data);
        group.GlobalContext.PrepareForCompilation();
        var context = new CompileContext(text, CompileScriptKind.GlobalScript, "scan", group.GlobalContext) { ExternalMacros = MacroRegistry.Of(data).Table() };
        context.Parse();
        return context.HasErrors ? [] : context.OutputGlobalFunctionNames ?? [];
    }

    /// <summary>
    /// Whether a script file "name" belongs in a global script: it declares functions, and it is not itself the body of a function (a return or an argument outside of them)
    /// that only has helpers inside.
    /// </summary>
    public static bool IsGlobalText(GameMakerData data, string name, string text)
    {
        var declared = DeclaredFunctions(data, text);
        return declared.Contains(name) || declared.Count > 0 && !BodyWord().IsMatch(FunctionBlock().Replace(StringOrComment().Replace(text, " "), " "));
    }

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/|@""[^""]*""|@'[^']*'|""(?:\\.|[^""\\])*""", RegexOptions.Singleline)]
    private static partial Regex StringOrComment();

    [GeneratedRegex(@"\bfunction\b[^{]*\{(?>[^{}]+|(?<open>\{)|(?<-open>\}))*(?(open)(?!))\}")]
    private static partial Regex FunctionBlock();

    [GeneratedRegex(@"\b(?:return|argument\d*|argument_count)\b")]
    private static partial Regex BodyWord();

    /// <summary>Refuses a text for a global script that declares a function other code already declares: the file would hold two functions of one name.</summary>
    public static void CheckFunctionsFree(GameMakerData data, string entry, string text) => CheckFunctionsFree(data, entry, text, null);

    private static void CheckFunctionsFree(GameMakerData data, string entry, string text, GameMakerCode? own)
    {
        if (!entry.StartsWith(GlobalPrefix, StringComparison.Ordinal)) return;
        foreach (var name in DeclaredFunctions(data, text))
        {
            var owners = data.Code.Where(c => c?.Name?.Content == FunctionPrefix + name && !ReferenceEquals(c, own)).Select(c => (c.ParentEntry ?? c).Name.Content).OfType<string>().ToList();
            if (owners.Count > 0 && !owners.Contains(entry)) throw new InvalidOperationException(Localizer.Current.Format("codeText.functionTaken", ("name", name), ("entry", owners[0])));
        }
    }

    /// <summary>Whether the script resource is a global script: code that runs at the start of the game and declares functions.</summary>
    internal static bool IsGlobal(GameMakerScript script) => script.Code is { ParentEntry: null, Name.Content: { } entry } && entry.StartsWith(GlobalPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The edit that copies a global script: a new one with the source's text, in which its functions and the calls of them get names of their own, since two scripts cannot declare one function.
    /// The function named like the script takes the name of the copy, any other one the copy's name as an ending.
    /// </summary>
    internal static EditCommand Duplicate(GameMakerData data, string source, GameMakerCode code, string copy)
    {
        string text;
        try
        {
            // Template strings hold code inside a string; written as a plain call, every name stands outside of one.
            text = new DecompileContext(new GlobalDecompileContext(data), code, new DecompileSettings { CleanupTemplateStrings = false }).DecompileToString();
        }
        catch (DecompilerException e)
        {
            throw new InvalidOperationException($"The code of '{source}' cannot be read, so it cannot be copied: {e.Message}", e);
        }

        var names = DeclaredFunctions(data, text).ToDictionary(n => n, n => n == source ? copy : FreeName(data, $"{n}_{copy}"), StringComparer.Ordinal);
        if (names.Count > 0)
        {
            // A string is matched whole, so a name inside one stays; a name after a dot is a member of something else, and one before a colon in a struct is its key.
            var pattern = @"""(?:\\.|[^""\\])*""|(?<![\w.])(?:" + string.Join('|', names.Keys.Select(Regex.Escape)) + @")(?!\w)(?<!([{,]\s*)\w+(?=\s*:))";
            text = Regex.Replace(text, pattern, m => names.GetValueOrDefault(m.Value, m.Value), RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
        }

        CheckFunctionsFree(data, GlobalPrefix + copy, text);
        return new GroupCommand([new ResourceListCommand("scripts", ResourceListCommand.New, copy, global: true), new EditCodeCommand(GlobalPrefix + copy, text)]);
    }

    private static string FreeName(GameMakerData data, string name)
    {
        var free = name;
        for (var n = 2; RenameService.IsNameInUse(data, free) || data.Code.ByName(FunctionPrefix + free) is not null; n++) free = name + n;
        return free;
    }

    /// <summary>Whether the entry gml_Script_name declares a function "name" itself: a call of the name would only declare that function again and return 0.</summary>
    internal static bool DeclaresItself(GameMakerCode code)
    {
        // The compiler names a function inside another entry gml_Script_function_entry, and gml_Script_function@entry since 2023.
        var name = code.Name?.Content;
        return name?.StartsWith(FunctionPrefix, StringComparison.Ordinal) == true && code.ChildEntries.Any(c => c.Name?.Content is { } child && (child == $"{name}_{name}" || child == $"{name}@{name}"));
    }

    /// <summary>
    /// Points the calls that are linked to a script resource at the function of the same name its code declares: of one global script, or of all of them.
    /// Returns what it changed, for undo; the function list is the caller's to restore.
    /// </summary>
    internal static List<(GameMakerCode Code, GameMakerInstruction Instruction, GameMakerFunction Before)> Relink(GameMakerData data, GameMakerCode? only = null)
    {
        var moved = new List<(GameMakerCode, GameMakerInstruction, GameMakerFunction)>();
        if (!HasFunctions(data) || data.Code is null || data.Functions is null) return moved;
        if (only is not null && only.Name?.Content?.StartsWith(GlobalPrefix, StringComparison.Ordinal) != true) return moved;
        var functions = new Dictionary<string, GameMakerFunction>(StringComparer.Ordinal);
        foreach (var function in data.Functions)
            if (function?.Name?.Content is { } name) functions.TryAdd(name, function);
        var targets = new Dictionary<GameMakerFunction, GameMakerFunction>();
        foreach (var script in data.Scripts)
        {
            if (script is not { Name.Content: { } name, Code: { ParentEntry: null } code } || only is not null && !ReferenceEquals(code, only)) continue;
            if (code.Name?.Content?.StartsWith(GlobalPrefix, StringComparison.Ordinal) != true || !functions.TryGetValue(name, out var stale) || IsOther(data, name)) continue;
            if (code.ChildEntries.Any(c => c.Name?.Content == FunctionPrefix + name) && functions.TryGetValue(FunctionPrefix + name, out var function)) targets[stale] = function;
        }

        if (targets.Count == 0) return moved;
        foreach (var code in data.Code.OfType<GameMakerCode>())
            foreach (var instruction in code.Instructions)
                if (instruction.ValueFunction is { } called && targets.TryGetValue(called, out var function))
                {
                    moved.Add((code, instruction, called));
                    instruction.ValueFunction = function;
                }

        foreach (var stale in targets.Keys) data.Functions.Remove(stale);
        return moved;
    }

    /// <summary>
    /// Turns a plain script (code gml_Script_name) into a global one when its new text declares functions, as every script of GameMaker 2.3 and later is: inside a plain script nothing can call them.
    /// Returns the way back, or null when the script stays as it is.
    /// </summary>
    internal static Action? MakeGlobal(GameMakerData data, GameMakerCode code, string text)
    {
        if (!HasFunctions(data) || data.GlobalInitScripts is not { } starts || code is not { ParentEntry: null, Name: { Content: { } entry } before } || !entry.StartsWith(FunctionPrefix, StringComparison.Ordinal)) return null;
        var name = entry[FunctionPrefix.Length..];
        if (!ReferenceEquals(data.Scripts.ByName(name)?.Code, code) || data.Code.ByName(GlobalPrefix + name) is not null || !IsGlobalText(data, name, text)) return null;
        // Without a function of its own name the script would leave its callers with nothing to call.
        if (!DeclaredFunctions(data, text).Contains(name) && data.Code.Any(c => c?.Instructions.Any(i => i.ValueFunction?.Name?.Content is { } called && (called == name || called == entry)) == true)) return null;
        CheckFunctionsFree(data, GlobalPrefix + name, text, code);
        var locals = data.CodeLocals?.For(code);
#pragma warning disable CA2000 // the list owns the entry
        var start = new GameMakerGlobalInit { Code = code };
#pragma warning restore CA2000
        Rename(data.Strings.MakeString(GlobalPrefix + name));
        starts.Add(start);
        return () =>
        {
            starts.Remove(start);
            Rename(before);
        };

        void Rename(GameMakerString to)
        {
            code.Name = to;
            locals?.Name = to;
        }
    }

    /// <summary>
    /// The entries that call a function of <paramref name="only"/> (of any script without it) by a name that meant nothing when they were compiled: the call looks for a variable, and the game stops at it.
    /// Compiled again they reach the function. A name some code gives a value to is a variable, and its calls are right.
    /// </summary>
    internal static List<string> EarlyCallers(GameMakerData data, GameMakerCode? only = null)
    {
        if (!HasFunctions(data) || data.Code is null) return [];
        var names = new Dictionary<string, GameMakerCode>(StringComparer.Ordinal); // with the script that declares each
        foreach (var script in data.Scripts)
            if (script is { Name.Content: { } name, Code: { } code } && (only is null || ReferenceEquals(code.ParentEntry ?? code, only)))
            {
                if (code.ParentEntry is null && code.Name?.Content == FunctionPrefix + name) names.TryAdd(name, code);
                else if (code.ParentEntry is { Name.Content: { } parent } && parent.StartsWith(GlobalPrefix, StringComparison.Ordinal) && name.StartsWith(FunctionPrefix, StringComparison.Ordinal)) names.TryAdd(name[FunctionPrefix.Length..], code.ParentEntry);
            }

        var variables = (data.Variables ?? []).Select(v => v?.Name?.Content).ToHashSet(StringComparer.Ordinal);
        foreach (var name in names.Keys.Where(n => !variables.Contains(n)).ToList()) names.Remove(name);
        if (names.Count == 0) return [];
        var callers = new List<(string Name, string Entry)>();
        var locals = new HashSet<(string Name, string Entry)>(); // code with a local variable of the name means that one
        foreach (var code in data.Code.OfType<GameMakerCode>())
            for (var i = 0; i < code.Instructions.Count; i++)
            {
                if (code.Instructions[i].ValueVariable?.Name?.Content is not { } name || !names.TryGetValue(name, out var declares) || ReferenceEquals(code.ParentEntry ?? code, declares)) continue;
                var entry = (code.ParentEntry ?? code).Name.Content ?? "";
                if (code.Instructions[i].ValueVariable.InstanceType == GameMakerInstruction.InstanceType.Local) locals.Add((name, entry));
                else if (code.Instructions[i].Kind == GameMakerInstruction.Opcode.Pop) names.Remove(name);
                else if (i > 0 && i + 1 < code.Instructions.Count && code.Instructions[i + 1].Kind == GameMakerInstruction.Opcode.CallV && code.Instructions[i - 1].ValueFunction?.Name?.Content == "@@This@@")
                    callers.Add((name, entry));
            }

        return [.. callers.Where(c => names.ContainsKey(c.Name) && !locals.Contains(c)).Select(c => c.Entry).Distinct()];
    }

    /// <summary>What <see cref="DropUnused"/> has to look at after the entry changes or goes: every function its code names.</summary>
    internal static HashSet<GameMakerFunction> UsedBy(GameMakerCode code) => [.. code.Instructions.Select(i => i.ValueFunction).OfType<GameMakerFunction>()];

    /// <summary>Removes the functions of <paramref name="used"/> that nothing holds and no code calls any more: the game stops at its start when it cannot find a function of the list.</summary>
    internal static void DropUnused(GameMakerData data, HashSet<GameMakerFunction> used)
    {
        if (data.Functions is null) return;
        // A call of a plain script names the script itself, not its code entry.
        var held = data.Code.Select(c => c?.Name?.Content).Concat(data.Scripts.Select(s => s?.Name?.Content)).ToHashSet(StringComparer.Ordinal);
        used.RemoveWhere(f => f?.Name?.Content is not { } name || held.Contains(name) || IsOther(data, name));
        if (used.Count == 0) return;
        used.ExceptWith(data.Code.SelectMany(c => c?.Instructions ?? []).Select(i => i.ValueFunction).OfType<GameMakerFunction>());
        foreach (var function in used) data.Functions.Remove(function);
    }

    // A built-in or extension function of the same name is what the call means.
    private static bool IsOther(GameMakerData data, string name) =>
        (data.BuiltinList ??= new BuiltinList(data)).LookupBuiltinFunction(name) is not null
        || (data.Extensions ?? []).Any(e => (e?.Files ?? []).Any(f => (f?.Functions ?? []).Any(x => x?.Name?.Content == name)));
}
