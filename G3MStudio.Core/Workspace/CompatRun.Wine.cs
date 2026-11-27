using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

public static partial class CompatRun
{
    private sealed partial class Context
    {
        public CompatLaunch? Wine()
        {
            var program = Forced(CompatMode.Wine) is { } set ? FindProgram(probe, set) : DetectWine();
            if (program is null) return null;
            var prefix = WinePrefix;
            var shown = prefix ?? probe.Env("WINEPREFIX") ?? Join(probe.Home, ".wine");
            // Apple's Game Porting Toolkit script takes the prefix as its first argument
            IReadOnlyList<string> leading = Name(program) == "gameportingtoolkit" ? [shown, exe] : [exe];
            return new(CompatMode.Wine, program, leading, Env(prefix), exe, Prefix: shown, SteamSaves: Saves);
        }

        private string? DetectWine()
        {
            foreach (var name in new[] { "wine", "wine64" })
            {
                if (FindTool(probe, name) is { } found) return found;
            }

            if (!probe.IsMacOS) return null;
            if (FindTool(probe, "wine-stable") is { } stable) return stable;
            foreach (var app in probe.Folders("/Applications").Where(f => Name(f).StartsWith("Wine", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".app", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
            {
                foreach (var tail in new[] { "Contents/Resources/start/bin/wine", "Contents/Resources/wine/bin/wine" })
                {
                    if (probe.FileExists(Join(app, tail))) return Join(app, tail);
                }
            }

            const string crossOver = "/Applications/CrossOver.app/Contents/SharedSupport/CrossOver/bin/wine";
            return probe.FileExists(crossOver) ? crossOver : FindTool(probe, "gameportingtoolkit");
        }
    }
}
