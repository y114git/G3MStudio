using Avalonia.Controls;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Running .csx scripts on the open data file.</summary>
public sealed partial class MainWindow
{
    public void RunScript() => RunScriptAsync().Forget();

    /// <summary>Asks for a few lines of C# and runs them as a script with the same globals as a .csx file (UTMT-APP-05).</summary>
    public void RunCommand() => RunCommandAsync().Forget();

    // The last command stays in the box for the next one, so a tweak is a small edit and not a retype.
    private string _lastCommand = "";

    public async Task RunCommandAsync()
    {
        if (await ProjectDialogs.AskTextAsync(this, Loc.Current["scripts.commandTitle"], Loc.Current["scripts.commandLabel"], _lastCommand, true) is not { Length: > 0 } code) return;
        _lastCommand = code;
        var path = Path.Combine(Path.GetTempPath(), "command-" + Guid.NewGuid().ToString("N") + ".csx");
        await File.WriteAllTextAsync(path, code);
        try { await RunScriptAsync(path, remember: false, Loc.Current["scripts.commandTitle"]); }
        finally { File.Delete(path); }
    }

    private readonly MenuItem _recentScriptsMenu = new() { Name = "RecentScripts" };

    /// <summary>Tools > Run Recent Script: the scripts run last, newest first. It is off without an open file or a recent script.</summary>
    private void RefreshRecentScripts()
    {
        _recentScriptsMenu.Items.Clear();
        foreach (var path in Workspaces.Scripts.Paths)
        {
            var item = new MenuItem { Header = Path.GetFileName(path), Tag = path };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => RunScriptAsync(path).Forget();
            _recentScriptsMenu.Items.Add(item);
        }

        _recentScriptsMenu.IsEnabled = Workspaces.Scripts.Paths.Count > 0 && Registry.HasContext(AppCommands.WorkspaceOpen);
        if (Workspaces.Scripts.Paths.Count == 0) return;
        _recentScriptsMenu.Items.Add(new Separator());
        var clear = new MenuItem { Name = "ClearRecentScripts" };
        clear.Bind(MenuItem.HeaderProperty, Tr("scripts.clearRecent"));
        clear.Click += (_, _) => Workspaces.Scripts.Clear();
        _recentScriptsMenu.Items.Add(clear);
    }

