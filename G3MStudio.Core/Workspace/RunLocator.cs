namespace G3MStudio.Core.Workspace;

public enum RunnerCheck { Known, Unknown, Missing }

/// <summary>Finds the game executable of a data file on Windows, Linux and macOS, and tells a known runner from any other program.</summary>
public static class RunLocator
{
    /// <summary>The runner for a data file: next to it, one folder up (Steam keeps game.unx in assets/), or in the macOS bundle's MacOS folder. Null when none is there.</summary>
    public static string? Find(string dataFile, string? gameFileName)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(dataFile)) ?? ".";
        var names = Names(dataFile, gameFileName, !OperatingSystem.IsWindows());
        var parent = Directory.GetParent(folder)?.FullName;
        string?[] folders = [folder, parent, parent is null ? null : Path.Combine(parent, "MacOS")];
        foreach (var where in folders.OfType<string>())
        {
            foreach (var name in names.Where(n => OperatingSystem.IsWindows() || !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            {
                var path = Path.GetFullPath(Path.Combine(where, name));
                if (File.Exists(path)) return path;
            }
        }

        // The exe may carry any name (a renamed or prefixed one): take the one that matches the data or game name, or the only one.
        return OperatingSystem.IsWindows() ? PickExe(Executables(folder), dataFile, gameFileName).Chosen : null;
    }

    /// <summary>The .exe files of the data folder that may be the game (helpers such as uninstallers are left out), best match first; empty when there are none or the folder cannot be read. For a choice when <see cref="Find"/> found no single one.</summary>
    public static List<string> Candidates(string dataFile, string? gameFileName) =>
        PickExe(Executables(Path.GetDirectoryName(Path.GetFullPath(dataFile)) ?? "."), dataFile, gameFileName).Candidates;

    private static string[] Executables(string folder)
    {
        try
        {
            return Directory.GetFiles(folder); // PickExe keeps the .exe ones in any letter case
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static readonly string[] HelperPrefixes = ["unins", "vc_redist", "vcredist", "crash", "unitycrash", "dxsetup", "dotnet", "oalinst", "setup", "updater", "installer", "redist", "steamerrorreporter", "notification_helper"];

    /// <summary>True for an installer, redistributable, crash reporter or updater that sits beside a game.</summary>
    internal static bool IsHelper(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return HelperPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || name.Contains("crashhandler", StringComparison.OrdinalIgnoreCase) || name.Contains("crashpad", StringComparison.OrdinalIgnoreCase);
    }

    // Letters and digits only, so "$while_1", "while 1" and "While1" match; a name with no letter or digit never matches.
    private static string Plain(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>Is the file named like the data file, the game name or the data folder?</summary>
    internal static bool NameMatches(string file, string dataFile, string? gameFileName)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(dataFile)) ?? "") ?? "";
        var plain = Plain(Path.GetFileNameWithoutExtension(file));
        return plain.Length > 0 && new[] { Path.GetFileNameWithoutExtension(dataFile), string.IsNullOrWhiteSpace(gameFileName) ? "" : Path.GetFileNameWithoutExtension(gameFileName), folder }.Any(w => Plain(w) == plain);
    }

    /// <summary>Ranks the .exe files of a folder: the ones named like the data file, the game name or the folder first. Chosen is set when the choice is clear (one candidate, or one name match); otherwise the caller asks.</summary>
    internal static (string? Chosen, List<string> Candidates) PickExe(IEnumerable<string> files, string dataFile, string? gameFileName)
    {
        var candidates = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !IsHelper(f)).ToList();
        var matches = candidates.Where(f => NameMatches(f, dataFile, gameFileName)).ToList();
        candidates = [.. matches.Concat(candidates.Except(matches).Order(StringComparer.OrdinalIgnoreCase))];
        return (candidates.Count == 1 ? candidates[0] : matches.Count == 1 ? matches[0] : null, candidates);
    }

    /// <summary>Is the program a runner Studio knows (the game name, or a file called runner)? Anything else is allowed with a warning.</summary>
    public static RunnerCheck Check(string runner, string dataFile, string? gameFileName, bool fromProject = false)
    {
        runner = Unquote(runner);
        var resolved = Resolve(runner, fromProject ? dataFile : null);
        if (resolved is null) return RunnerCheck.Missing;
        // A relative path from a global setting that lands inside the data folder could be a planted program: a matching name proves nothing.
        if (!fromProject && !Path.IsPathRooted(runner) && runner.IndexOfAny(['/', '\\']) >= 0 && IsInside(Path.GetDirectoryName(Path.GetFullPath(dataFile)), resolved)) return RunnerCheck.Unknown;
        var name = Path.GetFileName(resolved);
        return Names(dataFile, gameFileName, !OperatingSystem.IsWindows()).Contains(name, StringComparer.OrdinalIgnoreCase) || name.Contains("runner", StringComparison.OrdinalIgnoreCase)
            ? RunnerCheck.Known
            : RunnerCheck.Unknown;
    }

    private static bool IsInside(string? folder, string path) =>
        folder is not null && path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>A runner that <see cref="Find"/> scanned for: Known only when it is the game file in the folder of the data file, else Unknown (a generic "runner" file one folder up could be anything).</summary>
    public static RunnerCheck CheckFound(string runner, string dataFile, string? gameFileName)
    {
        if (!File.Exists(runner)) return RunnerCheck.Missing;
        var folder = Path.GetDirectoryName(Path.GetFullPath(dataFile));
        var sameFolder = string.Equals(Path.GetDirectoryName(Path.GetFullPath(runner)), folder, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        return sameFolder && (GameNames(dataFile, gameFileName, !OperatingSystem.IsWindows()).Contains(Path.GetFileName(runner), StringComparer.OrdinalIgnoreCase) || NameMatches(runner, dataFile, gameFileName)) ? RunnerCheck.Known : RunnerCheck.Unknown;
    }

    // Explorer's Copy as path puts quotes around the path.
    private static string Unquote(string runner) => runner.Trim().Trim('"');

    /// <summary>The full path of a program given by path or by a bare name looked up on PATH; null when it is nowhere. A relative path with a separator is taken from the folder of <paramref name="dataFile"/>; without a data file, from the current directory.</summary>
    public static string? Resolve(string runner, string? dataFile = null)
    {
        runner = Unquote(runner);
        if (runner.Length == 0) return null;
        if (runner.IndexOfAny(['/', '\\']) >= 0 || Path.IsPathRooted(runner))
        {
            var full = Path.IsPathRooted(runner) || dataFile is null ? Path.GetFullPath(runner) : Path.GetFullPath(runner, Path.GetDirectoryName(Path.GetFullPath(dataFile)) ?? ".");
            return File.Exists(full) ? full : null;
        }

        var extensions = OperatingSystem.IsWindows() ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE").Split(';').Prepend("") : [""];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                try
                {
                    var path = Path.Combine(dir, runner + extension);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException)
                {
                    // a malformed PATH entry
                }
            }
        }

        return null;
    }

    internal static List<string> GameNames(string dataFile, string? gameFileName, bool unix = false)
    {
        var game = string.IsNullOrWhiteSpace(gameFileName) ? Path.GetFileNameWithoutExtension(dataFile) : Path.GetFileNameWithoutExtension(gameFileName);
        List<string> names = [game + ".exe", game, game + ".x86_64", game + ".AppImage"];
        if (unix) names.Add(game + ".sh"); // a launcher script named after the game; any other script stays unknown
        return names;
    }

    // Windows: Game.exe. Linux: the runner file or Game.x86_64. macOS: Mac_Runner inside the bundle.
    internal static List<string> Names(string dataFile, string? gameFileName, bool unix = false) =>
        [.. GameNames(dataFile, gameFileName, unix), "runner", "Runner", "runner.exe", "Runner.exe", "Mac_Runner", "game.x86_64"];
}
