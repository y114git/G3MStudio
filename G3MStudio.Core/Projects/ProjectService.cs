using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>Turns Project mode on and off for a data file and finds the project of a file that is opened.</summary>
public sealed partial class ProjectService(UserData userData, SettingsStore? settings = null)
{
    private readonly UserData _userData = userData;

    public SettingsStore Settings { get; } = settings ?? new SettingsStore(userData);

    public ProjectRegistry Registry { get; } = ProjectRegistry.Load(userData);

    /// <summary>The default projects folder: next to the program.</summary>
    public string DefaultRoot { get; init; } = Path.Combine(ProgramFolder.Path, "projects");

    /// <summary>What the location question shows first.</summary>
    public string SuggestedRoot => Registry.RememberedRoot ?? DefaultRoot;

    /// <summary>A new or empty folder for a project of this name in the projects folder: the name, then the name with -2, -3 and so on.</summary>
    public string FreeFolder(string name, string? root = null)
    {
        root ??= SuggestedRoot;
        var safe = SafeName(name);
        var folder = Path.Combine(root, safe);
        for (var n = 2; Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(); n++) folder = Path.Combine(root, $"{safe}-{n}");
        return folder;
    }

    /// <summary>Why the UTMT project of the data file opened last could not be attached, or null.</summary>
    public string? AttachFailure { get; private set; }

    /// <summary>
    /// Opens the project of an opened data file, matched by path, then by size and MD5. Null when there is none or
    /// its folder is gone (Enable project exports it again). The data file is compared with the last synced state.
    /// </summary>
    public ProjectLink? Attach(Workspace.Workspace workspace, ProjectRecord? rebuilt = null)
    {
        AttachFailure = null;
        if (Registry.Find(workspace.Identity) is not { } record || !File.Exists(record.ProjectFile)) return null;
        var changed = record.Synced.Md5.Length > 0 && !string.Equals(record.Synced.Md5, workspace.Identity.Md5, StringComparison.OrdinalIgnoreCase);
        if (record.ArchiveSource != workspace.Archive?.Source || !changed && !Workspace.PathRules.Same(record.Synced.Path, workspace.Identity.Path))
        {
            // The same game file opened from another path (a copy): the project follows it.
            record = record with { Synced = changed ? record.Synced : workspace.Identity, ArchiveSource = workspace.Archive?.Source };
            Registry.Put(record);
        }

        try
        {
            var ownWrite = rebuilt?.Id == record.Id && rebuilt.Synced == workspace.Identity;
            return workspace.Project = new ProjectLink(workspace, record, Registry, _userData, changed && !ownWrite, Settings);
        }
        catch (Exception e) when (record.UtmtMain is not null && (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException))
        {
            // The data file still opens. The window offers to open the project again.
            AttachFailure = e.Message;
            return null;
        }
    }

    /// <summary>The one-time offer to enable a project: true the first time a data file is opened without a project.</summary>
    public bool ShouldOffer(Workspace.Workspace workspace)
    {
        if (workspace.Project is not null || Registry.WasOffered(workspace.Path)) return false;
        Registry.MarkOffered(workspace.Path);
        return true;
    }

    /// <summary>Ends Project mode for the open file. The project is archived (it can be enabled again); the data file is not touched.</summary>
    public void Disable(Workspace.Workspace workspace)
    {
        if (workspace.Project is not { } link) return;
        workspace.Project = null;
        link.Detach();
        Registry.Put(link.Record with { Archived = true });
    }

    /// <summary>Turns the project off at once and deletes its folder and snapshots in the background. Of a UTMT project only what Studio keeps about it goes.</summary>
    public async Task DisableAndDeleteAsync(Workspace.Workspace workspace)
    {
        if (workspace.Project is not { } link) return;
        workspace.Project = null;
        link.Detach();
        // The record goes last: a folder a program still holds fails here with the project still listed, and a retry finishes the job.
        await ProjectLink.WhenFree(() => Task.Run(() =>
        {
            if (!link.IsUtmt) SnapshotFiles.Delete(link.Folder); // a UTMT project folder is the user's, also outside Studio
            SnapshotFiles.Delete(_userData.Combine("projects", link.Record.Id));
            return 0;
        }), CancellationToken.None);
        Registry.Remove(link.Record.Id);
    }

    /// <summary>The newest rotating backup of a data file, or null.</summary>
    public string? NewestBackup(string dataFile)
    {
        var pipeline = new SavePipeline(_userData);
        return Enumerable.Range(1, pipeline.BackupCount).Select(slot => pipeline.BackupSlot(dataFile, slot)).FirstOrDefault(File.Exists);
    }
}
