using G3MLib.Modding.Integrity;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Settings > Code > Check all code after opening a file: the background check of every code entry and of the links in the data file.</summary>
public sealed partial class MainWindow
{
    /// <summary>The check that runs for the open file, or null.</summary>
    internal CodeAnalysis? Analysis { get; private set; }

    // Runs the check for the file on show while the setting is on; another file, a closed file or the setting turned off stops it.
    private void UpdateAnalysis(Workspace? workspace)
    {
        var wanted = workspace is not null && !workspace.IsClosed && Workspaces.Settings.Current.CodeAnalyzeOnOpen;
        if (Analysis is { } running && (!wanted || running.Workspace != workspace))
        {
            running.Dispose();
            Analysis = null;
            ShowAnalysis();
        }

        if (!wanted || Analysis is not null || workspace is null) return;
        var analysis = Analysis = new CodeAnalysis(workspace, entry => _codeTabs.Values.Any(t => t.Entry == entry));
        analysis.ProgressChanged += ShowAnalysis;
        analysis.StartAsync().Forget();
#pragma warning disable CA2025 // the task only compares the check, it never uses it after Dispose
        CheckLinksAsync(workspace, analysis).Forget();
#pragma warning restore CA2025
    }

    // The links of the data file, as Tools > Check Data File finds them; the rows join the panel without opening it.
    private async Task CheckLinksAsync(Workspace workspace, CodeAnalysis analysis)
    {
        try
        {
            var issues = await workspace.ReadInBackground(data => DataIntegrityService.ValidateOnly(data).Issues, CancellationToken.None);
            if (!ReferenceEquals(Analysis, analysis) || workspace.IsClosed) return; // stopped meanwhile
            workspace.Problems.SetRaw(IntegrityProblems.Key, IntegrityProblems.From(issues));
        }
        catch (OperationCanceledException)
        {
            // the file closed meanwhile
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            FailureReport.Report(e, "analysis.links", FailureReport.FileTags(workspace.Path, workspace.Data));
        }
    }

    private void ShowAnalysis()
    {
        if (Analysis is not { IsRunning: true } analysis)
        {
            AnalysisText.IsVisible = false;
            return;
        }

        var (done, total) = analysis.Progress;
        AnalysisText.Text = Loc.Current.Format("status.analysis", ("done", done), ("total", total));
        AnalysisText.IsVisible = true;
    }
}
