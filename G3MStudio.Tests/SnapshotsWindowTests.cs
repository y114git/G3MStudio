using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

public sealed class SnapshotsWindowTests
{
    [Fact]
    public Task TheSnapshotWindowKeepsListsAndActionsInViewOnALandscapePhone() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        AppCommands.PretendMobile = true;
        UiSizing.FitScreen(960, 432);
        var userData = new UserData(dir.File("user"));
        var service = new WorkspaceService(userData, RecentFiles.Load(userData));
        try
        {
            var file = TestData.WriteSample(dir, withCode: true);
            var workspace = await service.OpenAsync(file);
            var link = await service.Projects.EnableAsync(workspace, dir.File("projects"), cancellationToken: TestContext.Current.CancellationToken);
            await link.WithSnapshotsAsync(store => link.TakeSnapshot(store, [], "Checkpoint"));
            foreach (var language in Loc.Current.Languages.Keys.ToList())
            {
                Loc.Current.SetLanguage(language);
                var window = new SnapshotsWindow(link, () => true, () => { }) { Width = 960, Height = 432 };
                try
                {
                    var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Show();
                    var lists = window.GetVisualDescendants().OfType<ListBox>().Where(c => c.Name is "SnapshotList" or "SnapshotChanges").ToList();
                    Assert.Equal(2, lists.Count);
                    var history = lists.Single(c => c.Name == "SnapshotList");
                    history.SelectionChanged += (_, _) => { if (history.SelectedItem is not null) selected.TrySetResult(); };
                    if (history.SelectedItem is not null) selected.TrySetResult();
                    await selected.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    foreach (var control in lists.Cast<Control>().Concat(window.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Name?.StartsWith("Snapshot", StringComparison.Ordinal) == true || b.Name == "Close")))
                    {
                        var at = control.TranslatePoint(default, window);
                        Assert.True(at is { } point && point.X >= 0 && point.Y >= 0 &&
                            point.X + control.Bounds.Width <= window.ClientSize.Width + 1 &&
                            point.Y + control.Bounds.Height <= window.ClientSize.Height + 1 && control.Bounds.Height > 0,
                            $"{language} {control.Name} {at} {control.Bounds.Size} in {window.ClientSize}");
                    }
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            service.Close();
            AppCommands.PretendMobile = false;
            Loc.Current.SetLanguage("en");
        }
    });

    [Fact]
    public Task UnchangedLinesOfADiffStayVisible() => HeadlessApp.Run(() =>
    {
        var rows = " same\n+new\n-old".Split('\n').Select(Mods.ModsUi.UnifiedRow).ToArray();
        var window = new Window { Content = new StackPanel { Children = { rows[0], rows[1], rows[2] } } };
        window.Show();
        Assert.All(rows, row => Assert.NotNull(row.Foreground));
        Assert.Equal(3, rows.Select(row => row.Foreground!.ToString()).Distinct().Count());
        window.Close();
        return Task.CompletedTask;
    });
}
