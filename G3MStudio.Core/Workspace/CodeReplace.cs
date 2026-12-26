using G3MLib.DataFile.Decompiler;

namespace G3MStudio.Core.Workspace;

/// <param name="Lines">Lines that were changed.</param>
/// <param name="Entries">Code entries that were changed.</param>
/// <param name="Failed">Entries that were left as they were: they did not decompile, or the new text did not compile.</param>
/// <param name="Stale">Entries with a chosen line that no longer reads as it did in the preview; those lines were skipped.</param>
public sealed record CodeReplaceResult(int Lines, int Entries, IReadOnlyList<string> Failed, IReadOnlyList<string>? Stale = null);

/// <summary>Find and replace across all code (SF-03): writes the checked lines of a preview as one undoable edit.</summary>
public static class CodeReplace
{
    /// <summary>
    /// Replaces the matches on the chosen lines of the current decompiled text. An entry that fails to decompile or compile is left unchanged and listed;
    /// the others are written together, so one Undo takes the whole replacement back.
    /// </summary>
    public static async Task<CodeReplaceResult> ApplyAsync(Workspace workspace, CodeSearchOptions options, IReadOnlyCollection<CodeHit> chosen, CancellationToken cancellationToken = default)
    {
        if (options.Replacement is null) throw new ArgumentException("There is no replacement text.", nameof(options));
        var regex = CodeSearch.CreateRegex(options);
        var failed = new List<string>();
        var staleEntries = new List<string>();
        var edits = new List<(EditCodeCommand Command, string Entry, int Lines)>();
        await Task.Run(() =>
        {
            GlobalDecompileContext context;
            using (workspace.Lock.Read()) context = workspace.DecompileContext();
            foreach (var group in chosen.GroupBy(h => h.Entry, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string text;
                try
                {
                    using (workspace.Lock.Read()) text = workspace.Project?.GetCodeSource(group.Key) ?? CodeText.Decompile(workspace.Data, group.Key, context);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException or IndexOutOfRangeException)
                {
                    failed.Add(group.Key);
                    continue;
                }

                var lines = text.Split('\n');
                var changed = 0;
                var stale = false;
                foreach (var line in group.Select(h => h.Line).Distinct())
                {
                    // The text changed since the preview: skip the line instead of rewriting something the user never saw.
                    if (line < 1 || line > lines.Length || !CodeSearch.SameLine(group.First(h => h.Line == line), lines[line - 1]))
                    {
                        stale = true;
                        continue;
                    }

                    // The preview matched the line without its carriage return, so $ means the same here.
                    var original = lines[line - 1];
                    var bare = original.TrimEnd('\r');
                    var replaced = CodeSearch.ReplaceLine(regex, options, bare);
                    if (replaced is null || replaced == bare) continue;
                    lines[line - 1] = replaced + original[bare.Length..];
                    changed++;
                }

                if (stale) staleEntries.Add(group.Key);
                if (changed > 0) edits.Add((new EditCodeCommand(group.Key, string.Join('\n', lines)), group.Key, changed));
            }
        }, cancellationToken);

        // Each edit is tried alone first, so every entry that does not compile or assemble is found in one pass and the rest are written as one group.
        if (edits.Count > 0)
        {
            foreach (var (command, error) in await workspace.ProbeInBackground([.. edits.Select(e => e.Command)]))
            {
                var bad = edits.First(e => e.Command == command);
                failed.Add(error is CodeCompileException compile ? compile.Entry : bad.Entry);
                edits.Remove(bad);
            }
        }

        if (edits.Count > 0) await workspace.EditInBackground(new GroupCommand([.. edits.Select(e => e.Command)]));

        return new CodeReplaceResult(edits.Sum(e => e.Lines), edits.Count, failed, staleEntries);
    }
}
