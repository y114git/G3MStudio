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
/// Files that are not there are looked for beside <paramref name="original"/>, the data file this one was built from.
/// </summary>
public sealed class Fingerprinter(GameMakerData data, string? path = null, string? original = null) : IDisposable
{
    /// <summary>What <see cref="Unread"/> names: the pictures of a sprite, tile set or font, or the audio of a sound.</summary>
    public const string Pictures = "pictures", Audio = "audio";

    private readonly string? _folder = path is null ? null : Path.GetDirectoryName(Path.GetFullPath(path));
    private readonly Dictionary<string, Dictionary<string, object>> _roots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int?> _groupCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?[]?> _groupHashes = new(StringComparer.Ordinal);
    private TextureWorker? _worker;
    private readonly List<GameMakerEmbeddedTexture> _pages = []; // the pages the worker holds decoded, the last used at the end
    private long _held;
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
        // The library hash of a tile set and a font holds the picture's place on its texture page, so a repack would change it: the rows without the place, and the pixels, stand for it.
        // A particle system is hashed by the library only by the names of its emitters.
        if (type is "tileSets" or "fonts" && Root(type, name) is { } root) return Combine("", RowsWithoutPlace(root).Concat(PictureOf(root).Select(item => Pixels(item, name))));
        if (type == "particleSystems" && data.ParticleSystems.FirstOrDefault(p => p?.Name?.Content == name) is { } system)
            return Combine(hash, system.Emitters.Select(e => Encoding.UTF8.GetBytes(_all["ParticleSystemEmitters"].GetValueOrDefault(e?.Resource?.Name?.Content ?? "", ""))));
        return hash;
    }

    /// <summary>
    /// What of the resource cannot be read in this file, so its content cannot be compared: <see cref="Pictures"/> (a texture page stored outside the data file that is not there,
    /// or a frame outside its page) or <see cref="Audio"/> (an audio group or streamed file that is not there, or an entry it lacks). Null when everything can be read.
    /// </summary>
    public string? Unread(string type, string name)
    {
        if (type is "sprites" or "tileSets" or "fonts")
            return Root(type, name) is { } root && PictureOf(root).Any(item => !Readable(item)) ? Pictures : null;
        return type == "sounds" && SoundOf(name) is { } sound && !AudioAt(sound).Readable ? Audio : null;
    }

    /// <summary>
    /// The hash of a resource for telling whether it changed between two files. It is <see cref="Of"/> except for a sound, whose audio is taken by content: the number of its entry in the
    /// audio group file is left out (adding a sound renumbers the ones after it), audio replaced but not saved yet counts, and a streamed sound counts by the bytes of its file.
    /// Null when the audio could not be read after all (an entry or a file that fails while it is read).
    /// </summary>
    public string? Content(string type, string name)
    {
        if (type != "sounds" || SoundOf(name) is not { } sound) return Of(type, name);
        return AudioHash(sound) is { } audio ? Combine(Shape(type, name), [Encoding.UTF8.GetBytes(audio)]) : null;
    }

    /// <summary>The pixels of each frame of a sprite, tile set or font as a hash, null for a frame that cannot be read: frames both files can read are compared even when others cannot.</summary>
    public IReadOnlyList<string?> Frames(string type, string name) =>
        Root(type, name) is { } root ? [.. PictureOf(root).Select(item => Readable(item) ? Convert.ToHexString(SHA256.HashData(Pixels(item, name))) : null)] : [];

    /// <summary>
    /// True when <see cref="Of"/> may miss a change that <see cref="Content"/> sees: a sound whose audio is held for the next save, or one streamed from its own file (the library hashes only its name).
    /// </summary>
    public bool NeedsContent(string type, string name) =>
        type == "sounds" && SoundOf(name) is { } sound && (ExternalAudio.Of(data)?.Held(sound) is not null || ExternalAudio.Locate(data, _folder, sound) is { Kind: ExternalKind.Streamed });

    /// <summary>
    /// The hash of a resource without the content <see cref="Unread"/> names and without where that content sits (texture page places, audio entry numbers): what can be compared when the content cannot.
    /// </summary>
    public string Shape(string type, string name)
    {
        if (Root(type, name) is not { } root) return "";
        // A sprite keeps its frames' places in Textures[...] (the list's own row, its frame count, stays), a sound its entry number and embedded audio in AudioID and AudioFile.
        string[] places = type switch { "sprites" => ["Textures["], "sounds" => ["AudioID", "AudioFile"], _ => ["Texture"] };
        var rows = PropertyModel.Describe(root).Where(r => !places.Any(p => r.Path.StartsWith(p, StringComparison.Ordinal))).Select(r => Encoding.UTF8.GetBytes(r.Path + "=" + r.Value + (char)10));
        if (root is not GameMakerSprite sprite) return Combine("", rows);
        // The rows list at most 50 frames and show a mask only by its size, so every frame's size and every mask's bits are added.
        var frames = Textures(sprite).Select(i => Encoding.UTF8.GetBytes(FormattableString.Invariant($"frame {i.SourceWidth}x{i.SourceHeight} {i.TargetX},{i.TargetY} {i.TargetWidth}x{i.TargetHeight} {i.BoundingWidth}x{i.BoundingHeight}\n")));
        var masks = (sprite.CollisionMasks ?? []).Select(m => m?.Data is { } bits ? SHA256.HashData(bits) : [0]);
        return Combine("", rows.Concat(frames).Concat(masks));
    }

    // The resource of a type by name, the first of that name as PropertyModel.FindRoot finds it, from an index built once per type.
    private object? Root(string type, string name)
    {
        if (!_roots.TryGetValue(type, out var byName))
        {
            _roots[type] = byName = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var item in ResourceTypes.All.FirstOrDefault(t => t.Key == type)?.Items(data) ?? []) byName.TryAdd(ResourceTypes.NameOf(item), item);
        }

        return byName.GetValueOrDefault(name);
    }

    private GameMakerSound? SoundOf(string name) => Root("sounds", name) as GameMakerSound;

    // A frame can be read when its page has a picture that was loaded (an external page that is not there gives a 1x1 stand-in) and the frame lies inside it.
    private static bool Readable(GameMakerTexturePageItem item) =>
        item.TexturePage is { } page && page.TextureData?.Image is { } image && (!page.TextureExternal || page.TextureLoaded)
        && item.SourceWidth > 0 && item.SourceHeight > 0 && item.SourceX + item.SourceWidth <= image.Width && item.SourceY + item.SourceHeight <= image.Height;

    // Where the audio of a sound is (null: in the data file, or it has none) and whether it can be read there. Reads no audio bytes.
    private (bool Readable, ExternalSource? Source) AudioAt(GameMakerSound sound)
    {
        if (ExternalAudio.Locate(data, _folder, sound) is not { } source) return (true, null);
        if (!source.Exists && original is not null && ExternalAudio.Locate(data, Path.GetDirectoryName(original), sound) is { Exists: true } other) source = other;
        if (source.Kind == ExternalKind.Group && ExternalAudio.Of(data)?.Held(sound) is not null) return (true, source);
        if (!source.Exists) return (false, source);
        return (source.Kind == ExternalKind.Streamed || sound.AudioID < GroupCount(source.Path), source);
    }

    private string? AudioHash(GameMakerSound sound)
    {
        var (readable, source) = AudioAt(sound);
        if (!readable) return null;
        try
        {
            if (source is null) return Convert.ToHexString(SHA256.HashData(sound.AudioFile?.Data ?? []));
            if (source.Kind == ExternalKind.Streamed)
            {
                using var stream = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Convert.ToHexString(SHA256.HashData(stream));
            }

            if (ExternalAudio.Of(data)?.Held(sound) is { } held) return Convert.ToHexString(SHA256.HashData(held));
            return GroupHashes(source.Path) is { } hashes && sound.AudioID < hashes.Length ? hashes[sound.AudioID] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A group file is opened only for as long as it is read, as the library does: a save may be replacing it beside the data file.
    private int GroupCount(string file)
    {
        if (!_groupCounts.TryGetValue(file, out var count)) _groupCounts[file] = count = ReadGroup(file, group => group.Count);
        return count ?? 0;
    }

    // The hash of every entry of a group file, read once when the first sound in it is compared by its audio.
    private string?[]? GroupHashes(string file)
    {
        if (!_groupHashes.TryGetValue(file, out var hashes))
            _groupHashes[file] = hashes = ReadGroup(file, group => Enumerable.Range(0, group.Count).Select(i => EntryHash(group, i)).ToArray());
        return hashes;
    }

    // One entry that cannot be read leaves only its own sound uncompared.
    private static string? EntryHash(AudioGroupFile group, int id)
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(group.GetEntry(id).Span));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    private static T? ReadGroup<T>(string file, Func<AudioGroupFile, T> read)
    {
        try
        {
            using var group = AudioGroupFile.Open(file);
            return read(group);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return default;
        }
    }

    private static IEnumerable<byte[]> RowsWithoutPlace(object root) =>
        PropertyModel.Describe(root).Where(r => !r.Path.StartsWith("Texture", StringComparison.Ordinal)).Select(r => Encoding.UTF8.GetBytes(r.Path + "=" + r.Value + (char)10));

    private static IEnumerable<GameMakerTexturePageItem> PictureOf(object root) => root is GameMakerFont font ? new[] { font.Texture }.OfType<GameMakerTexturePageItem>() : Textures(root);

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
        Keep(_worker, item.TexturePage);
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

    /// <summary>How many bytes of decoded pages stay at hand.</summary>
    internal long PageBudget { get; init; } = Math.Min(512L << 20, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 8);

    // The worker keeps each page it decodes, and all the pages of a big game do not fit in memory. Sprites jump between pages, so the recently used ones stay.
    private void Keep(TextureWorker worker, GameMakerEmbeddedTexture? page)
    {
        if (page is null) return;
        if (!_pages.Remove(page)) _held += Bytes(page);
        _pages.Add(page);
        while (_held > PageBudget && _pages.Count > 1)
        {
            _held -= Bytes(_pages[0]);
            worker.Evict(_pages[0]);
            _pages.RemoveAt(0);
        }
    }

    private static long Bytes(GameMakerEmbeddedTexture page) => page.TextureData?.Image is { } image ? 4L * image.Width * image.Height : 0;

    /// <summary>Every instance of the room once; a layer lists the same objects as the room's own list.</summary>
    public static IEnumerable<GameMakerRoom.GameObject> InstancesOf(GameMakerRoom room) =>
        RoomInstanceCommand.Lists(room).SelectMany(l => l).DistinctBy(i => i.InstanceID);

    public void Dispose() => _worker?.Dispose();
}
