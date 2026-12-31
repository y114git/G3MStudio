namespace G3MStudio.Core.Commands;

public static partial class AppCommands
{
    public const string WorkspaceOpen = "workspaceOpen";
    public const string TabHistoryBack = "tabHistoryBack", TabHistoryForward = "tabHistoryForward";

    /// <summary>Set while a resource is selected in the Explorer or open in the tab in front, which rename, duplicate, move, delete and copy name work on.</summary>
    public static string CanNew(string type) => "canNew." + type;

    public const string ResourceSelected = "resourceSelected";

    /// <summary>Set while the tab in front is a sprite, a room, a sound, a font or a tile set, which the commands of the Sprite, Room, Sound, Font and Tile Set menus work on.</summary>
    public const string SpriteTab = "spriteTab", PictureTab = "pictureTab", SoundTab = "soundTab", RoomTab = "roomTab", FontTab = "fontTab", TileSetTab = "tileSetTab", ProjectOn = "projectOn", ProjectOff = "projectOff", StudioProjectOn = "studioProjectOn", UtmtOn = "utmtOn";

    /// <summary>
    /// The macOS defaults of the commands whose usual keys the system takes there. In shortcut text Ctrl reads as Cmd on macOS and Control is the Control key itself.
    /// Cmd+Tab switches apps, F11 shows the desktop, Cmd+Opt+H hides the other apps, and Opt with an arrow moves by word in text; these follow Safari, Xcode and VS Code for Mac instead.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Shortcut, string[] Aliases)> MacDefaults = new Dictionary<string, (string, string[])>
    {
        ["tabs.next"] = ("Ctrl+Shift+OemCloseBrackets", ["Control+Tab", "Ctrl+PageDown"]),
        ["tabs.previous"] = ("Ctrl+Shift+OemOpenBrackets", ["Control+Shift+Tab", "Ctrl+PageUp"]),
        ["view.fullscreen"] = ("Control+Ctrl+F", []),
        ["dock.toggleAll"] = ("Control+Ctrl+H", []),
        ["tabs.back"] = ("Control+OemMinus", []),
        ["tabs.forward"] = ("Control+Shift+OemMinus", []),
        ["code.expandSelection"] = ("Control+Ctrl+Shift+Right", []),
        ["code.shrinkSelection"] = ("Control+Ctrl+Shift+Left", []),
    };

    public static CommandRegistry Create(IShell shell) => Create(shell, OperatingSystem.IsMacOS());

    public static CommandRegistry Create(IShell shell, bool macOS)
    {
        var registry = new CommandRegistry();
        AddFileAndRun(registry, shell);
        AddEditAndMods(registry, shell);
        AddViewAndTools(registry, shell);
        AddOrganize(registry, shell);
        AddNavigation(registry, shell);
        foreach (var (id, shortcut) in CodeCommands) registry.Add(new Command(id, shortcut, () => shell.CodeCommand(id), CodeTab));
        foreach (var (id, shortcut) in ImageCommands) registry.Add(new Command(id, shortcut, () => shell.ImageCommand(id), ImageTab, Aliases: ImageAliases.GetValueOrDefault(id)));
        if (macOS)
            foreach (var (id, (shortcut, aliases)) in MacDefaults) registry.SetDefaults(id, shortcut, aliases);
        if (Mobile)
        {
            foreach (var id in DesktopOnly) registry.SetRun(id, () => shell.DesktopOnly(id));
            registry.Remove("view.fullscreen"); // the app fills the screen there already
        }
        return registry;
    }

