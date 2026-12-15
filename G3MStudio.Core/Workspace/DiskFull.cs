namespace G3MStudio.Core.Workspace;

/// <summary>A write that failed because the drive is full. The settings and lists the program keeps for itself are saved as the user works, so this must not end the program.</summary>
public static class DiskFull
{
    // ENOSPC is 28 on Linux and macOS (the HResult of an IOException there is the error number); Windows has ERROR_HANDLE_DISK_FULL (39) and ERROR_DISK_FULL (112).
    public static bool Is(Exception e) => e is IOException io && (OperatingSystem.IsWindows() ? (io.HResult & 0xFFFF) is 39 or 112 : io.HResult == 28);

    /// <summary>The error a free-space check raises before writing: the same kind <see cref="Is"/> knows, so it is shown and handled as a full drive.</summary>
    public static IOException Error(string message) => new(message, OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);

    /// <summary>The free space where <paramref name="path"/> lies. On Linux, macOS and Android that is the deepest mount above it, not "/": Android keeps shared storage apart from the small root.</summary>
    public static long FreeSpace(string path) => new DriveInfo(MountOf(Path.GetFullPath(path), DriveInfo.GetDrives().Select(d => d.Name))).AvailableFreeSpace;

    internal static string MountOf(string path, IEnumerable<string> roots)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return roots.Where(root => path.Equals(root, comparison) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison))
            .MaxBy(root => root.Length) ?? Path.GetPathRoot(path) ?? "";
    }
}
