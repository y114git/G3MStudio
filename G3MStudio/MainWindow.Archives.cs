using System.Text.RegularExpressions;
using G3MLib.Packages;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using ApkPackage = G3MStudio.Core.Packages.ApkPackage;

namespace G3MStudio;

public sealed partial class MainWindow
{
    private sealed class ArchiveQuestion(string? name, IReadOnlyList<string>? entries) : InvalidOperationException
    {
        public string? Name { get; } = name;
        public IReadOnlyList<string>? Entries { get; } = entries;
    }

    // The library asks synchronously. Let the read unwind, ask on the UI thread and retry with the answer.
    private sealed class ArchiveInputs : IDisposable
    {
        private string? _password;
        public string? Choice { get; private set; }
        private readonly ArchivePaths _files;

        public ArchiveInputs(CancellationToken token = default)
        {
            _files = new ArchivePaths(token)
            {
                Password = name => Interlocked.Exchange(ref _password, null) ?? throw new ArchiveQuestion(name, null),
                Choose = names => Choice ?? throw new ArchiveQuestion(null, names),
            };
        }

        public async Task<T> ReadAsync<T>(MainWindow window, Func<ArchivePaths, T> read, CancellationToken token = default)
        {
            Choice = null;
            while (true)
            {
                try { return await Task.Run(() => read(_files), token); }
                catch (ArchiveQuestion question)
                {
                    if (question.Entries is { } entries)
                    {
                        var index = await ProjectDialogs.AskChoiceAsync(window, Loc.Current["app.archiveFiles"], Loc.Current["common.dataFileType"], entries)
                            ?? throw new OperationCanceledException();
                        Choice = entries[index];
                    }
                    else
                    {
                        _password = await ProjectDialogs.AskTextAsync(window, Loc.Current["app.archivePassword"],
                            Loc.Current.Format("apk.passwordLabel", ("name", question.Name ?? "")), "", false, secret: true) ?? throw new OperationCanceledException();
                    }
                }
            }
        }

        public void Dispose() => _files.Dispose();
    }

    private Task<string?> ArchiveKeyAsync(string? game = null) => ApkKeyAsync(Workspaces.Settings.Current.SigningFor(game), CancellationToken.None);

    internal void IncludedFilesChanged(Workspace workspace, bool pending, bool unpackedApk)
    {
        if (workspace.Archive is null && !unpackedApk) return;
        workspace.Unsent = pending;
        if (Workspaces.Current == workspace) UpdateTexts();
    }

    private async Task<string?> ArchiveEntryKeyAsync(string source)
    {
        using var files = new ArchiveInputs();
        return await ArchiveKeyAsync(ArchivePaths.IsApkPath(source) ? await ArchiveGameAsync(files, source, CancellationToken.None) : null);
    }

    private static string WithoutPasswords(string path) => Path.GetFullPath(ArchivePaths.Mask(path).Replace("(***)", "", StringComparison.Ordinal));

    // A picked archive is known by the address of the picked file: every pick of it makes another cache copy.
    private ArchiveEntry EntryOf(string path, string outer)
    {
        var (source, archive) = (WithoutPasswords(path), Path.GetFullPath(outer));
        var document = PickedCopies.DocumentOf(archive);
        return new ArchiveEntry(source, archive, () => ArchiveEntryKeyAsync(source), document, PickedCopies.WriteBackAsync, document is null ? ArchiveDocument.StampOfFile : PickedCopies.ContentOf);
    }

    // Changes of this entry that never reached its archive, which may be gone by now.
    private bool HasKept(string path) => ArchivePaths.OuterArchive(path, output: true) is { } outer && ArchiveDocument.Exists(Workspaces.UserData, EntryOf(path, outer));

