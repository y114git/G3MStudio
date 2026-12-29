namespace G3MStudio.Core.Projects;

/// <summary>What the Git client of a phone can do with the address of a remote.</summary>
public static class GitRemotes
{
    /// <summary>An SSH address, which the phone build has no transport for: <c>ssh://</c>, or the short <c>user@host:path</c>.</summary>
    public static bool IsSsh(string url)
    {
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) return url[..scheme] is "ssh" or "git+ssh" or "ssh+git";
        var colon = url.IndexOf(':', StringComparison.Ordinal);
        var slash = url.IndexOf('/', StringComparison.Ordinal);
        return colon > 1 && (slash < 0 || colon < slash); // one letter before the colon is a drive
    }

    /// <summary>Only over https to the scheme, host and port of <paramref name="remote"/>: not in clear text, and not where a redirect or another port leads.</summary>
    public static bool MaySend(Uri remote, Uri target) =>
        target.Scheme == Uri.UriSchemeHttps && Uri.Compare(remote, target, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
}
