using Avalonia.Controls;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Saving and replacing the picture of a whole embedded texture page.</summary>
public sealed partial class MainWindow
{
    /// <summary>Uses an area picked on a page as a page item, a new sprite or a new frame of a sprite, without a new page (one undoable edit).</summary>
    private void UseArea(Workspace workspace, GameMakerEmbeddedTexture page, Control anchor, (int X, int Y, int W, int H) area, string mode)
    {
        var pageName = page.Name?.Content ?? "";
        void Run(string sprite)
        {
            try
            {
                workspace.Edit(new SpriteFromAreaCommand(pageName, area, mode, sprite));
                if (mode != SpriteFromAreaCommand.ItemOnly) Docking.OpenTab("resource", ResourceTypes.KeyOf("sprites", sprite), false);
                Notify(NotificationLevel.Info, Loc.Current.Format("pages.areaUsed", ("x", area.X), ("y", area.Y), ("width", area.W), ("height", area.H)));
            }
            catch (InvalidOperationException e)
            {
                Notify(NotificationLevel.Error, e.Message);
            }
        }

        if (mode == SpriteFromAreaCommand.AddFrame)
        {
            G3MStudio.Editor.ResourcePicker.Show(anchor, workspace, "sprites", null, key =>
            {
                if (ResourceTypes.SplitKey(key) is not var (_, sprite)) return;
                GameMakerSprite? found;
                using (workspace.Lock.Read()) found = workspace.Data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite);
                if (found is not null && (found.Width != area.W || found.Height != area.H))
                    Notify(NotificationLevel.Warning, Loc.Current.Format("pages.sizeMismatch", ("sw", found.Width), ("sh", found.Height), ("width", area.W), ("height", area.H)));
                else Run(sprite);
            });
            return;
        }

        var name = "";
        if (mode == SpriteFromAreaCommand.NewSprite)
            using (workspace.Lock.Read()) name = FileImport.NameFor(workspace.Data, "spr_area.png");
        Run(name);
    }

    public void ExportPage() => ExportPageAsync().Forget();

    public void ReplacePage() => ReplacePageAsync().Forget();

    public void ResizePage() => ResizePageAsync().Forget();

    /// <summary>Asks for the new size with a live line of what happens to the pictures on the page, then resizes it as one undoable edit.</summary>
    public async Task ResizePageAsync()
    {
        if (FrontPage() is not var (workspace, page)) return;
        (int Width, int Height) size;
        List<string> pages;
        int automatic;
        using (workspace.Lock.Read())
        {
            var texture = PageResizeCommand.Find(workspace.Data, page);
            if (texture.TextureData?.Image is not { } image) return;
            size = (image.Width, image.Height);
            pages = [.. workspace.Data.EmbeddedTextures.Where(t => !t.TextureExternal && t.TextureData?.Image is not null).Select(t => t.Name?.Content ?? "")];
            automatic = TextureFit.AutomaticMaxSide(workspace.Data);
        }

        string Plan((int Width, int Height) to, FitOptions fit)
        {
            using (workspace.Lock.Read()) return Editor.FitText.Describe(TextureFit.Plan(workspace.Data, [], PageResizeCommand.Find(workspace.Data, page), to, fit));
        }

        if (await new Editor.ResizePageWindow(page, size, Plan, pages, automatic).AskAsync(this) is not { } chosen || (chosen.Width, chosen.Height) == size) return;
        try
        {
            if (workspace.Edit(new PageResizeCommand(page, chosen.Width, chosen.Height, chosen.Fit))) Notify(NotificationLevel.Info, Loc.Current.Format("pages.resized", ("page", page), ("width", chosen.Width), ("height", chosen.Height)));
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("pages.failed", ("name", page), ("reason", e.Message)));
        }
    }

    private (Workspace Workspace, string Name)? FrontPage()
    {
        var key = Explorer.SelectedKey ?? (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null);
        if (Workspaces.Current is { } workspace && key is not null && ResourceTypes.SplitKey(key) is var (type, name) && type == "embeddedTextures") return (workspace, name);
        Notify(NotificationLevel.Info, Loc.Current["pages.noPage"]);
        return null;
    }

    public async Task ExportPageAsync()
    {
        if (FrontPage() is not var (workspace, page)) return;
        if (await PickPatchFile(Loc.Current["pages.pickSave"], true, ".png") is not { } path) return;
        try
        {
            var png = await Task.Run(() =>
            {
                using (workspace.Lock.Read()) return ReplacePageCommand.ReadPng(workspace.Data, page);
            });
            await File.WriteAllBytesAsync(path, png);
            Notify(NotificationLevel.Info, Loc.Current.Format("pages.exported", ("page", page), ("path", path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("pages.failed", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }

    public async Task ReplacePageAsync()
    {
        if (FrontPage() is not var (workspace, page)) return;
        if (await PickPatchFile(Loc.Current["pages.pick"], false) is not { } path) return;
        try
        {
            var picture = await File.ReadAllBytesAsync(path);
            if (await EditOrForceAsync(workspace, force => new ReplacePageCommand(page, picture, force), page)) Notify(NotificationLevel.Info, Loc.Current.Format("pages.replaced", ("page", page)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ImageMagick.MagickException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("pages.failed", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }
}
