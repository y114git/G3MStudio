using System.Runtime.CompilerServices;
using G3MLib.Analyzer.Compiler;
using G3MLib.DataFile;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Decompiler;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;

/// <summary>
/// The compile check of Apply without its effect: the text is compiled for the real game (its version, its built-ins and its functions, with the script kind
/// of the entry) and nothing is linked, so the data file stays as it is. Syntax and semantic errors show while typing instead of on Apply.
/// </summary>
public static class LiveCompile
{
    // One compile context per data state: building it reads every variable, and a compile sets state on it, so runs on it take turns.
    private sealed class State(int version, GlobalDecompileContext context)
    {
        public readonly int Version = version;
        public readonly GlobalDecompileContext Context = context;
    }

    private static readonly ConditionalWeakTable<Workspace, StrongBox<State>> States = [];

    /// <summary>The errors the compile of <paramref name="entry"/> with <paramref name="text"/> finds, or null when the entry cannot be checked this way (the caller then parses only).</summary>
    /// <remarks>Reads the data under its read lock, so it may run on any thread; it never writes to it.</remarks>
    public static IReadOnlyList<GmlDiagnostic>? Check(Workspace workspace, string entry, string text, CancellationToken cancellationToken)
    {
        try
        {
            using (workspace.Lock.Read())
            {
                var data = workspace.Data;
                var code = data.Code?.ByName(entry);
                if (code is null) return null;
                var context = ContextFor(workspace, data);
                lock (context)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var group = new CompileGroup(data, context) { PersistLinkingLookups = true };
                    // Like Apply: the macros of the text win over the ones other entries declare.
                    group.AddMacros(text);
                    foreach (var (name, value) in MacroRegistry.Of(data).Table(entry)) group.Macros.TryAdd(name, value);
                    group.QueueCodeReplace(code, text);
                    var result = group.Check(cancellationToken);
                    return result.Successful ? [] : [.. (result.Errors ?? []).Select(e => e.Diagnostic).DistinctBy(d => (d.Span.StartOffset, d.Code))];
                }
            }
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            // Data this check cannot read (an odd or partly built file) falls back to the plain parse.
            return null;
        }
    }

    /// <summary>Drops the compile context of <paramref name="workspace"/>; the next check builds it again.</summary>
    public static void Release(Workspace workspace) => States.Remove(workspace);

    private static GlobalDecompileContext ContextFor(Workspace workspace, GameMakerData data)
    {
        var box = States.GetValue(workspace, _ => new StrongBox<State>());
        lock (box)
        {
            var version = workspace.History.Version;
            if (box.Value is { } state && state.Version == version) return state.Context;
            // The shared decompile context builds the function list once; this one reuses it, so making it changes nothing in the data.
            workspace.DecompileContext();
            var context = new GlobalDecompileContext(data, data.GlobalFunctions);
            box.Value = new State(version, context);
            return context;
        }
    }
}
