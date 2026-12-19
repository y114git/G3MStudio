using System.Globalization;
using System.Text;
using G3MStudio.Core.Projects;
using LibGit2Sharp;

namespace G3MStudio.Mobile;

/// <summary>
/// The commands that read history and move between branches: log, diff, branch, symbolic-ref and switch.
/// </summary>
internal static partial class Git
{
    private static bool TryParseMaxCount(string arg, out int count)
    {
        count = 0;
        return arg.StartsWith("--max-count=", StringComparison.Ordinal)
            && int.TryParse(arg["--max-count=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out count);
    }

    private static GitResult Log(string folder, int maxCount)
    {
        using var repo = new Repository(folder);
        if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
            return new GitResult(128, "", $"fatal: your current branch '{HeadShortName(repo)}' does not have any commits yet");

        if (maxCount <= 0) return new GitResult(0, "", "");

        var commits = repo.Commits.QueryBy(new CommitFilter
        {
            IncludeReachableFrom = repo.Head,
            SortBy = CommitSortStrategies.Time,
        });

        var sb = new StringBuilder();
        var emitted = 0;
        foreach (var commit in commits)
        {
            if (emitted++ >= maxCount) break;
            sb.Append(commit.Sha)
              .Append('\x1f')
              .Append(commit.Author.Name)
              .Append('\x1f')
              .Append(FormatIsoStrict(commit.Author.When))
              .Append('\x1f')
              .Append(Subject(commit.Message))
              .Append('\x1e')
              .Append('\n');
        }

        return new GitResult(0, sb.ToString(), "");
    }

    private static string FormatIsoStrict(DateTimeOffset when) =>
        when.Offset == TimeSpan.Zero
            ? when.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : when.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    // Git's %s joins lines of the first non-blank paragraph (up to the first whitespace-only line) with spaces, trimming trailing whitespace.
    private static string Subject(string message)
    {
        if (string.IsNullOrEmpty(message)) return "";
        var lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraph = new List<string>();
        foreach (var line in lines)
        {
            var trimmed = line.TrimEnd();
            if (trimmed.Length == 0)
            {
                if (paragraph.Count > 0) break;
                continue;
            }

            paragraph.Add(trimmed);
        }

        return string.Join(' ', paragraph);
    }

    private static GitResult Diff(string folder, string path, bool cached)
    {
        using var repo = new Repository(folder);
        var normalized = NormalizePath(path);
        var explicitOptions = new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false };
        var compareOptions = new LibGit2Sharp.CompareOptions { ContextLines = 3 };
        string[] paths = [normalized];

        using var patch = cached
            ? repo.Diff.Compare<Patch>(repo.Head.Tip?.Tree, DiffTargets.Index, paths, explicitOptions, compareOptions)
            : repo.Diff.Compare<Patch>(paths, includeUntracked: false, explicitOptions, compareOptions);

        return new GitResult(0, patch.Content, "");
    }

    private static GitResult Branches(string folder)
    {
        using var repo = new Repository(folder);
        var local = repo.Branches
            .Where(b => !b.IsRemote)
            .OrderBy(b => b.FriendlyName, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        if (repo.Info.IsHeadDetached && repo.Head.Tip is not null)
            sb.Append("*(HEAD detached at ").Append(repo.Head.Tip.Sha[..7]).Append(")\n");

        foreach (var branch in local)
            sb.Append(branch.IsCurrentRepositoryHead ? '*' : ' ').Append(branch.FriendlyName).Append('\n');

        return new GitResult(0, sb.ToString(), "");
    }

    private static GitResult SymbolicRefHead(string folder)
    {
        using var repo = new Repository(folder);
        if (repo.Refs["HEAD"] is not SymbolicReference sym)
            return new GitResult(128, "", "fatal: ref HEAD is not a symbolic ref");

        return new GitResult(0, ShortRefName(sym.TargetIdentifier) + "\n", "");
    }

    private static GitResult Switch(string folder, string branch, bool create)
    {
        using var repo = new Repository(folder);
        var canonical = "refs/heads/" + branch;
        if (create)
        {
            if (repo.Branches[canonical] is not null)
                return new GitResult(128, "", $"fatal: a branch named '{branch}' already exists");
            if (!Reference.IsValidName(canonical))
                return new GitResult(128, "", $"fatal: '{branch}' is not a valid branch name");

            if (repo.Info.IsHeadUnborn)
            {
                repo.Refs.UpdateTarget("HEAD", canonical);
                return new GitResult(0, "", $"Switched to a new branch '{branch}'");
            }

            var created = repo.CreateBranch(branch);
            LibGit2Sharp.Commands.Checkout(repo, created, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.None });
            return new GitResult(0, "", $"Switched to a new branch '{branch}'");
        }

        var target = repo.Branches[canonical];
        if (target is null)
            return new GitResult(128, "", $"fatal: invalid reference: {branch}");

        LibGit2Sharp.Commands.Checkout(repo, target, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.None });
        return new GitResult(0, "", $"Switched to branch '{branch}'");
    }
}
