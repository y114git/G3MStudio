using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using G3MLib.Packages;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// An entry of an archive and how the app reaches the archive. Source is the archive path joined with the entry, without a password. Document is the
/// address of a picked archive, whose cache copy is at another path after every pick. WriteBack sends the written archive on to its picked file and
/// answers null, or the key of the message that says why not. StampOf is cheap to ask and changes when another program changes the archive; by
/// default it is the size and write time.
/// </summary>
public sealed record ArchiveEntry(string Source, string Outer, Func<Task<string?>> SigningKey, string? Document = null, Func<string, Task<string?>>? WriteBack = null, Func<string, string>? StampOf = null);

/// <summary>
/// The working copy of one data file of an archive: a folder of the user data, found again by archive and entry and held by one process at a time.
/// Its record says what the archive held when the files were taken from it or last written into it. A folder that differs from the record, or whose
/// journal has edits, is undelivered and stays until a write into the archive worked or the user discarded it. Each instance is one hold on the folder.
/// </summary>
public sealed class ArchiveDocument : IDisposable
{
    private sealed record Record(string Source, string Data, string Stamp, Dictionary<string, FileStamp> Files,
        HashSet<string>? Removed = null, bool Package = false);

    // What every hold of this process shares: a second open never takes the files again.
    private sealed class Folder(UserData userData, string home, ArchiveEntry entry, Record record, FileStream held)
    {
        public UserData UserData => userData;
        public string Home => home;
        public ArchiveEntry Entry => entry;
        public FileStream Held => held;
        public string Root => Path.Join(home, "files");
        public string Local => Path.Join(Root, Record.Data);
        public Record Record { get; set; } = record;
        public SemaphoreSlim Delivering { get; } = new(1, 1);
        public int Holders { get; set; }
        public bool Discarding { get; set; }
        public bool Unsent { get; set; }
    }

    private static readonly Dictionary<string, Folder> Live = new(StringComparer.Ordinal);
    private static readonly FileStamp NeedsWrite = new(-1, default);
    private readonly Folder _folder;
    private bool _released;
    private string? _key;
    private Dictionary<string, FileStamp>? _before;

    private ArchiveDocument(Folder folder)
    {
        _folder = folder;
        folder.Holders++;
    }

    public string Outer => _folder.Entry.Outer;
    public string Source => _folder.Entry.Source;
    public string Local => _folder.Local;

    private string LocalFolder => Path.GetDirectoryName(Local) ?? throw new InvalidDataException();
    internal string? PackageRoot => _folder.Record.Package ? _folder.Root : null;

    internal bool OccupiedArchiveName(string source, string target)
    {
        if (!File.Exists(Outer)) return false;
        using var output = new ArchivePaths();
        var root = ContainerFolder(output.Output(Source), _folder.Record.Data);
        var before = Path.GetRelativePath(_folder.Root, source).Replace('\\', '/');
        var after = Path.GetRelativePath(_folder.Root, target).Replace('\\', '/');
        return output.ExistingOutputs()
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Any(name => !name.Equals(before, StringComparison.OrdinalIgnoreCase) &&
                (name.TrimEnd('/').Equals(after, StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith(after + "/", StringComparison.OrdinalIgnoreCase) ||
                 !name.EndsWith('/') && after.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)) &&
                (_folder.Record.Removed?.Contains(name.Replace('/', Path.DirectorySeparatorChar)) != true ||
                 File.Exists(Path.Join(_folder.Root, name))));
    }

    // True only for the first hold of a folder that came back with changes its archive has not.
    public bool Recovered { get; private init; }

    /// <summary>The last write into the archive failed, or the folder came back with changes: the document counts as changed.</summary>
    public bool Unsent => _folder.Unsent;

    /// <summary>The user dropped the changes: the last hold that goes takes the folder and its journal with it.</summary>
    public bool Discarding
    {
        get => _folder.Discarding;
        set => _folder.Discarding = value;
    }

    /// <summary>Told about files that are gone from the folder although Studio did not remove them.</summary>
    public Action<string>? Warn { get; set; }

    public static string StampOfFile(string path) => FileStamp.Of(path) is { } stamp ? $"{stamp.Length}/{stamp.WriteUtc.Ticks}" : "";

