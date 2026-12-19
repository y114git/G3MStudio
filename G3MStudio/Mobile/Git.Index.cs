using System.Diagnostics.CodeAnalysis;
using System.Text;
using G3MStudio.Core.Projects;
using G3MStudio.Localization;
using LibGit2Sharp;

namespace G3MStudio.Mobile;

/// <summary>
/// The commands that work on the index and the working folder: status, add, restore, rm and commit.
/// </summary>
internal static partial class Git
{
    private static GitResult Status(string folder)
    {
        using var repo = new Repository(folder);
        var status = repo.RetrieveStatus(new StatusOptions
        {
            Show = StatusShowOption.IndexAndWorkDir,
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = false,
            DetectRenamesInIndex = true,
            DetectRenamesInWorkDir = false,
        });

        List<(string Path, char Index, char Work, string? OldPath)> entries = [];
        foreach (var entry in status)
        {
            var state = entry.State;
            if (state is FileStatus.Unaltered or FileStatus.Ignored or FileStatus.Nonexistent) continue;

            var path = NormalizePath(entry.FilePath);
            if (state.HasFlag(FileStatus.Conflicted))
            {
                var (x, y) = ConflictCodes(repo.Index.Conflicts[entry.FilePath]);
                entries.Add((path, x, y, null));
                continue;
            }

            if (state == FileStatus.NewInWorkdir)
            {
                entries.Add((path, '?', '?', null));
                continue;
            }

            var indexCode = IndexCode(state);
            var workCode = WorkCode(state);
            var oldPath = indexCode == 'R' && entry.HeadToIndexRenameDetails is { } rename
                ? NormalizePath(rename.OldFilePath)
                : null;

            // A file removed from the index while still on disk reports both "D " and "??" in git status.
            if (indexCode != ' ' || workCode != ' ')
                entries.Add((path, indexCode, workCode, oldPath));
            if (state.HasFlag(FileStatus.NewInWorkdir))
                entries.Add((path, '?', '?', null));
        }

        // Git prints tracked/staged changes sorted by path first, then untracked files sorted by path.
        entries.Sort((a, b) =>
        {
            var untrackedCmp = (a.Index == '?' ? 1 : 0).CompareTo(b.Index == '?' ? 1 : 0);
            return untrackedCmp != 0 ? untrackedCmp : string.CompareOrdinal(a.Path, b.Path);
        });

        var sb = new StringBuilder();
        foreach (var (path, index, work, oldPath) in entries)
        {
            sb.Append(index).Append(work).Append(' ').Append(path).Append('\0');
            if (index == 'R' && oldPath is not null) sb.Append(oldPath).Append('\0');
        }

        return new GitResult(0, sb.ToString(), "");
    }

    private static char IndexCode(FileStatus state)
    {
        if (state.HasFlag(FileStatus.RenamedInIndex)) return 'R';
        if (state.HasFlag(FileStatus.NewInIndex)) return 'A';
        if (state.HasFlag(FileStatus.ModifiedInIndex)) return 'M';
        if (state.HasFlag(FileStatus.DeletedFromIndex)) return 'D';
        if (state.HasFlag(FileStatus.TypeChangeInIndex)) return 'T';
        return ' ';
    }

    private static char WorkCode(FileStatus state)
    {
        if (state.HasFlag(FileStatus.ModifiedInWorkdir)) return 'M';
        if (state.HasFlag(FileStatus.DeletedFromWorkdir)) return 'D';
        if (state.HasFlag(FileStatus.TypeChangeInWorkdir)) return 'T';
        return ' ';
    }

    private static (char Index, char Work) ConflictCodes(Conflict? conflict)
    {
        var a = conflict?.Ancestor is not null;
        var o = conflict?.Ours is not null;
        var t = conflict?.Theirs is not null;
        return (a, o, t) switch
        {
            (true, false, false) => ('D', 'D'),
            (false, true, false) => ('A', 'U'),
            (true, true, false) => ('U', 'D'),
            (false, false, true) => ('U', 'A'),
            (true, false, true) => ('D', 'U'),
            (false, true, true) => ('A', 'A'),
            _ => ('U', 'U'),
        };
    }

