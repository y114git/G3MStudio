using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

public sealed partial class ExplorerModel
{
    /// <summary>A type with more entries than this starts folded when a file is opened: 100,000 rows take seconds to lay out. A filter opens it, and so does a click.</summary>
    public const int FoldedAbove = 5000;

    // Types the user opened or folded by hand keep their state across files.
    private readonly HashSet<string> _touched = [];

    /// <summary>Every type, the data group and the quick access group start folded when a file is loaded, except those opened or folded by hand.</summary>
    public bool TypesFolded { get; set; }

    public void Load(GameMakerData? data)
    {
        _data = data;
        _sortedSections.Clear();
        ReadSections();
        foreach (var section in _sections.Where(s => !s.Type.IsData && !_touched.Contains(s.Type.Key)))
            _ = TypesFolded || section.ItemCount > FoldedAbove ? _expanded.Remove(section.Type.Key) : _expanded.Add(section.Type.Key);
        foreach (var group in new[] { DataGroup, QuickGroup }.Where(g => !_touched.Contains(g))) _ = TypesFolded ? _expanded.Remove(group) : _expanded.Add(group);
        Rebuild();
    }

    /// <summary>Reads the names again after an edit or a language change.</summary>
    public void Reload()
    {
        ReadSections();
        Rebuild();
    }

    /// <summary>Like <see cref="Reload"/>, but raises <see cref="Changed"/> only when an entry was added, removed or renamed; an edit of a property changes none.</summary>
    public void Refresh()
    {
        if (ReadSections()) Rebuild();
    }

    public void SetFilter(string text)
    {
        Filter = text.Trim();
        (_typeFilter, _needle) = SplitPrefix(Filter);
        Rebuild();
    }
}