    internal static string HomeOf(UserData userData, ArchiveEntry entry)
    {
        // Only the outer file follows the file system's case rules. ZIP entries are case sensitive.
        var outer = entry.Document ?? UserData.KeyFor(entry.Outer);
        var key = outer + "\0" + Path.GetRelativePath(entry.Outer, entry.Source);
        return userData.Combine("archives", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }

    private static string RecordFile(string home) => Path.Join(home, "archive.json");

    private static Record? Read(string home)
    {
        try
        {
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(RecordFile(home))) is { Source: not null, Data: not null, Stamp: not null, Files: not null } record ? record : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    private static void Write(string home, Record record) => UserData.WriteAllTextAtomic(RecordFile(home), JsonSerializer.Serialize(record));

    /// <summary>Whether a working folder of this entry is there.</summary>
    public static bool Exists(UserData userData, ArchiveEntry entry) => File.Exists(RecordFile(HomeOf(userData, entry)));

    /// <summary>
    /// A hold on the working folder of an entry. A folder that is open in this process, or that is undelivered, is used as it lies and
    /// <paramref name="extracted"/> is ignored. Otherwise the folder takes the files beside <paramref name="extracted"/>, with
    /// <paramref name="stamp"/> read before they were extracted. Null when nothing is extracted and there is nothing to come back to.
    /// </summary>
    /// <exception cref="DataFileInUseException">Another window has this entry open.</exception>
    public static ArchiveDocument? Keep(UserData userData, ArchiveEntry entry, string? extracted = null, string stamp = "") =>
        Keep(userData, entry, extracted, stamp, null, null);

    public static async Task<ArchiveDocument> ExtractAsync(UserData userData, ArchiveEntry entry, string stamp, Func<Task<string>> extract, CancellationToken cancellationToken, Func<string?>? packageRoot = null)
    {
        // The hold of a file that was just closed would hand out its old copy, whatever the archive has now.
        await WorkspaceService.ReleasedAsync(HomeOf(userData, entry), cancellationToken);
        if (await Task.Run(() => Keep(userData, entry)) is { } kept) return kept;
        var held = await Task.Run(() => Lock(HomeOf(userData, entry), entry.Source));
        try
        {
            var local = await extract();
            if (stamp != (entry.StampOf ?? StampOfFile)(entry.Outer)) throw new IOException(Localizer.Current.Format("save.changedRefused", ("name", Path.GetFileName(entry.Outer))));
            var document = await Task.Run(() => Keep(userData, entry, local, stamp, held, packageRoot?.Invoke())) ?? throw new InvalidDataException();
            held = null; // the folder owns the lock now
            return document;
        }
        finally
        {
            if (held is not null) await held.DisposeAsync();
        }
    }

    private static ArchiveDocument? Keep(UserData userData, ArchiveEntry entry, string? extracted, string stamp, FileStream? held, string? packageRoot)
    {
        entry = entry with { Source = Path.GetFullPath(entry.Source) };
        var home = HomeOf(userData, entry);
        lock (Live)
        {
            if (Live.TryGetValue(home, out var live))
                return live.Discarding ? throw new DataFileInUseException(entry.Source, new IOException()) : new ArchiveDocument(live);
            if (extracted is null && !Directory.Exists(home)) return null;
            if (extracted is not null) Sweep(userData, home);
            try
            {
                held ??= Lock(home, entry.Source);
                var record = Read(home);
                var recovered = record is not null
                    ? Directory.Exists(Path.Join(home, "files")) && Pending(userData, home, record)
                    : extracted is not null && Journaled(userData, home);
                if (recovered)
                {
                    var lost = record is null;
                    record ??= new Record(entry.Source, packageRoot is null
                        ? Path.GetFileName(extracted ?? "")
                        : Path.GetRelativePath(packageRoot, extracted ?? throw new InvalidDataException()), "", [], Package: packageRoot is not null); // the archive is unknown: a write asks first
                    var local = Path.Join(home, "files", record.Data);
                    if (!File.Exists(local))
                    {
                        if (extracted is null) return null;
                        File.Move(extracted, local);
                    }

                    if (lost)
                    {
                        var from = packageRoot ?? Path.GetDirectoryName(extracted) ?? throw new InvalidDataException();
                        var original = Files(from, record.Data);
                        // Every file counts, but only names we extracted can replace an existing entry.
                        var recoveredFiles = Files(Path.Join(home, "files"), record.Data)
                            .ToDictionary(file => file.Key, file => original.ContainsKey(file.Key) ? NeedsWrite : default);
                        record = record with { Files = recoveredFiles };
                    }
                    // A picked archive has a new cache path: the record follows it, so the cleanup of picked copies keeps the right one.
                    if (lost || record.Source != entry.Source) Write(home, record = record with { Source = entry.Source });
                }
                else if (extracted is null) return null;
                else record = Take(home, entry.Source, extracted, stamp, packageRoot);

                var folder = new Folder(userData, home, entry, record, held) { Unsent = recovered };
                Live.Add(home, folder);
                held = null; // the folder has it now
                return new ArchiveDocument(folder) { Recovered = recovered };
            }
            finally
            {
                held?.Dispose();
            }
        }
    }

    // The lock file stays when the folder goes: deleting it would let two processes hold it.
    private static FileStream Lock(string home, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(home) ?? ".");
        try
        {
            return new FileStream(home + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (IOException e) when (Journal.IsHeld(e))
        {
            throw new DataFileInUseException(source, e);
        }
    }

    // The record is written last, so a folder whose extraction was cut short has none.
    private static Record Take(string home, string source, string extracted, string stamp, string? packageRoot)
    {
        Drop(home);
        var from = packageRoot ?? Path.GetDirectoryName(extracted) ?? throw new InvalidDataException();
        var root = Path.Join(home, "files");
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToArray())
        {
            var target = Path.Join(root, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? root);
            File.Move(file, target);
        }

        var data = Path.GetRelativePath(from, extracted);
        var record = new Record(source, data, stamp, Files(root, data), Package: packageRoot is not null);
        Write(home, record);
        return record;
    }

    private static void Drop(string home)
    {
        if (!Directory.Exists(home)) return;
        File.Delete(RecordFile(home)); // first: what is left of a half deleted folder is extracted again
        Directory.Delete(home, true);
    }

    // Names Studio itself creates beside a data file: backups, temporary files and run copies. They never go into the archive.
    private static bool IsOwnName(string name, string data)
    {
        var file = Path.GetFileName(name);
        return IncludedFiles.IsTemporary(file) || UserData.TempName().IsMatch(file) || PathRules.Same(name, data + ".bak") || PathRules.Same(name, data + ".corrupt");
    }

    // A file that cannot be read gets the default stamp, which equals no recorded one.
    private static Dictionary<string, FileStamp> Files(string root, string data, Record? record = null) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(file => (Name: Path.GetRelativePath(root, file), Stamp: FileStamp.Of(file) ?? default))
        .Where(file => !IsOwnName(file.Name, data) && (record is null || record.Files.ContainsKey(file.Name) ||
            PathRules.Same(file.Name, Path.ChangeExtension(data, ".yydebug")) || PathRules.Same(file.Name, data + ".offsetmap.txt")))
        .ToDictionary(file => file.Name, file => file.Stamp);

    private static bool Differs(string home, Record record)
    {
        var files = Files(Path.Join(home, "files"), record.Data, record);
        return files.Any(file => !record.Files.TryGetValue(file.Key, out var known) || known != file.Value) ||
            record.Removed?.Any(name => !files.ContainsKey(name)) == true;
    }

    private static bool Pending(UserData userData, string home, Record record)
    {
        try
        {
            return Differs(home, record) || Journal.HasRecords(userData, Path.Join(home, "files", record.Data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // A folder without a record: only edits in a journal are worth keeping it for.
    private static bool Journaled(UserData userData, string home)
    {
        var root = Path.Join(home, "files");
        try
        {
            return Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any(file => Journal.HasRecords(userData, file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Folders that a crash left behind and that hold nothing of their own: a data file can be hundreds of megabytes.
    private static void Sweep(UserData userData, string opening)
    {
        var root = userData.Combine("archives");
        if (!Directory.Exists(root)) return;
        foreach (var home in Directory.GetDirectories(root).Where(home => home != opening && !Live.ContainsKey(home)))
        {
            try
            {
                using var held = Lock(home, home);
                if (Read(home) is { } record ? !Pending(userData, home, record) : !Journaled(userData, home)) Drop(home);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // held by another window or a scanner: a later open tries again
            }
        }
    }

    /// <summary>The archive entries whose folders are undelivered, so their cached picks are kept.</summary>
    public static IEnumerable<string> Undelivered(UserData userData)
    {
        var root = userData.Combine("archives");
        if (!Directory.Exists(root)) return [];
        return [.. Directory.GetDirectories(root).Select(home => Read(home) is { } record && Pending(userData, home, record) ? record.Source : null).OfType<string>()];
    }

    /// <summary>Whether a file of the folder has not reached the archive; a folder that cannot be read counts.</summary>
    public bool Pending()
    {
        try
        {
            return Differs(_folder.Home, _folder.Record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The files of the folder as they are now: another value means that one of them changed.</summary>
    public string State() => string.Join('|', Files(_folder.Root, _folder.Record.Data, _folder.Record).OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => $"{file.Key}*{file.Value.Length}*{file.Value.WriteUtc.Ticks}"));

    internal void EditIncluded(string source, string? destination)
    {
        _folder.Delivering.Wait();
        try
        {
            lock (_folder)
            {
                var record = _folder.Record;
                var name = Path.GetRelativePath(_folder.Root, source);
                var removed = record.Removed is null ? [] : new HashSet<string>(record.Removed, StringComparer.Ordinal);
                if (record.Files.GetValueOrDefault(name) != default) removed.Add(name);
                var files = new Dictionary<string, FileStamp>(record.Files);
                if (destination is not null)
                {
                    var targetName = Path.GetRelativePath(_folder.Root, destination);
                    files[targetName] = files.GetValueOrDefault(targetName) == default ? default : NeedsWrite;
                }

                // Record the intent first, then count the removal only once the original name is absent.
                var next = record with { Files = files, Removed = removed };
                Write(_folder.Home, next);
                _folder.Record = next;
                try
                {
                    if (destination is null) File.Delete(source);
                    else File.Move(source, destination);
                }
                catch
                {
                    Write(_folder.Home, record);
                    _folder.Record = record;
                    throw;
                }
            }
        }
        finally
        {
            _folder.Delivering.Release();
        }
    }

    // Register a Studio addition before writing it. A game may create unrelated files in the same folder.
    internal void Include(string path)
    {
        var name = Path.GetRelativePath(_folder.Root, path);
        lock (_folder)
        {
            var record = _folder.Record;
            if (record.Files.ContainsKey(name)) return;
            if (Reserved(path)) throw new IOException(Message("app.archiveName", name));
            var next = record with { Files = new Dictionary<string, FileStamp>(record.Files) { [name] = default } };
            Write(_folder.Home, next);
            _folder.Record = next;
        }
    }

    /// <summary>Whether Studio creates files of this name itself, so a file of the user must not have it.</summary>
    public bool Reserved(string path)
    {
        var name = Path.GetRelativePath(_folder.Root, path);
        return IsOwnName(name, _folder.Record.Data) || _folder.Record.Package && ApkPackage.IsSignature(name.Replace('\\', '/'));
    }

    private string StampNow() => (_folder.Entry.StampOf ?? StampOfFile)(Outer);

    /// <summary>Null while the archive is as recorded. Otherwise another program changed it, and the action accepts writing the entry into what it holds now.</summary>
    public Action? OutsideChange()
    {
        if (!File.Exists(Outer)) return null;
        var found = StampNow();
        return found == _folder.Record.Stamp ? null : () => _folder.Record = _folder.Record with { Stamp = found };
    }

    /// <summary>False when the archive or the entry is gone, or its format or encryption prevents writing.</summary>
    public bool CanWrite()
    {
        if (!File.Exists(Outer)) return false;
        using var output = new ArchivePaths();
        try
        {
            return Has(output, output.Output(Source));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Has(ArchivePaths output, string entry) => output.ExistingOutputs().Any(path => PathRules.Same(Path.GetFullPath(path), Path.GetFullPath(entry)));

    private static string ContainerFolder(string target, string relativeData)
    {
        do
        {
            target = Path.GetDirectoryName(target) ?? throw new InvalidDataException();
            relativeData = Path.GetDirectoryName(relativeData) ?? "";
        }
        while (relativeData.Length > 0);
        return target;
    }

    /// <summary>A hold on the open folder whose data file is <paramref name="local"/>, or null when the file is no archive's working copy.</summary>
    public static ArchiveDocument? Find(string local)
    {
        lock (Live)
        {
            var folder = Live.Values.FirstOrDefault(open => PathRules.Same(open.Local, Path.GetFullPath(local)));
            return folder is null ? null : new ArchiveDocument(folder);
        }
    }

    public ArchiveDocument Hold()
    {
        lock (Live)
        {
            ObjectDisposedException.ThrowIf(_folder.Holders == 0, this);
            return new ArchiveDocument(_folder) { Warn = Warn };
        }
    }

    /// <summary>
    /// A hold for a step that writes files of the folder itself, past the save: the archive is checked and the key asked first, and
    /// <see cref="PushAsync"/> of this hold sends only what changed after this call.
    /// </summary>
    public async Task<ArchiveDocument> PrepareAsync()
    {
        var held = Hold();
        try
        {
            if (!await Task.Run(held.CanWrite)) throw new IOException(Message("app.archiveReadOnly"));
            if (OutsideChange() is not null) throw new IOException(Message("save.changedRefused"));
            if (ArchivePaths.IsApkPath(Source)) held._key = await _folder.Entry.SigningKey() ?? throw new OperationCanceledException();
            held._before = await Task.Run(() => Files(_folder.Root, _folder.Record.Data, _folder.Record));
            return held;
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    private string Message(string key, string file = "") => Localizer.Current.Format(key, ("name", Path.GetFileName(Outer)), ("file", file));

    internal async Task<SaveResult> WriteAsync(SavePipeline pipeline, SaveResult result) =>
        await PushAsync(pipeline.WriteBack) is { } message ? result with { Saved = false, Failure = SaveFailure.WriteBack, Message = message } : result;

    /// <summary>
    /// Writes the data file and every other file of the folder that changed or was added into the archive, then sends the archive on. One write at a
    /// time; the record takes the files as they were when they were copied, so later changes stay undelivered. Null when it arrived, otherwise the
    /// message that says why not.
    /// </summary>
    public async Task<string?> PushAsync(Func<string, Task<string?>>? writeBack)
    {
        using var held = Hold();
        await _folder.Delivering.WaitAsync();
        var failure = "app.pickWriteBackFailed";
        var named = "";
        try
        {
            var key = ArchivePaths.IsApkPath(Source) ? _key ?? await _folder.Entry.SigningKey() ?? throw new OperationCanceledException() : null;
            var record = _folder.Record;
            var staged = new Dictionary<string, FileStamp>(record.Files);
            List<string> removed = [];
            await Task.Run(async () =>
            {
                using var output = new ArchivePaths { SigningKey = () => key ?? throw new OperationCanceledException() };
                // Asked before the library, which would make a new archive where one is gone.
                var target = "";
                try
                {
                    if (File.Exists(Outer)) target = output.Output(Source);
                }
                catch (InvalidDataException)
                {
                    target = "";
                }

                if (target.Length == 0 || !Has(output, target))
                {
                    failure = "app.archiveReadOnly";
                    throw new IOException();
                }

                if (StampNow() != record.Stamp) throw new IOException();
                var folder = ContainerFolder(target, record.Data);
                var files = Files(_folder.Root, record.Data, record);
                var existingNames = output.ExistingOutputs().ToArray();
                if (_before is null && record.Removed is { } removals)
                {
                    var archiveFolder = ContainerFolder(Source, record.Data);
                    foreach (var name in removals.Where(name => !files.ContainsKey(name)))
                    {
                        if (existingNames.Contains(Path.Join(folder, name), StringComparer.Ordinal)) output.Remove(Path.Join(archiveFolder, name));
                        removed.Add(name);
                        staged.Remove(name);
                    }
                }

                var existing = existingNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, now) in files)
                {
                    var file = Path.Join(_folder.Root, name);
                    var data = name == record.Data;
                    // A file that was not there, or cannot be read, is never taken for unchanged.
                    if ((_before ?? (data ? null : record.Files)) is { } known && known.TryGetValue(name, out var then) && then == now) continue;
                    var entry = data ? target : Path.Join(folder, name);
                    // A new name cannot replace an entry that was left in the archive.
                    if (record.Files.GetValueOrDefault(name) == default && !data && existing.Contains(entry) &&
                        !removed.Any(old => old.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        (failure, named) = ("app.archiveTaken", name);
                        throw new IOException();
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(entry) ?? throw new InvalidDataException());
                    File.Copy(file, entry, true);
                    staged[name] = now;
                }

                await output.CommitAsync();
            });
            writeBack ??= _folder.Entry.WriteBack;
            if (writeBack is not null && await writeBack(Outer) is { } error) return Failed(error);
            var stamp = StampNow();
            var missing = await Task.Run(() =>
            {
                lock (_folder)
                {
                    foreach (var name in _folder.Record.Files.Keys)
                        if (!removed.Contains(name)) staged.TryAdd(name, default);
                    var remaining = _before is null ? null : _folder.Record.Removed;
                    var next = record with { Stamp = stamp, Files = staged, Removed = remaining };
                    Write(_folder.Home, next);
                    _folder.Record = next;
                }
                _folder.Unsent = Pending();
                return staged.Where(file => file.Value != default && !File.Exists(Path.Join(_folder.Root, file.Key))).Select(file => file.Key).ToArray();
            });
            if (missing.Length > 0) Warn?.Invoke(Message("app.archiveMissing", string.Join(", ", missing)));
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or CryptographicException)
        {
            return Failed(failure);
        }
        finally
        {
            _folder.Delivering.Release();
        }

        string Failed(string message)
        {
            _folder.Unsent = true;
            return Message(message, named);
        }
    }

    /// <summary>What goes with a copy of the data file saved at <paramref name="target"/>: the audio groups and the files the archive does not have yet.</summary>
    internal List<SidecarWrite> CopyChanges(string target, ExternalAudio audio)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
        var record = _folder.Record;
        var groups = audio.GroupFiles();
        List<SidecarWrite> writes = [];
        foreach (var (name, now) in Files(_folder.Root, record.Data, record))
        {
            var source = Path.Join(_folder.Root, name);
            var relative = Path.GetRelativePath(LocalFolder, source); // the names of the groups start there
            if (name == record.Data || !groups.Contains(relative) && !IncludedFiles.AudioGroupName().IsMatch(Path.GetFileName(name)) && record.Files.TryGetValue(name, out var then) && then == now) continue;
            if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            var path = Path.Join(folder, relative);
            if (PathRules.Same(path, target)) throw new IOException(Message("app.archiveName", name));
            writes.Add(new(path, temp => File.Copy(source, temp, true)));
        }

        return writes;
    }

    /// <summary>The names of the files of <see cref="CopyChanges"/>.</summary>
    public IReadOnlyList<string> Companions(ExternalAudio audio) =>
        [.. CopyChanges(Local, audio).Select(write => Path.GetRelativePath(LocalFolder, write.Target))];

    public void Dispose()
    {
        lock (Live)
        {
            if (_released) return;
            _released = true;
            if (--_folder.Holders > 0) return;
            Live.Remove(_folder.Home);
            try
            {
                if (_folder.Discarding) Journal.Delete(_folder.UserData, _folder.Local);
                if (_folder.Discarding || !Pending(_folder.UserData, _folder.Home, _folder.Record)) Drop(_folder.Home);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a scanner holds a file: the next open or sweep sees what is left
            }
            finally
            {
                _folder.Held.Dispose();
            }
        }
    }

    /// <summary>Lets go of the folder as the end of the process would: nothing is checked, written or deleted.</summary>
    internal void Abandon()
    {
        lock (Live)
        {
            _released = true;
            Live.Remove(_folder.Home);
            _folder.Holders = 0;
            _folder.Held.Dispose();
        }
    }
}
