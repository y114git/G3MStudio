using System.Text.Json;

namespace G3MStudio.Core.Workspace;

/// <summary>The scripts that were run last, newest first, kept as <c>recent-scripts.json</c> in the user data folder. They belong to the user, not to a data file, so every file offers the same list.</summary>
public sealed class RecentScripts
{
    public const int Max = 10;

    private readonly string _file;
    private List<string> _paths = [];

    private RecentScripts(string file) => _file = file;

    public event Action? Changed;

    public IReadOnlyList<string> Paths => _paths;

    public static RecentScripts Load(UserData userData)
    {
        var list = new RecentScripts(userData.Combine("recent-scripts.json"));
        try
        {
            if (File.Exists(list._file)) list._paths = [.. (JsonSerializer.Deserialize<List<string?>>(File.ReadAllText(list._file)) ?? []).OfType<string>().Where(p => p.Length > 0).Take(Max)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Nothing precious is in the list: a damaged or locked file starts it empty and the next run writes it again.
        }

        return list;
    }

    /// <summary>The script was run: it moves to the front.</summary>
    public void Add(string path)
    {
        var full = Path.GetFullPath(path);
        _paths = [full, .. _paths.Where(p => !PathRules.Comparer.Equals(p, full))];
        if (_paths.Count > Max) _paths.RemoveRange(Max, _paths.Count - Max);
        Commit();
    }

    /// <summary>The file is gone: a pick of it takes it out of the list.</summary>
    public void Remove(string path)
    {
        if (_paths.RemoveAll(p => PathRules.Comparer.Equals(p, path)) > 0) Commit();
    }

    public void Clear()
    {
        if (_paths.Count == 0) return;
        _paths = [];
        Commit();
    }

    private void Commit()
    {
        try { UserData.WriteAllTextAtomic(_file, JsonSerializer.Serialize(_paths)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a list that cannot be written is kept in memory for this session
        Changed?.Invoke();
    }
}
