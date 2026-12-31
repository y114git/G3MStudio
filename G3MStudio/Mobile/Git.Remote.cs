using System.Text;
using G3MStudio.Core.Projects;
using LibGit2Sharp;

namespace G3MStudio.Mobile;

/// <summary>
/// The commands that talk to remotes: remote, fetch, pull, push and rev-list.
/// </summary>
internal static partial class Git
{
    private static GitResult Remotes(string folder)
    {
        using var repo = new Repository(folder);
        var sb = new StringBuilder();
        foreach (var remote in repo.Network.Remotes)
            sb.Append(remote.Name).Append('\n');
        return new GitResult(0, sb.ToString(), "");
    }

    private static GitResult RemoteUrl(string folder, string name)
    {
        using var repo = new Repository(folder);
        return repo.Network.Remotes[name] is { } remote ? new GitResult(0, remote.Url + "\n", "") : new GitResult(2, "", $"error: No such remote '{name}'");
    }

    private static GitResult AddRemote(string folder, string name, string url)
    {
        using var repo = new Repository(folder);
        if (repo.Network.Remotes[name] is not null)
            return new GitResult(3, "", $"error: remote {name} already exists.");

        repo.Network.Remotes.Add(name, url);
        return new GitResult(0, "", "");
    }

    private static GitResult FetchAllPrune(string folder)
    {
        using var repo = new Repository(folder);
        foreach (var remote in repo.Network.Remotes.Where(r => !GitRemotes.IsSsh(r.Url))) // there is no SSH here, and the other remotes still fetch
        {
            var refspecs = remote.FetchRefSpecs.Select(r => r.Specification);
            var options = new FetchOptions
            {
                Prune = true,
                TagFetchMode = TagFetchMode.Auto,
                CredentialsProvider = CredentialsFromUrl,
            };
            LibGit2Sharp.Commands.Fetch(repo, remote.Name, refspecs, options, null);
        }

        return new GitResult(0, "", "");
    }

    private static GitResult PullFastForwardOnly(string folder, IReadOnlyDictionary<string, string>? environment)
    {
        using var repo = new Repository(folder);
        var head = repo.Head;
        if (repo.Info.IsHeadDetached || !head.IsTracking || head.RemoteName is null)
            return new GitResult(1, "", "There is no tracking information for the current branch.");

        var remote = repo.Network.Remotes[head.RemoteName];
        if (remote is null)
            return new GitResult(128, "", $"fatal: '{head.RemoteName}' does not appear to be a git repository");

        var fetchOptions = new FetchOptions
        {
            TagFetchMode = TagFetchMode.Auto,
            CredentialsProvider = CredentialsFromUrl,
        };
        LibGit2Sharp.Commands.Fetch(repo, remote.Name, remote.FetchRefSpecs.Select(r => r.Specification), fetchOptions, null);

        head = repo.Head;
        var tracked = head.TrackedBranch;
        if (tracked?.Tip is null)
            return new GitResult(1, "", $"fatal: couldn't find remote ref {head.UpstreamBranchCanonicalName ?? head.FriendlyName}");

        if (repo.Info.IsHeadUnborn)
        {
            var branchName = HeadShortName(repo);
            var created = repo.CreateBranch(branchName, tracked.Tip);
            LibGit2Sharp.Commands.Checkout(repo, created, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.None });
            return new GitResult(0, $"Fast-forward\n", "");
        }

        // A fast-forward makes no commit, so like git it needs no identity: the name only goes to the reflog.
        var committer = TryResolveSignatures(repo, environment, out _, out var known) ? known : new Signature("G3MStudio", "g3mstudio@localhost", DateTimeOffset.Now);
        var mergeResult = repo.Merge(tracked.Tip, committer, new MergeOptions
        {
            FastForwardStrategy = FastForwardStrategy.FastForwardOnly,
        });

