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

    private static readonly StringComparer PathComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    // The closed files whose journal a background job still holds, for every window of this process.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> Releasing = new(PathComparer);

    public event Action<Workspace?>? CurrentChanged;

    /// <summary>Raised while the open file is still the current one, before it is closed or replaced: the last moment its state can be written.</summary>
    public event Action? CurrentChanging;

    /// <summary>Reads the file with progress. The previous workspace is closed only after the new one has loaded.</summary>
    /// <exception cref="OperationCanceledException">Cancelled; nothing changes.</exception>
    public Task<Workspace> OpenAsync(string path, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default) =>
        OpenAsync(path, null, progress, cancellationToken);

    public async Task<Workspace> OpenAsync(string path, ArchiveDocument? archive, IProgress<GameMakerProgress>? progress, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("Data file not found.", full);

        var started = Current;
        var warnings = new List<string>();
        var stamp = FileStamp.Of(full);
        var read = GameMakerIO.ReadAsync(full, progress ?? NoProgress.Instance, cancellationToken, (warning, _) => { lock (warnings) warnings.Add(warning); });
        var identity = DataFileIdentity.ComputeAsync(full, cancellationToken);
        await WhenRead(read, identity, full);
        var data = await read;

        // Closed first: the same file reopened would find its own journal still held. Any other file must have a free journal before the current one closes.
        if (Current != started || cancellationToken.IsCancellationRequested)
        {
            data.Dispose();
            throw new OperationCanceledException(cancellationToken);
        }
        var previous = Current;
        var reopen = previous is not null && PathComparer.Equals(previous.Path, full);
        // A background job of a closed file keeps its journal until the job ends, whichever window closed it.
        var released = reopen ? previous?.Released : Releasing.GetValueOrDefault(full);
        if (!reopen)
        {
            try
            {
                if (released is not null) await released.WaitAsync(cancellationToken);
                await Journal.EnsureFreeAsync(UserData, full, cancellationToken);
            }
            catch
            {
                data.Dispose();
                throw;
            }
        }
        if (Current != previous)
        {
            data.Dispose();
            throw new OperationCanceledException(cancellationToken);
        }
        Close();
        if (released is not null)
        {
            if (reopen)
            {
                try
                {
                    await released.WaitAsync(cancellationToken);
                    await Journal.EnsureFreeAsync(UserData, full, cancellationToken);
                }
                catch
                {
                    data.Dispose();
                    throw;
                }
            }

            if (Current is not null)
            {
                data.Dispose();
                throw new OperationCanceledException(cancellationToken);
            }
            // A save of the closed file finished during the wait: what was read is the file before it, so read the saved one
            if (FileStamp.Of(full) != stamp)
            {
                data.Dispose();
                return await OpenAsync(path, archive, progress, cancellationToken);
            }
        }
        var workspace = new Workspace(full, await identity, data, warnings) { Archive = archive, Unsent = archive?.Unsent == true };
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
        workspace.IdentityChanged += identity => RememberIdentity(workspace, identity);
        CurrentChanged?.Invoke(workspace);
        if ((writeFailure ?? workspace.JournalOpenFailure) is { } failure) workspace.ReportDataWriteFailure(failure);
        return workspace;
    }

    // A replacement can succeed locally and then fail on its way to the provider. In either case
    // the next edit must start from the new bytes and the journal that belongs to them.
    public async Task<Workspace> RewriteAsync(Workspace workspace, Func<Task> write, bool discard = false)
    {
        if (Current != workspace || workspace.Rewriting || workspace.History.Frozen) throw new OperationCanceledException();
        var stamp = FileStamp.Of(workspace.Path);
        workspace.Rewriting = true;
        workspace.Freeze();
        var next = workspace;
        try
        {
            await write();
        }
        finally
        {
            try
            {
                if (Current == workspace && FileStamp.Of(workspace.Path) != stamp)
                {
                    next = await ReloadAsync(workspace, discard);
                }
            }
            finally
            {
                workspace.Rewriting = false;
                if (Current == next) next.TakeQueued(workspace);
            }
        }

        return Current == next ? next : throw new OperationCanceledException();
    }

    internal async Task<Workspace> ReloadAsync(Workspace workspace, bool discard = false)
    {
        if (Current != workspace) throw new OperationCanceledException();
        if (discard && !workspace.DiscardJournal()) throw new IOException(Localization.Localizer.Current["utmtText.pending"]);
        var archive = workspace.Archive?.Hold();
        try
        {
            var next = await OpenAsync(workspace.Path, archive, null, CancellationToken.None);
            archive = null;
            return next;
        }
        finally
        {
            archive?.Dispose();
        }
    }

    public void Close()
    {
        var old = Current;
        if (old is null) return;
        CurrentChanging?.Invoke();
        Current = null;
        Releasing[old.Path] = old.Released;
        _ = old.Released.ContinueWith(_ => Releasing.TryRemove(new KeyValuePair<string, Task>(old.Path, old.Released)), TaskScheduler.Default);
        old.Dispose();
        CurrentChanged?.Invoke(null);
    }
}
