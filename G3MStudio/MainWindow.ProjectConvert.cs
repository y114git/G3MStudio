using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Project > Change Project Type: a Full project becomes Delta and back; to and from a UTMT project it is converted into a new folder.</summary>
public sealed partial class MainWindow
{
    public void ConvertProject() => ConvertProjectAsync().Forget();

    public async Task ConvertProjectAsync()
    {
        if (Workspaces.Current is not { Project: { } link } workspace)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.none"]);
            return;
        }

        if (link.IsUtmt)
        {
            await ConvertOpenUtmtAsync(link);
            return;
        }

        var (title, toDelta) = (Loc.Current["project.convert.title"], !link.IsDelta);
        if (await ProjectDialogs.AskChoiceAsync(this, title, Loc.Current.Format("project.convert.pick", ("name", workspace.Name)), [Loc.Current[toDelta ? "project.kind.delta" : "project.kind.full"], Loc.Current["project.kind.utmt"]], null, 0) is not { } picked) return;
        var toUtmt = picked == 1;
        var message = Loc.Current.Format(toUtmt ? "project.convert.toUtmt" : toDelta ? "project.convert.toDelta" : "project.convert.toFull", ("name", workspace.Name));
        if (!await (Confirmer?.Invoke(title, message) ?? ProjectDialogs.AskEitherAsync(this, title, message, "project.convert.button", "common.cancel"))) return;
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-convert-").FullName;
        try
        {
            if (toUtmt && !toDelta && !Workspaces.Projects.NeedsOriginal(link.Record)) await ConvertToUtmtAsync(workspace, link, null);
            else if (!toDelta && !toUtmt) await link.ConvertToFullAsync(Pipeline);
            else
            {
                // The copy kept at the first open is the game's own file; only without one is the user asked for it.
                await ModBaseTask;
                var kept = ModBase.Find(workspace.Path) is { } entry ? await Task.Run(() => ModBase.TryExtract(entry, scratch)) : null;
                if (kept is not null) Notify(NotificationLevel.Info, Loc.Current.Format("project.kind.usedOriginal", ("name", workspace.Name)));
                if ((kept ?? await PickPatchFile(Loc.Current["project.convert.pickOriginal"], false, Path.GetExtension(workspace.Path))) is not { } original) return;
                if (toUtmt)
                {
                    await ConvertToUtmtAsync(workspace, link, original);
                    return;
                }

                var wrong = await link.ConvertToDeltaAsync(original, Pipeline);
                if (wrong > 0)
                {
                    Notify(NotificationLevel.Error, Loc.Current.Format("project.convert.lossy", ("name", workspace.Name), ("count", wrong)));
                    return;
                }
            }

            if (!toUtmt) Notify(NotificationLevel.Info, Loc.Current.Format("project.convert.done", ("name", workspace.Name), ("kind", Loc.Current[toDelta ? "project.kind.delta" : "project.kind.full"])));
        }
        catch (Exception e) when (IsProjectFailure(e))
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.convert.failed", ("reason", e.Message)));
        }
        finally
        {
            CopyPackage.TryDelete(scratch);
            UpdateTexts();
        }
    }
}
