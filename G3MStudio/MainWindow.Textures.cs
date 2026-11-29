using G3MStudio.Core.Settings;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MLib.Modding.Resources;
using G3MStudio.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

/// <summary>Tools that work on the texture pages of the whole data file.</summary>
public sealed partial class MainWindow
{
    public void RepackTextures() => RepackTexturesAsync().Forget();

    /// <summary>Tests answer the Repack dialog with choices and a group name (null for every group) instead of showing it.</summary>
    internal Func<(RepackChoices Choices, string? Group)>? RepackChooser { get; set; }

    /// <summary>
    /// Asks how to pack, shows the page counts the choices give, and applies the plan the dialog showed. Like an import it is a bulk change:
    /// it needs a file without unsaved edits, cannot be undone, and Revert to Saved is the way back.
    /// </summary>
    public async Task RepackTexturesAsync()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (!await UnsavedOkAsync(workspace, "risky.unsavedBulk")) return;

        var repacker = new TexturePageRepacker(workspace.Data);
        Task<RepackPlan> Plan(RepackChoices choices, GameMakerTextureGroupInfo? group, IProgress<BatchProgress> progress, CancellationToken token) => Task.Run(() =>
        {
            using (workspace.Lock.Read()) return repacker.Plan(choices.ToOptions(group), progress, token);
        }, token);

        RepackChoices picked;
        RepackPlan plan;
        if (RepackChooser is { } choose)
        {
            var (choices, name) = choose();
            var group = name is null ? null : workspace.Data.TextureGroupInfo?.FirstOrDefault(g => g.Name?.Content == name);
            (picked, plan) = (choices, await Plan(choices, group, new Progress<BatchProgress>(), CancellationToken.None));
        }
        else
        {
            var groups = (workspace.Data.TextureGroupInfo ?? []).Where(g => workspace.Data.EmbeddedTextures.Any(t => !t.TextureExternal && ReferenceEquals(t.TextureInfo, g))).ToList();
            if (await new RepackWindow(groups, Workspaces.Settings.Current.Repack, Plan).AskAsync(this) is not { } answer) return;
            (picked, plan) = (answer.Choices, answer.Plan);
        }

        Workspaces.Settings.Update(s => s with { Repack = picked }, false);
        await RunPatchAsync("textures.repacking", async token =>
        {
            var (before, after) = plan.PageCount;
            await workspace.ApplyBulkAsync(() => repacker.Apply(plan), true);
            return (true, Loc.Current.Format("textures.done", ("before", before), ("after", after)));
        });
    }
}
