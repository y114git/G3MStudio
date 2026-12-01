using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MLib.Modding.Resources;
using ImageMagick;

namespace G3MStudio.Core.Workspace;

/// <summary>A sprite frame as pixels for the painter, and the pixels back as a PNG for <see cref="ReplaceFrameCommand"/>. The picture is the part of the frame that is stored on the texture page.</summary>
public static class FramePicture
{
    public static PixelBuffer Read(GameMakerData data, string sprite, int frame)
    {
        var item = (data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.")).Textures.ElementAtOrDefault(frame)?.Texture
            ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}.");
        return ReadItem(item, sprite);
    }

    /// <summary>The pixels of a picture file (png, jpg, bmp, gif, webp) from its bytes; throws when they cannot be read.</summary>
    public static PixelBuffer FromBytes(byte[] bytes)
    {
        using var image = ReplaceFrameCommand.ReadPicture(bytes);
        image.Alpha(AlphaOption.Set);
        using var pixels = image.GetPixels();
        return new PixelBuffer((int)image.Width, (int)image.Height, pixels.ToByteArray(PixelMapping.RGBA) ?? throw new InvalidOperationException("The picture has no pixels."));
    }

    /// <summary>A texture page item as pixels (a frame, or the picture of a tile set).</summary>
    public static PixelBuffer ReadItem(GameMakerTexturePageItem item, string name)
    {
        // A plain item (stored at its own size) is a copy out of the decoded page; a scaled one goes through the library.
        if (item.TexturePage is { } page && (item.SourceWidth, item.SourceHeight) == (item.TargetWidth, item.TargetHeight) && PagePixels.Holds(page, item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight))
            return PagePixels.Read(page, item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight);
        using var worker = new TextureWorker();
        using var image = worker.GetTextureFor(item, name);
        image.Alpha(AlphaOption.Set);
        using var pixels = image.GetPixels();
        return new PixelBuffer((int)image.Width, (int)image.Height, pixels.ToByteArray(PixelMapping.RGBA) ?? throw new InvalidOperationException("The picture has no pixels."));
    }

    /// <summary>A texture page item cut from its page, as a PNG (UTMT-TEX-02).</summary>
    public static byte[] ItemToPng(GameMakerTexturePageItem item, string name)
    {
        using var worker = new TextureWorker();
        using var image = worker.GetTextureFor(item, name);
        return image.ToByteArray(MagickFormat.Png);
    }

    /// <summary>
    /// The canvas every frame of a sprite fits on at its offset: the sprite's size, or more when a frame reaches past it.
    /// A frame stored trimmed is drawn at its target offset on this canvas.
    /// </summary>
    public static (int Width, int Height) FullCanvas(GameMakerSprite sprite)
    {
        var (width, height) = ((int)sprite.Width, (int)sprite.Height);
        foreach (var item in sprite.Textures.Select(t => t?.Texture).OfType<GameMakerTexturePageItem>())
            (width, height) = (Math.Max(width, item.TargetX + item.TargetWidth), Math.Max(height, item.TargetY + item.TargetHeight));
        return (width, height);
    }

