using G3MStudio.Core.Settings;
using Avalonia.Platform.Storage;
using G3MLib.Modding.Caching;
using G3MLib.Modding.Logging;
using G3MLib.Modding.Merging;
using G3MLib.Modding.Patching;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Workspace;
using G3MStudio.Core.Notifications;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Creating, applying and validating patch files of the library, on files on disk.</summary>
public sealed partial class MainWindow
{
    private const string PatchExtension = ".g3mpatch";

    /// <summary>Replaces the file dialog (title, save or open; null when cancelled). Tests set it.</summary>
    public Func<string, bool, Task<string?>>? FilePicker { get; set; }

    private Task<string?> PickPatchFile(string title, bool save, string? extension = null) => FilePicker?.Invoke(title, save) ?? PickFileCoreAsync(title, save, extension ?? PatchExtension);

    // Android's picker shows no title, so the name is the only hint of what gets saved. The pickers add the extension themselves. The open file's own name is never offered, so one tap cannot overwrite it.
    internal static string? SuggestedName(string? openPath, string extension) =>
        openPath is { } path && !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : null;

    private async Task<string?> PickFileCoreAsync(string title, bool save, string extension)
    {
        if (save)
        {
            var target = await Pick.SaveAsync(StorageProvider, new FilePickerSaveOptions { Title = title, DefaultExtension = extension.TrimStart('.'), SuggestedFileName = SuggestedName(Workspaces.Current?.Path, extension) });
            return target?.TryGetLocalPath();
        }

        var files = await Pick.FilesAsync(StorageProvider, new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files is [{ } file, ..] ? file.TryGetLocalPath() : null;
    }

    /// <summary>Replaces the dialog that picks several files (title; empty when cancelled). Tests set it.</summary>
    public Func<string, Task<IReadOnlyList<string>>>? FilesPicker { get; set; }

    private async Task<IReadOnlyList<string>> PickPatchFiles(string title)
    {
        if (FilesPicker is { } picker) return await picker(title);
        var files = await Pick.FilesAsync(StorageProvider, new FilePickerOpenOptions { Title = title, AllowMultiple = true });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private ModsOptions ModsSettings => Workspaces.Settings.Current.Mods;

    /// <summary>The analysis cache of the library in Studio's data folder: a second run on the same game skips the hashing. None when the setting is off.</summary>
    private G3MCacheOptions ModCache => ModsSettings.UseCache ? G3MCacheOptions.FromDirectory(Workspaces.Settings.UserData.Combine("g3mcache")) : G3MCacheOptions.None;

    /// <summary>Receives (done, total) of every progress report of a Mods operation. Tests set it.</summary>
    public Action<int, int>? PatchProgressProbe { get; set; }

    /// <summary>The steps of an in-memory apply (one per resource type) go to the Output panel; the overlay follows the library's own percentage.</summary>
    private IProgress<BatchProgress> StepLog => new Progress<BatchProgress>(p => _live.Log.Add($"{p.Item} {p.Done}/{p.Total}", false));

    public void ExportMod() => ExportModAsync().Forget();

    /// <summary>Makes a G3M mod zip from the open (saved) data file: a patch against the chosen original plus a generated mod_config.json to edit later.</summary>
    public async Task ExportModAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (!await UnsavedOkAsync(workspace, "risky.unsavedExport", "mods.needsSave")) return;

        using var files = new ArchiveInputs();
        if (await ResolveModBaseAsync(workspace, files) is not var (original, temp)) return;
        try
        {
            if (await PickPatchFile(Loc.Current["mods.pickModOut"], true) is { } output) await PackageG3MModAsync(original, workspace, output);
        }
        finally
        {
            if (temp is not null) CopyPackage.TryDelete(temp);
        }
    }

    /// <summary>Writes the G3M mod zip for the changes of a saved data file against its original.</summary>
    internal Task PackageG3MModAsync(string original, Workspace workspace, string output) =>
        RunPatchOutputAsync("mods.packaging", output, async (destination, token) =>
        {
            var folder = Directory.CreateTempSubdirectory("g3mstudio-mod-").FullName;
            var patch = Path.Combine(folder, "mod.g3mpatch");
            try
            {
                var result = await CreatePatchFromAsync(original, workspace, patch, token);
                if (!result.Success) return (false, result.Error);
                var game = workspace.Data.GeneralInfo?.Name?.Content ?? Path.GetFileNameWithoutExtension(workspace.Path);
                ModPackage.Write(destination, patch, workspace.Name, game, Path.GetFileName(workspace.Path));
                return (true, Loc.Current.Format("mods.packaged", ("path", output)));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }, asFile: true);

    /// <summary>
    /// Makes a patch from the original file to the saved data file of the workspace. With no unsaved edits the open data is the modified file, so the library takes it
    /// instead of reading the file again; the call then runs on one pool thread under the read lock, which does not allow a change meanwhile.
    /// </summary>
    private Task<PatchCreateResult> CreatePatchFromAsync(string original, Workspace workspace, string output, CancellationToken token)
    {
        var cache = ModCache;
        return Task.Run(async () =>
        {
            PatchCreateResult? fromModel = null;
            // The read lock belongs to this thread, so it must be held here while the call finishes; this pool thread has no context to deadlock on.
            // Unsaved edits are checked under the same lock, so none can land between the check and the read.
            using (workspace.Lock.Read())
                if (!workspace.History.IsDirty) fromModel = PatchService.CreatePatchAsync(original, workspace.Path, output, precomputedModifiedData: workspace.Data, cacheOptions: cache, cancellationToken: token).GetAwaiter().GetResult();
            return fromModel ?? await PatchService.CreatePatchAsync(original, workspace.Path, output, cacheOptions: cache, cancellationToken: token);
        }, token);
    }

    public void MergePatches() => MergePatchesAsync().Forget();

    /// <summary>Merges two or more patches made from the same original into one patch; conflicts that cannot be merged by code or property are counted in the message.</summary>
    public async Task MergePatchesAsync()
    {
        using var files = new ArchiveInputs();
        var original = Workspaces.Current?.Path ?? await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickOriginal"], false));
        if (original is null) return;
        var patches = new List<string>();
        foreach (var path in await PickPatchFiles(Loc.Current["mods.pickPatches"]))
        {
            if (await ArchiveInputAsync(files, path, PatchExtension) is not { } patch) return;
            patches.Add(patch);
        }
        if (patches.Count < 2)
        {
            if (patches.Count > 0) Notify(NotificationLevel.Warning, Loc.Current["mods.needTwo"]);
            return;
        }

        if (await PickPatchFile(Loc.Current["mods.pickPatchOut"], true) is not { } output) return;
        await RunPatchOutputAsync("mods.merging", output, async (destination, token) =>
        {
            // The library writes this report next to the output by itself when something conflicts; the setting asks for it in every case.
            var report = Path.ChangeExtension(destination, ".merge_log.md");
            var result = await MergeService.MergePatchesAsync(original, [.. patches], new MergeOptions { OutputPath = destination, UseCodeMerge = true, UsePropertyMerge = true, CacheOptions = ModCache, ReportPath = ModsSettings.MergeReport ? report : null }, token);
            if (!result.Success) return (false, result.Error);
            var text = Loc.Current.Format("mods.merged", ("path", output), ("merged", result.AutoMerged), ("conflicts", result.TotalConflicts));
            return (true, (ModsSettings.MergeReport || result.TotalConflicts > 0) && File.Exists(report) ? text + " " + Loc.Current.Format("mods.mergedReport", ("path", Path.ChangeExtension(output, ".merge_log.md"))) : text);
        });
    }

    public void CreatePatch() => CreatePatchAsync().Forget();

    public void ApplyPatch() => ApplyPatchAsync().Forget();

    public void ValidatePatch() => ValidatePatchAsync().Forget();

    public void ApplyMod() => ApplyModAsync().Forget();

    /// <summary>
    /// Applies a patch to the open data file in memory. Like an import it is a bulk change: it needs a file without unsaved edits, cannot be undone,
    /// and Revert to Saved is the way back. A patch that fails after it started may leave the file partly changed, so the failure says so.
    /// </summary>
    public async Task ApplyPatchOpenAsync(string? givenPatch = null)
    {
        using var files = new ArchiveInputs();
        if (Workspaces.Current is not { } workspace) return;
        if (!await UnsavedOkAsync(workspace, "risky.unsavedBulk")) return;

        if (await ArchiveInputAsync(files, givenPatch ?? await PickPatchFile(Loc.Current["mods.pickPatch"], false), PatchExtension) is not { } patch) return;
        var name = Path.GetFileName(patch);
        if (!await Confirm(Loc.Current["mods.openTitle"], Loc.Current.Format("mods.openAsk", ("name", name)))) return;
        await RunPatchAsync("mods.applyingOpen", async token =>
        {
            PatchApplyResult? result = null;
            // ApplyBulkAsync runs the action on a pool thread, where blocking cannot deadlock.
            await workspace.ApplyBulkAsync(() => result = PatchService.ApplyPatchAsync(workspace.Data, patch, new PatchApplyOptions { DataFilePath = workspace.Path }, StepLog, token).GetAwaiter().GetResult(), true);
            return result is { Success: true } ? (true, Loc.Current.Format("mods.appliedOpen", ("name", name))) : (false, (result?.Error ?? Loc.Current["mods.unknownError"]) + " " + Loc.Current["mods.openPartly"]);
        });
    }

    /// <summary>Applies the patches of a mod ZIP that target the open data file to it in memory, in order, as one bulk change (see <see cref="ApplyPatchOpenAsync"/>).</summary>
    public async Task ApplyModOpenAsync(string? zipPath = null)
    {
        using var files = new ArchiveInputs();
        if (Workspaces.Current is not { } workspace) return;
        if (!await UnsavedOkAsync(workspace, "risky.unsavedBulk")) return;

        zipPath = await ArchiveInputAsync(files, zipPath ?? await PickPatchFile(Loc.Current["mods.pickMod"], false, ".zip"), ".zip");
        if (zipPath is null) return;
        ModInfo mod;
        try
        {
            mod = ModImport.Read(zipPath);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("mods.modInvalid", ("reason", e.Message)));
            return;
        }

        var file = Path.GetFileName(workspace.Path);
        var usable = ModImport.ForDataFile(mod, workspace.Path).Where(p => p.Supported).ToList();
        if (usable.Count == 0)
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("mods.modNoMatch", ("name", mod.Name), ("file", file)));
            return;
        }

