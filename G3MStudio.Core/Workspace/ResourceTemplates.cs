using System.Globalization;
using G3MLib.DataFile;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>The edit that makes a new resource from its template: a room of 1024 by 768 with one Instances layer (when the game uses layers), an empty object, path or timeline, a script (a global one holds its empty function), a second of silence for a sound.</summary>
public static class ResourceTemplates
{
    public static EditCommand New(GameMakerData data, string type, string name, bool force = false, bool global = false)
    {
        var create = new ResourceListCommand(type, ResourceListCommand.New, name, force, global);
        // Like GameMaker's own new script: with its function there from the start, a call written before the body links to the function.
        if (type == "scripts" && global && ScriptCalls.HasFunctions(data) && RenameService.IsValidName(name) && data.Code?.ByName("gml_GlobalScript_" + name) is null)
            return new GroupCommand([create, new EditCodeCommand("gml_GlobalScript_" + name, $"function {name}()\n{{\n}}")]);
        if (type != "rooms" || !data.Rooms.Any(r => r?.Layers?.Count > 0)) return create;
        return new GroupCommand([create, new RoomLayerCommand(name, RoomLayerCommand.AddInstances, 0, "Instances")]);
    }

    /// <summary>The edit that makes a new font named <paramref name="name"/> from a TrueType or OpenType file (one undo step): the template font, its glyphs drawn from the file.</summary>
    public static EditCommand NewFont(GameMakerData data, string name, byte[] fontFile) =>
        new GroupCommand([New(data, "fonts", name), new FontReplaceCommand(name, fontFile, allCharacters: true)]);

    /// <summary>The edit that makes a new sprite named <paramref name="name"/> from the pictures (one undo step): the template sprite, then the frames as its own pictures, with the box, margins and mask of their size.</summary>
    public static EditCommand NewSprite(GameMakerData data, string name, IReadOnlyList<PixelBuffer> frames, bool force = false)
    {
        if (frames.Count == 0) throw new InvalidDataException("There are no frames to save.");
        var (w, h) = (frames[0].Width, frames[0].Height);
        if (frames.Any(f => (f.Width, f.Height) != (w, h))) throw new InvalidDataException("The frames differ in size.");
        SetPropertyCommand Set(string path, int value) => new("sprites", name, path, value.ToString(CultureInfo.InvariantCulture));
        return new GroupCommand([ResourceTemplates.New(data, "sprites", name, force), new FramesImportCommand(name, FramePicture.ToPngs(frames, FramePicture.MaxPngBytes), true),
            Set("Width", w), Set("Height", h), Set("MarginLeft", 0), Set("MarginTop", 0), Set("MarginRight", w - 1), Set("MarginBottom", h - 1), new RecalcMaskCommand(name)]);
    }
}
