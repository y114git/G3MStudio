namespace G3MStudio.Core.Projects;

/// <summary>Where the Git client of a phone may send a name and password.</summary>
public static class GitCredentials
{
    /// <summary>Only over https to the scheme, host and port of <paramref name="remote"/>: not in clear text, and not where a redirect or another port leads.</summary>
    public static bool MaySend(Uri remote, Uri target) =>
        target.Scheme == Uri.UriSchemeHttps && Uri.Compare(remote, target, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
}
