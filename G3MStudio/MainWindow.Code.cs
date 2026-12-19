using Avalonia.Threading;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;

namespace G3MStudio;

// Code editor commands that need the window: they act on the code tab in front.
public sealed partial class MainWindow
{
    private CodeEditorTab? ActiveCodeTab => Docking.ActiveTabId is { } id && _codeTabs.TryGetValue(id, out var tab) ? tab : null;

    public void CodeCommand(string id) => ActiveCodeTab?.Run(id);

    // The menu title's "..." does not belong in the middle of the sentence.
    public void DesktopOnly(string id) => Notify(NotificationLevel.Warning, Loc.Current.Format("app.desktopOnly", ("command", Loc.Current[Core.Commands.AppCommands.TitleKey(id)].TrimEnd('.', '…'))));

    /// <summary>Wires the window-level requests of a code editor: opening, find usages, rename and hover pictures.</summary>
    private void ConnectCodeTab(CodeEditorTab editor, Workspace workspace)
    {
        editor.Registry = Registry;
        editor.HighlightMatches(_searchPattern);
        editor.ResourceMenu = FrontResourceMenu;
        editor.GoToRequested += key => Docking.OpenTab(key.StartsWith("code:", StringComparison.Ordinal) ? "code" : "resource", key, Editor.EditorOptions.NavigatePreview);
        editor.DefinitionRequested += (key, name) => OpenDefinition(key, name, Editor.EditorOptions.NavigatePreview);
        editor.FindUsagesRequested += name => ShowNameUsagesAsync(workspace, name, editor).Forget();
        editor.RenameResourceRequested += AskRenameResource;
        editor.HelpRequested += word =>
        {
            Docking.ShowPanel("Reference");
            _reference.Show(word);
        };
        editor.ManualRequested += OpenManual;
        editor.RenameAcrossRequested += name =>
        {
            if (ApplyCodeEditors()) CodeRenameDialog.AskAsync(this, workspace, name).Forget();
        };
    }

    /// <summary>Opens the code a game function is defined in, with the caret on its declaration.</summary>
    private void OpenDefinition(string key, string name, bool preview = false)
    {
        if (Docking.OpenTab("code", key, preview) is not { } tab) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (!_codeTabs.TryGetValue(tab.Id, out var editor)) return;
            await editor.Ready; // the text must be in before a declaration has an offset
            editor.GoToDeclaration(name);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Find Usages for a name typed in code: the usages of the resource of that name, else every place the name is used in code.</summary>
    private async Task ShowNameUsagesAsync(Workspace workspace, string name, CodeEditorTab? from = null)
    {
        // A var local or parameter of the function at the caret belongs to that function alone: its uses there, not every same name in the game.
        if (from?.LocalUsages(name) is { } own)
        {
            Docking.ShowPanel("Usages");
            await _usages.ShowAsync(name, Task.FromResult<IReadOnlyList<UsageHit>>([.. own.Select(h => new UsageHit("code", h.Entry, $"{h.Line}: {h.Text}"))]));
            return;
        }

        ApplyCodeEditorsForSearch();
        Docking.ShowPanel("Usages");
        if (GmlUsages.Resolve(workspace, name) is var (type, resource)) await _usages.ShowAsync(resource, UsageSearch.FindAsync(workspace, type, resource), workspace.Nicknames.Both(type, resource));
        else await _usages.ShowAsync(name, CodeNameUsagesAsync(workspace, name));
    }

    private static async Task<IReadOnlyList<UsageHit>> CodeNameUsagesAsync(Workspace workspace, string name) =>
        [.. (await CodeScan.FindNameAsync(workspace, name)).Select(h => new UsageHit("code", h.Entry, $"{h.Line}: {h.Text}"))];

    /// <summary>The line number at the start of a usage row of code ("12: x = 1;"), or 1.</summary>
    private static int LineOf(string where) => int.TryParse(where.Split(':', 2)[0], out var line) ? line : 1;
}
