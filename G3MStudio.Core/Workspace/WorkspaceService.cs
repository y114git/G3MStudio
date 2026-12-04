using G3MLib.DataFile;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

/// <summary>Opens and closes the single workspace of a window and keeps the recent list.</summary>
public sealed partial class WorkspaceService(UserData userData, RecentFiles recent)
{
    public UserData UserData { get; } = userData;

    public RecentFiles Recent { get; } = recent;

    public RecentScripts Scripts { get; } = RecentScripts.Load(userData);

    public LastFolder LastFolder { get; } = new(userData);

    public ProjectService Projects { get; } = new(userData);

    public SettingsStore Settings => Projects.Settings;

    public Workspace? Current { get; private set; }

    public event Action<Workspace?>? CurrentChanged;

    /// <summary>Raised while the open file is still the current one, before it is closed or replaced: the last moment its state can be written.</summary>
    public event Action? CurrentChanging;

    /// <summary>Reads the file with progress. The previous workspace is closed only after the new one has loaded.</summary>
    /// <exception cref="OperationCanceledException">Cancelled; nothing changes.</exception>
    public async Task<Workspace> OpenAsync(string path, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("Data file not found.", full);

        var warnings = new List<string>();
        var stamp = FileStamp.Of(full);
        var read = GameMakerIO.ReadAsync(full, progress ?? NoProgress.Instance, cancellationToken, (warning, _) => { lock (warnings) warnings.Add(warning); });
        var identity = DataFileIdentity.ComputeAsync(full, cancellationToken);
        await WhenRead(read, identity, full);
        var data = await read;

        // Closed first: the same file reopened would find its own journal still held. Any other file must have a free journal before the current one closes.
        var previous = Current;
        var reopen = previous is not null && string.Equals(previous.Path, full, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        if (!reopen)
        {
            try { Journal.EnsureFree(UserData, full); }
            catch
            {
                data.Dispose();
                throw;
            }
        }
        Close();
        if (reopen && previous is not null)
        {
            try { await previous.Released.WaitAsync(cancellationToken); } // a background job of the closed file keeps its journal until the job ends
            catch
            {
                data.Dispose();
                throw;
            }

            // A save of the closed file finished during the wait: what was read is the file before it, so read the saved one
            if (FileStamp.Of(full) != stamp)
            {
                data.Dispose();
                return await OpenAsync(path, progress, cancellationToken);
            }
        }
        var workspace = new Workspace(full, await identity, data, warnings);
        workspace.RememberStamp(stamp);
        _ = workspace.ExternalAudio; // made now: an audio group edit replayed from the journal finds it through the model
        try
        {
            workspace.StartJournal(UserData); // holds the journal, so no other Studio is saving this file: a temp file of a killed save can go
            if (File.Exists(full + SavePipeline.NextSuffix)) File.Delete(full + SavePipeline.NextSuffix);
            workspace.LoadLocks(UserData); // after the journal, which replays edits that were allowed when they were made
            Projects.Attach(workspace);
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
        if (Current is not null) CurrentChanging?.Invoke();
        Current = workspace;
        // The file is open whatever the data folder allows: a failed write is reported after the window has the workspace.
        var writeFailure = RememberOpened(workspace);
        workspace.IdentityChanged += RememberIdentity;
        CurrentChanged?.Invoke(workspace);
        if ((writeFailure ?? workspace.JournalOpenFailure) is { } failure) workspace.ReportDataWriteFailure(failure);
        return workspace;
    }

    public void Close()
    {
        var old = Current;
        if (old is null) return;
        CurrentChanging?.Invoke();
        Current = null;
        old.Dispose();
        CurrentChanged?.Invoke(null);
    }
}
