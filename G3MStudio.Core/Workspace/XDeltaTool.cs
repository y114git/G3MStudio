namespace G3MStudio.Core.Workspace;

/// <summary>Finds the xdelta3 program the library starts for xdelta patches. The library takes a path only; it never searches.</summary>
public static class XDeltaTool
{
    private static readonly string[] Names = ["xdelta3", "xdelta"];

    /// <summary>The configured file when it exists; with nothing configured the first xdelta3 or xdelta on the PATH. Null when there is none.</summary>
    public static string? Find(string configured, string? pathVariable = null)
    {
        if (configured.Length > 0) return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat" } : [""];
        var folders = (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var candidate in folders.SelectMany(folder => Names.SelectMany(name => extensions.Select(extension => Candidate(folder, name + extension)))))
        {
            if (candidate is not null && File.Exists(candidate)) return candidate;
        }

        return null;
    }

    // A PATH entry with characters a path cannot hold gives no candidate.
    private static string? Candidate(string folder, string file)
    {
        try
        {
            return Path.Combine(folder.Trim('"'), file);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