    /// <summary>The .csx files in the Scripts folder next to the program, subfolders included (UTMT-SCRIPT-01).</summary>
    private static (string Folder, List<string> Files) ScriptsFolder()
    {
        var folder = Path.Combine(Core.ProgramFolder.Path, "Scripts");
        return (folder, Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.csx", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList() : []);
    }

    /// <summary>Asks where the script is when the Scripts folder next to the program holds some: a file picker or a list of that folder. Null when cancelled.</summary>
    private async Task<string?> PickScriptAsync()
    {
        var (folder, files) = ScriptsFolder();
        if (files.Count > 0)
        {
            if (await ProjectDialogs.AskChoiceAsync(this, Loc.Current["scripts.title"], Loc.Current["scripts.source"], [Loc.Current["scripts.sourceFile"], Loc.Current["scripts.sourceFolder"]], null, 0) is not { } source) return null;
            if (source == 1) return await ProjectDialogs.AskChoiceAsync(this, Loc.Current["scripts.title"], Loc.Current["scripts.pick"], [.. files.Select(f => Path.GetRelativePath(folder, f))]) is { } at ? files[at] : null;
        }

        return await PickPatchFile(Loc.Current["scripts.pick"], false);
    }

    /// <summary>
    /// Asks for a .csx file, warns what a script can do, and runs it as a bulk change (it cannot be undone; Revert to Saved is the way back).
    /// It needs a file without unsaved edits, like an import.
    /// </summary>
    public async Task RunScriptAsync(string? chosen = null, bool remember = true, string? displayName = null)
    {
        if (Workspaces.Current is not { } workspace) return;
        if (chosen is not null && !File.Exists(chosen))
        {
            Workspaces.Scripts.Remove(chosen);
            Notify(NotificationLevel.Error, Loc.Current.Format("scripts.failed", ("name", Path.GetFileName(chosen)), ("reason", Loc.Current["start.missing"])));
            return;
        }

        if (!await UnsavedOkAsync(workspace, "risky.unsavedBulk")) return;

        if ((chosen ?? await PickScriptAsync()) is not { } path) return;
        // A typed command lives in a temp file whose name means nothing to the user
        var name = displayName ?? Path.GetFileName(path);
        if (!await Confirm(Loc.Current["scripts.title"], Loc.Current.Format("scripts.confirm", ("name", name)))) return;
        if (remember) Workspaces.Scripts.Add(path);
        Notify(NotificationLevel.Info, Loc.Current.Format("scripts.running", ("name", name)));
        List<string> saves = [];
        var host = NewScriptHost(name, saves);
        // The script holds the data lock and waits for the UI thread when it asks something, so nothing on the window may take that lock meanwhile.
        // Only the progress overlay stays live: its Cancel button (or Escape) stops the script at its next call into the library.
        using var source = _exporting = new CancellationTokenSource();
        (_exportName, _exportDone, _exportTotal) = (name, 0, 0);
        SetBlocked(true);
        ShowProgress();
        try
        {
            var error = await ScriptRunner.RunAsync(workspace, path,
                text => Avalonia.Threading.Dispatcher.UIThread.Post(() => Notify(NotificationLevel.Info, text)),
                text => Avalonia.Threading.Dispatcher.UIThread.Post(() => Notify(NotificationLevel.Warning, text)),
                new ScriptOptions(host, AllowUnsaved: true), source.Token);
            foreach (var saved in saves) await Pick.DeliverAsync(saved);
            if (error is not null && source.IsCancellationRequested) Notify(NotificationLevel.Warning, Loc.Current.Format("scripts.cancelled", ("name", name)));
            else if (error is not null) Notify(NotificationLevel.Error, Loc.Current.Format("scripts.failed", ("name", name), ("reason", error)));
            else if (host.FinishedMessage) Notify(NotificationLevel.Info, Loc.Current.Format("scripts.done", ("name", name)));
            if (host.Selections.Count > 0 && UsageSearch.TypeKeyOf(host.Selections[^1]) is { } type) OpenEntry(ResourceTypes.KeyOf(type, ResourceTypes.NameOf(host.Selections[^1])));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or OperationCanceledException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("scripts.failed", ("name", name), ("reason", e.Message)));
        }
        finally
        {
            SetBlocked(false);
            _exporting = null;
            _exportName = null;
            Progress.IsVisible = false;
        }
    }

    private bool _blocked;

    // Everything but the progress overlay and the toasts stops taking input while a script runs (see RunScriptAsync).
    private void SetBlocked(bool on)
    {
        _blocked = on;
        foreach (var part in new Avalonia.Controls.Control[] { TabButtons, MainMenu, StatusBar, Start, WorkArea, SettingsHost }) part.IsEnabled = !on;
    }

    // The script runs on a pool thread and holds the write lock, so a prompt is shown on the UI thread and the script waits for the answer. The answer never touches the data.
    private ScriptHost NewScriptHost(string name, List<string> saves)
    {
        // Runs on the script thread, never on the UI thread, so waiting for the UI thread cannot deadlock.
        static T OnUi<T>(Func<Task<T>> work) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(work).GetAwaiter().GetResult();
        return new ScriptHost
        {
            Question = text => OnUi(() => Confirm(Loc.Current["scripts.title"], text)),
            Input = (title, label, current, multiline) => OnUi(() => ProjectDialogs.AskTextAsync(this, title, label, current, multiline)),
            ChooseDirectory = () => OnUi(() => PickFolderAsync(Loc.Current["scripts.pickFolder"])),
            LoadFile = (extension, _) => OnUi(() => PickPatchFile(Loc.Current["scripts.pickFile"], false, extension.Length > 0 ? extension : null)),
            SaveFile = (extension, _) =>
            {
                var picked = OnUi(() => PickPatchFile(Loc.Current["scripts.pickSave"], true, extension.Length > 0 ? extension : null));
                if (picked is not null) saves.Add(picked);
                return picked;
            },
            Progress = (label, status, value, maximum) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _exportName = label ?? _exportName ?? name;
                (_exportDone, _exportTotal) = (value, (int)Math.Max(maximum, 0));
                ShowProgress();
            }),
        };
    }
}
