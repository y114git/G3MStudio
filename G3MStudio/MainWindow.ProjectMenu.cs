using Avalonia.Controls;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>The Project menu for people who know UTMT: Open Project, New Project, Close Project, recent projects, and a tip on every item that is off.</summary>
public sealed partial class MainWindow
{
    private static readonly string[] ProjectTipIds = ["project.new", "project.enable", "project.close", "project.sync", "project.options", "project.convert", "project.resolve", "project.snapshots", "project.pending", "project.moveDataFile", "project.disable"];

    public void ShowProjectSnapshots()
    {
        if (Workspaces.Current is not { Project: { IsUtmt: false } link } workspace) return;
        ShowTool(PerFile + "snapshots", () => new SnapshotsWindow(link, () => StillCurrent(workspace) && ApplyCodeEditors(), ScheduleFolderCheck));
    }

    private readonly MenuItem _recentProjectsMenu = new() { Name = "RecentProjects" };

    public void OpenProject() => OpenProjectAsync().Forget();

    /// <summary>
    /// Opens a project from its <c>.g3mproj</c> file, its folder, or a UTMT project (folder or project.json). A project the program
    /// knows opens its data file; otherwise the data file is asked for and must be the one the project was last synced with.
    /// </summary>
    public async Task OpenProjectAsync(string? given = null)
    {
        if ((given ?? await PickPatchFile(Loc.Current["project.open.pick"], false, G3MProjectService.FileExtension)) is not { } path) return;
        if (UtmtProjectImporter.Detect(path) is not null)
        {
            await OpenUtmtProjectAsync(path);
            return;
        }

        var file = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*" + G3MProjectService.FileExtension).FirstOrDefault() : path;
        if (file is null || !File.Exists(file) || !string.Equals(Path.GetExtension(file), G3MProjectService.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.open.notProject", ("path", path)));
            return;
        }

        var projects = Workspaces.Projects;
        var folder = Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".";
        var name = Path.GetFileNameWithoutExtension(file);
        string? data = null;
        if (projects.Registry.Projects.FirstOrDefault(p => PathRules.Same(p.Folder, folder)) is { } known)
        {
            if (known.ArchiveSource is { } source)
            {
                projects.Registry.TakeOver(known with { Archived = false });
                await OpenAsync(source);
                return;
            }
            if (File.Exists(known.Synced.Path)) data = known.Synced.Path;
        }
        // A known data file was saved by Studio and differs from the project's base on purpose; only a file the user picks must be the one the project was made from.
        var picked = data is null;
        data ??= await PickPatchFile(Loc.Current["project.open.pickData"], false, ".win");
        if (data is null) return;
        try
        {
            var project = await G3MProjectService.OpenAsync(file);
            var identity = await DataFileIdentity.ComputeAsync(data);
            if (picked && project.BaseFile is { } recorded && (recorded.Size != identity.Size || !string.Equals(recorded.Md5, identity.Md5, StringComparison.OrdinalIgnoreCase)))
            {
                Notify(NotificationLevel.Error, Loc.Current.Format("project.open.mismatch", ("name", Path.GetFileName(data))));
                return;
            }

            var record = projects.Link(folder, name, identity);
            // A shared delta project: the picked file is the game's own; the changes go into it before it opens (an open copy of it is closed first).
            if (projects.NeedsOriginal(record))
            {
                if (Workspaces.Current is { } open && PathRules.Same(open.Path, data))
                {
                    if (open.IsDirty)
                    {
                        Notify(NotificationLevel.Error, Loc.Current["project.open.saveFirst"]);
                        return;
                    }

                    Workspaces.Close();
                }

                await projects.ApplyDeltaAsync(record);
            }
        }
        catch (Exception e) when (e is ProjectException or IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.open.failed", ("reason", e.Message)));
            return;
        }

        // The file that is already open only needs the project attached; any other file opens and finds it.
        if (Workspaces.Current is { Project: null } current && PathRules.Same(current.Path, data) && projects.Attach(current) is { } link)
        {
            FollowProject(link);
        }
        else await OpenAsync(data);
    }

    public void NewProject() => EnableProjectAsync(ask: true).Forget();

    /// <summary>The start page button: a project needs a data file, so with none open it asks for one first.</summary>
    public async Task NewProjectFromStartAsync()
    {
        if (Workspaces.Current is null) await PickAndOpenAsync();
        if (Workspaces.Current is { Project: null }) await EnableProjectAsync(ask: true);
    }

    /// <summary>Ends Project mode for the open file and keeps the project folder; Open Project (or the offer when the file opens) brings it back.</summary>
    public void CloseProject()
    {
        if (Workspaces.Current is not { Project: not null } workspace)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.none"]);
            return;
        }

        Workspaces.Projects.Disable(workspace);
        BindGit();
        UpdateTexts();
    }

    /// <summary>A closed or unregistered project beside the file that was just opened is offered, so nobody has to find it by hand; without one, the one-time offer to enable a project.</summary>
    internal async Task OfferProjectAsync(Workspace workspace)
    {
        var file = await Workspaces.Projects.FindClosedAsync(workspace);
        if (Workspaces.Current != workspace || workspace.Project is not null) return; // closed or changed while the folders were read
        if (file is not null)
            Notifications.Post(NotificationLevel.Info, Loc.Current.Format("project.found", ("name", Path.GetFileNameWithoutExtension(file))), Loc.Current["project.foundAction"], () => OpenProjectAsync(file).Forget());
        else if (Workspaces.Projects.ShouldOffer(workspace))
            Notifications.Post(NotificationLevel.Info, Loc.Current["project.offer"], Loc.Current["project.enable.action"], RunEnableProject); // a method, not a lambda: a lambda here would share its closure with the workspace of this method
    }

    internal void RefreshRecentProjects()
    {
        _recentProjectsMenu.Items.Clear();
        var records = Workspaces.Projects.Registry.Projects.Where(p => Directory.Exists(p.Folder)).Take(10).ToList();
        foreach (var record in records)
        {
            var item = new MenuItem { Header = RecentName((record.Name, record.Folder), records.Select(r => (r.Name, r.Folder))), Tag = record.Folder };
            ToolTip.SetTip(item, record.Folder);
            item.Click += (_, _) => OpenProjectAsync(record.ProjectFile).Forget();
            _recentProjectsMenu.Items.Add(item);
        }

        if (_recentProjectsMenu.Items.Count > 0) return;
        var none = new MenuItem { IsEnabled = false };
        none.Bind(MenuItem.HeaderProperty, Tr("project.recent.none"));
        _recentProjectsMenu.Items.Add(none);
    }

    /// <summary>A Project item that is off says why: no data file is open, the file already has a project, or it has none yet.</summary>
    private void RefreshProjectTips()
    {
        foreach (var id in ProjectTipIds)
        {
            if (!_menuItems.TryGetValue(id, out var item) || Registry.Find(id) is not { } command) continue;
            if (Registry.IsEnabled(command))
            {
                RefreshMenuTip(id);
                continue;
            }

            var why = !Registry.HasContext(AppCommands.WorkspaceOpen) ? "project.why.noFile" : command.When == AppCommands.ProjectOff ? "project.why.hasProject" : Registry.HasContext(AppCommands.ProjectOn) ? "project.why.notUtmt" : "project.why.noProject";
            if (id == "project.snapshots" && Registry.HasContext(AppCommands.ProjectOn)) why = "snapshots.studioOnly";
            ToolTip.SetTip(item, Loc.Current[why]);
            ToolTip.SetShowOnDisabled(item, true);
        }
    }
}
