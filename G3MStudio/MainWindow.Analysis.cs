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
            Analysis = null;
            running.Dispose();
            ShowAnalysis();
        }

        if (!wanted || Analysis is not null || workspace is null) return;
        var analysis = Analysis = new CodeAnalysis(workspace, entry => _codeTabs.Values.Any(t => t.Entry == entry));
        // A late report of a check that was stopped (another file opened meanwhile) must not touch the status bar of the current one.
        analysis.ProgressChanged += () =>
        {
            if (ReferenceEquals(Analysis, analysis)) ShowAnalysis();
        };
        analysis.StartAsync().Forget();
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
