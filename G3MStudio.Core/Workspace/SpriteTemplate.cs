using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using ImageMagick;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// The template of a new sprite: one transparent frame of 32 by 32 pixels, origin at the top left, a rectangle collision box over the whole frame.
/// The frame goes on a small texture page of its own that is added to the sprite's texture group; no other page is packed again, so it is quick on any game and
/// <see cref="ResourceListCommand"/> can undo it (the library's whole-group repack stops on some games).
/// </summary>
public static class SpriteTemplate
{
    public const int Size = 32;
    private const int PageSize = 64;

    /// <summary>The texture group the new page joins: the group of the first page kept in the data file, or null when the file has none (older games).</summary>
    public static GameMakerTextureGroupInfo? GroupOf(GameMakerData data) => data.EmbeddedTextures.FirstOrDefault(t => !t.TextureExternal)?.TextureInfo;

    /// <summary>
    /// Puts a picture on a texture page of its own (a power of two, at least 64 pixels, transparent around it) that joins the first group, and returns its page item.
    /// <see cref="RemoveItem"/> takes it out again.
    /// </summary>
    public static GameMakerTexturePageItem AddItem(GameMakerData data, MagickImage picture, GameMakerEmbeddedTexture? like = null)
    {
        // A page made in place of another joins that page's texture group, so the game loads it with the resources it served.
        var group = like is null ? GroupOf(data) : like.TextureInfo; // null in older games, which keep no texture groups
        // A file with no page of its own (all external, or none at all) gets a PNG page with the model's defaults.
        var template = like ?? data.EmbeddedTextures.FirstOrDefault(t => !t.TextureExternal);
        var (w, h) = (checked((ushort)picture.Width), checked((ushort)picture.Height));
        var side = Math.Max(PageSize, (int)System.Numerics.BitOperations.RoundUpToPowerOf2(Math.Max(picture.Width, picture.Height)));
        using var canvas = new MagickImage(MagickColors.Transparent, (uint)side, (uint)side);
        canvas.Composite(picture, 0, 0, CompositeOperator.Copy);
        var page = new GameMakerEmbeddedTexture
        {
            TextureData = new GameMakerEmbeddedTexture.TexData { Image = PageImage(canvas, template?.TextureData.Image.Format ?? GMImage.ImageFormat.Png) },
            IndexInGroup = group?.TexturePages.Count ?? 0,
            TextureWidth = side,
            TextureHeight = side,
            Name = new GameMakerString($"Texture {data.EmbeddedTextures.Count}"),
        };
        if (template is not null) (page.Scaled, page.GeneratedMips) = (template.Scaled, template.GeneratedMips);
        if (group is not null) page.TextureInfo = group;
        data.EmbeddedTextures.Add(page);
        group?.TexturePages.Add(new(page));
        var item = new GameMakerTexturePageItem { TexturePage = page, SourceX = 0, SourceY = 0, SourceWidth = w, SourceHeight = h, TargetX = 0, TargetY = 0, TargetWidth = w, TargetHeight = h, BoundingWidth = w, BoundingHeight = h };
        data.TexturePageItems.Add(item);
        return item;
    }

    /// <summary>
    /// A page picture in the given format. A PNG is written without the date and time chunks ImageMagick adds by default, so the same picture always
    /// gives the same bytes and a saved data file does not carry the time of the edit.
    /// </summary>
    public static GMImage PageImage(IMagickImage<byte> picture, GMImage.ImageFormat format)
    {
        if (format != GMImage.ImageFormat.Png) return GMImage.FromMagickImage(picture).ConvertToFormat(format);
        picture.Strip(); // the profiles and comments of a picture file, which the raw pixels of the other formats leave behind too
        picture.Settings.SetDefine(MagickFormat.Png, "exclude-chunks", "date,time");
        return GMImage.FromPng(picture.ToByteArray(MagickFormat.Png32));
    }

    /// <summary>Takes a page item made by <see cref="AddItem"/>, its page and its place in the group out again.</summary>
    public static void RemoveItem(GameMakerData data, GameMakerTexturePageItem item)
    {
        if (item.TexturePage is not { } page) return;
        data.EmbeddedTextures.Remove(page);
        if (page.TextureInfo?.TexturePages is { } pages && pages.FirstOrDefault(r => ReferenceEquals(r.Resource, page)) is { } entry) pages.Remove(entry);
        data.TexturePageItems.Remove(item);
    }

