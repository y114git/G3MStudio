using System.Security.Cryptography;
using G3MLib.Packages;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument
{
    internal async Task EditIncludedAsync(string source, string? destination, string? trash = null)
    {
        await _folder.Delivering.WaitAsync();
        try
        {
            lock (_folder)
            {
                if (trash is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(trash) ?? throw new InvalidDataException());
                    File.Copy(source, trash);
                }
                if (destination is not null)
                    Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidDataException());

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
                if (ExistingTarget(output) is not { } target)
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
            var missing = await Task.Run(() => RecordDelivery(record, stamp, staged, removed));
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

    private string? ExistingTarget(ArchivePaths output)
    {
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

        return target.Length > 0 && Has(output, target) ? target : null;
    }

    private string[] RecordDelivery(Record record, string stamp, Dictionary<string, FileStamp> staged, List<string> removed)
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
        return [.. staged.Where(file => file.Value != default && !File.Exists(Path.Join(_folder.Root, file.Key))).Select(file => file.Key)];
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
}