    // The package name of the apk an entry lies in, so saving signs with the key remembered for that game.
    private async Task<string?> ArchiveGameAsync(ArchiveInputs files, string entry, CancellationToken token)
    {
        var apk = ApkPrefix().Match(entry);
        if (!apk.Success) return null;
        try
        {
            var manifest = await files.ReadAsync(this, paths => paths.Input(apk.Groups[1].Value + "/AndroidManifest.xml"), token);
            return await Task.Run(() =>
            {
                using var stream = File.OpenRead(manifest);
                return ApkPackage.ManifestNames(stream).Package;
            }, token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; } // no manifest: the default key
    }

    [GeneratedRegex(@"^(.*\.apk(\([^)]*\))?)([\\/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ApkPrefix();

    private static readonly SemaphoreSlim Extracting = new(1, 1);

    private async Task<ArchiveDocument?> ExtractArchiveAsync(string path, CancellationToken token, string? open = null, ArchiveDocument? held = null)
    {
        if (held is not null) return held.Hold(); // path is its extracted file already
        if (ArchivePaths.OuterArchive(path, output: true) is not { } outer) return null;

        // The entry that is open already is refused before its extracted file is touched.
        void RefuseOpen(string source)
        {
            if (open is null || !PathRules.Same(source, open)) return;
            Notify(NotificationLevel.Warning, Loc.Current["copyTo.sameFile"]);
            throw new OperationCanceledException();
        }

        ArchiveDocument? Warned(ArchiveDocument? document)
        {
            document?.Warn = text => Notify(NotificationLevel.Warning, text);
            return document;
        }

        await Extracting.WaitAsync(token);
        try
        {
            return await ExtractAsync();
        }
        finally
        {
            Extracting.Release();
        }

        async Task<ArchiveDocument?> ExtractAsync()
        {
            var entry = EntryOf(path, outer);
            RefuseOpen(entry.Source);
            using var files = new ArchiveInputs(token);
            var stamp = (entry.StampOf ?? ArchiveDocument.StampOfFile)(entry.Outer);
            if (File.Exists(outer) && ArchivePaths.IsArchive(entry.Source) && !entry.Source.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                var chosen = await files.ReadAsync(this, paths =>
                {
                    var names = paths.ListEntries(path, dataFilesOnly: true);
                    return names.Count switch
                    {
                        0 => throw new InvalidDataException(Loc.Current["common.dataFileType"]),
                        1 => names[0],
                        _ => paths.Choose!(names),
                    };
                }, token);
                path = Path.Join(path, chosen);
                entry = EntryOf(path, outer);
                RefuseOpen(entry.Source);
            }

            if (!File.Exists(outer)) return Warned(await Task.Run(() => ArchiveDocument.Keep(Workspaces.UserData, entry), token));
            string? packageRoot = null;
            return Warned(await ArchiveDocument.ExtractAsync(Workspaces.UserData, entry, stamp, async () =>
            {
                var extracted = await files.ReadAsync(this, paths => paths.InputWithPackageRoot(path), token);
                packageRoot = extracted.PackageRoot;
                return extracted.File;
            }, token, () => packageRoot));
        }
    }

    private async Task<Workspace?> OpenOtherAsync(string path)
    {
        ArchiveDocument? archive = null;
        try
        {
            archive = await ExtractArchiveAsync(path, CancellationToken.None, Workspaces.Current?.Archive?.Source);
            var workspace = await Workspaces.OpenDetachedAsync(archive?.Local ?? path, archive, null, CancellationToken.None);
            archive = null;
            return workspace;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", Path.GetFileName(ArchivePaths.Mask(path))), ("reason", e.Message)));
            return null;
        }
        finally { archive?.Dispose(); }
    }

    private Task RunPatchOutputAsync(string title, string output, Func<string, CancellationToken, Task<(bool Success, string? Text)>> write, bool open = false, bool asFile = false) =>
        RunPatchAsync(title, async token =>
        {
            string? key = null;
            using var files = new ArchivePaths(token) { SigningKey = () => key ?? throw new OperationCanceledException() };
            var target = await Task.Run(() => files.Output(output, asFile: asFile), token);
            if (files.HasApkOutput) key = await ArchiveKeyAsync() ?? throw new OperationCanceledException();
            var result = await write(target, token);
            if (result.Success)
            {
                await Task.Run(() => files.CommitAsync(token), token);
                await Pick.DeliverAsync(ArchivePaths.OuterArchive(output, output: true) ?? output);
            }
            return result;
        }, open ? output : null);

    private async Task<string?> ArchiveInputAsync(ArchiveInputs inputs, string? path, string? extension = null)
    {
        if (path is null) return null;
        try
        {
            if (!ArchivePaths.IsArchivePath(path)) return path;
            return await inputs.ReadAsync(this, files =>
            {
                if (extension is null) return files.Input(path);
                if (extension == ".zip" || ArchivePaths.IsG3MPatchZip(path)) return files.Input(path, asFile: true);
                return files.Input(path, filter: name => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
            });
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", Path.GetFileName(ArchivePaths.Mask(path))), ("reason", e.Message)));
            return null;
        }
    }
}
