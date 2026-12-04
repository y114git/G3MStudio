using G3MLib.Modding.Integrity;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Tools that check and repair the links inside the data file.</summary>
public sealed partial class MainWindow
{
    public void CheckData() => CheckDataAsync().Forget();

    public void RepairData() => RepairDataAsync().Forget();

    /// <summary>Looks for broken links without changing anything and lists each problem in the Problems panel; a problem that names a resource opens it.</summary>
    public async Task CheckDataAsync()
    {
        if (Workspaces.Current is not { } workspace || !ApplyCodeEditors()) return;
        await RunPatchAsync("integrity.checking", async token =>
        {
            var issues = await Task.Run(() =>
            {
                using (workspace.Lock.Read()) return DataIntegrityService.ValidateOnly(workspace.Data).Issues;
            }, token);
            var found = ShowIntegrity(workspace, IntegrityProblems.From(issues));
            return (true, found == 0 ? Loc.Current["integrity.clean"] : Loc.Current.Format("integrity.found", ("count", found)));
        });
    }

    /// <summary>Repairs the data file as one undoable edit, after telling what it changes. What the repair could not fix goes to the Problems panel.</summary>
    public async Task RepairDataAsync()
    {
        if (Workspaces.Current is not { } workspace || !ApplyCodeEditors()) return;
        if (!await Confirm(Loc.Current["integrity.title"], Loc.Current["integrity.confirm"])) return;
        await RunPatchAsync("integrity.repairing", async _ =>
        {
            var command = new RepairDataCommand();
            try
            {
                await workspace.EditInBackground(command);
            }
            catch (NothingToRepairException)
            {
                ShowIntegrity(workspace, IntegrityProblems.From(command.Remaining));
                return (true, Loc.Current["integrity.nothing"]);
            }

            var left = ShowIntegrity(workspace, IntegrityProblems.From(command.Remaining));
            var fixes = command.Repairs.Count;
            return (true, left == 0 ? Loc.Current.Format("integrity.done", ("count", fixes)) : Loc.Current.Format("integrity.doneLeft", ("count", fixes), ("left", left)));
        });
    }

    /// <summary>
    /// Settings > Files: the problems found before Save or Save As go to the Problems panel, and the save goes on only when the user says so.
    /// A check that fails itself does not stop the save: the save reads the written file back anyway.
    /// </summary>
    private async Task<bool> CheckBeforeSaveAsync(Workspace workspace)
    {
        // A second Save while the check or its question is open does not start another one
        if (_checkingBeforeSave) return false;
        _checkingBeforeSave = true;
        try
        {
            return await CheckBeforeSaveCoreAsync(workspace);
        }
        finally
        {
            _checkingBeforeSave = false;
        }
    }

    private bool _checkingBeforeSave;

    private async Task<bool> CheckBeforeSaveCoreAsync(Workspace workspace)
    {
        IReadOnlyList<IntegrityIssue> issues;
        try
        {
            issues = await Task.Run(() =>
            {
                using (workspace.Lock.Read()) return DataIntegrityService.ValidateOnly(workspace.Data).Issues;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            FailureReport.Report(e, "save-check", FailureReport.FileTags(workspace.Path, workspace.Data));
            return true;
        }

        var found = ShowIntegrity(workspace, IntegrityProblems.From(issues));
        return found == 0 || await Confirm(Loc.Current["integrity.beforeSaveTitle"], Loc.Current.Format("integrity.beforeSave", ("count", found)));
    }

    private int ShowIntegrity(Workspace workspace, IReadOnlyList<Problem> rows)
    {
        workspace.Problems.SetRaw(IntegrityProblems.Key, rows);
        if (rows.Count > 0) Docking.ShowPanel("Problems");
        return rows.Count;
    }
}
