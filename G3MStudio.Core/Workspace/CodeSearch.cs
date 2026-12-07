using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace G3MStudio.Core.Workspace;

/// <param name="Entry">Name of the code entry.</param>
/// <param name="Line">One based line of the decompiled text.</param>
/// <param name="Text">The line, trimmed.</param>
/// <param name="Replaced">The line after the replacement, trimmed; null in a plain search.</param>
/// <param name="Column">One based column of the first match in the untrimmed line.</param>
/// <param name="Matches">Every match on the line, as offsets in <paramref name="Text"/>, each with its replacement in a replace preview.</param>
/// <param name="Before">The lines above the match, trimmed, as many as the options ask for.</param>
/// <param name="After">The lines below the match, trimmed.</param>
/// <param name="LineHash">Set when <paramref name="Text"/> is only a window of a very long line: a hash of the whole trimmed line, so a replace can still tell whether the line changed.</param>
public sealed record CodeHit(string Entry, int Line, string Text, string? Replaced = null, int Column = 1, IReadOnlyList<CodeMatch>? Matches = null, IReadOnlyList<string>? Before = null, IReadOnlyList<string>? After = null, int LineHash = 0);

/// <summary>One match on a line: where it sits in the trimmed text and, in a replace preview, the text that would take its place.</summary>
public sealed record CodeMatch(int Start, int Length, string? Replacement = null);

/// <summary>Which code entries a search looks at, by what their names say they belong to.</summary>
public enum CodeScope { All, Objects, Scripts, Rooms }

/// <param name="Query">The text or pattern to find.</param>
/// <param name="CaseSensitive">Match upper and lower case apart.</param>
/// <param name="UseRegex">The query is a regular expression.</param>
/// <param name="Sequential">One entry at a time, for low-memory mode: parallel decompiling holds one text per core.</param>
/// <param name="WholeWord">The match must not touch a letter, digit or underscore.</param>
/// <param name="Replacement">Set for a replace preview: the text that takes the place of each match (group references with a regular expression, literal text otherwise).</param>
public sealed record CodeSearchOptions(string Query, bool CaseSensitive = false, bool UseRegex = false, bool Sequential = false, bool WholeWord = false, string? Replacement = null)
{
    /// <summary>A replacement takes the case of what it replaces: upper case, lower case or a capital first letter.</summary>
    public bool PreserveCase { get; init; }

    /// <summary>Lines kept above and below each hit.</summary>
    public int Context { get; init; }

    /// <summary>The search stops once this many lines match; the result says it was cut.</summary>
    public int MaxHits { get; init; } = int.MaxValue;

    /// <summary>Only these entries are searched; null means every entry.</summary>
    public IReadOnlyCollection<string>? Entries { get; init; }

    public CodeScope Scope { get; init; }

    /// <summary>The order of the entries in the result: the Explorer's sort (list order, A to Z, Z to A); null sorts by name, ordinal.</summary>
    public ExplorerSort? Order { get; init; }

    /// <summary>Name patterns separated by commas or spaces: <c>*</c> and <c>?</c> are wildcards, a pattern without them matches part of a name, a leading <c>!</c> leaves matching entries out.</summary>
    public string Files { get; init; } = "";
}

/// <param name="Hits">Matches, ordered by entry name and line.</param>
/// <param name="Searched">Entries that were decompiled.</param>
/// <param name="Failed">Entries that could not be decompiled and so were not searched.</param>
/// <param name="Truncated">The search stopped at <see cref="CodeSearchOptions.MaxHits"/>; more lines match.</param>
public sealed record CodeSearchResult(IReadOnlyList<CodeHit> Hits, int Searched, int Failed, bool Truncated = false);

/// <summary>
/// Find in code (UTMT's most used search): decompiles every top-level code entry in parallel under the model's read lock, one entry at a time so
/// edits are never kept waiting, and lists the lines that match. A child entry is part of its parent's text.
/// </summary>
public static partial class CodeSearch
{
    /// <summary>
    /// The decompiled text of every entry searched, valid for one state of the model (edit history version and decompiler settings), so the next search of
    /// the same state only scans text. Capped, and dropped by <see cref="Forget"/> when memory runs low.
    /// </summary>
    private sealed class TextCache
    {
        public int Version = -1, Revision = -1;
        public readonly ConcurrentDictionary<string, string> Texts = new(StringComparer.Ordinal);
        public long Chars;
    }

