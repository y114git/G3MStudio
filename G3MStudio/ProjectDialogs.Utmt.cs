using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using G3MStudio.Core.Projects;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>The dialogs of UTMT projects: what to do with one and where it goes, what a conversion did, and which side wins when both changed a file.</summary>
internal static partial class ProjectDialogs
{
    private static readonly Dictionary<string, string> WarningKeys = new()
    {
        ["options"] = "project.utmt.warn.options",
        ["scripts"] = "project.utmt.warn.scripts",
        ["ignoredFolders"] = "project.utmt.warn.ignoredFolders",
        ["history"] = "project.utmt.warn.history",
        ["library"] = "project.utmt.warn.library",
        ["export"] = "project.utmt.warn.export",
        ["gitMissing"] = "project.utmt.warn.gitMissing",
        ["gitFailed"] = "project.utmt.warn.gitFailed",
    };

    /// <summary>The text of one conversion warning, in the language of the program.</summary>
    public static string WarningText(UtmtWarning warning) => Loc.Current.Format(WarningKeys[warning.Key], ("detail", warning.Detail));

    /// <summary>What the open question starts with: the remembered kind, which kinds are offered, who keeps a new default (null: nobody), and the original data file when it is known.</summary>
    internal sealed record UtmtDefaults(ProjectKind Kind = ProjectKind.Ask, OpenUtmt Open = OpenUtmt.Ask, Action<ProjectKind>? Remember = null, string? Original = null)
    {
        // A UTMT project is a change set: a project of only the changes keeps it that way, so that is the choice when none is remembered.
        public KindChoice Picker()
        {
            var choice = Open switch
            {
                OpenUtmt.Keep => KindPicker(Kind, ProjectKind.Utmt),
                OpenUtmt.Convert => KindPicker(Kind, ProjectKind.Delta, ProjectKind.Full),
                _ => KindPicker(Kind is ProjectKind.Utmt ? ProjectKind.Ask : Kind, ProjectKind.Delta, ProjectKind.Full, ProjectKind.Utmt),
            };
            choice.View.IsVisible = Open != OpenUtmt.Keep;
            choice.Remember.IsVisible = Remember is not null;
            choice.Remember.IsChecked = Remember is not null && Kind != ProjectKind.Ask && Open != OpenUtmt.Ask;
            return choice;
        }
    }