    /// <summary>
    /// Puts an item that <see cref="RemoveItem"/> took out back in, with its page: a redo brings back the same objects, since the edits after it
    /// (a texture fit, an image edit) hold those objects and would otherwise write to ones that are no longer in the file.
    /// </summary>
    public static void PutBack(GameMakerData data, GameMakerTexturePageItem item)
    {
        if (item.TexturePage is { } page && !data.EmbeddedTextures.Contains(page))
        {
            data.EmbeddedTextures.Add(page);
            page.TextureInfo?.TexturePages.Add(new(page));
        }

        if (!data.TexturePageItems.Contains(item)) data.TexturePageItems.Add(item);
    }

    /// <summary>Adds the sprite to the data file with <paramref name="use"/> as its only frame, or with a blank frame on a page of its own when there is none.</summary>
    public static GameMakerSprite Create(GameMakerData data, string name, GameMakerTexturePageItem? use = null)
    {
        GameMakerTexturePageItem item;
        if (use is null)
        {
            using var blank = new MagickImage(MagickColors.Transparent, Size, Size);
            item = AddItem(data, blank);
        }
        else item = use;
        int w = use?.SourceWidth ?? Size, h = use?.SourceHeight ?? Size;

        var sprite = new GameMakerSprite
        {
            Name = data.Strings.MakeString(name),
            Width = (uint)w,
            Height = (uint)h,
            MarginLeft = 0,
            MarginRight = w - 1,
            MarginTop = 0,
            MarginBottom = h - 1,
            BBoxMode = 0,
            Smooth = false,
            Transparent = false,
            Preload = false,
            SepMasks = GameMakerSprite.SepMaskType.AxisAlignedRect,
            OriginX = 0,
            OriginY = 0,
            IsSpecialType = true,
            SSpriteType = GameMakerSprite.SpriteType.Normal,
            SVersion = data.Sprites.Where(s => s is { IsSpecialType: true }).Select(s => s.SVersion).DefaultIfEmpty(data.IsVersionAtLeast(2023, 2) ? 3u : 2u).Max(),
            GMS2PlaybackSpeed = 30,
        };
        sprite.Textures.Add(new GameMakerSprite.TextureEntry { Texture = item });
        sprite.V2Sequence = NewSequence(sprite, data);
        if (sprite.SVersion >= 3) sprite.V3NineSlice = new GameMakerSprite.NineSlice();
        data.Sprites.Add(sprite);
        return sprite;
    }

    // The sequence of a sprite of GameMaker 2.3 and later: one track of sprite frames with one key.
    private static GameMakerSequence NewSequence(GameMakerSprite sprite, GameMakerData data)
    {
        GameMakerSequence.Track track = new()
        {
            ModelName = data.Strings.MakeString("GMSpriteFramesTrack"),
            Name = data.Strings.MakeString("frames"),
            Tags = [],
            Tracks = [],
            OwnedResources = [],
            Keyframes = new GameMakerSequence.SpriteFramesKeyframes { List = [] },
        };
        var keyframes = (GameMakerSequence.SpriteFramesKeyframes)track.Keyframes;
        GameMakerSequence.Keyframe<GameMakerSequence.SpriteFramesKeyframes.Data> key = new() { Key = 0, Length = 1 };
        key.Channels.Add(new() { Channel = 0, Value = new() { Value = 0 } });
        keyframes.List.Add(key);
        GameMakerSequence sequence = new()
        {
            Name = sprite.Name,
            Playback = (GameMakerSequence.PlaybackType)1,
            PlaybackSpeed = sprite.GMS2PlaybackSpeed,
            PlaybackSpeedType = sprite.GMS2PlaybackSpeedType,
            Length = 1,
            OriginX = sprite.OriginX,
            OriginY = sprite.OriginY,
            Volume = 1,
            Width = sprite.Width,
            Height = sprite.Height,
            BroadcastMessages = [],
            Moments = [],
            Tracks = [],
            FunctionIDs = [],
        };
        sequence.Tracks.Add(track);
        return sequence;
    }
}
