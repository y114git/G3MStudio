using G3MLib.DataFile.References;
using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

/// <summary>What a plain file becomes on import: a picture a sprite, a WAV, OGG or MP3 file a sound, a GML text a script; and the resource name a file gives.</summary>
public static class FileImport
{
    internal static readonly string[] Pictures = [".png", ".bmp", ".gif", ".jpg", ".jpeg", ".webp"];

    /// <summary>The resource type the file makes ("sprites", "sounds", "scripts"), or null when the extension is not one of them.</summary>
    public static string? TypeOf(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return Pictures.Contains(extension) ? "sprites" : extension is ".wav" or ".ogg" or ".mp3" ? "sounds" : extension == ".gml" ? "scripts" : null;
    }

    /// <summary>True for a TrueType or OpenType font file or collection by its extension (.ttf, .otf, .ttc, .otc).</summary>
    public static bool IsFont(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc" or ".otc";

    /// <summary>A free resource name from the file name: other characters become underscores, a leading digit gets one, a taken name gets a number.</summary>
    public static string NameFor(GameMakerData data, string path)
    {
        var stem = Clean(Path.GetFileNameWithoutExtension(path));
        var name = stem;
        for (var n = 1; RenameService.IsNameInUse(data, name) || data.Code?.ByName("gml_Script_" + name) is not null; n++) name = $"{stem}_{n}";
        return name;
    }

    /// <summary>A resource name from a file name: other characters become underscores and a leading digit gets one.</summary>
    public static string Clean(string stem)
    {
        var name = new string([.. stem.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_')]);
        return name.Length == 0 || char.IsAsciiDigit(name[0]) ? "_" + name : name;
    }
}