        if (!await Confirm(Loc.Current["mods.modTitle"], Loc.Current.Format("mods.openModAsk", ("name", mod.Name), ("version", mod.Version), ("count", usable.Count), ("file", file)))) return;
        await RunPatchAsync("mods.applyingOpen", async token =>
        {
            string? error = null;
            await workspace.ApplyBulkAsync(() =>
            {
                // The payloads are read straight from the archive; no copy goes to the temp folder.
                using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
                foreach (var patch in usable)
                {
                    using var payload = ModImport.OpenSeekable(zip, patch);
                    // Runs on the pool thread of ApplyBulkAsync, where blocking cannot deadlock.
                    var result = PatchService.ApplyPatchAsync(workspace.Data, payload, new PatchApplyOptions { DataFilePath = workspace.Path }, StepLog, token).GetAwaiter().GetResult();
                    if (result.Success) continue;
                    error = result.Error;
                    return;
                }
            }, true);
            return error is null ? (true, Loc.Current.Format("mods.appliedOpen", ("name", mod.Name))) : (false, error + " " + Loc.Current["mods.openPartly"]);
        });
    }

    /// <summary>Draws the glyphs of a font again from a TrueType or OpenType file at the font's size (one undo step). The size is the font's EmSize, set in its property list first.</summary>
    public async Task ReplaceFontAsync(string name, string? file = null)
    {
        if (Workspaces.Current is not { } workspace) return;
        file ??= await PickPatchFile(Loc.Current["fonts.pickFile"], false, ".ttf");
        if (file is null) return;
        try
        {
            if (await ReadFontFileAsync(file) is not { } bytes) return;

            var size = workspace.Data.Fonts.FirstOrDefault(f => f?.Name?.Content == name)?.EmSize ?? 0;
            if (!await Confirm(Prompts.ReplaceFont, Loc.Current["fonts.replace"], Loc.Current.Format("fonts.replaceAsk", ("name", Shown("fonts", name)), ("file", Path.GetFileName(file)), ("size", size.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture))))) return;
            if (Workspaces.Current != workspace) return; // another file was opened while the question was up
            var command = new FontReplaceCommand(name, bytes);
            await MemoryLimit.RetryOnOutOfMemoryAsync(() => Task.Run(() => { using (workspace.Lock.Read()) command.Prepare(workspace.Data); return true; }), Memory.Relieve);
            workspace.Edit(command);
            Notify(NotificationLevel.Info, Loc.Current.Format("fonts.replaced", ("name", Shown("fonts", name))));
        }
        catch (OutOfMemoryException)
        {
            NotifyOutOfMemory("memory.opFont");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("fonts.replaceFailed", ("reason", e.Message)));
        }
    }

    /// <summary>
    /// Writes a font as a TrueType file whose outlines trace its glyph pixels, or with <paramref name="bmFont"/> as a BMFont description (.fnt)
    /// with its glyph sheet beside it as a PNG named after it; other programs and engines read either.
    /// </summary>
    public async Task ExportFontAsync(string name, bool bmFont, string? file = null)
    {
        if (Workspaces.Current is not { } workspace || workspace.Data.Fonts.FirstOrDefault(f => f?.Name?.Content == name) is not { Texture: not null } font) return;
        file ??= await PickPatchFile(Loc.Current[bmFont ? "fonts.exportFnt" : "fonts.exportTtf"], true, bmFont ? ".fnt" : ".ttf");
        if (file is null) return;

        // Named like the pages of the BMFont tool, so it can never be the description itself. The picker asked only about the description.
        var page = Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileNameWithoutExtension(file) + "_0.png");
        if (bmFont && File.Exists(page) && !await Confirm(Loc.Current["organize.packageOverwriteTitle"], Loc.Current.Format("fonts.exportPageExists", ("file", Path.GetFileName(page))))) return;
