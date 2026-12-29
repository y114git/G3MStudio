using System.Globalization;
using G3MStudio.Core.Projects;
using LibGit2Sharp;

namespace G3MStudio.Mobile;

/// <summary>
/// LibGit2Sharp stand-in for the <c>git</c> program on phones and tablets. Answers the exact argument lists
/// <c>GitService</c> sends and formats output the way <c>git</c> does.
/// </summary>
internal static partial class Git
{
    // Run inside the command's error handling, so a libgit2 that fails to load ends that command instead of the app
    private static readonly Lazy<bool> Transports = new(() =>
    {
        _ = GlobalSettings.RegisterSmartSubtransport<GitHttp>("http");
        _ = GlobalSettings.RegisterSmartSubtransport<GitHttp>("https");
        // Shared storage belongs to the media user, never to the app, and a phone has one user: git's safe.directory check only blocks every project there
        GlobalSettings.SetOwnerValidation(false);
        return true;
    });

    public static Task<GitResult> RunAsync(string folder, string[] args, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) =>
        Task.Run(() => Run(folder, args, environment, cancellationToken), cancellationToken);

    private static GitResult Run(string folder, string[] args, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GitHttp.LastError.Value = null;

        try
        {
            _ = Transports.Value;
            return args switch
            {
                ["--version"] => new GitResult(0, $"git version 2.0.0 (libgit2 {GlobalSettings.Version.InformationalVersion})\n", ""),
                ["init"] => Init(folder),
                ["status", "--porcelain=v1", "-z", "--untracked-files=all"] => Status(folder),
                ["add", "--all"] => Add(folder, null),
                ["add", "--all", "--", var path] => Add(folder, path),
                ["restore", "--staged", "--", var path] => RestoreStaged(folder, path),
                ["rm", "-r", "--cached", "--quiet", "--ignore-unmatch", "--", var path] => RmCached(folder, path, recursive: true),
                ["rm", "--cached", "--quiet", "--ignore-unmatch", "--", var path] => RmCached(folder, path, recursive: false),
                ["commit", "--message", var message] => Commit(folder, message, environment),
                ["log", var maxArg, "--format=%H%x1f%an%x1f%aI%x1f%s%x1e"] when TryParseMaxCount(maxArg, out var max) => Log(folder, max),
                ["diff", "--no-ext-diff", "--no-textconv", "--", var path] => Diff(folder, path, cached: false),
                ["diff", "--no-ext-diff", "--no-textconv", "--cached", "--", var path] => Diff(folder, path, cached: true),
                ["branch", "--format=%(HEAD)%(refname:short)"] => Branches(folder),
                ["symbolic-ref", "--short", "HEAD"] => SymbolicRefHead(folder),
                ["switch", var branch] => Switch(folder, branch, create: false),
                ["switch", "--create", var branch] => Switch(folder, branch, create: true),
                ["remote"] => Remotes(folder),
                ["remote", "add", var name, var url] => AddRemote(folder, name, url),
                ["remote", "get-url", var name] => RemoteUrl(folder, name),
                ["fetch", "--all", "--prune"] => FetchAllPrune(folder),
                ["pull", "--ff-only"] => PullFastForwardOnly(folder, environment),
                ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"] => RevParseUpstream(folder),
                ["push"] => Push(folder, null, null),
                ["push", "--set-upstream", var remote, var branch] => Push(folder, remote, branch),
                ["rev-list", "--left-right", "--count", "HEAD...@{upstream}"] => RevListAheadBehind(folder),
                _ => new GitResult(1, "", "unsupported"),
            };
        }
        catch (RepositoryNotFoundException)
        {
            return new GitResult(128, "", "fatal: not a git repository (or any of the parent directories): .git");
        }
        catch (EmptyCommitException)
        {
            return new GitResult(1, "", "nothing to commit");
        }
        catch (NonFastForwardException e)
        {
            return new GitResult(128, "", e.Message);
        }
        catch (CheckoutConflictException e)
        {
            return new GitResult(1, "", e.Message);
        }
        catch (LibGit2SharpException e)
        {
            var detail = GitHttp.LastError.Value;
            var message = !string.IsNullOrWhiteSpace(detail) && (string.IsNullOrWhiteSpace(e.Message) || !e.Message.Contains(detail, StringComparison.Ordinal))
                ? detail
                : e.Message;
            return new GitResult(1, "", message.Trim());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var detail = GitHttp.LastError.Value;
            return new GitResult(1, "", (!string.IsNullOrWhiteSpace(detail) ? detail : e.Message).Trim());
        }
    }

    private static GitResult Init(string folder)
    {
        var existed = Repository.IsValid(folder);
        var gitDir = Repository.Init(folder);
        if (!existed)
        {
            using var repo = new Repository(folder);
            // Keep file bytes and line endings untouched regardless of any machine-wide core.autocrlf setting.
            repo.Config.Set("core.autocrlf", false);
        }

        var output = existed
            ? $"Reinitialized existing Git repository in {gitDir}\n"
            : $"Initialized empty Git repository in {gitDir}\n";
        return new GitResult(0, output, "");
    }

    private static string? Env(IReadOnlyDictionary<string, string>? environment, string key) =>
        environment is not null && environment.TryGetValue(key, out var value) ? value : null;

    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";

    private static DateTimeOffset? ParseGitDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private static string HeadShortName(Repository repo) =>
        repo.Refs["HEAD"] is SymbolicReference sym ? ShortRefName(sym.TargetIdentifier) : repo.Head.FriendlyName;

    private static string ShortRefName(string fullRef) =>
        fullRef.StartsWith("refs/heads/", StringComparison.Ordinal) ? fullRef["refs/heads/".Length..]
        : fullRef.StartsWith("refs/", StringComparison.Ordinal) ? fullRef["refs/".Length..]
        : fullRef;

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
