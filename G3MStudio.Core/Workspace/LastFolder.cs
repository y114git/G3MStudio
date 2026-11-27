namespace G3MStudio.Core.Workspace;

/// <summary>The folder the last file dialog ended in, kept as <c>last-folder.txt</c> in the user data folder so the next dialog opens there, also after a restart.</summary>
public sealed class LastFolder
{
    private readonly string _file;
    private string _folder;

    public LastFolder(UserData userData)
    {
        _file = userData.Combine("last-folder.txt");
        try { _folder = File.Exists(_file) ? File.ReadAllText(_file).Trim() : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _folder = ""; } // an unreadable note only means the dialogs start in their default place
    }

    /// <summary>The remembered folder, or null when none was kept or it is gone.</summary>
    public string? Current => _folder.Length > 0 && Directory.Exists(_folder) ? _folder : null;

    /// <summary>Remembers the folder of a picked file, or the picked folder itself. A path that is not on disk (a save target in a new folder, a non-local pick) changes nothing.</summary>
    public void Remember(string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return;
        var folder = Directory.Exists(picked) ? picked : Path.GetDirectoryName(picked);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || folder == _folder) return;
        _folder = folder;
        try { UserData.WriteAllTextAtomic(_file, folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // kept in memory for this session
    }
}
