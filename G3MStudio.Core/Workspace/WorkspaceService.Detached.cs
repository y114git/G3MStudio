using G3MLib.DataFile;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

public sealed partial class WorkspaceService
{
    /// <summary>
    /// Opens another data file next to the current one, for work that touches both (copying resources). It is not the current workspace, has no
    /// project and is not in the recent list; the caller saves or drops it and disposes it.
    /// </summary>
    public Task<Workspace> OpenDetachedAsync(string path, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default) =>
        OpenDetachedAsync(path, null, progress, cancellationToken);

    public async Task<Workspace> OpenDetachedAsync(string path, ArchiveDocument? archive, IProgress<GameMakerProgress>? progress, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("Data file not found.", full);
        if (Current is { } current && string.Equals(current.Path, full, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("That data file is open already.");
        var warnings = new List<string>();
        var stamp = FileStamp.Of(full);
        var read = GameMakerIO.ReadAsync(full, progress ?? NoProgress.Instance, cancellationToken, (warning, _) => { lock (warnings) warnings.Add(warning); });
        var identity = DataFileIdentity.ComputeAsync(full, cancellationToken);
        await WhenRead(read, identity, full);
        var workspace = new Workspace(full, await identity, await read, warnings) { Archive = archive };
        workspace.RememberStamp(stamp);
        _ = workspace.ExternalAudio; // made now: an audio group edit replayed from the journal finds it through the model
        try
        {
            await workspace.StartJournalAsync(UserData, cancellationToken, replay: false); // read-only uses see the file as on disk, the copy target gets only the copied resources
        }
        catch
        {
            workspace.Dispose();
            throw;
        }

        return workspace;
    }

    // A file G3MLib cannot read is reported with its size range and the library version, never its name. A file another program holds open (a game that is running,
    // an archive tool still writing) is no fault of the reader: the open fails with the usual message and nothing is sent.
    private static async Task WhenRead(Task read, Task identity, string path)
    {
        try
        {
            await Task.WhenAll(read, identity);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if ((e is not IOException io || !Journal.IsHeld(io)) && IsFormFile(path)) FailureReport.Report(e, "g3mlib.read", FailureReport.FileTags(path));
            throw;
        }
    }

    // A file that does not start with FORM (a JSON or a zip picked by mistake) is no GameMaker data file, and one shorter than its FORM header says was cut off
    // (a download or copy that did not finish): the open fails with the usual message and nothing is sent.
    internal static bool IsFormFile(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[8];
            using var file = File.OpenRead(path);
            return file.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8 && head[..4].SequenceEqual("FORM"u8)
                && 8 + (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) <= file.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // unknown, so the failure is reported as before
        }
    }

    /// <summary>The run profile, recent list and last session of a file that was just opened; the exception when the data folder could not be written.</summary>
    private Exception? RememberOpened(Workspace workspace)
    {
        try
        {
            ApplyRunProfile(workspace);
            Recent.Add(workspace.Archive?.Source ?? workspace.Path, workspace.Name, workspace.Version, DateTimeOffset.Now, workspace.Identity);
            Settings.Update(x => x with { LastSession = workspace.Identity with { Path = workspace.Archive?.Source ?? workspace.Path } });
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e;
        }
    }

    private void RememberIdentity(Workspace workspace, DataFileIdentity identity)
    {
        try
        {
            if (workspace.Archive is { } archive) identity = identity with { Path = archive.Source };
            Recent.Refresh(identity);
            // A save that ends after another file was opened does not make its own the last one again.
            if (workspace == Current) Settings.Update(x => x with { LastSession = identity });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Current?.ReportDataWriteFailure(e);
        }
    }

    /// <summary>A moved or replaced data file keeps the run profile of the old path, unless the new path has one of its own.</summary>
    public void MoveRunProfile(string from, string to)
    {
        from = Path.GetFullPath(from);
        to = Path.GetFullPath(to);
        if (Settings.Current.FileRunProfiles.TryGetValue(from, out var name) && !Settings.Current.FileRunProfiles.ContainsKey(to))
            Settings.Update(x => x with { FileRunProfiles = new Dictionary<string, string>(x.FileRunProfiles) { [to] = name } });
    }

    private string? _lastActive;

    /// <summary>The data file remembers the run profile picked while it is open ( the per-file part of the settings).</summary>
    private void OnSettingsChanged()
    {
        var active = Settings.Current.ActiveRunProfile;
        if (active == _lastActive) return;
        _lastActive = active;
        if (Current is not { } workspace || active.Length == 0 || Settings.Current.FileRunProfiles.GetValueOrDefault(workspace.Path) == active) return;
        Settings.Update(x => x with { FileRunProfiles = new Dictionary<string, string>(x.FileRunProfiles) { [workspace.Path] = active } });
    }

    /// <summary>Picks the profile the file used last, when that profile still exists.</summary>
    private void ApplyRunProfile(Workspace workspace)
    {
        if (_lastActive is null)
        {
            _lastActive = Settings.Current.ActiveRunProfile;
            Settings.Changed += OnSettingsChanged;
        }

        var settings = Settings.Current;
        if (!settings.FileRunProfiles.TryGetValue(workspace.Path, out var name) || settings.RunProfiles.FirstOrDefault(p => p.Name == name) is not { } profile) return;
        _lastActive = name;
        Settings.Update(x => x.WithRunProfile(profile) with { ActiveRunProfile = name });
    }
}
