using G3MStudio.Core.Settings;
using Avalonia.Platform.Storage;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Export and import of resources as files, with progress and cancel, and Revert to Saved.</summary>
public sealed partial class MainWindow
{
    /// <summary>Replaces the folder dialog (the argument is its title; null when cancelled). Tests set it.</summary>
    public Func<string, Task<string?>>? FolderPicker { get; set; }

    /// <summary>Replaces the yes or no dialog (title, message). Tests set it.</summary>
    public Func<string, string, Task<bool>>? Confirmer { get; set; }

    private Task<string?> PickFolder(string title) => FolderPicker?.Invoke(title) ?? PickFolderAsync(title);

    /// <summary>A web link names a file: the user sees the address and agrees first, then the file is saved to a temporary folder and a data file is opened; anything else is left there and its place shown.</summary>
    public async Task DownloadLinkAsync(string address, HttpClient? http = null)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("links.badAddress", ("address", address)));
            return;
        }

        var host = uri.Host;
        if (!await Confirm(Loc.Current["links.downloadTitle"], Loc.Current.Format("links.downloadAsk", ("host", host), ("address", address)))) return;
        var client = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using var own = http is null ? client : null;
        string? folder = null;
        var keep = false; // an opened data file or an unknown file stays in the folder
        try
        {
            folder = Directory.CreateTempSubdirectory("g3mstudio-link-").FullName;
            Notify(NotificationLevel.Info, Loc.Current.Format("links.downloading", ("host", host)));
            var file = await Core.Links.LinkDownloader.DownloadAsync(client, address, folder);
            if (Core.Links.FileAssociations.Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                keep = true;
                await OpenAsync(file);
            }
            else if (string.Equals(Path.GetExtension(file), ".g3mpatch", StringComparison.OrdinalIgnoreCase)) await ApplyPatchAsync(file);
            else if (string.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase)) await ApplyModAsync(file);
            else
            {
                keep = true;
                Notify(NotificationLevel.Info, Loc.Current.Format("links.downloaded", ("path", file)));
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("links.downloadFailed", ("reason", e.Message)));
        }
        finally
        {
            if (!keep && folder is not null) Core.Workspace.CopyPackage.TryDelete(folder);
        }
    }

    private Task<bool> Confirm(string title, string message) => Confirmer?.Invoke(title, message) ?? ProjectDialogs.AskConfirmAsync(this, title, message);

    private async Task<string?> PickFolderAsync(string title)
    {
        if (!StorageProvider.CanPickFolder) return null;
        var folders = await Pick.FoldersAsync(StorageProvider, new FolderPickerOpenOptions { Title = title });
        return folders is [{ } folder, ..] ? Pick.FolderPath(folder) : null;
    }

    public void ExportSelection() => ExportSelectionAsync().Forget();

    public void ExportAll() => ExportAllAsync().Forget();

    public void ExportYy() => ExportYyAsync().Forget();

    /// <summary>Tests set this to answer the format question without the dialog.</summary>
    public Func<G3MLib.DataFile.Interop.YyFormat, Task<G3MLib.DataFile.Interop.YyFormat?>>? YyFormatChooser { get; set; }

    // The selected sprites, sounds, scripts, objects and rooms; the other types have no .yy form.
    private List<(string Type, string Name)> YyKeys() => [.. BulkResources.Split(ActionKeys()).Where(i => YyExport.Types.Contains(i.Type))];

    /// <summary>Asks for the GameMaker format (the last choice comes first), then writes the selected resources as .yy assets to a folder.</summary>
    public async Task ExportYyAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        var all = ActionKeys();
        var items = YyKeys();
        if (items.Count == 0)
        {
            if (all.Count > 0 && ResourceTypes.SplitKey(all[0]) is var (type, _)) Notify(NotificationLevel.Info, Loc.Current.Format("transfer.unsupported", ("type", Loc.Current["explorer.type." + type])));
            return;
        }

        var last = Workspaces.Settings.Current.YyExportFormat;
        var format = YyFormatChooser is { } choose ? await choose(last) : await AskYyFormatAsync(last);
        if (format is not { } chosen || await PickFolder(Loc.Current["transfer.pickExport"]) is not { } folder) return;
        if (chosen != last) Workspaces.Settings.Update(s => s with { YyExportFormat = chosen });
        await RunOperationAsync(workspace.Name, (progress, token) => YyExport.ExportAsync(workspace, folder, items, chosen, progress, token), folder);
    }

    private async Task<G3MLib.DataFile.Interop.YyFormat?> AskYyFormatAsync(G3MLib.DataFile.Interop.YyFormat last)
    {
        var picked = await ProjectDialogs.AskChoiceAsync(this, Loc.Current["transfer.yy.formatTitle"], Loc.Current["transfer.yy.formatLabel"], ["LTS 2022", "LTS 2026"], null, (int)last);
        return picked is { } index ? (G3MLib.DataFile.Interop.YyFormat)index : null;
    }

    public void Transfer() => TransferAsync().Forget();

    /// <summary>Asks which way to move resources, then runs that command (tests set <see cref="TransferChooser"/>).</summary>
    public async Task TransferAsync()
    {
        var id = TransferChooser is { } choose ? await choose() : await new TransferWindow().ShowDialog<string?>(this);
        if (id is not null) Registry.Execute(id);
    }

    public Func<Task<string?>>? TransferChooser { get; set; }

    public void ImportResources() => ImportAsync().Forget();

    public void ImportPackage() => ImportPackageAsync().Forget();

    public void RevertToSaved() => RevertAsync().Forget();

    public void ImportFiles() => ImportFilesAsync().Forget();

    public async Task ImportFilesAsync()
    {
        await ImportFileListAsync(await PickPatchFiles(Loc.Current["transfer.pickFiles"]), review: false);
    }

    /// <summary>
    /// Dropped files and folders: pictures (a GIF gives a frame for each of its frames), sounds and GML become resources or replace the parts of the ones with
    /// their names (see <see cref="ImportPathsAsync"/>). A font file replaces the font with its name, or makes a new font.
    /// </summary>
    public void ImportFilePaths(IReadOnlyList<string> paths) => ImportFileListAsync(paths, review: paths.Any(Directory.Exists)).Forget();

    private async Task ImportFileListAsync(IReadOnlyList<string> paths, bool review)
    {
        if (Workspaces.Current is not { } workspace) return;
        var fonts = paths.Where(p => File.Exists(p) && FileImport.IsFont(p)).ToList();
        foreach (var font in fonts)
        {
            var name = FileImport.Clean(Path.GetFileNameWithoutExtension(font));
            if (workspace.Data.Fonts?.Any(f => f?.Name?.Content == name) == true) await ReplaceFontAsync(name, font);
            else await NewFontFromFileAsync(font);
            if (Workspaces.Current != workspace) return; // another file was opened while a font question was up: the rest is not for it
        }

        var rest = paths.Except(fonts).ToList();
        if (rest.Count > 0) await ImportPathsAsync(rest, rest.Count == 1 ? Path.GetFileName(rest[0]) : Loc.Current.Format("transfer.import.fileCount", ("count", rest.Count)), review);
    }

    public void ImportCodeFolder() => ImportCodeFolderAsync().Forget();

    public async Task ImportCodeFolderAsync()
    {
        if (await PickFolder(Loc.Current["transfer.pickCodeFolder"]) is { } folder) await ImportCodePathsAsync([folder]);
    }

    public void ImportCodeFiles() => ImportCodeFilesAsync().Forget();

    public async Task ImportCodeFilesAsync() => await ImportCodePathsAsync(await PickPatchFiles(Loc.Current["transfer.pickCodeFiles"]));

    /// <summary>
    /// Import GML: .gml and .asm files (or the ones in a folder) replace the code of the existing entries they are named after. The matches and the files
    /// with no entry are listed first (those files can get new entries); the import is one undoable edit. Files that cannot be read or do not compile are
    /// listed, and the owner chooses to import the rest without them or to import nothing.
    /// </summary>
    public async Task ImportCodePathsAsync(IEnumerable<string> paths)
    {
        if (Workspaces.Current is not { } workspace || !ApplyCodeEditors()) return;
        try
        {
            var files = CodeFileImport.Collect(paths);
            CodeFilePlan plan;
            using (workspace.Lock.Read()) plan = CodeFileImport.Plan(workspace.Data, files);
            if (plan.Misses.Count > 0)
            {
                var names = string.Join(", ", plan.Misses.Take(8)) + (plan.Misses.Count > 8 ? $" ... +{plan.Misses.Count - 8}" : "");
                if (await Confirm(Loc.Current["transfer.codeTitle"], Loc.Current.Format("transfer.codeCreateAsk", ("count", plan.Misses.Count), ("names", names))))
                    using (workspace.Lock.Read()) plan = CodeFileImport.Plan(workspace.Data, files, createMissing: true);
            }

            if (plan.Matches.Count == 0)
            {
                Notify(NotificationLevel.Warning, Loc.Current["transfer.codeNone"]);
                return;
            }

            var matched = string.Join(Environment.NewLine, plan.Matches.Take(8).Select(m => "  " + m.Entry)) + (plan.Matches.Count > 8 ? Environment.NewLine + $"  ... +{plan.Matches.Count - 8}" : "");
            var missed = plan.Misses.Count == 0 ? "" : Environment.NewLine + Loc.Current.Format("transfer.codeMisses", ("count", plan.Misses.Count), ("names", string.Join(", ", plan.Misses.Take(8)) + (plan.Misses.Count > 8 ? $" ... +{plan.Misses.Count - 8}" : "")));
            if (!await Confirm(Loc.Current["transfer.codeTitle"], Loc.Current.Format("transfer.codePreview", ("count", plan.Matches.Count), ("names", matched)) + missed)) return;
            var (built, failures) = await CodeFileImport.BuildEachAsync(plan.Matches);
            // Each edit is tried alone first (the model is put back after every try), so every file that does not compile is found in one pass.
            var failed = failures.ToList();
            var items = built.ToList();
            foreach (var (command, error) in await workspace.ProbeInBackground([.. items.Select(i => i.Command)]))
            {
                var bad = items.First(i => i.Command == command);
                items.Remove(bad);
                failed.Add(new CodeFileFailure(Path.GetFileName(bad.Match.Path), error.Message.Split('\n')[0].Trim()));
            }

            if (failed.Count > 0)
            {
                var list = string.Join(Environment.NewLine, failed.Take(8).Select(f => $"  {f.File}: {f.Reason}")) + (failed.Count > 8 ? Environment.NewLine + $"  ... +{failed.Count - 8}" : "");
                if (items.Count == 0) throw new InvalidDataException(failed[0].Reason);
                if (!await Confirm(Loc.Current["transfer.codeTitle"], Loc.Current.Format("transfer.codeSkipAsk", ("failed", failed.Count), ("list", list), ("rest", items.Count)))) return;
            }

            await workspace.EditInBackground(new GroupCommand([.. items.Select(i => i.Command)]));
            Notify(NotificationLevel.Info, Loc.Current.Format("transfer.codeDone", ("count", items.Count)));
            if (failed.Count > 0) Notify(NotificationLevel.Warning, Loc.Current.Format("transfer.codeSkipped", ("count", failed.Count), ("names", string.Join(", ", failed.Select(f => f.File)))));
        }
        catch (OutOfMemoryException)
        {
            NotifyOutOfMemory("memory.opImport");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or CodeCompileException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("transfer.codeFailed", ("reason", e.Message)));
        }
    }

    /// <summary>Exports the entry selected in the Explorer, or the one in the tab in front, to a folder.</summary>
    public async Task ExportSelectionAsync()
    {
        if (Explorer.SelectedKeys.Count > 1 && Workspaces.Current is { } many)
        {
            await ExportManyAsync(many, BulkResources.Split(Explorer.SelectedKeys));
            return;
        }

        var key = Explorer.SelectedKey ?? (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null);
        if (Workspaces.Current is not { } workspace || key is null || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        if (!ResourceTransfer.Supports(type))
        {
            Notify(NotificationLevel.Info, Loc.Current.Format("transfer.unsupported", ("type", Loc.Current["explorer.type." + type])));
            return;
        }

        if (await PickFolder(Loc.Current["transfer.pickExport"]) is not { } folder) return;
        // Extensions and the general info are single entries; the others export the one named entry.
        ISet<string>? names = type is "extensions" or "general" ? null : new HashSet<string> { name };
        await RunOperationAsync(name, (progress, token) => ResourceTransfer.ExportAsync(workspace, folder, type, names, progress, token), folder);
    }

    /// <summary>Exports the selected entries of every type they belong to into one folder, as one batch with one progress bar.</summary>
    private async Task ExportManyAsync(Workspace workspace, IReadOnlyList<(string Type, string Name)> items)
    {
        var groups = items.Where(i => ResourceTransfer.Supports(i.Type)).GroupBy(i => i.Type).ToList();
        if (groups.Count == 0)
        {
            Notify(NotificationLevel.Info, Loc.Current.Format("transfer.unsupported", ("type", Loc.Current["explorer.type." + items[0].Type])));
            return;
        }

        if (await PickFolder(Loc.Current["transfer.pickExport"]) is not { } folder) return;
        await RunOperationAsync(Loc.Current.Format("transfer.selectedCount", ("count", items.Count)), async (progress, token) =>
        {
            var results = new List<ItemResult>();
            foreach (var group in groups)
            {
                // Extensions and the general info are single entries; the others export the named entries.
                ISet<string>? names = group.Key is "extensions" or "general" ? null : group.Select(i => i.Name).ToHashSet();
                results.AddRange(await ResourceTransfer.ExportAsync(workspace, folder, group.Key, names, progress, token));
            }

            return results;
        }, folder);
    }

    public async Task ExportAllAsync()
    {
        if (Workspaces.Current is not { } workspace || await PickFolder(Loc.Current["transfer.pickExport"]) is not { } folder) return;
        await RunOperationAsync(workspace.Name, (progress, token) => ResourceTransfer.ExportAllAsync(workspace, folder, progress, token), folder);
    }

    /// <summary>Replaces the import preview (scan, the default action of each item; returns the choices, or null when cancelled). Tests set it.</summary>
    public Func<ImportScan, IReadOnlyList<ImportAction>, Task<ImportChoice?>>? ImportReviewer { get; set; }

    /// <summary>Imports a folder: an exported folder, one type or item folder of it, or a folder of loose pictures, sounds and GML files.</summary>
    public async Task ImportAsync()
    {
        if (Workspaces.Current is null) return;
        if (await PickFolder(Loc.Current["transfer.pickImport"]) is { } folder) await ImportPathsAsync([folder], folder, review: true);
    }

    /// <summary>Imports a ZIP made by Export as Package: it is unpacked to a temporary folder and imported like a folder.</summary>
    public async Task ImportPackageAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (await PickPatchFile(Loc.Current["transfer.pickPackage"], false, ".zip") is not { } zip) return;
        string? scratch = null;
        try
        {
            scratch = Directory.CreateTempSubdirectory("g3mstudio-package-").FullName;
            await Task.Run(() => ResourceTransfer.UnpackPackage(zip, scratch));
            // Another file opened while the package unpacked: the import was meant for the first one.
            if (Workspaces.Current == workspace) await ImportPathsAsync([scratch], Path.GetFileName(zip), review: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("transfer.import.failed", ("reason", e.Message)));
        }
        finally
        {
            if (scratch is not null) CopyPackage.TryDelete(scratch);
        }
    }

    /// <summary>
    /// Scans the paths, shows the preview (always for a folder or package; for files only when something exists already, is refused or was left out), and imports
    /// what the owner chose as one undoable edit.
    /// </summary>
    public async Task ImportPathsAsync(IReadOnlyList<string> paths, string source, bool review)
    {
        // Text typed in an open code tab goes in first, so Undo of the import brings it back.
        if (Workspaces.Current is not { } workspace || paths.Count == 0 || !ApplyCodeEditors()) return;
        try
        {
            var (scan, defaults) = await Task.Run(() =>
            {
                using (workspace.Lock.Read())
                {
                    var found = ResourceImport.Scan(workspace.Data, paths);
                    return (found, (IReadOnlyList<ImportAction>)[.. found.Items.Select(i => ResourceImport.DefaultAction(workspace.Data, i))]);
                }
            });
            if (scan.Items.Count == 0)
            {
                Notify(NotificationLevel.Warning, Loc.Current.Format("transfer.import.nothing", ("source", source), ("reasons", string.Join("; ", scan.Ignored.Take(3)))));
                return;
            }

            var ask = review || scan.Ignored.Count > 0 || defaults.Any(a => a != ImportAction.Add);
            var choice = !ask ? new ImportChoice([.. scan.Items.Zip(defaults)], ImportParts.All)
                : ImportReviewer is { } reviewer ? await reviewer(scan, defaults) : await new ImportWindow(scan, defaults, source).AskAsync(this);
            if (choice is not null && Workspaces.Current == workspace) await ApplyImportAsync(workspace, scan, choice, source);
        }
        catch (OutOfMemoryException)
        {
            NotifyOutOfMemory("memory.opImport");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("transfer.import.failed", ("reason", e.Message)));
        }
    }

    private async Task ApplyImportAsync(Workspace workspace, ImportScan scan, ImportChoice choice, string source, bool allowLarge = false)
    {
        ImportBuild build;
        var used = SavedSizeChange();
        var version = workspace.History.Version;
        Task<ImportBuild> Run(SpriteSizeChange change) => Task.Run(() => { using (workspace.Lock.Read()) return ResourceImport.Build(workspace.Data, choice.Items, choice.Parts, scan.Emitters, allowLarge, change); });
        try
        {
            build = await Run(used);
        }
        catch (RiskyRefusalException e) when (!allowLarge)
        {
            if (await AskRiskyAsync(e, source)) await ApplyImportAsync(workspace, scan, choice, source, true);
            return;
        }

        // Existing sprites that get pictures of another size: one answer for all of them, and the build again only when it differs from the saved one
        if (build.Resized is [var resized, ..])
        {
            if (await ChooseSizeChangeAsync(resized, build.Resized.Count - 1, used) is not { } change || Workspaces.Current != workspace) return;
            // an edit made while the question was open makes the build stale
            if (change != used || workspace.History.Version != version) build = await Run(change);
        }

        if (build.Command is null)
        {
            Notify(NotificationLevel.Info, Loc.Current.Format("transfer.import.unchanged", ("count", build.Unchanged)));
            return;
        }

        try
        {
            await workspace.EditInBackground(build.Command);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or CodeCompileException or ImageMagick.MagickException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("transfer.import.failed", ("reason", e.Message)));
            return;
        }

        Notify(NotificationLevel.Info, Loc.Current.Format("transfer.import.done", ("count", build.Changed), ("unchanged", build.Unchanged)));
        if (build.Yy is { Skipped.Count: > 0 } yy) Notify(NotificationLevel.Warning, Loc.Current.Format("transfer.import.yyLeftOut", ("count", yy.Skipped.Count), ("list", string.Join("; ", yy.Skipped.Take(5)) + (yy.Skipped.Count > 5 ? $" ... +{yy.Skipped.Count - 5}" : ""))));
        // One resource opens; several are left in the Explorer, the last one selected.
        var imported = build.Keys.Where(k => !k.StartsWith("code:", StringComparison.Ordinal)).ToList();
        if (imported.LastOrDefault() is { } last)
        {
            Explorer.Select(last, flash: MotionPolicy.FlashesItem(imported.Count));
            if (imported.Count == 1) Docking.OpenTab("resource", last, false);
        }
    }

    /// <summary>Drops the unsaved changes and loads the file again, after the user agrees.</summary>
    public async Task RevertAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        var archive = workspace.Archive;
        if (!workspace.IsDirty && (archive is null || !await Task.Run(archive.Pending)))
        {
            Notify(NotificationLevel.Info, Loc.Current["transfer.nothingToRevert"]);
            return;
        }

        if (!await Confirm(Prompts.RevertToSaved, Loc.Current["transfer.revertTitle"], Loc.Current.Format("transfer.confirmRevert", ("name", Path.GetFileName(workspace.Path)), ("count", workspace.History.UnsavedCount)))) return;
        // Validate the saved version before giving up the journal. An archive is extracted again only after its last hold goes.
        var saved = archive?.Outer ?? workspace.Path;
        var entry = archive?.Source ?? workspace.Path;
        try
        {
            await Workspaces.RewriteAsync(workspace, async () =>
            {
                if (await PickedCopies.CheckAsync(saved) is { } error) throw new IOException(Loc.Current.Format(error, ("name", Path.GetFileName(saved))));
                using var inputs = new ArchiveInputs();
                var read = await ArchiveInputAsync(inputs, entry) ?? throw new OperationCanceledException();
                if (!File.Exists(read)) throw new IOException(Loc.Current.Format("app.archiveReadOnly", ("name", Path.GetFileName(saved))));
                using var data = await G3MLib.DataFile.GameMakerIO.ReadAsync(read);
            }, reopen: async () =>
            {
                if (!workspace.DiscardJournal()) throw new OperationCanceledException();
                archive?.Discarding = true;
                Workspaces.Close();
                await workspace.Released;
                await PickedCopies.DiscardAsync(saved);
                if (Workspaces.Current is not null) throw new OperationCanceledException();
                await OpenAsync(entry);
                return Workspaces.Current is { } opened && PathRules.Same(opened.Archive?.Source ?? opened.Path, entry) ? opened : throw new OperationCanceledException();
            });
        }
        catch (OperationCanceledException)
        {
            // A cancelled pick keeps the current document.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", Path.GetFileName(saved)), ("reason", e.Message)));
        }
    }

    /// <summary>Runs a batch with the progress overlay and its Cancel button, then reports one summary and lists what did not go well.</summary>
    private async Task RunOperationAsync(string name, Func<IProgress<BatchProgress>, CancellationToken, Task<IReadOnlyList<ItemResult>>> run, string folder)
    {
        using var source = _exporting = new CancellationTokenSource();
        (_exportName, _exportDone, _exportTotal) = (name, 0, 0);
        ShowProgress();
        try
        {
            var progress = new Progress<BatchProgress>(p => { (_exportDone, _exportTotal) = (p.Done, p.Total); ShowProgress(); });
            // An export only writes files, so it can run again after the caches were freed.
            var results = await MemoryLimit.RetryOnOutOfMemoryAsync(() => run(progress, source.Token), Memory.Relieve);
            foreach (var problem in results.Where(r => r.Kind is ResultKind.Failed or ResultKind.Warning))
                Notifications.Post(problem.Kind == ResultKind.Failed ? NotificationLevel.Error : NotificationLevel.Warning, $"{problem.Name}: {problem.Message}");
            var summary = Loc.Current.Format("transfer.summary", ("written", results.Count(r => r.Kind == ResultKind.Written)), ("skipped", results.Count(r => r.Kind == ResultKind.Skipped)),
                ("warnings", results.Count(r => r.Kind == ResultKind.Warning)), ("failed", results.Count(r => r.Kind == ResultKind.Failed)));
            var level = results.Any(r => r.Kind == ResultKind.Failed) ? NotificationLevel.Warning : NotificationLevel.Info;
            Notify(level, Loc.Current.Format("transfer.exportDone", ("folder", folder)) + " " + summary);
        }
        catch (OperationCanceledException)
        {
            Notify(NotificationLevel.Info, Loc.Current["transfer.cancelledExport"]);
        }
        catch (Exception e) when (OutOfMemory.Is(e))
        {
            NotifyOutOfMemory("memory.opExport");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("transfer.failed", ("reason", e.Message)));
        }
        finally
        {
            _exporting = null;
            _exportName = null;
            Progress.IsVisible = false;
            UpdateTexts();
        }
    }
}
