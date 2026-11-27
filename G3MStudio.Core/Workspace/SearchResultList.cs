namespace G3MStudio.Core.Workspace;

/// <summary>A line of the result list: an entry heading, a match, or the row that asks for more.</summary>
public abstract record SearchRow;

public sealed record GroupRow(string Entry, int Count, bool Collapsed, int Included) : SearchRow;

public sealed record HitRow(CodeHit Hit, bool Included) : SearchRow;

/// <summary>Closes a list that was cut at the cap.</summary>
public sealed record MoreRow(int Shown) : SearchRow;

/// <summary>
/// The matches of a search grouped by code entry, with the state the user gives them: which entries are folded and which matches are left out of a
/// replace. Folded entries and left-out matches survive a new search, so typing more of the query does not unfold the list.
/// </summary>
public sealed class SearchResultList
{
    private readonly Dictionary<string, List<CodeHit>> _groups = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
    private readonly HashSet<(string Entry, int Line, string Text)> _left = [];

    public int Count { get; private set; }

    public int Entries => _order.Count;

    /// <summary>The search stopped at the cap, so the list ends with a <see cref="MoreRow"/>.</summary>
    public bool Truncated { get; set; }

    /// <summary>Adds matches (an entry may arrive in pieces); entries show in the order they first arrive until <see cref="Sort"/>.</summary>
    public void Add(IEnumerable<CodeHit> hits)
    {
        foreach (var hit in hits)
        {
            if (!_groups.TryGetValue(hit.Entry, out var list))
            {
                _groups[hit.Entry] = list = [];
                _order.Add(hit.Entry);
            }

            list.Add(hit);
            Count++;
        }
    }

    public void Sort()
    {
        _order.Sort(StringComparer.Ordinal);
        foreach (var list in _groups.Values) list.Sort((a, b) => a.Line.CompareTo(b.Line));
    }

    /// <summary>Empties the list; folds and left-out matches stay.</summary>
    public void Clear()
    {
        _groups.Clear();
        _order.Clear();
        (Count, Truncated) = (0, false);
    }

    /// <summary>Forgets folds and left-out matches too (a new project).</summary>
    public void Reset()
    {
        Clear();
        _folded.Clear();
        _left.Clear();
    }

    /// <summary>Forgets the left-out matches (a new query lists other lines).</summary>
    public void ForgetChoices() => _left.Clear();

    public bool IsFolded(string entry) => _folded.Contains(entry);

    public void SetFolded(string entry, bool folded)
    {
        if (folded) _folded.Add(entry); else _folded.Remove(entry);
    }

    public bool IsIncluded(CodeHit hit) => !_left.Contains((hit.Entry, hit.Line, hit.Text));

    public void SetIncluded(CodeHit hit, bool included)
    {
        if (included) _left.Remove((hit.Entry, hit.Line, hit.Text)); else _left.Add((hit.Entry, hit.Line, hit.Text));
    }

    public void SetEntryIncluded(string entry, bool included)
    {
        if (_groups.TryGetValue(entry, out var list)) foreach (var hit in list) SetIncluded(hit, included);
    }

    public IReadOnlyList<CodeHit> HitsOf(string entry) => _groups.TryGetValue(entry, out var list) ? list : [];

    /// <summary>Every match, in the order of the list.</summary>
    public IEnumerable<CodeHit> All => _order.SelectMany(e => _groups[e]);

    /// <summary>The matches a replace will change: those that have a replacement and were not left out.</summary>
    public IReadOnlyList<CodeHit> Chosen => [.. All.Where(h => h.Replaced is not null && IsIncluded(h))];

    /// <summary>Takes matches out of the list (after they were replaced); an entry without matches goes too.</summary>
    public void Remove(IEnumerable<CodeHit> hits)
    {
        var gone = hits.ToHashSet();
        foreach (var entry in _order.ToList())
        {
            var list = _groups[entry];
            Count -= list.RemoveAll(gone.Contains);
            if (list.Count > 0) continue;
            _groups.Remove(entry);
            _order.Remove(entry);
        }
    }

    public GroupRow GroupOf(string entry) => new(entry, _groups[entry].Count, IsFolded(entry), _groups[entry].Count(IsIncluded));

    /// <summary>The rows that show: each entry heading followed by its matches unless it is folded.</summary>
    public IEnumerable<SearchRow> Rows()
    {
        foreach (var entry in _order)
        {
            yield return GroupOf(entry);
            if (IsFolded(entry)) continue;
            foreach (var hit in _groups[entry]) yield return new HitRow(hit, IsIncluded(hit));
        }

        if (Truncated) yield return new MoreRow(Count);
    }
}

/// <summary>Trims a long line to the part around its first match.</summary>
public static class SearchSnippet
{
    /// <summary>The line cut to start a little before the first match (with an ellipsis for what is dropped) and the matches moved to fit.</summary>
    public static (string Text, IReadOnlyList<CodeMatch> Matches) Around(CodeHit hit, int lead = 24)
    {
        var matches = hit.Matches ?? [];
        if (matches.Count == 0 || matches[0].Start <= lead + 1) return (hit.Text, matches);
        var cut = matches[0].Start - lead;
        return ("…" + hit.Text[cut..], [.. matches.Select(m => m with { Start = m.Start - cut + 1 })]);
    }
}
