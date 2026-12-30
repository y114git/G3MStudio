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

        public async Task<string> ReadAsync(MainWindow window, Func<ArchivePaths, string> read, CancellationToken token = default)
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

    private async Task<ArchiveDocument?> ExtractArchiveAsync(string path, CancellationToken token, string? open = null, ArchiveDocument? held = null)
    {
        if (held is not null) return held.Hold(); // path is its extracted file already
        if (ArchivePaths.OuterArchive(path) is not { } outer) return null;
        var files = new ArchiveInputs(token);
        try
        {
            var stamp = new FileInfo(outer).LastWriteTimeUtc;
            string? single = null;
            var local = await files.ReadAsync(this, paths => paths.Input(path, filter: path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? null : name =>
            {
                if (!ArchivePaths.IsDataFileName(name)) return false;
                single = name;
                return true;
            }), token);
            var clean = ArchivePaths.Mask(path).Replace("(***)", "", StringComparison.Ordinal);
            var choice = files.Choice ?? single;
            var source = Path.GetFullPath(choice is { } chosen ? Path.Join(clean, chosen) : clean);
            // The entry that is open already is refused before its extracted file is touched.
            if (open is not null && PathRules.Same(Path.GetFullPath(source), open))
            {
                Notify(NotificationLevel.Warning, Loc.Current["copyTo.sameFile"]);
                throw new OperationCanceledException();
            }

            var game = ArchivePaths.IsApkPath(source) ? await ArchiveGameAsync(files, choice is { } inner ? Path.Join(path, inner) : path, token) : null;
            var document = await Task.Run(() => ArchiveDocument.Keep(Workspaces.UserData, source, outer, local, stamp, () => ArchiveKeyAsync(game)), token);
            if (!document.Recover) return document;
            try
            {
                var action = await AskClose(new ClosePrompt(Path.GetFileName(outer), 1, false, ArchiveRecovery: true));
                token.ThrowIfCancellationRequested();
                if (action == CloseChoice.Discard) await Task.Run(() => document.Restore(local), token);
                else if (action == CloseChoice.Save)
                {
                    if (document.OutsideChange() is { } accept)
                    {
                        if (await new DiskChangedWindow(Path.GetFileName(outer)).AskAsync(this) != DiskChangedChoice.Overwrite) throw new OperationCanceledException();
                        accept();
                    }
                    if (await document.PushAsync(PickedCopies.WriteBackAsync) is { } error) Notify(NotificationLevel.Error, error);
                }
                else if (action != CloseChoice.DoItLater) throw new OperationCanceledException();
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        finally { files.Dispose(); }
    }

    private async Task<bool> DiscardArchiveAsync(Workspace workspace)
    {
        if (workspace.Archive is not { } archive) return true;
        using var held = archive.Hold();
        try
        {
            if (!await Task.Run(held.Pending)) return true;
            using var inputs = new ArchiveInputs();
            var original = await inputs.ReadAsync(this, files => files.Input(held.Source));
            if (!StillCurrent(workspace)) return false;
            await Task.Run(() => held.Restore(original));
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return false;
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