    private static void AddFileAndRun(CommandRegistry registry, IShell shell)
    {
        void Add(string id, string? shortcut, Action run, string? when = null, string[]? aliases = null) => registry.Add(new Command(id, shortcut, run, when, Aliases: aliases));

        Add("file.newData", "Ctrl+N", shell.NewDataFile);
        Add("file.open", "Ctrl+O", shell.OpenDataFile);
        Add("file.save", "Ctrl+S", shell.Save, WorkspaceOpen);
        Add("file.saveAs", "Ctrl+Shift+S", shell.SaveAs, WorkspaceOpen);
        Add("file.saveCopy", null, shell.SaveCopy, WorkspaceOpen);
        Add("file.revert", null, shell.RevertToSaved, WorkspaceOpen);
        Add("file.exportSelection", null, shell.ExportSelection, WorkspaceOpen);
        Add("file.exportAll", null, shell.ExportAll, WorkspaceOpen);
        Add("file.exportYy", null, shell.ExportYy, WorkspaceOpen);
        Add("file.transfer", null, shell.Transfer, WorkspaceOpen);
        Add("file.import", null, shell.ImportResources, WorkspaceOpen);
        Add("file.importFromData", null, shell.ImportFromDataFile, WorkspaceOpen);
        Add("file.importPackage", null, shell.ImportPackage, WorkspaceOpen);
        Add("file.importFiles", null, shell.ImportFiles, WorkspaceOpen);
        Add("file.importSheetNew", null, shell.NewSpriteFromSheet, WorkspaceOpen);
        Add("file.importFontNew", null, shell.NewFontFromFile, WorkspaceOpen);
        Add("file.importCodeFolder", null, shell.ImportCodeFolder, WorkspaceOpen);
        Add("file.importCodeFiles", null, shell.ImportCodeFiles, WorkspaceOpen);
        Add("help.checkUpdates", null, shell.CheckForUpdates);
        Add("run.game", "F5", shell.RunGame, WorkspaceOpen);
        Add("run.withRuntime", null, shell.RunWithRuntime, WorkspaceOpen);
        Add("run.restart", "Ctrl+F5", shell.RestartGame, WorkspaceOpen);
        Add("run.stop", "Shift+F5", shell.StopGame);
        Add("edit.editAudio", null, shell.EditAudio, WorkspaceOpen);
        Add("edit.replaceAudio", null, shell.ReplaceAudio, WorkspaceOpen);
        Add("edit.generateSound", null, shell.GenerateSound, WorkspaceOpen);
        Add("edit.recordSound", null, shell.RecordSound, WorkspaceOpen);
        Add("edit.exportAudio", null, shell.ExportAudio, WorkspaceOpen);
        Add("edit.playSound", null, shell.PlaySound, SoundTab);
        Add("edit.stopSound", null, shell.StopSound, SoundTab);
        Add("edit.loopSound", null, shell.LoopSound, SoundTab);
        Add("edit.replaceFont", null, shell.ReplaceFont, FontTab);
        Add("edit.editImage", null, shell.EditImage, PictureTab);
        Add("edit.replaceFrame", null, shell.ReplaceFrame, SpriteTab);
        Add("edit.duplicateFrame", null, shell.DuplicateFrame, SpriteTab);
        Add("edit.addFrame", null, shell.AddFrame, SpriteTab);
        Add("edit.resizeSprite", null, shell.ResizeSprite, SpriteTab);
        Add("edit.spritePlay", null, shell.SpritePlay, SpriteTab);
        Add("edit.spriteLoop", null, shell.SpriteLoop, SpriteTab);
        Add("edit.spriteOnion", null, shell.SpriteOnion, SpriteTab);
        Add("edit.spriteLockOrigin", null, shell.SpriteLockOrigin, SpriteTab);
        Add("edit.recalculateMask", null, shell.RecalculateMask, SpriteTab);
        Add("edit.importMask", null, shell.ImportMask, SpriteTab);
        Add("edit.exportMask", null, shell.ExportMask, SpriteTab);
        Add("edit.exportGif", null, shell.ExportGif, SpriteTab);
        Add("edit.importSheet", null, shell.ImportSheet, SpriteTab);
        Add("edit.replaceFramesFromFiles", null, shell.ReplaceFramesFromFiles, SpriteTab);
        Add("edit.exportFrames", null, shell.ExportFrames, SpriteTab);
        Add("edit.exportAllAudio", null, shell.ExportAllAudio, WorkspaceOpen);
        Add("edit.removeFrame", null, shell.RemoveFrame, SpriteTab);
        Add("mods.createPatch", null, shell.CreatePatch, WorkspaceOpen);
        Add("mods.applyPatch", null, shell.ApplyPatch);
        Add("mods.mergePatches", null, shell.MergePatches);
        Add("mods.compareDataFiles", null, shell.CompareDataFiles);
        Add("mods.exportPack", null, shell.ExportModPack, WorkspaceOpen);
        Add("mods.rememberBase", null, shell.RememberModBase, WorkspaceOpen);
        Add("mods.clearBase", null, shell.ClearModBase);
        Add("settings.resetPrompts", null, shell.ResetPrompts);
        Add("run.migrateOptions", null, shell.MigrateRunOptions, WorkspaceOpen);
        Add("mods.applyPack", null, shell.ApplyModPack, WorkspaceOpen);
        Add("tools.exportPage", null, shell.ExportPage, WorkspaceOpen);
        Add("tools.replacePage", null, shell.ReplacePage, WorkspaceOpen);
        Add("tools.resizePage", null, shell.ResizePage, WorkspaceOpen);
        Add("tools.repackTextures", null, shell.RepackTextures, WorkspaceOpen);
        Add("tools.checkData", null, shell.CheckData, WorkspaceOpen);
        Add("tools.repairData", null, shell.RepairData, WorkspaceOpen);
        Add("room.creationCode", null, shell.ShowCreationCode, RoomTab);
        Add("room.creationOrder", null, shell.ShowCreationOrder, RoomTab);
        Add("room.exportTiles", null, shell.ExportTiles, RoomTab);
        Add("room.importTiles", null, shell.ImportTiles, RoomTab);
        Add("room.imageToTiles", null, shell.ConvertImageToTiles, RoomTab);
        Add("room.play", "Ctrl+Shift+F5", shell.PlayRoom, RoomTab);
        Add("room.savePng", null, shell.SaveRoomPng, RoomTab);
        Add("room.autoTile", null, shell.ToggleAutoTile, RoomTab);
        Add("room.retileSelection", null, shell.RetileSelection, RoomTab);
        Add("room.addLayer", null, shell.AddRoomLayer, RoomTab);
        Add("room.duplicateLayer", null, shell.DuplicateRoomLayer, RoomTab);
        Add("room.toggleGrid", null, shell.ToggleRoomGrid, RoomTab);
        Add("room.toggleSnap", null, shell.ToggleRoomSnap, RoomTab);
        Add("room.zoomFit", null, shell.FitRoomView, RoomTab);
        Add("room.zoomActual", null, shell.ActualRoomView, RoomTab);
    }

