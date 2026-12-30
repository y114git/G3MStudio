using G3MLib.DataFile;
using G3MStudio.Core.Projects;
using G3MLib.Modding.Hashing;

namespace G3MStudio.Core.Workspace;

/// <summary>Size, MD5 and path of a data file at open time; the key that later finds its project.</summary>
public sealed record DataFileIdentity(string Path, long Size, string Md5)
{
    public static async Task<DataFileIdentity> ComputeAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = System.IO.Path.GetFullPath(path);
        return new DataFileIdentity(full, new FileInfo(full).Length, await FileHash.ComputeMd5Async(full, cancellationToken));
    }
}

/// <summary>G3MLib declares its progress parameters non-nullable although null is allowed; this stands in for "no progress".</summary>
internal sealed class NoProgress : IProgress<GameMakerProgress>
{
    public static readonly NoProgress Instance = new();

    public void Report(GameMakerProgress value)
    {
    }
}

/// <summary>One open data file: the G3MLib model is the live representation.</summary>
public sealed partial class Workspace(string path, DataFileIdentity identity, GameMakerData data, IReadOnlyList<string> warnings) : IDisposable
{
    public ArchiveDocument? Archive { get; internal set; }

    public string Path { get; private set; } = path;

    public DataFileIdentity Identity { get; private set; } = identity;

    /// <summary>The file was saved or moved: its size, MD5 and path changed. The recent list and the last session follow it.</summary>
    public event Action<DataFileIdentity>? IdentityChanged;

    public GameMakerData Data { get; } = data;

    /// <summary>Whether the code of this file uses the string rules of GameMaker Studio 2 (escapes, @"" and $"" strings); GameMaker 1.4 has none of them.</summary>
    public bool Gms2OrLater => Data.IsVersionAtLeast(2);

    /// <summary>Guards the model for background jobs, as G3MLib describes for hosts.</summary>
    public ModelLock Lock { get; } = new();

    /// <summary>Load warnings from the reader (design/shell.md 14.1 item 4).</summary>
    public IReadOnlyList<string> Warnings { get; } = warnings;

    public string Name => Data.GeneralInfo?.DisplayName?.Content is { Length: > 0 } name ? name : System.IO.Path.GetFileName(Path);

    public string Version => Data.GeneralInfo is { } info ? $"{info.Major}.{info.Minor}.{info.Release}.{info.Build}" : "";

    public EditHistory History { get; } = new(data);

    public ProblemsModel Problems { get; } = new();

    /// <summary>The resources locked in Studio (read only here, the file is untouched).</summary>
    public ResourceLocks Locks { get; private set; } = new();

    /// <summary>The display names of resources (Studio only, the file is untouched); the real name stays the identity.</summary>
    public Nicknames Nicknames { get; private set; } = new();

    /// <summary>The project of this data file when Project mode is on, else null.</summary>
    public ProjectLink? Project { get; internal set; }

    public bool Rewriting { get; internal set; }

    public bool IsDirty => History.IsDirty || Unsent;

    /// <summary>The file holds changes that did not reach where it came from: its archive or its picked file.</summary>
    public bool Unsent { get; set; }

    private ExternalAudio? _externalAudio;

    /// <summary>Reads the audio of sounds kept in audio group files or streamed files beside the data file; its files are closed with the workspace.</summary>
    public ExternalAudio ExternalAudio => LazyInitializer.EnsureInitialized(ref _externalAudio, () => new ExternalAudio(this));

    /// <summary>True once the file is closed: work posted before that must not read the model.</summary>
    public bool IsClosed
    {
        get { lock (_busyGate) return _disposeWanted; }
    }

    /// <summary>Closing the file while a job reads the model must not pull it out from under the job: a save is cancelled, and the model is released when the last job ends.</summary>
    public void Dispose()
    {
        lock (_busyGate)
        {
            _disposeWanted = true;
            if (_busy > 0)
            {
                _closing.Cancel();
                return;
            }
        }

        Release();
    }

    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the model and the journal are released, which a running job can delay past <see cref="Dispose"/>.</summary>
    public Task Released => _released.Task;

    // A read that did not register as a job may still hold the lock or wait for it: the release follows it, and only a short one is waited for here.
    private void Release()
    {
        var idle = Task.Run(DisposeLock);
        if (idle.Wait(TimeSpan.FromMilliseconds(250))) ReleaseModel();
        else _ = idle.ContinueWith(_ => ReleaseModel(), TaskScheduler.Default);
    }

    private void DisposeLock()
    {
        while (true)
        {
            using (Write()) { }
            try
            {
                Lock.Dispose();
                return;
            }
            catch (SynchronizationLockException)
            {
                // Another read came in between.
            }
        }
    }

    private void ReleaseModel()
    {
        try
        {
            _externalAudio?.Dispose();
            _journal?.Dispose();
            _heldJournal?.Dispose();
            _applying.Dispose();
            Data.Dispose();
            Archive?.Dispose();
            _closing.Dispose();
            PagePixels.ForgetDecoded();
        }
        finally
        {
            _released.TrySetResult();
        }
    }
}