    private static GitResult Add(string folder, string? path)
    {
        using var repo = new Repository(folder);
        if (path is null or ".")
        {
            LibGit2Sharp.Commands.Stage(repo, "*");
            return new GitResult(0, "", "");
        }

        var normalized = NormalizePath(path);
        var full = Path.Combine(repo.Info.WorkingDirectory, normalized);
        var existsOnDisk = File.Exists(full) || Directory.Exists(full);
        var inIndex = repo.Index[normalized] is not null
            || repo.Index.Any(e => e.Path.StartsWith(normalized + "/", StringComparison.Ordinal));
        if (!existsOnDisk && !inIndex)
            return new GitResult(128, "", $"fatal: pathspec '{path}' did not match any files");

        // ExplicitPathsOptions avoids globbing filenames that contain wildcards or brackets.
        var explicitOptions = new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false };
        LibGit2Sharp.Commands.Stage(repo, normalized, new StageOptions { ExplicitPathsOptions = explicitOptions });
        return new GitResult(0, "", "");
    }

    private static GitResult RestoreStaged(string folder, string path)
    {
        using var repo = new Repository(folder);
        if (repo.Info.IsHeadUnborn)
            return new GitResult(128, "", "fatal: could not resolve HEAD");

        if (path == ".")
        {
            repo.Index.Replace(repo.Head.Tip);
            repo.Index.Write();
            return new GitResult(0, "", "");
        }

        var normalized = NormalizePath(path);
        var inHead = repo.Head.Tip[normalized] is not null;
        var inIndex = repo.Index[normalized] is not null
            || repo.Index.Any(e => e.Path.StartsWith(normalized + "/", StringComparison.Ordinal));
        if (!inHead && !inIndex)
            return new GitResult(128, "", $"error: pathspec '{path}' did not match any file(s) known to git");

        LibGit2Sharp.Commands.Unstage(repo, normalized, new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false });
        return new GitResult(0, "", "");
    }

    private static GitResult RmCached(string folder, string path, bool recursive, bool force = false)
    {
        using var repo = new Repository(folder);
        if (path == "." && !recursive)
            return new GitResult(128, "", "fatal: not removing '.' recursively without -r");

        var normalized = path == "." ? "." : NormalizePath(path).TrimEnd('/');
        List<string> matches = [.. repo.Index
            .Where(e => path == "."
                || string.Equals(e.Path, normalized, StringComparison.Ordinal)
                || (recursive && e.Path.StartsWith(normalized + "/", StringComparison.Ordinal)))
            .Select(e => e.Path)
            .Distinct(StringComparer.Ordinal)];
        if (matches.Count == 0)
            return new GitResult(0, "", "");

        if (!force)
        {
            var matchSet = new HashSet<string>(matches, StringComparer.Ordinal);
            var status = repo.RetrieveStatus(new StatusOptions
            {
                Show = StatusShowOption.IndexAndWorkDir,
                IncludeUntracked = false,
                IncludeIgnored = false,
                DetectRenamesInIndex = false,
                DetectRenamesInWorkDir = false,
            });
            List<string> blocked = [.. status
                .Where(e => HasStagedContentDifferentFromBoth(e.State) && matchSet.Contains(NormalizePath(e.FilePath)))
                .Select(e => NormalizePath(e.FilePath))
                .Order(StringComparer.Ordinal)];
            if (blocked.Count > 0)
            {
                var header = blocked.Count == 1
                    ? "error: the following file has staged content different from both the\nfile and the HEAD:"
                    : "error: the following files have staged content different from both the\nfile and the HEAD:";
                var list = string.Join('\n', blocked.Select(p => "    " + p));
                return new GitResult(1, "", $"{header}\n{list}\n(use -f to force removal)");
            }
        }

        if (path == ".") repo.Index.Clear();
        else foreach (var match in matches) repo.Index.Remove(match);
        repo.Index.Write();
        return new GitResult(0, "", "");
    }

    private static bool HasStagedContentDifferentFromBoth(FileStatus state) =>
        (state & (FileStatus.NewInIndex | FileStatus.ModifiedInIndex | FileStatus.TypeChangeInIndex)) != 0
        && (state & (FileStatus.ModifiedInWorkdir | FileStatus.TypeChangeInWorkdir)) != 0;

    private static GitResult Commit(string folder, string message, IReadOnlyDictionary<string, string>? environment)
    {
        if (string.IsNullOrWhiteSpace(message))
            return new GitResult(1, "", "Aborting commit due to empty commit message.");

        using var repo = new Repository(folder);
        var wasUnborn = repo.Info.IsHeadUnborn;
        if (wasUnborn && repo.Index.Count == 0)
            return new GitResult(1, "", "nothing to commit");

        if (!TryResolveSignatures(repo, environment, out var author, out var committer))
            return new GitResult(128, "", Loc.Current["git.identityMissing"]);

        var commit = repo.Commit(message, author, committer);
        var branchName = HeadShortName(repo);
        var rootTag = wasUnborn ? " (root-commit)" : "";
        return new GitResult(0, $"[{branchName}{rootTag} {commit.Sha[..7]}] {Subject(commit.Message)}\n", "");
    }

    // The repository's own user.name and user.email come first; the environment (the user's identity from Settings) fills what the repository leaves empty.
    private static bool TryResolveSignatures(Repository repo, IReadOnlyDictionary<string, string>? environment, [NotNullWhen(true)] out Signature? author, [NotNullWhen(true)] out Signature? committer)
    {
        var configName = repo.Config.Get<string>("user.name", ConfigurationLevel.Local)?.Value;
        var configEmail = repo.Config.Get<string>("user.email", ConfigurationLevel.Local)?.Value;
        var now = DateTimeOffset.Now;
        var authorDate = ParseGitDate(Env(environment, "GIT_AUTHOR_DATE")) ?? now;
        var committerDate = ParseGitDate(Env(environment, "GIT_COMMITTER_DATE")) ?? now;

        var authorName = FirstNonEmpty(configName, Env(environment, "GIT_AUTHOR_NAME"));
        var authorEmail = FirstNonEmpty(configEmail, Env(environment, "GIT_AUTHOR_EMAIL"));
        var committerName = FirstNonEmpty(configName, Env(environment, "GIT_COMMITTER_NAME"));
        var committerEmail = FirstNonEmpty(configEmail, Env(environment, "GIT_COMMITTER_EMAIL"));
        if (authorName.Length == 0 || authorEmail.Length == 0 || committerName.Length == 0 || committerEmail.Length == 0)
        {
            (author, committer) = (null, null);
            return false;
        }

        author = new Signature(authorName, authorEmail, authorDate);
        committer = new Signature(committerName, committerEmail, committerDate);
        return true;
    }
}