    private static void AddEditAndMods(CommandRegistry registry, IShell shell)
    {
        void Add(string id, string? shortcut, Action run, string? when = null, string[]? aliases = null) => registry.Add(new Command(id, shortcut, run, when, Aliases: aliases));

        Add("mods.exportMod", null, shell.ExportMod, WorkspaceOpen);
        Add("mods.validatePatch", null, shell.ValidatePatch);
        Add("mods.applyMod", null, shell.ApplyMod);
        Add("mods.applyXDelta", null, shell.ApplyXDelta);
        Add("mods.createXDelta", null, shell.CreateXDelta);
        Add("mods.applyBps", null, shell.ApplyBps);
        Add("file.close", "Ctrl+Alt+W", shell.CloseWorkspace, WorkspaceOpen);
        Add("file.exit", "Ctrl+Q", shell.Exit);
        Add("edit.undo", "Ctrl+Z", shell.Undo, WorkspaceOpen);
        Add("edit.redo", "Ctrl+Y", shell.Redo, WorkspaceOpen, ["Ctrl+Shift+Z"]); // Ctrl+Shift+Z is redo in most editors and the only redo on macOS
        Add("project.open", null, shell.OpenProject);
        Add("project.new", null, shell.NewProject, ProjectOff);
        Add("project.enable", null, shell.EnableProject, ProjectOff);
        Add("project.close", null, shell.CloseProject, ProjectOn);
        Add("project.sync", null, shell.SyncProject, ProjectOn);
        Add("project.options", null, shell.ProjectOptions, ProjectOn);
        Add("project.convert", null, shell.ConvertProject, ProjectOn);
        Add("project.resolve", null, shell.ResolveExternalChange, ProjectOn);
        Add("project.snapshots", null, shell.ShowProjectSnapshots, StudioProjectOn);
        Add("project.pending", null, shell.ShowPendingAssets, UtmtOn);
        Add("project.moveDataFile", null, shell.MoveDataFile, ProjectOn);
        Add("project.disable", null, shell.DisableProject, ProjectOn);
        foreach (var panel in Panels) Add("view.panel." + panel.ToLowerInvariant(), null, () => shell.ShowPanel(panel));
        Add("edit.rename", "F2", shell.Rename, ResourceSelected);
        Add("edit.delete", null, shell.DeleteResource, ResourceSelected);
        Add("edit.duplicate", null, shell.DuplicateResource, ResourceSelected);
        Add("edit.copyToOtherFile", null, shell.CopyToOtherFile, WorkspaceOpen);
        Add("edit.reveal", null, shell.RevealInExplorer, WorkspaceOpen);
        Add("edit.toggleFavourite", null, shell.ToggleFavourite, WorkspaceOpen);
        Add("edit.addTag", null, shell.AddTag, WorkspaceOpen);
        Add("edit.moveUp", "Ctrl+Alt+Up", shell.MoveResourceUp, ResourceSelected);
        Add("edit.moveDown", "Ctrl+Alt+Down", shell.MoveResourceDown, ResourceSelected);
        Add("edit.moveTop", "Ctrl+Alt+Home", shell.MoveResourceTop, ResourceSelected);
        Add("edit.moveBottom", "Ctrl+Alt+End", shell.MoveResourceBottom, ResourceSelected);
        Add("edit.copyName", null, shell.CopyName, ResourceSelected);
        Add("edit.findUnreferenced", null, shell.FindUnreferenced, WorkspaceOpen);
        Add("edit.findChildren", null, shell.FindChildren, WorkspaceOpen);
        Add("tabs.next", "Ctrl+Tab", shell.NextTab, WorkspaceOpen, ["Ctrl+PageDown"]);
        Add("tabs.previous", "Ctrl+Shift+Tab", shell.PreviousTab, WorkspaceOpen, ["Ctrl+PageUp"]);
        foreach (var type in Workspace.ResourceListCommand.Creatable) Add("file.new." + type, null, () => shell.NewResource(type), CanNew(type));
        Add("edit.selectAll", "Ctrl+A", shell.SelectAll, WorkspaceOpen);
        Add("edit.find", "Ctrl+F", shell.Find, WorkspaceOpen);
        Add("edit.findInCode", "Ctrl+Shift+F", shell.ShowSearch, WorkspaceOpen);
        Add("edit.replaceInCode", "Ctrl+Shift+H", shell.ShowReplace, WorkspaceOpen);
        Add("edit.assetNumbers", null, shell.ReplaceAssetNumbers, WorkspaceOpen);
        Add("edit.findUsages", "Shift+F12", shell.FindUsages, WorkspaceOpen);
        Add("edit.findUses", null, shell.FindUses, WorkspaceOpen);
    }
}