        var output = mergeResult.Status == MergeStatus.UpToDate ? "Already up to date.\n" : "Fast-forward\n";
        return new GitResult(0, output, "");
    }

    private static GitResult RevParseUpstream(string folder)
    {
        using var repo = new Repository(folder);
        if (repo.Info.IsHeadDetached)
            return new GitResult(128, "", "fatal: HEAD does not point to a branch");

        var head = repo.Head;
        if (!head.IsTracking || head.TrackedBranch is null)
            return new GitResult(128, "", $"fatal: no upstream configured for branch '{HeadShortName(repo)}'");

        return new GitResult(0, head.TrackedBranch.FriendlyName + "\n", "");
    }

    private static GitResult Push(string folder, string? remoteName, string? branchName)
    {
        using var repo = new Repository(folder);
        var setUpstream = remoteName is not null && branchName is not null;

        Branch branch;
        string targetRemoteName;
        string destinationRef;
        List<Branch>? matching = null;

        if (remoteName is not null && branchName is not null)
        {
            branch = repo.Branches["refs/heads/" + branchName];
            if (branch is null || branch.Tip is null)
                return new GitResult(1, "", $"error: src refspec {branchName} does not match any");

            targetRemoteName = remoteName;
            destinationRef = branch.CanonicalName;
        }
        else
        {
            var configuredDefault = repo.Config.Get<string>("push.default", ConfigurationLevel.Local)?.Value;
            var pushDefault = configuredDefault ?? "simple";
            if (pushDefault == "nothing")
                return new GitResult(128, "", "fatal: You didn't specify any refspecs to push, and push.default is \"nothing\".");

            if (repo.Info.IsHeadUnborn || repo.Head.Tip is null)
                return new GitResult(1, "", $"error: src refspec {HeadShortName(repo)} does not match any");

            if (pushDefault == "current")
            {
                if (repo.Info.IsHeadDetached)
                    return new GitResult(128, "", "fatal: You are not currently on a branch.");

                branch = repo.Head;
                targetRemoteName = branch.RemoteName ?? "origin";
                destinationRef = branch.CanonicalName;
            }
            else if (pushDefault is "simple" or "upstream" or "tracking")
            {
                if (repo.Info.IsHeadDetached || !repo.Head.IsTracking || repo.Head.RemoteName is null)
                    return new GitResult(128, "", $"fatal: The current branch {HeadShortName(repo)} has no upstream branch.");

                branch = repo.Head;
                targetRemoteName = branch.RemoteName;
                destinationRef = branch.UpstreamBranchCanonicalName ?? branch.CanonicalName;
                if (pushDefault == "simple" && !string.Equals(destinationRef, branch.CanonicalName, StringComparison.Ordinal))
                    return DifferentUpstream(targetRemoteName, destinationRef, configuredDefault is null);
            }
            else if (pushDefault == "matching")
            {
                branch = repo.Head;
                targetRemoteName = branch.RemoteName ?? "origin";
                destinationRef = branch.CanonicalName;
                // Like git, match against the heads the remote has now, not the last fetch
                if (repo.Network.Remotes[targetRemoteName] is { } listed)
                {
                    var heads = repo.Network.ListReferences(listed.PushUrl ?? listed.Url, CredentialsFromUrl).Select(r => r.CanonicalName).ToHashSet(StringComparer.Ordinal);
                    matching = [.. repo.Branches.Where(b => !b.IsRemote && b.Tip is not null && heads.Contains(b.CanonicalName))];
                    if (matching.Count == 0)
                        return new GitResult(0, "", "No refs in common and none specified; doing nothing.\nPerhaps you should specify a branch.\n");
                }
            }
            else
            {
                return new GitResult(128, "",
                    $"error: malformed value for push.default: {pushDefault}\n" +
                    "error: must be one of nothing, matching, simple, upstream or current");
            }
        }

        return PushRefs(repo, branch, targetRemoteName, destinationRef, matching, setUpstream);
    }

    private static GitResult PushRefs(Repository repo, Branch branch, string targetRemoteName, string destinationRef, List<Branch>? matching, bool setUpstream)
    {
        var remote = repo.Network.Remotes[targetRemoteName];
        if (remote is null)
            return new GitResult(128, "", $"fatal: '{targetRemoteName}' does not appear to be a git repository");

        List<string> pushErrors = [];
        var pushOptions = new PushOptions
        {
            CredentialsProvider = CredentialsFromUrl,
            OnPushStatusError = err => pushErrors.Add($"! [rejected] {err.Reference} ({err.Message})"),
        };

        var pushed = matching?.Select(b => (Branch: b, Ref: b.CanonicalName)).ToList() ?? [(branch, destinationRef)];
        repo.Network.Push(remote, pushed.Select(p => $"{p.Branch.CanonicalName}:{p.Ref}"), pushOptions);
        if (pushErrors.Count > 0)
            return new GitResult(1, "", string.Join('\n', pushErrors));

        if (setUpstream)
        {
            repo.Branches.Update(branch,
                b => b.Remote = remote.Name,
                b => b.UpstreamBranch = destinationRef);
        }

        // Update the local remote-tracking ref so rev-parse @{upstream} and rev-list see the pushed commit right away.
        foreach (var (pushedBranch, pushedRef) in pushed)
            if (TrackingRefFor(remote, pushedRef) is { } trackingRef)
                repo.Refs.Add(trackingRef, pushedBranch.Tip.Id, allowOverwrite: true);

        return new GitResult(0, "", "");
    }

    private static GitResult DifferentUpstream(string remote, string destinationRef, bool implicitDefault)
    {
        var chooseLine = implicitDefault
            ? "\n\nTo choose either option permanently, see push.default in 'git help config'."
            : "";
        return new GitResult(128, "",
            "fatal: The upstream branch of your current branch does not match\n" +
            "the name of your current branch.  To push to the upstream branch\n" +
            "on the remote, use\n\n" +
            $"    git push {remote} HEAD:{ShortRefName(destinationRef)}\n\n" +
            "To push to the branch of the same name on the remote, use\n\n" +
            $"    git push {remote} HEAD{chooseLine}\n\n" +
            "To avoid automatically configuring an upstream branch when its name\n" +
            "won't match the local branch, see option 'simple' of branch.autoSetupMerge\n" +
            "in 'git help config'.");
    }

    private static string? TrackingRefFor(Remote remote, string remoteRef)
    {
        foreach (var spec in remote.FetchRefSpecs)
        {
            var parts = spec.Specification.TrimStart('+').Split(':', 2);
            if (parts.Length != 2) continue;
            var (src, dst) = (parts[0], parts[1]);
            if (src.EndsWith('*') && dst.EndsWith('*'))
            {
                var srcPrefix = src[..^1];
                var dstPrefix = dst[..^1];
                if (remoteRef.StartsWith(srcPrefix, StringComparison.Ordinal))
                    return dstPrefix + remoteRef[srcPrefix.Length..];
            }
            else if (string.Equals(src, remoteRef, StringComparison.Ordinal))
            {
                return dst;
            }
        }

        return null;
    }

    private static GitResult RevListAheadBehind(string folder)
    {
        using var repo = new Repository(folder);
        if (repo.Info.IsHeadUnborn || repo.Info.IsHeadDetached || repo.Head.Tip is null)
            return new GitResult(128, "", "fatal: ambiguous argument 'HEAD...@{upstream}': unknown revision");

        var head = repo.Head;
        if (!head.IsTracking || head.TrackedBranch?.Tip is null)
            return new GitResult(128, "", $"fatal: no upstream configured for branch '{head.FriendlyName}'");

        var divergence = repo.ObjectDatabase.CalculateHistoryDivergence(head.Tip, head.TrackedBranch.Tip);
        return new GitResult(0, $"{divergence.AheadBy ?? 0}\t{divergence.BehindBy ?? 0}\n", "");
    }

    private static UsernamePasswordCredentials? CredentialsFromUrl(string url, string? usernameFromUrl, SupportedCredentialTypes types)
    {
        if (!types.HasFlag(SupportedCredentialTypes.UsernamePassword)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(usernameFromUrl)) return null;

        var parts = uri.UserInfo.Split(':', 2);
        var user = parts.Length > 0 && parts[0].Length > 0 ? Uri.UnescapeDataString(parts[0]) : usernameFromUrl ?? "";
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
        return user.Length == 0 && pass.Length == 0
            ? null
            : new UsernamePasswordCredentials { Username = user, Password = pass };
    }
}