#if MOBILE
        // A file picked without a path is a lone copy that is sent back alone, so the sheet beside it needs a pick of its own.
        if (bmFont && PickedCopies.IsCopy(file))
        {
            if (await PickFileCoreAsync(Loc.Current["fonts.exportFnt"], true, ".png") is not { } picked) return;
            page = picked;
        }
#endif
        try
        {
            await Task.Run(() =>
            {
                using var read = workspace.Lock.Read();
                var sheet = FramePicture.ReadItem(font.Texture, name);
                if (!bmFont)
                {
                    File.WriteAllBytes(file, FontFileExport.TrueType(font, sheet));
                    return;
                }

                File.WriteAllBytes(page, FramePicture.ItemToPng(font.Texture, name));
                File.WriteAllText(file, FontFileExport.BmFont(font, sheet.Width, sheet.Height, Path.GetFileName(page)));
            });
            await Pick.DeliverAsync(file);
            if (bmFont) await Pick.DeliverAsync(page);
            Notify(NotificationLevel.Info, Loc.Current.Format("fonts.exported", ("name", Shown("fonts", name)), ("file", Path.GetFileName(file))));
        }
        catch (OutOfMemoryException)
        {
            NotifyOutOfMemory("memory.opFont");
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) // a sheet that cannot be decoded throws its codec's own exception
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("fonts.exportFailed", ("reason", e.Message)));
        }
    }

    public void NewFontFromFile() => NewFontFromFileAsync().Forget();

    /// <summary>Makes a new font named after a TrueType or OpenType file, with a glyph for every character of the file drawn at size 12 (one undo step), and opens it.</summary>
    public async Task NewFontFromFileAsync(string? file = null)
    {
        if (Workspaces.Current is not { } workspace) return;
        file ??= await PickPatchFile(Loc.Current["fonts.pickFile"], false, ".ttf");
        if (file is null) return;
        try
        {
            if (await ReadFontFileAsync(file) is not { } bytes || Workspaces.Current != workspace) return;
            var name = FileImport.NameFor(workspace.Data, file);
            // The glyphs are drawn inside the edit, so it runs off the UI thread; it also waits for a save that is running.
            await MemoryLimit.RetryOnOutOfMemoryAsync(async () => { await workspace.EditInBackground(ResourceTemplates.NewFont(workspace.Data, name, bytes)); return true; }, Memory.Relieve);
            if (Workspaces.Current != workspace) return;
            Docking.OpenTab("resource", ResourceTypes.KeyOf("fonts", name), false);
            Notify(NotificationLevel.Info, Loc.Current.Format("fonts.created", ("name", Shown("fonts", name)), ("file", Path.GetFileName(file))));
        }
        catch (OutOfMemoryException)
        {
            NotifyOutOfMemory("memory.opFont");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("fonts.createFailed", ("reason", e.Message)));
        }
    }

    // The bytes of a font file, or null (after a notice) when it is no TrueType or OpenType font or too large.
    private async Task<byte[]?> ReadFontFileAsync(string file)
    {
        if (new FileInfo(file).Length > FontReplaceCommand.MaxFontBytes)
        {
            Notify(NotificationLevel.Error, Loc.Current["fonts.notAFont"]);
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(file);
        if (FontReplaceCommand.LooksLikeFont(bytes)) return bytes;
        Notify(NotificationLevel.Error, Loc.Current["fonts.notAFont"]);
        return null;
    }

    /// <summary>
    /// Applies a G3M mod ZIP: reads its mod_config.json, takes the patch operations whose target is the data file in use (the open one, or one picked), asks, and applies
    /// them in order into a new file. The data file is never overwritten; the result can be opened from the notice. Payloads other than .g3mpatch are reported, not run.
    /// </summary>
    public async Task ApplyModAsync(string? zipPath = null, bool? toOpen = null)
    {
        using var files = new ArchiveInputs();
        if (Workspaces.Current is not null)
        {
            if ((toOpen ??= await AskApplyTargetAsync("cmd.mods.applyMod")) is null) return;
            if (toOpen == true)
            {
                await ApplyModOpenAsync(zipPath);
                return;
            }
        }

        zipPath = await ArchiveInputAsync(files, zipPath ?? await PickPatchFile(Loc.Current["mods.pickMod"], false, ".zip"), ".zip");
        if (zipPath is null) return;
        ModInfo mod;
        try
        {
            mod = ModImport.Read(zipPath);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("mods.modInvalid", ("reason", e.Message)));
            return;
        }

        var data = Workspaces.Current?.Path ?? await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickData"], false));
        if (data is null) return;
        var file = Path.GetFileName(data);
        var matching = ModImport.ForDataFile(mod, data);
        if (matching.Count == 0)
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("mods.modNoMatch", ("name", mod.Name), ("file", file)));
            return;
        }

        var usable = matching.Where(p => p.Supported).ToList();
        if (usable.Count == 0)
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("mods.modUnsupported", ("name", mod.Name), ("file", file)));
            return;
        }

        var skipped = matching.Count - usable.Count;
        if (!await Confirm(Loc.Current["mods.modTitle"], Loc.Current.Format("mods.modAsk", ("name", mod.Name), ("version", mod.Version), ("count", usable.Count), ("file", file)) + (skipped > 0 ? " " + Loc.Current.Format("mods.modSkipped", ("count", skipped)) : ""))) return;
        if (await PickPatchFile(Loc.Current["mods.pickDataOut"], true, Path.GetExtension(data)) is not { } output) return;
        if (PickedCopies.SameFile(output, data))
        {
            Notify(NotificationLevel.Warning, Loc.Current["mods.sameFile"]);
            return;
        }

        await RunPatchOutputAsync("mods.applyingMod", output, async (destination, token) =>
        {
            var work = Directory.CreateTempSubdirectory("g3mstudio-mod-").FullName;
            try
            {
                var current = data;
                for (var i = 0; i < usable.Count; i++)
                {
                    var payload = ModImport.Extract(zipPath, usable[i], work);
                    var next = i == usable.Count - 1 ? destination : Path.Combine(work, "step" + i + ".win");
                    var result = await PatchService.ApplyPatchAsync(current, payload, next, verifyModifiedHash: ModsSettings.VerifyResult, cancellationToken: token);
                    if (!result.Success) return (false, result.Error);
                    current = next;
                }

                return (true, Loc.Current.Format("mods.modApplied", ("name", mod.Name), ("path", output)));
            }
            finally
            {
                Directory.Delete(work, true);
            }
        }, open: true);
    }

    /// <summary>The open (saved) data file is the modified one; the user picks the original it differs from.</summary>
    public async Task CreatePatchAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (!await UnsavedOkAsync(workspace, "risky.unsavedExport", "mods.needsSave")) return;

        using var files = new ArchiveInputs();
        if (await ResolveModBaseAsync(workspace, files) is not var (original, temp)) return;
        try
        {
            if (await PickPatchFile(Loc.Current["mods.pickPatchOut"], true) is not { } output) return;
            await RunPatchOutputAsync("mods.creating", output, async (destination, token) =>
            {
                var result = await CreatePatchFromAsync(original, workspace, destination, token);
                return (result.Success, result.Success ? Loc.Current.Format("mods.created", ("path", output)) : result.Error);
            });
        }
        finally
        {
            if (temp is not null) CopyPackage.TryDelete(temp);
        }
    }

    /// <summary>With a data file open, asks where the result of Apply Patch or Apply Mod goes: into the open file or a new file (default, since the open file cannot be undone). Null when cancelled.</summary>
    private async Task<bool?> AskApplyTargetAsync(string commandKey) =>
        await ProjectDialogs.AskChoiceAsync(this, Loc.Current[commandKey].TrimEnd('.'), Loc.Current["mods.target"], [Loc.Current["mods.targetOpen"], Loc.Current["mods.targetNew"]], null, 1) is { } at ? at == 0 : null;

    /// <summary>Patches the open data file in memory or into a new file (asked when a file is open), or a data file the user picks into a new file; the new-file route never overwrites the original.</summary>
    public async Task ApplyPatchAsync(string? givenPatch = null, bool? toOpen = null)
    {
        using var files = new ArchiveInputs();
        if (Workspaces.Current is not null)
        {
            if ((toOpen ??= await AskApplyTargetAsync("cmd.mods.applyPatch")) is null) return;
            if (toOpen == true)
            {
                await ApplyPatchOpenAsync(givenPatch);
                return;
            }
        }

        var data = Workspaces.Current?.Path ?? await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickData"], false));
        if (data is null || await ArchiveInputAsync(files, givenPatch ?? await PickPatchFile(Loc.Current["mods.pickPatch"], false), PatchExtension) is not { } patch
            || await PickPatchFile(Loc.Current["mods.pickDataOut"], true, Path.GetExtension(data)) is not { } output) return;
        if (PickedCopies.SameFile(output, data))
        {
            Notify(NotificationLevel.Warning, Loc.Current["mods.sameFile"]);
            return;
        }

        await RunPatchOutputAsync("mods.applying", output, async (destination, token) =>
        {
            var result = await PatchService.ApplyPatchAsync(data, patch, destination, verifyModifiedHash: ModsSettings.VerifyResult, cancellationToken: token);
            return (result.Success, result.Success ? Loc.Current.Format("mods.applied", ("path", output)) : result.Error);
        });
    }

    public async Task ValidatePatchAsync()
    {
        using var files = new ArchiveInputs();
        if (await ArchiveInputAsync(files, await PickPatchFile(Loc.Current["mods.pickPatch"], false), PatchExtension) is not { } patch) return;
        await RunPatchAsync("mods.validating", async token =>
        {
            var result = await PatchService.ValidatePatchAsync(patch, Workspaces.Current?.Path, ModCache, token);
            return (result.Success, result.Success ? Loc.Current.Format("mods.valid", ("name", Path.GetFileName(patch))) : result.Error);
        });
    }

    /// <summary>Runs one patch operation behind the progress overlay. The delegate returns whether it worked and the message or the error text.</summary>
    private async Task RunPatchAsync(string titleKey, Func<CancellationToken, Task<(bool Success, string? Text)>> run, string? openResult = null)
    {
        var what = Loc.Current[titleKey];
        using var source = _exporting = new CancellationTokenSource();
        (_exportName, _exportDone, _exportTotal) = (what, 0, 0);
        ShowProgress();
        // The library reports through a scope of this operation only: its messages go to the Output panel and its percentage to the overlay.
        IProgress<ModdingProgress> progress = new Progress<ModdingProgress>(p =>
        {
            (_exportDone, _exportTotal) = p.IsComplete ? (100, 100) : (p.Current, p.Total);
            PatchProgressProbe?.Invoke(_exportDone, _exportTotal);
            ShowProgress();
        });
        using var scope = LogService.BeginScope(m => { if (m.Level != ModdingLogLevel.Trace) _live.Log.Add(m.Message, m.Level == ModdingLogLevel.Error); }, progress.Report);
        try
        {
            var (ok, text) = await run(source.Token);
            if (ok && openResult is not null) Notifications.Post(NotificationLevel.Info, text ?? string.Empty, Loc.Current["mods.openResult"], () => OpenAsync(openResult).Forget());
            else Notify(ok ? NotificationLevel.Info : NotificationLevel.Error, ok ? text ?? string.Empty : Loc.Current.Format("mods.failed", ("what", what), ("reason", text ?? Loc.Current["mods.unknownError"])));
        }
        catch (OperationCanceledException)
        {
            Notify(NotificationLevel.Info, Loc.Current["mods.cancelled"]);
        }
        catch (OutOfMemoryException)
        {
            Memory.Relieve();
            Notify(NotificationLevel.Error, Loc.Current.Format("memory.failed", ("name", what)));
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            // Any other failure of the patch (a bug in the library included) is told to the user: a fire-and-forget caller would otherwise lose it silently.
            Notify(NotificationLevel.Error, Loc.Current.Format("mods.failed", ("what", what), ("reason", e.Message)));
        }
        finally
        {
            _exporting = null;
            _exportName = null;
            Progress.IsVisible = false;
            UpdateTexts();
            // A patch, compare or pack build leaves the copies of the data file it worked on as garbage; the file is still open, so the working set is not trimmed.
            ReclaimAfterFile();
        }
    }
}
