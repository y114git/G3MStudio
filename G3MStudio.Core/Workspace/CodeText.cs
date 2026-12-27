using G3MLib.Analyzer.Decompiler;
using G3MLib.DataFile;
using G3MLib.DataFile.Decompiler;

namespace G3MStudio.Core.Workspace;

public static class CodeText
{
    /// <summary>The names of the code entries that stand on their own (a child entry is part of its parent's text). None in a file without code, such as a YYC game.</summary>
    public static IEnumerable<string> Entries(GameMakerData data) => (data.Code ?? []).Where(c => c is { ParentEntry: null }).Select(c => c.Name?.Content).OfType<string>();

    /// <summary>GML of one code entry, decompiled from the model. Hold <see cref="Workspace.Lock"/> for reading when called off the UI thread.</summary>
    public static string Decompile(GameMakerData data, string entry) => Decompile(data, entry, new GlobalDecompileContext(data));

    /// <summary>The text of an entry as the user knows it: the project's own when it has one (a UTMT project), else the decompiled code. Call it under the read lock.</summary>
    public static string Read(Workspace workspace, string entry, GlobalDecompileContext? context = null) =>
        workspace.Project?.GetCodeSource(entry) ?? Decompile(workspace.Data, entry, context ?? workspace.DecompileContext());

    /// <summary>The VM assembly of one code entry (UTMT-CODE-04). Hold <see cref="Workspace.Lock"/> for reading when called off the UI thread.</summary>
    public static string Disassemble(GameMakerData data, string entry)
    {
        var code = data.Code.ByName(entry) ?? throw new InvalidOperationException($"Code entry '{entry}' was not found.");
        return code.Disassemble(data.Variables, data.CodeLocals?.For(code), data.CodeLocals is null);
    }

    /// <summary>
    /// Same, with a context made once for the data file. Building it costs far more than one entry (it reads every function and variable),
    /// so a search over thousands of entries shares one.
    /// </summary>
    public static string Decompile(GameMakerData data, string entry, GlobalDecompileContext context)
    {
        var code = data.Code.ByName(entry) ?? throw new InvalidOperationException($"Code entry '{entry}' was not found.");
        return new DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
    }
}