    /// <summary>
    /// Asks for the original data file, the kind of project to continue with, and the new project folder (or, for a project that stays a UTMT project, the data file to write).
    /// Null when cancelled.
    /// </summary>
    internal static async Task<UtmtImportRequest?> AskUtmtAsync(Window owner, UtmtProjectInfo info, string suggestedFolder, bool gitInstalled, UtmtDefaults? defaults = null)
    {
        defaults ??= new();
        var window = Shell("project.utmt.title", 620);
        var dataCaption = new TextBlock { Text = Loc.Current["project.utmt.dataFile"] };
        var data = new TextBox { Name = "DataFile", Text = defaults.Original, MinWidth = 300 }.LabeledBy(dataCaption);
        var folderCaption = new TextBlock { Text = Loc.Current["project.utmt.destination"] };
        var folder = new TextBox { Name = "Destination", Text = suggestedFolder, MinWidth = 300 }.LabeledBy(folderCaption);
        var outputCaption = new TextBlock { Text = Loc.Current["project.utmt.output"], TextWrapping = TextWrapping.Wrap };
        var output = new TextBox { Name = "Output", MinWidth = 300 }.LabeledBy(outputCaption);
        var git = new CheckBox { Name = "Git", Content = Loc.Current["project.utmt.git"], IsChecked = gitInstalled, IsEnabled = gitInstalled };
        var scripts = new CheckBox { Name = "Scripts", Content = Loc.Current.Format("project.utmt.scripts", ("detail", string.Join(", ", info.Scripts))), IsChecked = false, IsVisible = info.Scripts.Count > 0 };
        var choice = defaults.Picker();
        var error = new TextBlock { Name = "Error", TextWrapping = TextWrapping.Wrap, Foreground = (IBrush?)Application.Current?.FindResource("Danger") }.HideWhenEmpty();
        UtmtImportRequest? answer = null;

        var dataRow = BrowseRow(window, "BrowseData", data, async () =>
        {
            var files = await Pick.FilesAsync(window.StorageProvider, new FilePickerOpenOptions { Title = Loc.Current["project.utmt.pickData"] });
            return files is [{ } file, ..] ? file.TryGetLocalPath() : null;
        });
        var folderRow = BrowseRow(window, "BrowseFolder", folder, () => PickFolderAsync(window, "project.utmt.pickFolder"));
        var outputRow = BrowseRow(window, "BrowseOutput", output, async () => await PickFolderAsync(window, "project.utmt.pickOutput") is { } place ? Path.Combine(place, DataName()) : null);
        var convert = Btn(window, "project.utmt.convert", "Ok", () =>
        {
            var keep = choice.Kind == ProjectKind.Utmt;
            var target = keep ? output : folder;
            var (source, place) = (data.Text?.Trim() ?? "", target.Text?.Trim() ?? "");
            Control? wrong = source.Length == 0 ? data : place.Length == 0 ? target : info.Scripts.Count > 0 && scripts.IsChecked != true ? scripts : null;
            if (wrong is not null)
            {
                error.Text = wrong != scripts ? Loc.Current[keep ? "project.utmt.needOutput" : "project.utmt.needFields"]
                    : keep ? Loc.Current["utmtText.consent"] : Loc.Current.Format("utmtText.runsScripts", ("scripts", string.Join(", ", info.Scripts)));
                Motion.Shake(wrong);
                return;
            }

            answer = new UtmtImportRequest(info.MainFile, source, place, !keep && git.IsChecked == true, scripts.IsChecked == true, choice.Kind == ProjectKind.Delta, keep);
            if (choice.Remember.IsChecked == true) defaults.Remember?.Invoke(choice.Kind);
            window.Close();
        });
        string DataName() => Path.GetFileName(data.Text?.Trim()) is { Length: > 0 } name ? name : "data.win";
        string? suggested = null;
        void Suggest()
        {
            if (!string.IsNullOrWhiteSpace(output.Text) && output.Text != suggested) return; // typed by the user
            output.Text = suggested = Path.Combine(suggestedFolder, DataName());
        }

        void Refresh(ProjectKind chosen)
        {
            var keep = chosen == ProjectKind.Utmt;
            folderCaption.IsVisible = folderRow.IsVisible = git.IsVisible = !keep;
            outputCaption.IsVisible = outputRow.IsVisible = keep;
            convert.Content = Loc.Current[keep ? "project.utmt.keep" : "project.utmt.convert"];
            error.Text = "";
        }

        data.TextChanged += (_, _) => Suggest();
        // The option before it is still on when a new one reports itself, so the kind comes from the event.
        foreach (var (chosen, option) in choice.Options) option.IsCheckedChanged += (_, _) => { if (option.IsChecked == true) Refresh(chosen); };
        Suggest();
        Refresh(choice.Kind);
        Frame(window, new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Loc.Current["project.utmt.intro"], TextWrapping = TextWrapping.Wrap },
                new TextBlock { Name = "ProjectLine", Text = Loc.Current.Format("project.utmt.project", ("name", info.Name), ("count", info.Total)), TextWrapping = TextWrapping.Wrap },
                dataCaption,
                dataRow,
                choice.View,
                folderCaption,
                folderRow,
                git,
                outputCaption,
                outputRow,
                scripts,
                error,
                Buttons(convert, Btn(window, "common.cancel", "Cancel", window.Close)),
            },
        }, DialogFrame.Snapshot([data, folder, output, git, scripts, .. choice.Fields]));
        await window.ShowDialog(owner);
        return answer;
    }

    private static async Task<string?> PickFolderAsync(Window window, string titleKey) =>
        await Pick.FoldersAsync(window.StorageProvider, new FolderPickerOpenOptions { Title = Loc.Current[titleKey] }) is [{ } picked, ..] ? Pick.FolderPath(picked) : null;

    private static DockPanel BrowseRow(Window window, string name, TextBox target, Func<Task<string?>> pick)
    {
        var button = Btn(window, "project.utmt.browse", name, async () =>
        {
            if (await pick() is { } picked) target.Text = picked;
        });
        DockPanel.SetDock(button, Avalonia.Controls.Dock.Right);
        button.Margin = new Thickness(8, 0, 0, 0);
        return new DockPanel { LastChildFill = true, Children = { button, target } };
    }

    /// <summary>Files changed here and outside: true writes the version of the program over them, false takes the folder's, null decides later.</summary>
    public static async Task<bool?> AskUtmtConflictAsync(Window owner, IReadOnlyCollection<string> files)
    {
        var window = Shell("project.conflicts.title", 560);
        bool? answer = null;
        Frame(window, new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Loc.Current["project.utmt.conflict"], TextWrapping = TextWrapping.Wrap },
                new TextBlock { Name = "Files", Text = Shorten(files), TextWrapping = TextWrapping.Wrap },
                Buttons(
                    Btn(window, "project.utmt.takeFolder", "TakeFolder", () => { answer = false; window.Close(); }),
                    Btn(window, "project.utmt.keepMine", "KeepMine", () => { answer = true; window.Close(); }),
                    Btn(window, "project.external.later", "Cancel", window.Close)),
            },
        });
        await window.ShowDialog(owner);
        return answer;
    }

    /// <summary>One line each, and how many were left out.</summary>
    internal static string Shorten(IReadOnlyCollection<string> names)
    {
        var lines = names.Order(StringComparer.OrdinalIgnoreCase).Take(12);
        return string.Join(Environment.NewLine, names.Count > 12 ? lines.Append(Loc.Current.Format("project.utmt.more", ("count", names.Count - 12))) : lines);
    }

    /// <summary>The result of a conversion: what was written, the warnings, and the counts. True when the user wants the project opened.</summary>
    public static async Task<bool> ShowUtmtReportAsync(Window owner, UtmtImportReport report)
    {
        var window = Shell("project.utmt.report.title", 620);
        var open = false;
        var git = Loc.Current[report.Git switch { UtmtGitState.Initialized => "project.utmt.report.gitInitialized", UtmtGitState.Existing => "project.utmt.report.gitExisting", _ => "project.utmt.report.gitNone" }];
        var warnings = new StackPanel { Name = "Warnings", Spacing = 6 };
        foreach (var warning in report.Warnings) warnings.Children.Add(new TextBlock { Text = WarningText(warning), TextWrapping = TextWrapping.Wrap });
        if (report.Warnings.Count == 0) warnings.Children.Add(new TextBlock { Name = "NoWarnings", Text = Loc.Current["project.utmt.report.none"], TextWrapping = TextWrapping.Wrap });
        var counts = string.Join(Environment.NewLine, report.Info.Resources.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key}: {r.Value}")
            .Append(report.ProjectFile).Append(report.DataFile));
        var details = new Expander
        {
            Name = "Details",
            Header = Loc.Current["project.utmt.report.details"],
            Content = new TextBox { Name = "DetailsText", Text = counts, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 200 },
        };
        Frame(window, new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Name = "Summary", Text = Loc.Current.Format("project.utmt.report.summary", ("count", report.Resources), ("folder", report.ProjectFolder), ("file", report.DataFile)), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Name = "GitLine", Text = git, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.Current["project.utmt.report.warnings"], FontWeight = FontWeight.SemiBold },
                warnings,
                details,
                Buttons(Btn(window, "project.utmt.report.open", "Ok", () => { open = true; window.Close(); }), Btn(window, "project.utmt.report.close", "Cancel", window.Close)),
            },
        });
        await window.ShowDialog(owner);
        return open;
    }
}
