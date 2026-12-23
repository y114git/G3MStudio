using Avalonia.Controls;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Settings;

namespace G3MStudio;

public partial class MainWindow
{
    /// <summary>Asks for a name, adds an empty resource and opens it.</summary>
    public void NewResource(string type)
    {
        if (Workspaces.Current is not { } workspace || !ResourceListCommand.Creatable.Contains(type)) return;
        var label = Loc.Current["explorer.typeOne." + type];
        if (!ResourceListCommand.CanHold(workspace.Data, type))
        {
            Notify(NotificationLevel.Info, Loc.Current.Format("explorer.noSection", ("type", label)));
            return;
        }

        var dialog = new RenameWindow("", name => CreateResource(workspace, type, name), Loc.Current.Format("explorer.newTitle", ("type", label)), Loc.Current.Format("explorer.newLabel", ("type", label)), Loc.Current["explorer.newOk"],
            type == "scripts" && ScriptCalls.HasFunctions(workspace.Data) ? new RenameOptions(ExtraText: Loc.Current["settings.newScriptGlobal"], ExtraValue: Workspaces.Settings.Current.NewScriptGlobal, SetExtra: on => Workspaces.Settings.Update(x => x with { NewScriptGlobal = on }, notify: false)) : null);
        AskNameAsync(dialog).Forget();
    }

    private string? _unusualName;

    // An unusual name is warned about once in the dialog; the same name sent again, or the setting that allows risky actions, goes through.
    private bool ForceUnusualName(string name)
    {
        var choice = RiskPolicy.Of(Workspaces.Settings.Current);
        return choice == RiskChoice.Allow || choice == RiskChoice.Ask && _unusualName == name;
    }

    private string UnusualNameReply(UnusualNameException e, string name)
    {
        if (RiskPolicy.Of(Workspaces.Settings.Current) == RiskChoice.Refuse) return e.Message;
        _unusualName = name;
        return Loc.Current.Format(e.Taken ? "explorer.nameTaken" : "explorer.nameUnusual", ("name", name));
    }

    // The warning about an unusual name belongs to one dialog: a later dialog starts with a clean slate.
    private async Task AskNameAsync(RenameWindow dialog)
    {
        try
        {
            await dialog.AskAsync(this);
        }
        finally
        {
            _unusualName = null;
        }
    }

    /// <summary>Makes the resource; with <paramref name="audio"/> (a new sound) the audio goes in with it as the same undoable step. Returns the reason it was refused, or null.</summary>
    internal string? CreateResource(Workspace workspace, string type, string name, byte[]? audio = null)
    {
        if (!ResourceListCommand.CanHold(workspace.Data, type)) return Loc.Current.Format("explorer.noSection", ("type", Loc.Current["explorer.typeOne." + type]));
        try
        {
            var make = ResourceTemplates.New(workspace.Data, type, name, ForceUnusualName(name), type == "scripts" && Workspaces.Settings.Current.NewScriptGlobal);
            if (!workspace.Edit(audio is null ? make : new GroupCommand([make, new ReplaceAudioCommand(name, audio, changeKind: true)]))) return Queued();
        }
        catch (UnusualNameException e)
        {
            return UnusualNameReply(e, name);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }

        _unusualName = null;
        var key = ResourceTypes.KeyOf(type, name);
        Explorer.Select(key, flash: true);
        Docking.OpenTab("resource", key, false);
        return null;
    }

    // The edit waits while the file is saved or exported, so there is nothing to select or open yet.
    private string? Queued()
    {
        _unusualName = null;
        Notify(NotificationLevel.Info, Loc.Current["app.editQueued"]);
        return null;
    }

    /// <summary>Asks for a name and copies the selected object or script; the copy opens when it is made.</summary>
    public void DuplicateResource()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (Explorer.SelectedKeys.Count > 1)
        {
            DuplicateMany(workspace, BulkResources.Split(Explorer.SelectedKeys));
            return;
        }

