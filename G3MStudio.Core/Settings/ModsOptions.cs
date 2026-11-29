namespace G3MStudio.Core.Settings;

/// <summary>How the Mods menu runs the library's patch, merge and compare tools; set in Settings, read each time a command starts.</summary>
public sealed record ModsOptions
{
    /// <summary>Keep the analysis of data files (hashes, resource names) in Studio's folder, so a second run on the same game skips it.</summary>
    public bool UseCache { get; init; } = true;

    /// <summary>Check the patched data file against the hash stored in the patch when a patch is applied to a file.</summary>
    public bool VerifyResult { get; init; } = true;

    /// <summary>Write the conflict report next to the merged patch (Merge Patches), even when nothing conflicted.</summary>
    public bool MergeReport { get; init; }

    /// <summary>Write every changed property into the comparison report instead of the short list.</summary>
    public bool FullDiffReport { get; init; }

    /// <summary>The xdelta3 program that the xdelta commands start; empty looks for it on the PATH.</summary>
    public string XDeltaPath { get; init; } = "";

    internal ModsOptions Clamped() => this with { XDeltaPath = (XDeltaPath ?? "").Trim() };
}