    /// <summary>True when the frame is stored as a part of the picture it draws: at an offset, or smaller than the sprite's canvas.</summary>
    public static bool Trimmed(GameMakerData data, string sprite, int frame)
    {
        var found = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        var item = found.Textures.ElementAtOrDefault(frame)?.Texture ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}.");
        var (width, height) = FullCanvas(found);
        return (item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight) != (0, 0, width, height);
    }

    /// <summary>A frame as it is drawn: its stored part at its offset on the sprite's <see cref="FullCanvas"/>. The image editor works on this picture.</summary>
    public static PixelBuffer ReadFull(GameMakerData data, string sprite, int frame)
    {
        var found = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        return OnCanvas(data, sprite, found.Textures.ElementAtOrDefault(frame)?.Texture ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}."));
    }

    /// <summary>A frame's page item drawn at its offset on the sprite's <see cref="FullCanvas"/>.</summary>
    public static PixelBuffer OnCanvas(GameMakerData data, string sprite, GameMakerTexturePageItem item)
    {
        var found = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        var part = ReadItem(item, sprite);
        var (width, height) = FullCanvas(found);
        if ((item.TargetX, item.TargetY, part.Width, part.Height) == (0, 0, width, height)) return part;
        var full = new PixelBuffer(width, height);
        full.Place(part, item.TargetX, item.TargetY, blend: false);
        return full;
    }

    /// <summary>
    /// True when a whole-sprite resize should work on the frames as they are drawn: some frame is trimmed, and every frame lies inside the sprite's box
    /// (a frame that reaches past it has no size as drawn that the sprite's scale fits).
    /// </summary>
    public static bool HasTrimmedFrames(GameMakerSprite sprite)
    {
        var items = sprite.Textures.Select(t => t?.Texture).OfType<GameMakerTexturePageItem>().ToList();
        return FullCanvas(sprite) == ((int)sprite.Width, (int)sprite.Height)
            && items.Any(i => (i.TargetX, i.TargetY, i.TargetWidth, i.TargetHeight) != (0, 0, (int)sprite.Width, (int)sprite.Height));
    }

    /// <summary>
    /// The edit that puts a picture file on one frame. A picture of the frame's stored size is that frame read back: it stays at the frame's offset.
    /// Any other size (the whole sprite, or new art) is the whole frame from the top left corner, at its own size: nothing is stretched or moved by the old trim.
    /// </summary>
    public static EditCommand ReplaceFrameWith(GameMakerData data, string sprite, int frame, PixelBuffer picture, byte[] file)
    {
        var item = (data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.")).Textures.ElementAtOrDefault(frame)?.Texture
            ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}.");
        if ((picture.Width, picture.Height) == (item.TargetWidth, item.TargetHeight))
            return (picture.Width, picture.Height) == (item.SourceWidth, item.SourceHeight) ? new ReplaceFrameCommand(sprite, frame, ToPng(picture)) : new TextureFitCommand("sprites", sprite, frame, ToPng(picture));
        return new FrameOwnPictureCommand(sprite, frame, file, (0, 0));
    }

    /// <summary>The files Export Frames writes for a sprite: name_0.png, name_1.png, in <paramref name="folder"/>, the names Import and Replace Frames from Files read back.</summary>
    public static List<FrameJob> ExportJobs(GameMakerData data, string sprite, string folder)
    {
        var item = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        return [.. item.Textures.Select((t, i) => new FrameJob(t.Texture ?? throw new InvalidOperationException($"Sprite '{sprite}' has no frame {i}."), CopyPackage.PathInside(folder, $"{sprite}_{i}.png"), false))];
    }

    /// <summary>
    /// Writes the frames through the library, which groups them by texture page and lets go of a page when its frames are done:
    /// a picture per frame would decode the same pages again and again. A frame that cannot be written throws with its reason.
    /// With a canvas (the sprite's <see cref="FullCanvas"/>) each frame is written at full size, at its offset on a clear canvas; without one only the stored part.
    /// </summary>
    public static void ExportFrames(IReadOnlyList<FrameJob> jobs, (int Width, int Height)? canvas = null, IProgress<BatchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var failed = FrameExporter.ExportPng(jobs, MaxPagesInFlight, progress, cancellationToken).FirstOrDefault(r => r.Kind == ResultKind.Failed);
        if (failed is not null) throw new InvalidOperationException($"{Path.GetFileName(failed.Name)}: {failed.Message}");
        if (canvas is not var (width, height)) return;
        // The library pads a frame to its bounding box, which is not always the sprite's size: the frame is placed here instead.
        // Every picture is padded into a file of its own before any frame is replaced, so a frame that fails to read leaves no mix of trimmed and full files.
        var staged = new List<(string Part, string Path)>();
        try
        {
            foreach (var job in jobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var full = new PixelBuffer(width, height);
                full.Place(FromBytes(File.ReadAllBytes(job.Path)), job.Item.TargetX, job.Item.TargetY, blend: false);
                var png = ToPng(full);
                // a name of its own, made only by this export, so a file of another program is never moved or deleted
                var part = $"{job.Path}.{Guid.NewGuid():N}.part";
                using (var stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
                {
                    staged.Add((part, job.Path));
                    stream.Write(png);
                }
            }

            foreach (var (part, path) in staged) File.Move(part, path, overwrite: true);
        }
        finally
        {
            foreach (var (part, _) in staged) TryDelete(part);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a leftover .part file is harmless; the export itself already reported its own error
        }
    }

    private const int MaxPagesInFlight = 2;

    /// <summary>The pictures are kept as base64 in the journal arguments, so the total is capped.</summary>
    public const long MaxPngBytes = 64L * 1024 * 1024;

    public static List<byte[]> ToPngs(IEnumerable<PixelBuffer> frames, long maxBytes)
    {
        var pngs = frames.Select(ToPng).ToList();
        var total = pngs.Sum(p => (long)p.Length);
        return total > maxBytes ? throw new InvalidDataException($"The frames are {total / 1048576} MB as PNG; the limit is {maxBytes / 1048576} MB. Import fewer or smaller frames.") : pngs;
    }

    public static byte[] ToPng(PixelBuffer picture)
    {
        var settings = new PixelReadSettings((uint)picture.Width, (uint)picture.Height, StorageType.Char, PixelMapping.RGBA);
        using var image = new MagickImage(picture.Data, settings);
        return image.ToByteArray(MagickFormat.Png);
    }
}