    /// <summary>Most characters the text cache keeps (2 bytes each); Settings sets it from the cache limit.</summary>
    public static long CacheCapChars { get; set; } = 16_000_000;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, TextCache> Caches = [];

    public static void Forget(Workspace workspace) => Caches.Remove(workspace);

    /// <summary>Runs the search; the onHits callback comes from worker threads with the hits of each entry as soon as it is read.</summary>
    public static async Task<CodeSearchResult> RunAsync(Workspace workspace, CodeSearchOptions options, IProgress<(int Done, int Total)>? progress = null, Action<IReadOnlyList<CodeHit>>? onHits = null, CancellationToken cancellationToken = default)
    {
        var matcher = CreateMatcher(options);
        var regex = CreateRegex(options); // also finds the spans of a plain query
        var allowed = SearchScopes.Filter(options);
        // Building the shared context reads every function and variable: not on the caller's thread, which is the UI thread.
        var (entries, context) = await Task.Run(() =>
        {
            using (workspace.Lock.Read())
                return ((string[])[.. workspace.Data.Code.Where(c => c.ParentEntry is null).Select(c => c.Name?.Content).OfType<string>().Where(allowed)], workspace.DecompileContext());
        }, cancellationToken);
        entries = options.Order switch
        {
            ExplorerSort.ListOrder => entries,
            ExplorerSort.NameAscending => [.. entries.OrderBy(e => e, StringComparer.OrdinalIgnoreCase)],
            ExplorerSort.NameDescending => [.. entries.OrderByDescending(e => e, StringComparer.OrdinalIgnoreCase)],
            _ => [.. entries.OrderBy(e => e, StringComparer.Ordinal)],
        };
        var cache = Caches.GetOrCreateValue(workspace);
        var (version, revision) = (workspace.History.Version, workspace.DecompilerRevision);
        lock (cache)
        {
            if (cache.Version != version || cache.Revision != revision)
            {
                cache.Texts.Clear();
                (cache.Version, cache.Revision, cache.Chars) = (version, revision, 0);
            }
        }

        var hits = new ConcurrentBag<CodeHit>();
        int done = 0, failed = 0, capIndex = int.MaxValue;
        // The list is cut at MaxHits in the order of the entries, so the search goes on until the finished entries from the start of that order hold more than the cap.
        var counts = new int[entries.Length];
        Array.Fill(counts, -1);
        var (prefix, prefixTotal, tally) = (0, 0, new object());
        var scan = Parallel.ForEachAsync(entries.Select((e, i) => (Entry: e, Index: i)), new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = options.Sequential ? 1 : Math.Max(1, Environment.ProcessorCount - 1) }, (item, token) =>
        {
            var (entry, index) = item;
            var count = 0;
            try
            {
                if (index > Volatile.Read(ref capIndex)) { Interlocked.Increment(ref done); return ValueTask.CompletedTask; }
                string? text;
                using (workspace.Lock.Read())
                {
                    // An edit takes the write lock, so under the read lock the version cannot move: a text is stored only for the state it was made from.
                    var current = workspace.History.Version == version && workspace.DecompilerRevision == revision;
                    if (!current || !cache.Texts.TryGetValue(entry, out text))
                    {
                        text = CodeText.Decompile(workspace.Data, entry, context);
                        if (current && Interlocked.Add(ref cache.Chars, text.Length) <= CacheCapChars) cache.Texts[entry] = text;
                    }
                }

                var found = Scan(entry, text, options, regex, matcher, token);
                if (found is not null)
                {
                    foreach (var hit in found) hits.Add(hit);
                    onHits?.Invoke(found);
                    count = found.Count;
                }
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException or IndexOutOfRangeException)
            {
                // The decompiler gives up on some entries; they are counted so the result says how complete it is.
                Interlocked.Increment(ref failed);
            }

            lock (tally)
            {
                counts[index] = count;
                while (prefix < counts.Length && counts[prefix] >= 0) prefixTotal += counts[prefix++];
                if (prefixTotal > options.MaxHits && capIndex == int.MaxValue) Volatile.Write(ref capIndex, prefix - 1); // later entries are not read; those running below it finish
            }
            // One report per 64 entries: each report is a job on the UI thread, and 12,000 of them made the window crawl while a search ran.
            var finished = Interlocked.Increment(ref done);
            if (finished % 64 == 0 || finished == entries.Length) progress?.Report((finished, entries.Length));
            return ValueTask.CompletedTask;
        });
        await scan;
        var position = options.Order == ExplorerSort.ListOrder ? entries.Select((e, i) => (e, i)).ToDictionary(x => x.e, x => x.i, StringComparer.Ordinal) : null;
        var ordered = (options.Order switch
        {
            ExplorerSort.ListOrder => hits.OrderBy(h => position![h.Entry]),
            ExplorerSort.NameAscending => hits.OrderBy(h => h.Entry, StringComparer.OrdinalIgnoreCase),
            ExplorerSort.NameDescending => hits.OrderByDescending(h => h.Entry, StringComparer.OrdinalIgnoreCase),
            _ => hits.OrderBy(h => h.Entry, StringComparer.Ordinal),
        }).ThenBy(h => h.Line).ToList();
        return new CodeSearchResult(ordered.Count > options.MaxHits ? ordered[..options.MaxHits] : ordered, entries.Length - failed, failed, ordered.Count > options.MaxHits);
    }

    /// <summary>Longest text a hit keeps of a line: a minified or generated line of 100,000 characters must not be copied into every hit.</summary>
    private const int MaxText = 300;
    private const int Lead = 24;

    /// <summary>The hits of one decompiled text. A line is a line in LF and CRLF text alike, so <c>$</c> matches before a carriage return.</summary>
    internal static List<CodeHit>? Scan(string entry, string text, CodeSearchOptions options, Regex regex, Func<string, bool> matcher, CancellationToken cancellationToken = default)
    {
        var lines = Array.ConvertAll(text.Split('\n'), line => line.TrimEnd('\r'));
        List<CodeHit>? found = null;
        for (var i = 0; i < lines.Length; i++)
        {
            // A cancel waits for the line being matched, not for the whole entry.
            if ((i & 127) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (matcher(lines[i]) && ReplaceLine(regex, options, lines[i]) is var replaced && replaced != lines[i] && MakeHit(regex, options, entry, lines, i, replaced) is { } hit)
                (found ??= []).Add(hit);
        }

        return found;
    }

    /// <summary>Runs one tiny search so the matcher and the line code are compiled before the first real one.</summary>
    public static void WarmUp()
    {
        var options = new CodeSearchOptions("a", UseRegex: true, Replacement: "b") { Context = 1 };
        Scan("warm", "var a = 1;\nvar b = a + 2;", options, CreateRegex(options), CreateMatcher(options));
    }

    /// <summary>Whether a line still reads as it did when the hit was made.</summary>
    internal static bool SameLine(CodeHit hit, string line)
    {
        var trimmed = line.Trim();
        return hit.LineHash != 0 ? HashOf(trimmed) == hit.LineHash : trimmed.Equals(hit.Text.Trim(), StringComparison.Ordinal);
    }

    private static int HashOf(string text) => string.GetHashCode(text, StringComparison.Ordinal) is var h and not 0 ? h : 1;

    // A cut never lands between the two halves of a surrogate pair.
    private static string Brief(string line)
    {
        line = line.Trim();
        if (line.Length <= MaxText) return line;
        var end = char.IsLowSurrogate(line[MaxText]) ? MaxText - 1 : MaxText;
        return line[..end] + "…";
    }

    private static CodeHit? MakeHit(Regex regex, CodeSearchOptions options, string entry, string[] lines, int index, string? replaced)
    {
        var line = lines[index];
        var leading = line.Length - line.TrimStart().Length;
        var text = line.Trim();
        var matches = new List<CodeMatch>();
        var column = 1;
        foreach (Match m in regex.Matches(line))
        {
            var start = m.Index - leading;
            // An empty match (^, $, \b, a*) is no hit in a search, but a replace may still insert text there.
            if (m.Length == 0) { if (options.Replacement is null) continue; start = Math.Clamp(start, 0, text.Length); }
            var length = m.Length;
            // A match that reaches into the white space the row trims at its ends keeps the part that is shown.
            if (start < 0) { length = Math.Max(0, length + start); start = 0; }
            if (start + length > text.Length) length = Math.Max(0, text.Length - start);
            if (matches.Count == 0) column = m.Index + 1;
            matches.Add(new CodeMatch(start, length, options.Replacement is null ? null : Expand(m, options)));
            if (matches.Count == 100) break;
        }

        if (matches.Count == 0 && options.Replacement is null) return null;
        var hash = 0;
        if (text.Length > MaxText)
        {
            hash = HashOf(text);
            var from = Math.Max(0, (matches.Count > 0 ? matches[0].Start : 0) - Lead);
            if (from > 0 && char.IsLowSurrogate(text[from])) from++;
            var to = Math.Min(text.Length, from + MaxText);
            if (to < text.Length && char.IsLowSurrogate(text[to])) to--;
            var shift = (from > 0 ? 1 : 0) - from;
            matches = [.. matches.Where(m => m.Start >= from && m.Start + m.Length <= to).Select(m => m with { Start = m.Start + shift })];
            text = (from > 0 ? "…" : "") + text[from..to] + (to < text.Length ? "…" : "");
        }

        string[]? before = null, after = null;
        if (options.Context > 0)
        {
            before = [.. lines[Math.Max(0, index - options.Context)..index].Select(Brief)];
            after = [.. lines[(index + 1)..Math.Min(lines.Length, index + 1 + options.Context)].Select(Brief)];
        }

        return new CodeHit(entry, index + 1, text, replaced is null ? null : Brief(replaced), column, matches, before, after, hash);
    }

    private static bool NeedsRegex(CodeSearchOptions options) => options.UseRegex || options.WholeWord || options.Replacement is not null;

    /// <summary>The pattern of the options as one regular expression: a plain query is escaped, a whole word match is fenced.</summary>
    public static Regex CreateRegex(CodeSearchOptions options)
    {
        if (options.Query.Length == 0) throw new ArgumentException("The search text is empty.", nameof(options));
        var pattern = options.UseRegex ? options.Query : Regex.Escape(options.Query);
        if (options.WholeWord)
        {
            // A plain query that starts or ends with a symbol (".foo") has no word edge to fence there.
            var lead = options.UseRegex || IsWord(options.Query[0]) ? @"(?<!\w)" : "";
            var trail = options.UseRegex || IsWord(options.Query[^1]) ? @"(?!\w)" : "";
            pattern = $"{lead}(?:{pattern}){trail}";
        }
        return new Regex(pattern, options.CaseSensitive ? RegexOptions.CultureInvariant : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The line with every match replaced; the line itself in a plain search, so a hit that changes nothing can be told from one that does.</summary>
    internal static string? ReplaceLine(Regex? regex, CodeSearchOptions options, string line) =>
        options.Replacement is null || regex is null ? null : regex.Replace(line, m => Expand(m, options));

    [GeneratedRegex(@"(?<!\\)\\(\d)")]
    private static partial Regex BackReference();

    /// <summary>The text for one match: group references (<c>$1</c> or <c>\1</c>) in a regular expression, the literal text otherwise, then the case of the match if asked.</summary>
    internal static string Expand(Match match, CodeSearchOptions options)
    {
        var replacement = options.Replacement ?? "";
        var text = options.UseRegex ? match.Result(BackReference().Replace(replacement, "$${$1}")) : replacement;
        return options.PreserveCase ? MatchCase(match.Value, text) : text;
    }

    private static string MatchCase(string found, string text)
    {
        if (!found.Any(char.IsLetter) || text.Length == 0) return text;
        if (!found.Any(char.IsLower)) return text.ToUpperInvariant();
        if (!found.Any(char.IsUpper)) return text.ToLowerInvariant();
        return char.IsUpper(found[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
    }

    internal static Func<string, bool> CreateMatcher(CodeSearchOptions options)
    {
        if (NeedsRegex(options)) return CreateRegex(options).IsMatch;
        if (options.Query.Length == 0) throw new ArgumentException("The search text is empty.", nameof(options));
        var comparison = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return line => line.Contains(options.Query, comparison);
    }
}
