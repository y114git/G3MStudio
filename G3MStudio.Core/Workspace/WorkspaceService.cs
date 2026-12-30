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

    /// <summary>Completes when the files under <paramref name="folder"/> that were closed are released.</summary>
    internal static Task ReleasedAsync(string folder, CancellationToken cancellationToken) =>
        Task.WhenAll(Releasing.Where(closed => closed.Key.StartsWith(folder + Path.DirectorySeparatorChar, PathRules.Comparison)).Select(closed => closed.Value)).WaitAsync(cancellationToken);

    public event Action<Workspace?>? CurrentChanged;

    /// <summary>Raised while the open file is still the current one, before it is closed or replaced: the last moment its state can be written.</summary>
    public event Action? CurrentChanging;

    /// <summary>Reads the file with progress. The previous workspace is closed only after the new one has loaded.</summary>
    /// <exception cref="OperationCanceledException">Cancelled; nothing changes.</exception>
    public Task<Workspace> OpenAsync(string path, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default) =>
        OpenAsync(path, null, progress, cancellationToken);

    public async Task<Workspace> OpenAsync(string path, ArchiveDocument? archive, IProgress<GameMakerProgress>? progress, CancellationToken cancellationToken, Func<bool>? beforeClose = null, bool attachProject = true)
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

        var reopen = started is not null && PathComparer.Equals(started.Path, full);
        var workspace = new Workspace(full, await identity, data, warnings) { Archive = archive, Unsent = archive?.Unsent == true };
        workspace.RememberStamp(stamp);
        try
        {
            if (!reopen && Releasing.TryGetValue(full, out var released)) await released.WaitAsync(cancellationToken);
            _ = workspace.ExternalAudio;
            if (!reopen) await workspace.StartJournalAsync(UserData, cancellationToken);
            // The destination has been read and locked. Only a same-file reload still needs our own journal.
            if (Current != started || cancellationToken.IsCancellationRequested || beforeClose?.Invoke() == false)
                throw new OperationCanceledException(cancellationToken);
            Close();
            if (reopen && started is not null)
            {
                // Once closed, finish the handoff even if Cancel was pressed in the meantime.
                void CheckClosed()
                {
                    if (Current is not null) throw new OperationCanceledException();
                }
                await started.Released;
                CheckClosed();
                if (FileStamp.Of(full) != stamp)
                {
                    workspace.Archive = null;
                    workspace.Dispose();
                    return await OpenAsync(path, archive, progress, CancellationToken.None, attachProject: attachProject);
                }

                await workspace.StartJournalAsync(UserData, CancellationToken.None);
                CheckClosed();
            }

            if (File.Exists(full + SavePipeline.NextSuffix)) File.Delete(full + SavePipeline.NextSuffix);
            workspace.LoadLocks(UserData);
            if (attachProject) Projects.Attach(workspace, reopen && started?.Rewriting == true ? started.Project?.Rebuilt : null);
        }
        catch
        {
            if (!workspace.IsClosed) workspace.Dispose();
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
    public async Task<Workspace> RewriteAsync(Workspace workspace, Func<Task> write, bool discard = false, Func<Task<Workspace>>? reopen = null)
    {
        if (Current != workspace || workspace.Rewriting || workspace.History.Frozen) throw new OperationCanceledException();
        var stamp = FileStamp.Of(workspace.Path);
        workspace.Rewriting = true;
        workspace.Freeze();
        var next = workspace;
        var applied = false;
        try
        {
            await write();
            if (Current == workspace && reopen is not null) next = await reopen();
        }
        finally
        {
            try
            {
                if (reopen is null && Current == workspace && FileStamp.Of(workspace.Path) != stamp)
                {
                    next = await ReloadAsync(workspace, discard);
                }
            }
            finally
            {
                workspace.Rewriting = false;
                if (Current == next) applied = next.TakeQueued(workspace);
            }
        }

        if (Current != next) throw new OperationCanceledException();
        if (workspace != next && workspace.Project?.Rebuilt is { } built)
        {
            if (next.Project is not { } project) throw new IOException(Localization.Localizer.Current["utmtText.pending"]);
            await project.FinishRewriteAsync(built, applied);
        }
        return next;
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
