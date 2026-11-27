using System.Text.RegularExpressions;

namespace G3MStudio.Core.Workspace;

/// <summary>Which code entries a search covers: the scope, an explicit entry list and the name patterns of the options.</summary>
public static class SearchScopes
{
    /// <summary>Entry name prefixes of each scope (the room creation code of a room starts with its own prefix).</summary>
    private static readonly Dictionary<CodeScope, string[]> Prefixes = new()
    {
        [CodeScope.Objects] = ["gml_Object_"],
        [CodeScope.Scripts] = ["gml_Script_", "gml_GlobalScript_"],
        [CodeScope.Rooms] = ["gml_Room_", "gml_RoomCC_"],
    };

    public static Func<string, bool> Filter(CodeSearchOptions options)
    {
        var (include, exclude) = Patterns(options.Files);
        var listed = options.Entries is null ? null : new HashSet<string>(options.Entries, StringComparer.Ordinal);
        Prefixes.TryGetValue(options.Scope, out var prefixes);
        return name =>
            (listed is null || listed.Contains(name))
            && (prefixes is null || prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            && (include.Count == 0 || include.Any(r => r.IsMatch(name)))
            && !exclude.Any(r => r.IsMatch(name));
    }

    /// <summary>Splits a pattern box into the patterns that must match and the ones (with a leading <c>!</c>) that must not.</summary>
    public static (List<Regex> Include, List<Regex> Exclude) Patterns(string text)
    {
        List<Regex> include = [], exclude = [];
        foreach (var part in text.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var negated = part[0] == '!';
            var glob = negated ? part[1..] : part;
            if (glob.Length == 0) continue;
            var pattern = glob.AsSpan().IndexOfAny('*', '?') >= 0
                ? "^" + Regex.Escape(glob).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$"
                : Regex.Escape(glob);
            (negated ? exclude : include).Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
        }

        return (include, exclude);
    }
}
