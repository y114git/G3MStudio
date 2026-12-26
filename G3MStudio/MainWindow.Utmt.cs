using G3MLib.Modding.Resources;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Project > Open Project (and a dropped folder) with a UndertaleModTool project: converts it into a G3MStudio project, or keeps working with it as it is.</summary>
public sealed partial class MainWindow
{
    /// <summary>Replaces the dialog that asks what to do with the project. Tests set it.</summary>
    public Func<UtmtProjectInfo, Task<UtmtImportRequest?>>? UtmtAsker { get; set; }

    /// <summary>Replaces the report dialog; true opens the new project. Tests set it.</summary>
    public Func<UtmtImportReport, Task<bool>>? UtmtReporter { get; set; }

    private static readonly Dictionary<string, string> StageKeys = new()
    {
        ["read"] = "project.utmt.stage.read",
        ["import"] = "project.utmt.stage.import",
        ["write"] = "project.utmt.stage.write",
        ["export"] = "project.utmt.stage.export",
        ["git"] = "project.utmt.stage.git",
    };

    /// <summary>Opens the UTMT project at <paramref name="path"/> (a folder or its project.json). Project > Open Project and a dropped folder reach it.</summary>
    public async Task OpenUtmtProjectAsync(string path)
    {
        // A dropped project runs without an awaiting caller, so every failure ends in a message; the expected import errors are not reported.
        try
        {
            if (UtmtProjectImporter.Detect(path) is { } main && Workspaces.Projects.FindUtmt(main) is { } known) await OpenKnownUtmtAsync(known);
            else await OpenNewUtmtAsync(path);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (e is not UtmtImportException && !IsProjectFailure(e)) FailureReport.Report(e, "utmt.import");
            Notify(NotificationLevel.Error, Loc.Current.Format("project.utmt.failed", ("reason", e.Message)));
        }
    }

    // With the original of an open UTMT project the only question is what to convert it into.
    private async Task OpenNewUtmtAsync(string path, string? original = null)
    {
        var settings = Workspaces.Settings.Current;
        var open = original is null ? settings.OpenUtmt : OpenUtmt.Convert;
        var info = UtmtProjectImporter.Inspect(path, allowEmpty: open != OpenUtmt.Convert);
        // Taken before the question, so a yes covers the scripts as they are now.
        var scripts = info.Scripts.Count > 0 ? await Task.Run(() => ProjectService.UtmtScriptHash(info.MainFile)) : null;
        var request = await (UtmtAsker?.Invoke(info) ?? ProjectDialogs.AskUtmtAsync(this, info, Workspaces.Projects.FreeFolder(info.Name), await GitService.IsInstalledAsync(), new(settings.NewProjectKind, open, original is null ? RememberUtmtChoice : null, original)));
        if (request is null) return;
        if (File.Exists(request.BaseDataFile) && await UtmtProjectImporter.CheckBaseAsync(info, request.BaseDataFile) == UtmtBaseCheck.Mismatch
            && !await Confirm(Loc.Current["project.utmt.mismatchTitle"], Loc.Current["project.utmt.mismatchAsk"])) return;
        if (request.Keep)
        {
            await KeepUtmtAsync(info.Name, request, request.RunScripts ? scripts : null);
            return;
        }

        (_exportName, _exportDone, _exportTotal) = (info.Name, 0, 0);
        using var source = _exporting = new CancellationTokenSource();
        ShowProgress();
        UtmtImportReport? report = null;
        try
        {
            var stage = new Progress<string>(s => { _exportName = $"{info.Name}: {Loc.Current[StageKeys[s]]}"; ShowProgress(); });
            report = await new UtmtProjectImporter(Workspaces.Projects).ImportAsync(request, stage, new Progress<BatchProgress>(p => { (_exportDone, _exportTotal) = (p.Done, p.Total); ShowProgress(); }), source.Token);
        }
        catch (OperationCanceledException)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.cancelled"]);
        }
        finally
        {
            _exportName = null;
            _exporting = null;
            Progress.IsVisible = false;
        }

        if (report is null) return;
        if (await (UtmtReporter?.Invoke(report) ?? ProjectDialogs.ShowUtmtReportAsync(this, report))) await OpenAsync(report.DataFile);
    }
}
