using G3MLib.DataFile.Models;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;
using ImageMagick;

namespace G3MStudio;

/// <summary>Editing the pictures of a sprite.</summary>
public sealed partial class MainWindow
{
    public void ReplaceFrame() => ReplaceFrameAsync().Forget();

    public void DuplicateFrame() => ChangeFrames(FrameListCommand.Duplicate);

    // The Sprite menu runs the code of the buttons in the sprite editor in front.
    private SpriteFramesView? FrontFrames()
    {
        if (Docking.ActiveTabId is { } id && _frameViews.TryGetValue(id, out var view)) return view;
        Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
        return null;
    }

    public void AddFrame() => _ = FrontFrames()?.AddAsync();

    public void ResizeSprite()
    {
        if (FrontFrames() is { } view && !view.RequestResize()) Notify(NotificationLevel.Info, Loc.Current["why.noFrames"]);
    }

    public void SpritePlay() => FrontFrames()?.TogglePlay();

    public void SpriteLoop() => FrontFrames()?.ToggleLoop();

    public void SpriteOnion() => FrontFrames()?.ToggleOnion();

    public void SpriteLockOrigin() => FrontFrames()?.ToggleLockOrigin();

    public void RemoveFrame() => ChangeFrames(FrameListCommand.Remove);

    /// <summary>Rebuilds the collision masks of the sprite in the front tab from its frames (a pixel is solid above alpha 0); one undoable step.</summary>
    public void RecalculateMask()
    {
        if (Workspaces.Current is not { } workspace || Docking.ActiveTabId is not { } id || !_frameViews.ContainsKey(id)
            || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, sprite))
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return;
        }

        workspace.Edit(new RecalcMaskCommand(sprite));
        Notify(NotificationLevel.Info, Loc.Current.Format("sprites.maskDone", ("sprite", Shown("sprites", sprite))));
    }

    /// <summary>The sprite and mask of the sprite tab in front: the mask of the clicked frame, or the last one when the sprite shares masks.</summary>
    private (Workspace Workspace, string Sprite, int Index, int Width, int Height, byte[] Data)? FrontMask()
    {
        if (Workspaces.Current is not { } workspace || Docking.ActiveTabId is not { } id || !_frameViews.TryGetValue(id, out var view)
            || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, name))
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return null;
        }

        var sprite = workspace.Data.Sprites.FirstOrDefault(s => s?.Name?.Content == name);
        if (sprite is null || sprite.CollisionMasks.Count == 0)
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noMask"]);
            return null;
        }

        var index = Math.Clamp(view.SelectedFrame, 0, sprite.CollisionMasks.Count - 1);
        var entry = sprite.CollisionMasks[index];
        return (workspace, name, index, entry.Width, entry.Height, entry.Data);
    }

    public void ExportMask() => ExportMaskAsync().Forget();

    public async Task ExportMaskAsync()
    {
        if (FrontMask() is not var (_, sprite, index, width, height, data)) return;
        if (await PickPatchFile(Loc.Current["sprites.pickMaskSave"], true, ".png") is not { } path) return;
        try
        {
            await File.WriteAllBytesAsync(path, MaskPicture.ToPng(data, width, height));
            await Pick.DeliverAsync(path);
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.maskExported", ("index", index), ("sprite", Shown("sprites", sprite)), ("path", path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.badPicture", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }

    /// <summary>Raised with each sheet import window, so a test can drive it.</summary>
    public event Action<SheetImportWindow>? SheetImportOpened;

    public void ImportSheet() => ImportSheetAsync().Forget();

    public void NewSpriteFromSheet() => ImportSheetAsync(true).Forget();

    /// <summary>Cuts a picture (or the frames of a GIF) into frames of the sprite in front, as one undoable step.</summary>
    public async Task ImportSheetAsync(bool newSprite = false, string? file = null)
    {
        if (Workspaces.Current is not { } workspace)
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return;
        }

        var sprite = "";
        GameMakerSprite? target = null;
        if (!newSprite)
        {
            if (Docking.ActiveTabId is not { } id || !_frameViews.ContainsKey(id) || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, name)
                || workspace.Data.Sprites.FirstOrDefault(s => s?.Name?.Content == name) is not { } found)
            {
                Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
                return;
            }

            (sprite, target) = (name, found);
        }

        if ((file ?? await PickPatchFile(Loc.Current["sprites.pickSheet"], false)) is not { } path) return;
        try
        {
            var frames = await Task.Run(() => SheetSplit.Read(File.ReadAllBytes(path)));
            var window = new SheetImportWindow(frames, SheetSplit.StripCount(path), target is null ? (frames[0].Width, frames[0].Height) : ((int)target.Width, (int)target.Height));
            SheetImportOpened?.Invoke(window);
            if (!await window.AskAsync(this)) return;
            SpriteSizeChange? change = null;
            if (window.Replace && target is not null && window.Frames is [var first, ..])
            {
                (int Width, int Height) size;
                using (workspace.Lock.Read()) size = ((int)target.Width, (int)target.Height);
                if ((first.Width, first.Height) != size)
                {
                    change = await ChooseSizeChangeAsync(new SpriteResized(sprite, size.Width, size.Height, first.Width, first.Height), 0, SavedSizeChange());
                    if (change is null || Workspaces.Current != workspace) return;
                }
            }

            EditCommand command;
            using (workspace.Lock.Read())
            {
                if (newSprite) command = ResourceTemplates.NewSprite(workspace.Data, sprite = FileImport.NameFor(workspace.Data, path), window.Frames);
                else command = FramesImportCommand.Build(workspace.Data, sprite, window.Frames, window.Replace, change: change);
            }

            workspace.Edit(command);
            if (newSprite) Docking.OpenTab("resource", ResourceTypes.KeyOf("sprites", sprite), false);
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.sheetImported", ("count", window.Frames.Count), ("sprite", Shown("sprites", sprite))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.badPicture", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }

    // The sprite of the tab in front, or a notice when the front tab is not a sprite.
    private (Workspace Workspace, string Sprite)? FrontSprite()
    {
        if (Workspaces.Current is { } workspace && Docking.ActiveTabId is { } id && _frameViews.ContainsKey(id)
            && Docking.Tabs.Get(id)?.Key is { } key && ResourceTypes.SplitKey(key) is var (_, sprite)) return (workspace, sprite);
        Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
        return null;
    }

    public void ReplaceFramesFromFiles() => ReplaceFramesFromFilesAsync().Forget();

    /// <summary>Replaces every frame of the sprite in front with the picked pictures, ordered by the number at the end of each name; one undoable step.</summary>
    public async Task ReplaceFramesFromFilesAsync(IReadOnlyList<string>? files = null)
    {
        if (FrontSprite() is not var (workspace, sprite)) return;
        files ??= await PickPatchFiles(Loc.Current["sprites.pickFrames"]);
        if (files.Count == 0) return;
        try
        {
            var used = SavedSizeChange();
            var version = workspace.History.Version;
            (int Frames, ImportBuild Build) Run(SpriteSizeChange change)
            {
                using (workspace.Lock.Read())
                {
                    var item = ResourceImport.FramesFor(workspace.Data, sprite, files);
                    if (item.Refusal is not null) throw new InvalidDataException(item.Refusal);
                    return (item.Frames?.Count ?? files.Count, ResourceImport.Build(workspace.Data, [(item, ImportAction.Replace)], ImportParts.Pictures, sizeChange: change));
                }
            }

            var (frames, build) = await Task.Run(() => Run(used));
            if (build.Resized is [var resized, ..])
            {
                if (await ChooseSizeChangeAsync(resized, 0, used) is not { } change || Workspaces.Current != workspace) return;
                // an edit made while the question was open makes the build stale
                if (change != used || workspace.History.Version != version) (frames, build) = await Task.Run(() => Run(change));
            }

            if (build.Command is null)
            {
                Notify(NotificationLevel.Info, Loc.Current.Format("sprites.framesSame", ("sprite", Shown("sprites", sprite))));
                return;
            }

            await workspace.EditInBackground(build.Command);
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.framesReplaced", ("count", frames), ("sprite", Shown("sprites", sprite))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.framesFailed", ("sprite", Shown("sprites", sprite)), ("reason", e.Message)));
        }
    }

    public void ExportFrames() => ExportFramesAsync().Forget();

    /// <summary>Writes each frame of the sprite in front as name_0.png, name_1.png to a folder, the names Import and Replace Frames from Files read back.</summary>
    public async Task ExportFramesAsync()
    {
        if (FrontSprite() is not var (workspace, sprite)) return;
        var size = FrameSizeChooser is { } choose ? await choose() : await ProjectDialogs.AskChoiceAsync(this, Loc.Current["sprites.framesSizeTitle"], Loc.Current["sprites.framesSizeLabel"],
            [Loc.Current["sprites.framesFullSize"], Loc.Current["sprites.framesTrimmed"]], null, 0);
        if (size is not { } picked || await PickFolder(Loc.Current["sprites.pickFramesFolder"]) is not { } folder) return;
        try
        {
            List<FrameJob> jobs;
            (int, int)? canvas = null;
            using (workspace.Lock.Read())
            {
                jobs = FramePicture.ExportJobs(workspace.Data, sprite, folder);
                if (picked == 0) canvas = FramePicture.FullCanvas(workspace.Data.Sprites.First(s => s?.Name?.Content == sprite));
            }

            var existing = jobs.Count(j => File.Exists(j.Path));
            if (existing > 0 && !await Confirm(Loc.Current["sprites.framesOverwriteTitle"], Loc.Current.Format("sprites.framesOverwrite", ("count", existing), ("folder", folder)))) return;
            await Task.Run(() =>
            {
                using (workspace.Lock.Read()) FramePicture.ExportFrames(jobs, canvas);
            });
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.framesExported", ("count", jobs.Count), ("sprite", Shown("sprites", sprite)), ("folder", folder)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.framesExportFailed", ("sprite", Shown("sprites", sprite)), ("reason", e.Message)));
        }
    }

    /// <summary>Tests answer the frame size question of Export Frames: 0 is the full sprite size, 1 the stored part only, null cancels.</summary>
    public Func<Task<int?>>? FrameSizeChooser { get; set; }

    public void ExportGif() => ExportGifAsync().Forget();

    public async Task ExportGifAsync()
    {
        if (Workspaces.Current is not { } workspace || Docking.ActiveTabId is not { } id || !_frameViews.ContainsKey(id)
            || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, sprite))
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return;
        }

        if (await PickPatchFile(Loc.Current["sprites.pickGifSave"], true, ".gif") is not { } path) return;
        try
        {
            var bytes = await Task.Run(() => { using (workspace.Lock.Read()) return SpriteGif.ToGif(workspace.Data, sprite); });
            await File.WriteAllBytesAsync(path, bytes);
            await Pick.DeliverAsync(path);
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.gifExported", ("sprite", Shown("sprites", sprite)), ("path", path)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.gifExportFailed", ("sprite", Shown("sprites", sprite)), ("reason", e.Message)));
        }
    }

    public void ImportMask() => ImportMaskAsync().Forget();

    public async Task ImportMaskAsync()
    {
        if (FrontMask() is not var (workspace, sprite, index, width, height, _)) return;
        if (await PickPatchFile(Loc.Current["sprites.pickMask"], false) is not { } path) return;
        try
        {
            workspace.Edit(new ImportMaskCommand(sprite, index, MaskPicture.FromPicture(await File.ReadAllBytesAsync(path), width, height)));
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.maskImported", ("index", index), ("sprite", Shown("sprites", sprite))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.badPicture", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }

    /// <summary>Duplicates or removes the clicked frame of the sprite in the front tab; one undoable step.</summary>
    public void ChangeFrames(string operation)
    {
        if (Workspaces.Current is not { } workspace || Docking.ActiveTabId is not { } id || !_frameViews.TryGetValue(id, out var view)
            || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, sprite))
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return;
        }

        var frame = view.SelectedFrame;
        EditOrForceAsync(workspace, force => new FrameListCommand(sprite, operation, frame, force), sprite).Forget();
    }

    /// <summary>Replaces the clicked frame of the sprite in the front tab with a picture file; one undoable step.</summary>
    public async Task ReplaceFrameAsync()
    {
        if (Workspaces.Current is not { } workspace || Docking.ActiveTabId is not { } id || !_frameViews.TryGetValue(id, out var view)
            || Docking.Tabs.Get(id)?.Key is not { } key || ResourceTypes.SplitKey(key) is not var (_, sprite))
        {
            Notify(NotificationLevel.Info, Loc.Current["sprites.noSprite"]);
            return;
        }

        if (await PickPatchFile(Loc.Current["sprites.pickPicture"], false) is not { } path) return;
        await ReplaceFrameFromAsync(workspace, sprite, view.SelectedFrame, path);
    }

    /// <summary>Replaces the one texture picture of a font or tile set with a picture file; one undoable step. True when it was replaced.</summary>
    public async Task<bool> ReplaceItemPictureAsync(Workspace workspace, string type, string name, string? file = null)
    {
        if ((file ?? await PickPatchFile(Loc.Current.Format("textureItem.pick", ("name", workspace.Nicknames.Both(type, name))), false)) is not { } path) return false;
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var picture = FramePicture.FromBytes(bytes); // refuses what cannot be read before it reaches the history
            (int Width, int Height) spot;
            using (workspace.Lock.Read()) spot = (ReplaceItemCommand.ItemOf(workspace.Data, type, name) is var item ? (item.TargetWidth, item.TargetHeight) : default);
            if ((picture.Width, picture.Height) != spot)
            {
                if (await ChooseSizeAsync(picture.Width, picture.Height, spot.Width, spot.Height, false, null) is not { } chosen) return false;
                if (chosen.Choice == ReplaceSizePolicy.Keep) bytes = FramePicture.ToPng(FramePicture.FitKeeping(picture, spot.Width, spot.Height));
            }

            workspace.Edit(new ReplaceItemCommand(type, name, bytes));
            Notify(NotificationLevel.Info, Loc.Current.Format("textureItem.replaced", ("name", workspace.Nicknames.Both(type, name))));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.badPicture", ("name", Path.GetFileName(path)), ("reason", e.Message)));
            return false;
        }
    }

    /// <summary>
    /// The way to put a picture of another size in a frame's spot: the saved choice, or the answer of the dialog (null when it was cancelled). Stretch is what the item replace does without a choice.
    /// A texture page item has no frame of its own, so the saved "own size" asks there. When the dialog also asked what the collision and the origin do, that answer comes along.
    /// </summary>
    private async Task<(ReplaceSizePolicy Choice, bool Grow, SpriteSizeChange? Size)?> ChooseSizeAsync(int pictureWidth, int pictureHeight, int frameWidth, int frameHeight, bool ownSize, (int Width, int Height)? spriteSize)
    {
        var settings = Workspaces.Settings.Current;
        var saved = settings.ReplaceSize;
        if (saved != ReplaceSizePolicy.Ask && (ownSize || saved != ReplaceSizePolicy.OwnSize)) return (saved, saved == ReplaceSizePolicy.OwnSize && spriteSize is { } s && (pictureWidth > s.Width || pictureHeight > s.Height), null); // a saved own size grows the sprite too, or the picture would stick out of its box
        if (SizeChooser is { } test) return await test(ownSize) is { } answer ? (answer.Choice, answer.Grow, null) : null;
        var window = new ReplaceSizeWindow(pictureWidth, pictureHeight, frameWidth, frameHeight, ownSize, spriteSize, SpriteSizeChange.From(settings));
        if (!await window.AskAsync(this)) return null;
        if (window.Remember && (ownSize || saved == ReplaceSizePolicy.Ask)) Workspaces.Settings.Update(x => x with { ReplaceSize = window.Choice });
        if (!window.AsksSizeChange) return (window.Choice, window.GrowSprite, null);
        if (window.Remember) RememberSizeChange(window.SizeChange);
        return (window.Choice, window.GrowSprite, window.SizeChange with { LockedOrigins = LockedOrigins() });
    }

    /// <summary>The saved size choice, with the sprites whose origin is locked in an open sprite editor.</summary>
    private SpriteSizeChange SavedSizeChange() => SpriteSizeChange.From(Workspaces.Settings.Current) with { LockedOrigins = LockedOrigins() };

    private HashSet<string> LockedOrigins()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, view) in _frameViews)
            if (view.OriginLocked && Docking.Tabs.Get(id)?.Key is { } key && ResourceTypes.SplitKey(key) is var (_, name)) names.Add(name);
        return names;
    }

    /// <summary>
    /// What the collision and the origin of a sprite do when new frames give it another size: the saved choice, or the answer of the dialog (null when it was cancelled).
    /// <paramref name="more"/> counts the other sprites the same answer is for; <paramref name="saved"/> is <see cref="SavedSizeChange"/>, returned as it is when nothing is asked.
    /// </summary>
    private async Task<SpriteSizeChange?> ChooseSizeChangeAsync(SpriteResized sprite, int more, SpriteSizeChange saved)
    {
        var settings = Workspaces.Settings.Current;
        if (settings.SizeCollision != SizeCollisionPolicy.Ask) return saved;
        if (SizeChangeChooser is { } test) return await test(sprite) is { } answer ? answer with { LockedOrigins = saved.LockedOrigins } : null;
        var message = Loc.Current.Format("replaceSize.spriteMessage", ("sprite", Shown("sprites", sprite.Sprite)), ("pw", sprite.Width), ("ph", sprite.Height), ("sw", sprite.OldWidth), ("sh", sprite.OldHeight));
        if (more > 0) message += " " + Loc.Current.Format("replaceSize.more", ("count", more));
        var window = new ReplaceSizeWindow(message, saved);
        if (!await window.AskAsync(this)) return null;
        if (window.Remember) RememberSizeChange(window.SizeChange);
        return window.SizeChange with { LockedOrigins = saved.LockedOrigins };
    }

    private void RememberSizeChange(SpriteSizeChange change) =>
        Workspaces.Settings.Update(x => x with { SizeCollision = change.KeepCollision ? SizeCollisionPolicy.Keep : SizeCollisionPolicy.Fit, SizeAnchor = change.Anchor });

    /// <summary>Test hook: answers what the collision and the origin do without a dialog (null cancels).</summary>
    internal Func<SpriteResized, Task<SpriteSizeChange?>>? SizeChangeChooser { get; set; }

    /// <summary>Test hook: answers the size choice without a dialog.</summary>
    internal Func<bool, Task<(ReplaceSizePolicy Choice, bool Grow)?>>? SizeChooser { get; set; }

    /// <summary>Puts a picture file on one frame of a sprite; one undoable step. Used by Replace Frame and by a picture dropped on a sprite tab.</summary>
    private async Task ReplaceFrameFromAsync(Workspace workspace, string sprite, int frame, string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var picture = FramePicture.FromBytes(bytes); // refuses what cannot be read before it reaches the history
            EditCommand command;
            (ReplaceSizePolicy Choice, bool Grow, SpriteSizeChange? Size) way = (ReplaceSizePolicy.Ask, false, null);
            bool differs;
            (int Width, int Height) spot, box;
            using (workspace.Lock.Read())
            {
                differs = FramePicture.SizeDiffers(workspace.Data, sprite, frame, picture);
                var target = workspace.Data.Sprites.First(s => s?.Name?.Content == sprite);
                var item = target.Textures[frame].Texture ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}.");
                (spot, box) = ((item.TargetWidth, item.TargetHeight), ((int)target.Width, (int)target.Height));
            }

            if (differs)
            {
                if (await ChooseSizeAsync(picture.Width, picture.Height, spot.Width, spot.Height, true, box) is not { } chosen) return;
                way = chosen;
                // a saved own size grows the sprite without the dialog, so the collision and the origin are asked here
                if (way.Grow && way.Size is null)
                {
                    way.Size = await ChooseSizeChangeAsync(new SpriteResized(sprite, box.Width, box.Height, Math.Max(box.Width, picture.Width), Math.Max(box.Height, picture.Height)), 0, SavedSizeChange());
                    if (way.Size is null) return;
                }
            }

            if (Workspaces.Current != workspace) return; // the file closed or changed while the question was open
            using (workspace.Lock.Read()) command = FramePicture.ReplaceFrameWith(workspace.Data, sprite, frame, picture, way.Choice, way.Grow ? way.Size : null);
            workspace.Edit(command);
            Notify(NotificationLevel.Info, Loc.Current.Format("sprites.replaced", ("frame", frame), ("sprite", Shown("sprites", sprite))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MagickException or InvalidDataException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("sprites.badPicture", ("name", Path.GetFileName(path)), ("reason", e.Message)));
        }
    }
}
