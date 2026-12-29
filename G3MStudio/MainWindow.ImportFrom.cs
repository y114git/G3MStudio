using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Import Resources from Another Data File: Copy to Other Data File the other way round, so the file in front takes resources of a file that is not open.</summary>
public sealed partial class MainWindow
{
    /// <summary>Replaces the choice of resources in the other file (gets that file; returns the resources, or null). Tests set it.</summary>
    public Func<Workspace, Task<IReadOnlyList<(string Type, string Name)>?>>? ImportFromChooser { get; set; }

    /// <summary>Replaces the choice of the other file (gets the file in front; returns a workspace the import owns and disposes, or null). Tests set it.</summary>
    public Func<Workspace, Task<Workspace?>>? ImportFromFileChooser { get; set; }

    public void ImportFromDataFile() => ImportFromDataFileAsync().Forget();

    /// <summary>Picks the other file, its resources, then shows the copy preview; the copy is one undoable edit of the file in front.</summary>
    public async Task ImportFromDataFileAsync()
    {
        if (Workspaces.Current is not { } target) return;
        using var source = ImportFromFileChooser is { } pickFile ? await pickFile(target) : await OpenImportSourceAsync(target);
        if (source is null) return;
        var items = ImportFromChooser is { } choose ? await choose(source) : await new ImportFromWindow(source).AskAsync(this);
        // The file in front may have closed or changed while the dialogs were open.
        if (items is not { Count: > 0 } || Workspaces.Current != target) return;
        if (ResourceCopier.TargetRefusal(source, target) is { } refusal)
        {
            Notify(NotificationLevel.Error, refusal);
            return;
        }

        var plan = CopyReviewer is { } review ? await review(source, target, items) : await new CopyToWindow(source, target, items).AskAsync(this);
        if (plan is not null && Workspaces.Current == target) await RunCopyAsync(source, target, plan);
    }

    private async Task<Workspace?> OpenImportSourceAsync(Workspace target)
    {
        if (await PickPatchFile(Loc.Current["importFrom.pickSource"], false) is not { } path) return null;
        if (PickedCopies.SameFile(path, target.Path))
        {
            Notify(NotificationLevel.Warning, Loc.Current["importFrom.sameFile"]);
            return null;
        }

        try
        {
            return await Workspaces.OpenDetachedAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or G3MLib.DataFile.GameMakerSerializationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", Path.GetFileName(path)), ("reason", e.Message)));
            return null;
        }
    }
}
