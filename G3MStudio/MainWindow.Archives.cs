using G3MLib.Packages;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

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
                        var index = await ProjectDialogs.AskChoiceAsync(window, Loc.Current["app.archiveFiles"], Loc.Current["mods.pickData"], entries)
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

    private Task<string?> ArchiveKeyAsync() => ApkKeyAsync(Workspaces.Settings.Current.SigningFor(null), CancellationToken.None);

    private async Task<ArchiveDocument?> ExtractArchiveAsync(string path, CancellationToken token, string? open = null)
    {
        if (ArchivePaths.OuterArchive(path) is not { } outer) return null;
        var files = new ArchiveInputs(token);
        try
        {
            var stamp = new FileInfo(outer).LastWriteTimeUtc;
            var local = await files.ReadAsync(this, paths => paths.Input(path), token);
            var clean = ArchivePaths.Mask(path).Replace("(***)", "", StringComparison.Ordinal);
            var source = files.Choice is { } chosen ? Path.Join(clean, chosen) : clean;
            // The entry that is open already is refused before its extracted file is touched.
            if (open is not null && PathRules.Same(Path.GetFullPath(source), open))
            {
                Notify(NotificationLevel.Warning, Loc.Current["copyTo.sameFile"]);
                throw new OperationCanceledException();
            }

            return await Task.Run(() => ArchiveDocument.Keep(Workspaces.UserData, source, outer, local, stamp, ArchiveKeyAsync), token);
        }
        finally { files.Dispose(); }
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
