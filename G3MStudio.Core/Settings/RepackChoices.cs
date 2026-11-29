using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Settings;

/// <summary>What the Repack Texture Pages dialog held when it was last applied (the group is not kept, it belongs to one file).</summary>
public sealed record RepackChoices
{
    public static readonly int[] PageSizes = [0, 256, 512, 1024, 2048, 4096, TextureFit.MaxPageSide];

    /// <summary>Largest page side; 0 means the largest page of the file (at least what the largest frame needs).</summary>
    public int MaxPageSize { get; init; }

    /// <summary>Pixels kept free around every frame.</summary>
    public int Border { get; init; } = 2;

    /// <summary>Pages are cut to powers of two. Off, they are cut to the used size, which older graphics cards and GameMaker 1.4 games may not accept.</summary>
    public bool PowerOfTwo { get; init; } = true;

    internal RepackChoices Clamped() => this with { MaxPageSize = Array.IndexOf(PageSizes, MaxPageSize) < 0 ? 0 : MaxPageSize, Border = Math.Clamp(Border, 0, 16) };

    /// <summary>The library options for these choices; <paramref name="group"/> null packs every texture group.</summary>
    public RepackOptions ToOptions(GameMakerTextureGroupInfo? group = null) =>
        new(MaxPageSize > 0 ? MaxPageSize : null, Border, group is null ? null : new HashSet<GameMakerTextureGroupInfo>(ReferenceEqualityComparer.Instance) { group }, PowerOfTwo);
}
