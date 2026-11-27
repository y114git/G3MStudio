using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using G3MStudio.Core.Projects;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>The answer of the new project dialog. <see cref="Root"/> is null when the remembered folder is used.</summary>
public sealed record NewProjectAnswer(string? Root, bool RememberRoot, bool Delta, bool RememberKind);

/// <summary>The two kinds of project, each with what it is good and bad at, so the choice is made where it matters.</summary>
internal static partial class ProjectDialogs
{
    /// <summary>The kind choice: two options with their explanations and "remember my choice".</summary>
    internal sealed record KindChoice(Control View, RadioButton Changes, CheckBox Remember)
    {
        public bool Delta => Changes.IsChecked == true;
    }

    internal static KindChoice KindPicker(ProjectKind current)
    {
        static RadioButton Option(string name, string titleKey, string textKey, bool chosen) => new()
        {
            Name = name,
            GroupName = "ProjectKind",
            IsChecked = chosen,
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = Loc.Current[titleKey], FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Loc.Current[textKey], TextWrapping = TextWrapping.Wrap },
                },
            },
        };

        var full = Option("KindFull", "project.kind.full", "project.kind.fullText", current != ProjectKind.Delta);
        var changes = Option("KindDelta", "project.kind.delta", "project.kind.deltaText", current == ProjectKind.Delta);
        var remember = new CheckBox { Name = "RememberKind", Content = Loc.Current["project.kind.remember"], IsChecked = current != ProjectKind.Ask };
        var view = new StackPanel
        {
            Name = "ProjectKind",
            Spacing = Mods.ModsUi.Space(2),
            Children = { new TextBlock { Text = Loc.Current["project.kind.title"], FontWeight = FontWeight.SemiBold }, full, changes, remember },
        };
        return new KindChoice(view, changes, remember);
    }

    /// <summary>
    /// Asks what a new project needs: the kind (when <paramref name="askKind"/>) and where projects are saved (when <paramref name="askRoot"/>). Null when cancelled.
    /// </summary>
    public static async Task<NewProjectAnswer?> AskNewProjectAsync(Window owner, string suggested, bool askRoot, bool askKind, ProjectKind kind)
    {
        var window = Shell(askKind ? "project.kind.dialogTitle" : "project.location.title", askKind ? 620 : 460);
        var caption = new TextBlock { Text = Loc.Current["project.location.label"] };
        var path = new TextBox { Name = "Folder", Text = suggested, MinWidth = 300 }.LabeledBy(caption);
        var remember = new CheckBox { Name = "Remember", Content = Loc.Current["project.location.remember"], IsChecked = true };
        var choice = KindPicker(kind);
        NewProjectAnswer? answer = null;
        var browse = Btn(window, "project.location.browse", "Browse", async () =>
        {
            var folders = await Pick.FoldersAsync(window.StorageProvider, new FolderPickerOpenOptions());
            if (folders is [{ } folder, ..] && folder.TryGetLocalPath() is { } picked) path.Text = picked;
        });
        DockPanel.SetDock(browse, Avalonia.Controls.Dock.Right);
        browse.Margin = new Thickness(Mods.ModsUi.Space(2), 0, 0, 0);
        var ok = Btn(window, "project.enable.button", "Ok", () =>
        {
            if (askRoot && string.IsNullOrWhiteSpace(path.Text)) return;
            answer = new NewProjectAnswer(askRoot ? (path.Text ?? "").Trim() : null, askRoot && remember.IsChecked == true, askKind ? choice.Delta : kind == ProjectKind.Delta, askKind && choice.Remember.IsChecked == true);
            window.Close();
        });
        var body = new StackPanel { Spacing = Mods.ModsUi.Space(3) };
        if (askKind) body.Children.Add(choice.View);
        if (askRoot)
        {
            body.Children.Add(caption);
            body.Children.Add(new DockPanel { LastChildFill = true, Children = { browse, path } });
            body.Children.Add(remember);
        }

        body.Children.Add(Buttons(ok, Btn(window, "common.cancel", "Cancel", window.Close)));
        Frame(window, body, DialogFrame.Snapshot(path, remember, choice.Changes, choice.Remember));
        await window.ShowDialog(owner);
        return answer;
    }
}