        var key = Explorer.SelectedKey ?? (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null);
        if (key is null || ResourceTypes.SplitKey(key) is not var (type, name) || !ResourceDuplicate.All.Contains(type)) return;
        _ = AskNameAsync(new RenameWindow("", copy => CopyResource(workspace, type, name, copy), Loc.Current.Format("explorer.duplicateTitle", ("name", workspace.Nicknames.Both(type, name))), Loc.Current["explorer.duplicateLabel"], Loc.Current["explorer.newOk"]));
    }

    private string? CopyResource(Workspace workspace, string type, string name, string copy)
    {
        try
        {
            // A name that is taken or not valid is refused before anything changes.
            ResourceDuplicate.CheckCopyName(copy, ForceUnusualName(copy));
            using (workspace.Lock.Read()) ResourceDuplicate.CheckCopyFree(workspace.Data, type, copy);
            if (!workspace.Edit(ResourceDuplicate.Build(type, name, copy))) return Queued();
        }
        catch (UnusualNameException e)
        {
            return UnusualNameReply(e, copy);
        }
        catch (Exception e) when (e is InvalidOperationException or CodeCompileException)
        {
            return e.Message;
        }

        _unusualName = null;
        var key = ResourceTypes.KeyOf(type, copy);
        Explorer.Select(key, flash: true);
        Docking.OpenTab("resource", key, false);
        return null;
    }

    public void MoveResourceUp() => MoveResource(-1);

    public void MoveResourceDown() => MoveResource(1);

    public void MoveResourceTop() => MoveResource(0, ResourceMoveCommand.Top);

    public void MoveResourceBottom() => MoveResource(0, ResourceMoveCommand.Bottom);

    private void MoveResource(int by, string to = "")
    {
        if (Workspaces.Current is not { } workspace) return;
        var key = Explorer.SelectedKey ?? (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null);
        if (key is null || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        MoveResourceAsync(workspace, type, name, by, to).Forget();
    }

    private bool _moving; // a move scans the code and asks first: a second move in that time is dropped, so each one is checked against the order it changes

    /// <summary>
    /// Moves a resource in its list as one undo step. The IDs of the resources it passes change, so it asks first, and it refuses while code holds a number that stands for one of them
    /// (that number would then mean another resource). False when nothing moved.
    /// </summary>
    public async Task<bool> MoveResourceAsync(Workspace workspace, string type, string name, int by, string to = "")
    {
        if (_moving) return false;
        _moving = true;
        try
        {
            // Text typed in a code tab is applied first, so the scan reads it. While the file is being saved the move would wait in the queue behind edits the scan never saw.
            bool Ready()
            {
                if (!ApplyCodeEditors()) return false;
                if (!workspace.History.Frozen) return true;
                Notify(NotificationLevel.Warning, Loc.Current.Format("explorer.moveBusy", ("name", workspace.Nicknames.Both(type, name))));
                return false;
            }

            // An edit made while the code was scanned or the question was open can change what the move passes: then it is checked again.
            int version;
            do
            {
                if (!Ready()) return false;
                version = workspace.History.Version;
                IReadOnlyList<string> affected;
                using (workspace.Lock.Read()) affected = ResourceMoveCommand.Affected(workspace.Data, type, name, by, to);
                if (affected.Count == 0) return false;
                var (uses, unread) = await AssetNumbersApply.FindIdUsesAsync(workspace, type, affected.ToHashSet(StringComparer.Ordinal));
                if (uses.Count > 0)
                {
                    Notify(NotificationLevel.Error, Loc.Current.Format("explorer.moveRefused", ("name", workspace.Nicknames.Both(type, name)), ("count", uses.Sum(u => u.Count)), ("entries", EntryList(workspace, [.. uses.Select(u => u.Entry)]))));
                    return false;
                }

                var text = Loc.Current.Format("explorer.moveAsk", ("name", workspace.Nicknames.Both(type, name)), ("count", affected.Count))
                    + (unread.Count > 0 ? Environment.NewLine + Loc.Current.Format("explorer.moveUnread", ("count", unread.Count), ("entries", EntryList(workspace, unread))) : "");
                if (!await Confirm(Prompts.MoveResource, Loc.Current["explorer.moveTitle"], text, "common.move")) return false;
                if (!ReferenceEquals(Workspaces.Current, workspace) || !Ready()) return false; // the file was closed meanwhile, or is being saved
            }
            while (workspace.History.Version != version);

            ResourceMoveCommand command = to.Length > 0 ? ResourceMoveCommand.To(type, name, to) : new(type, name, by);
            workspace.Edit(command);
            return true;
        }
        finally
        {
            _moving = false;
        }
    }

    private static string EntryList(Workspace workspace, IReadOnlyList<string> entries) =>
        string.Join(", ", entries.Take(3).Select(workspace.Nicknames.CodeLabel)) + (entries.Count > 3 ? $" (+{entries.Count - 3})" : "");

    /// <summary>Deletes every selected resource as one undo step, after one question that lists what uses them.</summary>
    private async Task DeleteManyAsync(Workspace workspace, IReadOnlyList<(string Type, string Name)> items)
    {
        using (workspace.Lock.Read()) items = BulkResources.WithoutInner(workspace.Data, items);
        var chosen = items.ToHashSet();
        var used = new List<(string Type, string Name, bool Used)>();
        var places = new List<string>();
        // shortcut: one reference index per resource (about 160 ms each on a large game); share one index when selections of hundreds matter.
        foreach (var (type, name) in items)
        {
            var outside = (await UsageSearch.FindAsync(workspace, type, name)).Where(h => h.OwnerType is null || !chosen.Contains((h.OwnerType, h.OwnerName))).ToList();
            used.Add((type, name, outside.Count > 0));
            places.AddRange(outside.Select(h => $"  {workspace.Nicknames.Both(type, name)} < {h.OwnerType} {workspace.Nicknames.OwnerLabel(h.OwnerType, h.OwnerName)}: {h.Where}"));
        }

        var list = string.Join(Environment.NewLine, items.Take(8).Select(i => "  " + workspace.Nicknames.Both(i.Type, i.Name))) + (items.Count > 8 ? Environment.NewLine + $"  ... +{items.Count - 8}" : "");
        var uses = places.Count == 0 ? "" : Environment.NewLine + Loc.Current.Format("explorer.deleteManyUses", ("count", places.Count), ("places", string.Join(Environment.NewLine, places.Take(8)) + (places.Count > 8 ? Environment.NewLine + $"  ... +{places.Count - 8}" : "")));
        if (!await Confirm(Prompts.DeleteMany, Loc.Current.Format("explorer.deleteManyTitle", ("count", items.Count)), Loc.Current.Format("explorer.deleteMany", ("count", items.Count), ("names", list)) + uses, "common.delete")) return;
        if (!await EditOrForceAsync(workspace, keep => BulkResources.Delete(used, keep), string.Join(", ", items.Take(3).Select(i => i.Name)))) return;

        foreach (var tab in Docking.Tabs.Tabs.Where(t => ResourceTypes.SplitKey(t.Key ?? "") is var (type, name) && chosen.Contains((type, name))).ToList()) Docking.CloseTab(tab.Id, true);
        // The folder, collection and tag entries stay: rows skip keys that do not exist, and undoing the delete brings the membership back.
    }

    /// <summary>Copies every selected resource as one undo step; the copies are named name_copy.</summary>
    private void DuplicateMany(Workspace workspace, IReadOnlyList<(string Type, string Name)> items)
    {
        try
        {
            EditCommand command;
            IReadOnlyList<string> keys;
            using (workspace.Lock.Read()) command = BulkResources.Duplicate(workspace.Data, items, out keys);
            if (keys.Count == 0) return;
            if (!workspace.Edit(command)) Queued();
            else
            {
                Notify(NotificationLevel.Info, Loc.Current.Format("explorer.duplicatedMany", ("count", keys.Count)));
                Explorer.Select(keys[^1], flash: MotionPolicy.FlashesItem(keys.Count));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or CodeCompileException)
        {
            Notify(NotificationLevel.Error, e.Message);
        }
    }

    public void DeleteResource()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (Explorer.SelectedKeys.Count == 0 && Explorer.SelectedRow is { Kind: ExplorerRowKind.Folder or ExplorerRowKind.Collection } box)
        {
            DeleteContainerAsync(box).Forget();
            return;
        }

        if (Explorer.SelectedKeys.Count > 1)
        {
            DeleteManyAsync(workspace, [.. BulkResources.Split(Explorer.SelectedKeys).Where(i => ResourceListCommand.Deletable.Contains(i.Type))]).Forget();
            return;
        }

        var key = Explorer.SelectedKey ?? (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null);
        if (key is null || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        if (type == "functions") DeleteFunctionAsync(workspace, name).Forget();
        else if (type == "variables") DeleteVariableAsync(workspace, name).Forget();
        else if (ResourceListCommand.Deletable.Contains(type)) DeleteAsync(workspace, key, type, name).Forget();
    }

    private async Task DeleteAsync(Workspace workspace, string key, string type, string name)
    {
        var target = ResourceTypes.Find(workspace.Data, key);
        if (target is null) return;
        if (target is GameMakerScript { Code: { ParentEntry: not null, Name.Content: { } function } })
        {
            await DeleteFunctionAsync(workspace, function);
            return;
        }

        var hits = await UsageSearch.FindAsync(workspace, type, name);
        var places = string.Join(Environment.NewLine, hits.Take(8).Select(h => $"  {h.OwnerType} {workspace.Nicknames.OwnerLabel(h.OwnerType, h.OwnerName)}: {h.Where}")) + (hits.Count > 8 ? Environment.NewLine + $"  ... +{hits.Count - 8}" : "");
        var shown = workspace.Nicknames.Both(type, name);
        // A resource in use is deleted only after the owner has seen where it is used and what will change; the command clears or removes those uses first.
        var question = hits.Count == 0
            ? (Loc.Current.Format("explorer.deleteTitle", ("name", shown)), Loc.Current.Format("explorer.deleteBody", ("name", shown)))
            : (Loc.Current.Format("explorer.deleteUsedTitle", ("name", shown)), Loc.Current.Format("explorer.deleteUsed", ("name", shown), ("count", hits.Count), ("places", places)));
        if (!await Confirm(Prompts.DeleteResource, question.Item1, question.Item2, "common.delete")) return;
        if (!await EditOrForceAsync(workspace, keep => hits.Count == 0 ? new ResourceListCommand(type, ResourceListCommand.Delete, name, keep) : new GroupCommand([new ClearReferencesCommand(type, name, keep), new ResourceListCommand(type, ResourceListCommand.Delete, name, keep)]), name)) return;

        foreach (var tab in Docking.Tabs.Tabs.Where(t => t.Key == key).ToList()) Docking.CloseTab(tab.Id, true);
    }

    /// <summary>The right-click menu of the Explorer: the commands that act on the entry, and New on a type heading.</summary>
    private void ShowExplorerMenu(ExplorerRow row, Control anchor)
    {
        if (Workspaces.Current is null) return;
        var menu = new ContextMenu();
        MenuItem Item(string id) => RegistryItem(id);
        if (row.IsItem && Explorer.SelectedKeys.Count > 1)
        {
            // Several selected: only the commands that work on all of them. Delete ends the organize group: a group of one would stand alone.
            menu.Items.Add(Item("file.exportSelection"));
            menu.Items.Add(Item("file.import")); // beside Export, so the way back in is found where the way out was
            menu.Items.Add(Item("file.importFromData"));
            if (YyKeys().Count > 0) menu.Items.Add(Item("file.exportYy"));
            menu.Items.Add(Item("edit.duplicate"));
            menu.Items.Add(Item("edit.copyToOtherFile"));
            menu.Items.Add(new Separator());
            foreach (var id in OrganizeBulk) menu.Items.Add(Item(id));
            if (Explorer.ParentOf(row) is { } holder && IsContainer(holder)) menu.Items.Add(Item("organize.removeFromGroup"));
            menu.Items.Add(Item("edit.delete"));
        }
        else if (row.IsItem)
        {
            foreach (var entry in ResourceMenuFor(ResourceTypes.KeyOf(row.Key, row.Text))) menu.Items.Add(entry);
            menu.Items.Add(Item("file.exportSelection"));
            menu.Items.Add(Item("file.import"));
            menu.Items.Add(Item("file.importFromData"));
            if (YyExport.Types.Contains(row.Key)) menu.Items.Add(Item("file.exportYy"));
            menu.Items.Add(new Separator());
            foreach (var id in OrganizeSingle) menu.Items.Add(Item(id));
            if (Explorer.ParentOf(row) is { } owner && IsContainer(owner)) menu.Items.Add(Item("organize.removeFromGroup"));
            // Move and Delete are a group of their own; a row that cannot move (a function, a variable) has Delete alone, which then ends the group above instead.
            List<MenuItem> order = [];
            if (ResourceMoveCommand.CanMove(Workspaces.Current.Data, row.Key, row.Text, -1)) order.Add(Item("edit.moveUp"));
            if (ResourceMoveCommand.CanMove(Workspaces.Current.Data, row.Key, row.Text, 1)) order.Add(Item("edit.moveDown"));
            if (ResourceMoveCommand.CanMoveTo(Workspaces.Current.Data, row.Key, row.Text, ResourceMoveCommand.Top)) order.Add(Item("edit.moveTop"));
            if (ResourceMoveCommand.CanMoveTo(Workspaces.Current.Data, row.Key, row.Text, ResourceMoveCommand.Bottom)) order.Add(Item("edit.moveBottom"));
            if (order.Count > 0) menu.Items.Add(new Separator());
            foreach (var item in order) menu.Items.Add(item);
            if (ResourceListCommand.Deletable.Contains(row.Key) || ResourceListCommand.IsTableEntry(row.Key)) menu.Items.Add(Item("edit.delete"));
        }

        if (IsContainer(row)) AddContainerMenu(menu, row);
        if (row.Kind == ExplorerRowKind.Type && row.Key == ExplorerModel.QuickFolders)
        {
            menu.Items.Add(Item("organize.newFolder"));
            if (_cut.Count > 0) menu.Items.Add(Item("organize.pasteIntoFolder"));
        }

        if (row.IsItem && _cut.Count > 0 && PasteTarget(out _)) menu.Items.Add(Item("organize.pasteIntoFolder"));

        if (row.Kind == ExplorerRowKind.Type && row.Key == ExplorerModel.QuickRecent)
        {
            var recent = new MenuItem { Header = Loc.Current["organize.openFolderMenu"] };
            recent.Click += (_, _) => Explorer.Model.Scope = ExplorerModel.QuickRecent;
            menu.Items.Add(recent);
        }

        if (row.Kind == ExplorerRowKind.Search)
        {
            var open = new MenuItem { Header = Loc.Current["organize.openFolderMenu"] };
            open.Click += (_, _) => Explorer.Model.Scope = ExplorerModel.SearchPrefix + row.Text;
            menu.Items.Add(open);
            var remove = new MenuItem { Header = Loc.Current["explorer.removeSearch"] };
            remove.Click += (_, _) => EditQuick(q => q.RemoveSearch(row.Text));
            menu.Items.Add(remove);
        }

        if (ResourceListCommand.Creatable.Contains(row.Key))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(Item("file.new." + row.Key));
            if (row.Key == "sounds")
            {
                menu.Items.Add(Item("edit.generateSound"));
                menu.Items.Add(Item("edit.recordSound"));
            }
        }

        AddTypeMenu(menu, row);
        if (menu.Items.Count > 0) menu.Open(anchor);
    }
}
