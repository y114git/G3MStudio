using G3MLib.Analyzer.Compiler;
using G3MLib.DataFile.Compiler;

namespace G3MStudio.Core.Workspace;

/// <summary>A compile error thrown by an edit: the message for the user and the structured diagnostics for the Problems panel.</summary>
public sealed class CodeCompileException(string entry, IReadOnlyList<GmlDiagnostic> diagnostics, string message) : InvalidOperationException(message)
{
    public string Entry { get; } = entry;

    public IReadOnlyList<GmlDiagnostic> Diagnostics { get; } = diagnostics;

    /// <summary>The exception of a failed compile. The parser reports one fault several times (the same place, or a cascade from it): each place is listed once, with its first message.</summary>
    public static CodeCompileException From(string entry, CompileResult result)
    {
        var errors = (result.Errors ?? []).DistinctBy(e => (e.Code.Name?.Content, e.Diagnostic.Span.StartOffset)).ToList();
        var message = string.Join('\n', errors.Select(e => (e.Code.Name?.Content is { Length: > 0 } code ? $"{code}: " : "") + e.GenerateDetailedMessage().TrimEnd()));
        return new CodeCompileException(entry, [.. errors.Select(e => e.Diagnostic)], message.Length > 0 ? message : result.PrintAllErrors(true));
    }
}

/// <summary>
/// One line of the Problems panel. Line and column are one based.
/// </summary>
public sealed record Problem(string Source, string Severity, string Code, string Message, int Line, int Column)
{
    /// <summary>The length of the marked text, 0 when unknown.</summary>
    public int Length { get; init; }

    /// <summary>A problem of the data file check names its resource here (a tab key), has no line, and opens that resource.</summary>
    public string? Resource { get; init; }
}

/// <summary>Turns the errors of the data file check into Problems panel rows. A finding gets a resource key when its chunk has an Explorer type, so a click opens it.</summary>
public static class IntegrityProblems
{
    public const string Key = "integrity";

    // The chunk of a finding to the type key of the Explorer; a finding of a chunk not listed here (GEN8) has no resource to open.
    private static string? TypeOf(string chunk) => chunk switch
    {
        "CODE" or "GLOB" => "code",
        "SCPT" => "scripts",
        "OBJT" => "objects",
        "ROOM" => "rooms",
        "SPRT" => "sprites",
        "BGND" => "tileSets",
        "FONT" => "fonts",
        "SOND" => "sounds",
        "TPAG" => "texturePageItems",
        "PSEM" => "particleSystems",
        _ => null,
    };

    public static IReadOnlyList<Problem> From(IEnumerable<G3MLib.Modding.Integrity.IntegrityIssue> issues) =>
    [
        .. issues.Where(i => i.Severity == G3MLib.Modding.Integrity.IntegritySeverity.Error).Select(i =>
            new Problem(i.Resource ?? i.Chunk, "Error", i.Code, i.Message, 0, 0) { Resource = i.Resource is { Length: > 0 } name && TypeOf(i.Chunk) is { } type ? ResourceTypes.KeyOf(type, name) : null }),
    ];
}

/// <summary>What the Problems panel lists: the latest problems of each source (a code entry), replaced as a whole.</summary>
public sealed class ProblemsModel
{
    private readonly Dictionary<string, IReadOnlyList<Problem>> _bySource = [];

    public IEnumerable<Problem> All => _bySource.Values.SelectMany(p => p).OrderBy(p => p.Source, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column);

    public event Action? Changed;

    public void Set(string source, IReadOnlyList<GmlDiagnostic> diagnostics)
    {
        if (Put(source, diagnostics)) Changed?.Invoke();
    }

    /// <summary>The same for many sources with one <see cref="Changed"/>, so the panel is built once for a batch of a background check.</summary>
    public void SetMany(IEnumerable<(string Source, IReadOnlyList<GmlDiagnostic> Diagnostics)> results)
    {
        var changed = false;
        foreach (var (source, diagnostics) in results) changed |= Put(source, diagnostics);
        if (changed) Changed?.Invoke();
    }

    private bool Put(string source, IReadOnlyList<GmlDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0) return _bySource.Remove(source);
        // The compiler can report the same spot twice with the same code (a short and a longer wording); the panel shows the first.
        _bySource[source] = [.. diagnostics.Select(d => new Problem(source, d.Severity.ToString(), d.Code, d.Message, d.Span.StartLine, d.Span.StartColumn) { Length = d.MacroName is null ? d.Span.Length : 0 }).DistinctBy(p => (p.Code, p.Line, p.Column))];
        return true;
    }

    /// <summary>Replaces what a source other than a code entry reported (the last run); the rows keep their own <see cref="Problem.Source"/>.</summary>
    public void SetRaw(string key, IReadOnlyList<Problem> problems)
    {
        if (problems.Count == 0) { Clear(key); return; }
        _bySource[key] = problems;
        Changed?.Invoke();
    }

    public void Clear(string source)
    {
        if (_bySource.Remove(source)) Changed?.Invoke();
    }
}
