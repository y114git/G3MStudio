using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Settings;

public sealed partial class SettingsPage
{
    private ComboBox Modes<T>(string name, T[] values, string[] keys, T current, Func<AppSettings, T, AppSettings> apply) where T : struct, Enum
    {
        var box = new ComboBox { Name = name, ItemsSource = keys.Select(k => Loc.Current[k]).ToList(), SelectedIndex = Array.IndexOf(values, current), MinWidth = Wide(15) };
        box.SelectionChanged += (_, _) => { if (!_building && box.SelectedIndex >= 0) _store.Update(x => apply(x, values[box.SelectedIndex])); };
        return box;
    }

    private Control[] ProjectsSection(AppSettings s)
    {
        CheckBox Check(string name, string key, bool value, Func<AppSettings, bool, AppSettings> apply)
        {
            var box = new CheckBox { Name = name, Tag = Loc.Current[key], Content = Loc.Current[key], IsChecked = value };
            box.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => apply(x, box.IsChecked == true)); };
            return box;
        }

        return
        [
            Heading("settings.projects"),
            Row("settings.projectKind", Modes("NewProjectKind", [ProjectKind.Ask, ProjectKind.Full, ProjectKind.Delta, ProjectKind.Utmt], ["settings.projectKindAsk", "project.kind.full", "project.kind.delta", "project.kind.utmt"], s.NewProjectKind, (x, k) => x with { NewProjectKind = k })),
            Row("settings.autosave", Triggers("AutoSave", s.Project.AutoSave, (x, t) => x with { Project = x.Project with { AutoSave = t } }),
                Number("AutoSaveSeconds", 1, 3600, 1, s.Project.AutoSaveSeconds, (x, n) => x with { Project = x.Project with { AutoSaveSeconds = n } }), new TextBlock { Text = Loc.Current["project.settings.seconds"], VerticalAlignment = VerticalAlignment.Center }),
            Row("settings.autosync", Triggers("AutoSync", s.Project.AutoSync, (x, t) => x with { Project = x.Project with { AutoSync = t } }),
                Number("AutoSyncSeconds", 1, 3600, 1, s.Project.AutoSyncSeconds, (x, n) => x with { Project = x.Project with { AutoSyncSeconds = n } }), new TextBlock { Text = Loc.Current["project.settings.seconds"], VerticalAlignment = VerticalAlignment.Center }),
            Check("AutomaticSnapshots", "snapshots.automatic", s.AutomaticSnapshots, (x, on) => x with { AutomaticSnapshots = on }),
            Row("snapshots.retention", Number("SnapshotRetention", 0, int.MaxValue, 1, s.SnapshotRetention, (x, n) => x with { SnapshotRetention = n })),
            Row("settings.openUtmt", Modes("OpenUtmt", [ProjectKind.Ask, ProjectKind.Delta, ProjectKind.Full, ProjectKind.Utmt], ["settings.projectKindAsk", "settings.openUtmtDelta", "settings.openUtmtFull", "settings.openUtmtKeep"], s.OpenUtmt, (x, o) => x with { OpenUtmt = o })),
            Row("settings.utmtOutside", Modes("OutsideChanges", [OutsideChanges.Ask, OutsideChanges.Reload, OutsideChanges.Ignore], ["project.outside.ask", "project.outside.reload", "project.outside.ignore"], s.Project.OutsideChanges, (x, o) => x with { Project = x.Project with { OutsideChanges = o } })),
            Check("UtmtMarked", "settings.utmtMarked", s.Project.Marked, (x, on) => x with { Project = x.Project with { Marked = on } }),
            Check("UtmtWarning", "settings.utmtWarning", !s.HideUtmtUnsupportedWarning, (x, on) => x with { HideUtmtUnsupportedWarning = !on }),
            new TextBlock { Text = Loc.Current["settings.projectsNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
            .. GitIdentityRows(s),
        ];
    }

    private Control[] GitIdentityRows(AppSettings s)
    {
        if (!Core.Commands.AppCommands.Mobile) return [];
        var name = new TextBox { Name = "GitName", Text = s.GitName, MinWidth = Wide(22.5) };
        ToolTip.SetTip(name, Loc.Current["settings.gitNameTip"]);
        name.TextChanged += (_, _) => { if (!_building) _store.Update(x => x with { GitName = (name.Text ?? "").Trim() }); };
        var email = new TextBox { Name = "GitEmail", Text = s.GitEmail, MinWidth = Wide(22.5) };
        ToolTip.SetTip(email, Loc.Current["settings.gitEmailTip"]);
        email.TextChanged += (_, _) => { if (!_building) _store.Update(x => x with { GitEmail = (email.Text ?? "").Trim() }); };
        return
        [
            SubHeading("settings.gitIdentity"),
            Row("settings.gitName", name),
            Row("settings.gitEmail", email),
        ];
    }
}
