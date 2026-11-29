using System.Security.Cryptography;
using System.Text;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Core.ModPack;

/// <summary>
/// A content hash of one resource, taken from the library's hash of the whole file (every property, room layers and tiles, audio bytes, glyphs, masks,
/// events, code). Pictures are hashed by pixels, not by their place on the texture page, so a repacked page changes nothing. The library hashes the whole
/// file at once, so the first lookup is slow on a big file: call it off the UI thread. <paramref name="path"/> is the data file on disk; it lets the hash read sound data kept in audio group files beside it.
/// </summary>
public sealed class Fingerprinter(GameMakerData data, string? path = null) : IDisposable
{
    private TextureWorker? _worker;
    private Dictionary<string, Dictionary<string, string>>? _all;

    // The library's group of each Explorer type.
    private static readonly Dictionary<string, string> Groups = new()
    {
        ["sprites"] = "Sprites",
        ["tileSets"] = "Backgrounds",
        ["sounds"] = "Sounds",
        ["paths"] = "Paths",
        ["scripts"] = "Scripts",
        ["shaders"] = "Shaders",
        ["fonts"] = "Fonts",
        ["timelines"] = "Timelines",
        ["objects"] = "GameObjects",
        ["rooms"] = "Rooms",
        ["extensions"] = "Extensions",
        ["sequences"] = "Sequences",
        ["animationCurves"] = "AnimationCurves",
        ["particleSystems"] = "ParticleSystems",
        ["code"] = "CodeEntries",
    };

    /// <summary>The hash, or null when the data file has no such resource.</summary>
    public string? Of(string type, string name)
    {
        if (!Groups.TryGetValue(type, out var group)) return null;
        _all ??= ResourceHashService.HashAll(data, path);
        if (!_all[group].TryGetValue(name, out var hash)) return null;
        // The library hashes a tile set's grid but not its picture, and a particle system only by the names of its emitters.
        if (type == "tileSets" && PropertyModel.FindRoot(data, type, name) is { } root) return Combine(hash, Textures(root).Select(item => Pixels(item, name)));
        if (type == "particleSystems" && data.ParticleSystems.FirstOrDefault(p => p?.Name?.Content == name) is { } system)
            return Combine(hash, system.Emitters.Select(e => Encoding.UTF8.GetBytes(_all["ParticleSystemEmitters"].GetValueOrDefault(e?.Resource?.Name?.Content ?? "", ""))));
        return hash;
    }

    private static string Combine(string hash, IEnumerable<byte[]> parts)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        all.AppendData(Encoding.UTF8.GetBytes(hash));
        foreach (var part in parts) all.AppendData(part);
        return Convert.ToHexString(all.GetHashAndReset());
    }

    public static IEnumerable<GameMakerTexturePageItem> Textures(object root) => root switch
    {
        GameMakerSprite sprite => sprite.Textures.Select(t => t.Texture).OfType<GameMakerTexturePageItem>(),
        GameMakerBackground background => new[] { background.Texture }.OfType<GameMakerTexturePageItem>(),
        _ => [],
    };

    private byte[] Pixels(GameMakerTexturePageItem item, string name)
    {
        _worker ??= new TextureWorker();
        try
        {
            using var image = _worker.GetTextureFor(item, name);
            using var pixels = image.GetPixels();
            return pixels.ToByteArray(PixelMapping.RGBA) ?? [];
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or ImageMagick.MagickException)
        {
            // One unreadable picture must not stop the whole comparison; it counts as its own marker.
            return System.Text.Encoding.UTF8.GetBytes("unreadable:" + name);
        }
    }

    /// <summary>Every instance of the room once; a layer lists the same objects as the room's own list.</summary>
    public static IEnumerable<GameMakerRoom.GameObject> InstancesOf(GameMakerRoom room) =>
        RoomInstanceCommand.Lists(room).SelectMany(l => l).DistinctBy(i => i.InstanceID);

    public void Dispose() => _worker?.Dispose();
}
