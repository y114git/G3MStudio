namespace G3MStudio.Core.Workspace;

public sealed partial class ExplorerModel
{
    /// <summary>Recent, favourites, saved searches and tags; the owner sets it from the view state and saves it again on <see cref="Changed"/>.</summary>
    public QuickAccess Quick
    {
        get;
        set
        {
            var same = ReferenceEquals(field, value) || field == value;
            field = value;
            if (!same) Rebuild(); // a reset of what already is the default must not rebuild 100,000 rows
        }
    } = QuickAccess.Empty;

    public ExplorerFilter Options => Quick.Filter;

    private bool TagOk(ExplorerRow row) => Options.Tag.Length == 0 || Quick.KeysOf(Options.Tag).Contains(ResourceTypes.KeyOf(row.Key, row.Text));

    // The sorted order of an untouched section, kept while its item array and the sort stay the same: opening or closing a heading or changing another
    // setting rebuilds the rows, and sorting 100,000 names again took 150 ms each time. Cleared with the sections (a load or a refresh makes new arrays).
    private readonly Dictionary<string, (ExplorerRow[] Source, ExplorerSort Sort, ExplorerRow[] Order)> _sortedSections = [];

    private ExplorerRow[] SortedSection(string key, ExplorerRow[] items)
    {
        if (_sortedSections.TryGetValue(key, out var kept) && ReferenceEquals(kept.Source, items) && kept.Sort == Options.Sort) return kept.Order;
        var result = Sorted(items);
        _sortedSections[key] = (items, Options.Sort, result);
        return result;
    }

    private ExplorerRow[] Sorted(ExplorerRow[] items)
    {
        // Labels are read once and compared ordinally; equal names keep their list order in both directions.
        var labels = new string[items.Length];
        var order = new int[items.Length];
        for (var i = 0; i < items.Length; i++) (labels[i], order[i]) = (items[i].Label, i);
        var sign = Options.Sort == ExplorerSort.NameAscending ? 1 : -1;
        Array.Sort(order, (a, b) => string.Compare(labels[a], labels[b], StringComparison.OrdinalIgnoreCase) is var c and not 0 ? sign * c : a.CompareTo(b));
        return [.. order.Select(i => items[i])];
    }

    private void AddQuick(List<ExplorerRow> rows)
    {
        var open = _expanded.Contains(QuickGroup);
        rows.Add(new ExplorerRow(ExplorerRowKind.Group, QuickGroup, Title(QuickGroup), 1) { Expanded = open });
        if (!open) return;
        void Heading(string key, int count) => rows.Add(new ExplorerRow(ExplorerRowKind.Type, key, Title(key), 2) { Count = count, Expanded = _expanded.Contains(key) });
        Heading(QuickRecent, Quick.Recent.Count);
        if (_expanded.Contains(QuickRecent)) rows.AddRange(KeyRows(Quick.Recent, 3, QuickRecent));
        Heading(QuickFavourites, Quick.Favourites.Count);
        if (_expanded.Contains(QuickFavourites)) rows.AddRange(KeyRows(Quick.Favourites, 3, QuickFavourites));
        Heading(QuickSearches, Quick.Searches.Count);
        if (_expanded.Contains(QuickSearches)) rows.AddRange(Quick.Searches.Select(q => new ExplorerRow(ExplorerRowKind.Search, "search", q, 3) { Count = SearchKeys(q).Count }));
        Heading(QuickTags, Quick.TagNames.Count);
        if (_expanded.Contains(QuickTags))
        {
            foreach (var tag in Quick.TagNames)
            {
                var key = TagPrefix + tag;
                rows.Add(new ExplorerRow(ExplorerRowKind.Type, key, tag, 3) { Count = KeyRows(Quick.KeysOf(tag), 0).Count(), Expanded = _expanded.Contains(key), Colour = Organizer.TagColours.GetValueOrDefault(tag, "") });
                if (_expanded.Contains(key)) rows.AddRange(KeyRows(Quick.KeysOf(tag), 4, key));
            }
        }

        AddCollections(rows);
        if (!FolderView) AddFolders(rows, 2);
    }

    // Entries that are gone from the data file are skipped; the key stays in the list in case an undo brings the entry back.
    private IEnumerable<ExplorerRow> KeyRows(IEnumerable<string> keys, int depth, string holder = "") =>
        keys.Select(k => LookupRows().GetValueOrDefault(k)).OfType<ExplorerRow>().Select(r => r with { Depth = depth, Holder = holder });
}
