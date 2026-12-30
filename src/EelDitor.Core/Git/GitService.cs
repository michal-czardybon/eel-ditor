using System.Diagnostics;
using System.Text;

namespace EelDitor.Core.Git;

public sealed record GitStatus(string Root, string Branch, IReadOnlyDictionary<string, string> Files)
{
    /// <summary>Number of changed (including untracked) files.</summary>
    public int ChangeCount => Files.Count;

    /// <summary>Every changed path with its index (staged) and work-tree (unstaged) state.</summary>
    public IReadOnlyList<GitEntry> Entries { get; init; } = [];

    /// <summary>Commits not yet pushed / not yet pulled (0 when there is no upstream).</summary>
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool HasUpstream { get; init; }

    /// <summary>
    /// A Subversion working copy: <see cref="Branch"/> is its folder in the repository ("trunk"), at <see cref="Url"/>, and
    /// every entry is in the work tree (there is no index).
    /// </summary>
    public bool IsSvn { get; init; }
    public string Url { get; init; } = "";
    public string RepositoryUrl { get; init; } = "";
    public long Revision { get; init; }

    /// <summary>A merge, rebase, cherry-pick or revert that stopped (on a conflict) and waits to be continued or aborted.</summary>
    public GitOperation InProgress { get; init; }
}

public enum GitOperation { None, Merge, Rebase, CherryPick, Revert }

/// <summary>How the upstream branch's commits are brought into the current branch.</summary>
public enum GitPullMode { FastForward, Merge, Rebase }

/// <summary>One line of <c>git status --porcelain</c>: X = index (staged), Y = work tree (unstaged).</summary>
public sealed record GitEntry(string FullPath, string RelativePath, char Index, char WorkTree, string? OriginalPath = null)
{
    public bool IsUntracked => Index == '?' && WorkTree == '?';
    public bool IsConflict => Index == 'U' || WorkTree == 'U' || (Index == 'A' && WorkTree == 'A') || (Index == 'D' && WorkTree == 'D');
    public bool HasStaged => !IsUntracked && !IsConflict && Index is not ' ' and not '?';
    public bool HasUnstaged => IsUntracked || IsConflict || WorkTree is not ' ';

    /// <summary>
    /// Whether the index has a text to bring back. Not for a conflict (git refuses), nor for a new file of which git was told only
    /// the name (<c>git add -N</c>): "restore" would write an empty file over it.
    /// </summary>
    public bool CanDiscard => HasUnstaged && !IsUntracked && !IsConflict && WorkTree != 'A';

    /// <summary>
    /// What unstaging the entry takes: a staged rename is the new name added and the old one deleted. With the new name only,
    /// the old one stayed in the staged list as a deleted file (user's report).
    /// </summary>
    public IEnumerable<string> StagedPaths => Index == 'R' && OriginalPath is { } old ? [RelativePath, old] : [RelativePath];

    // Subversion only.
    /// <summary>A folder: svn has them too, and names a new one without its files.</summary>
    public bool IsDirectory { get; init; }

    /// <summary>Gone from the disk without svn being told: still to be deleted from the repository.</summary>
    public bool IsMissing { get; init; }

    /// <summary>The contents are the same: only svn's properties changed.</summary>
    public bool OnlyProperties { get; init; }

    /// <summary>On TortoiseSVN's list "ignore-on-commit": not committed unless chosen.</summary>
    public bool LeftOut { get; init; }
}

public sealed record GitCommit(string Hash, string Author, DateTimeOffset Date, string Subject, string PathAtCommit)
{
    public string ShortHash => Hash.Length > 8 ? Hash[..8] : Hash;

    /// <summary>What the commit changed against its first parent (the repository log only); null when unknown.</summary>
    public GitStat? Stat { get; init; }

    /// <summary>Branches and tags pointing at the commit (the repository log only).</summary>
    public IReadOnlyList<GitRef> Refs { get; init; } = [];

    /// <summary>The parents' hashes, the first parent first (the repository log only).</summary>
    public IReadOnlyList<string> Parents { get; init; } = [];

    /// <summary>
    /// When the commit was made in this form (the repository log only; <see cref="Date"/> is the author's date). A rebase,
    /// a cherry-pick or an amend makes it later than the author's.
    /// </summary>
    public DateTimeOffset? CommitDate { get; init; }
}

/// <summary>The size of a commit as <c>git log --shortstat</c> tells it.</summary>
public sealed record GitStat(int Files, int Insertions, int Deletions);

public enum GitLogField { Message, Author }

/// <summary>How far <c>git reset</c> goes: the branch only (soft), also the index (mixed), also the files (hard).</summary>
public enum GitResetMode { Soft, Mixed, Hard }

/// <summary>
/// Which commits the repository log lists: a branch (<paramref name="Revision"/>: a full ref name; null: the current
/// one) or all of them, those whose message or author contains <paramref name="Text"/>, those changing
/// <paramref name="Path"/> (a file followed through renames, or a directory), between two days.
/// </summary>
public sealed record GitLogQuery(string? Revision = null, bool AllBranches = false, string? Text = null,
    GitLogField Field = GitLogField.Message, string? Path = null, DateOnly? Since = null, DateOnly? Until = null)
{
    /// <summary>Only some commits are listed: lines between them would join commits that are not parent and child.</summary>
    public bool Filtered => !string.IsNullOrEmpty(Text) || !string.IsNullOrEmpty(Path) || Since is not null || Until is not null;
}

public enum GitRefKind { Head, Branch, Remote, Tag, Other }

/// <summary>A ref pointing at a commit: its short name and kind (HEAD, a local or remote branch, a tag).</summary>
public sealed record GitRef(string Name, GitRefKind Kind)
{
    /// <summary>The refs of <c>%D</c> with <c>--decorate=full</c>: "HEAD -> refs/heads/main, tag: refs/tags/v1".</summary>
    public static IReadOnlyList<GitRef> Parse(string decoration)
    {
        var refs = new List<GitRef>();
        foreach (var part in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = part;
            if (name.StartsWith("HEAD -> ", StringComparison.Ordinal))
            {
                refs.Add(new GitRef("HEAD", GitRefKind.Head));
                name = name["HEAD -> ".Length..];
            }
            if (name.StartsWith("tag: ", StringComparison.Ordinal)) name = name["tag: ".Length..];
            refs.Add(FromFullName(name));
        }
        // A remote's HEAD (origin/HEAD) only repeats its default branch.
        refs.RemoveAll(IsRemoteHead);
        return refs;
    }

    /// <summary>The full ref name ("refs/heads/main") as git needs it to list that branch.</summary>
    public string FullName => Kind switch
    {
        GitRefKind.Branch => "refs/heads/" + Name,
        GitRefKind.Remote => "refs/remotes/" + Name,
        GitRefKind.Tag => "refs/tags/" + Name,
        GitRefKind.Head => "HEAD",
        _ => "refs/" + Name,
    };

    internal static bool IsRemoteHead(GitRef r) => r.Kind == GitRefKind.Remote && r.Name.EndsWith("/HEAD", StringComparison.Ordinal);

    internal static GitRef FromFullName(string name) => name switch
    {
        "HEAD" => new GitRef("HEAD", GitRefKind.Head),
        _ when name.StartsWith("refs/heads/", StringComparison.Ordinal) => new GitRef(name["refs/heads/".Length..], GitRefKind.Branch),
        _ when name.StartsWith("refs/remotes/", StringComparison.Ordinal) => new GitRef(name["refs/remotes/".Length..], GitRefKind.Remote),
        _ when name.StartsWith("refs/tags/", StringComparison.Ordinal) => new GitRef(name["refs/tags/".Length..], GitRefKind.Tag),
        _ => new GitRef(name.StartsWith("refs/", StringComparison.Ordinal) ? name["refs/".Length..] : name, GitRefKind.Other),
    };
}

public sealed record GitCommitFile(string Status, string Path, string? OriginalPath = null)
{
    /// <summary>Lines added and removed (<c>--numstat</c>); null for a binary file or when unknown.</summary>
    public int? Insertions { get; init; }
    public int? Deletions { get; init; }

    /// <summary>Git counts no lines in it: a binary file.</summary>
    public bool Binary { get; init; }
}

/// <summary>Everything about one commit for its details: the whole message, the author and committer, the parents.</summary>
public sealed record GitCommitDetails(string Hash, string Author, string AuthorEmail, DateTimeOffset AuthorDate,
    string Committer, DateTimeOffset CommitDate, IReadOnlyList<string> Parents, string Message);

/// <summary>One line of <c>git blame</c>: its number in the file (1-based) and the commit that last changed it.</summary>
public sealed record BlameLine(int Line, string Hash, string Author, DateTimeOffset Date, string Summary)
{
    public string ShortHash => Hash.Length > 8 ? Hash[..8] : Hash;

    /// <summary>All zeros: the line is not committed yet.</summary>
    public bool Uncommitted => Hash.All(c => c == '0');
}

/// <summary>
/// Thin wrapper over the <c>git</c> command line. Runs at below-normal priority so it never competes with
/// typing, and works with any git installation on PATH (no native libgit2 dependency).
/// </summary>
public static partial class GitService
{
    private static bool? _available;

    private static Task<bool>? _probe;

    /// <summary>Whether git can be run; probed once on a background thread (starting a process can be slow).</summary>
    public static Task<bool> AvailableAsync() => _probe ??= Task.Run(() => _available ??= Probe());

    /// <summary>Blocking check; do not call on the UI thread (use <see cref="AvailableAsync"/> or <see cref="KnownAvailable"/>).</summary>
    public static bool IsAvailable => AvailableAsync().GetAwaiter().GetResult();

    /// <summary>False only once git is known to be missing; true while the probe is still running.</summary>
    public static bool KnownAvailable => _available ?? true;

    private static bool Probe()
    {
        try { return Run(Environment.CurrentDirectory, ["--version"], CancellationToken.None).GetAwaiter().GetResult().ExitCode == 0; }
        catch (Exception) { return false; }
    }

    /// <summary>The working tree root containing <paramref name="path"/>, or null.</summary>
    public static string? FindRoot(string path)
    {
        string? dir = File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) : Path.GetFullPath(path);
        while (dir is not null)
        {
            string git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    public static string RelativePath(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    public static async Task<GitStatus?> StatusAsync(string root, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return null;
        // A submodule with only new files of its own is not a change of this repository (TortoiseGit does not list it
        // either): its commit and its tracked files are still compared.
        var r = await Run(root, ["status", "--porcelain=v1", "-z", "--branch", "--untracked-files=all", "--ignore-submodules=untracked"], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return null;
        string output = Encoding.UTF8.GetString(r.Output);
        var files = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var list = new List<GitEntry>();
        var movedAway = new List<string>();
        string branch = "";
        int ahead = 0, behind = 0;
        bool upstream = false;
        var entries = output.Split('\0');
        for (int i = 0; i < entries.Length; i++)
        {
            string e = entries[i];
            if (e.Length < 3) continue;
            if (e.StartsWith("## "))
            {
                branch = e[3..];
                var track = System.Text.RegularExpressions.Regex.Match(branch, @"\[(?:ahead (\d+))?(?:, )?(?:behind (\d+))?\]$");
                if (track.Success)
                {
                    if (track.Groups[1].Success) ahead = int.Parse(track.Groups[1].Value);
                    if (track.Groups[2].Success) behind = int.Parse(track.Groups[2].Value);
                }
                int dots = branch.IndexOf("...", StringComparison.Ordinal);
                if (dots >= 0) { branch = branch[..dots]; upstream = true; }
                if (branch.StartsWith("No commits yet on ")) branch = branch["No commits yet on ".Length..];
                continue;
            }
            char x = e[0], y = e[1];
            string rel = e[3..];
            string? original = null;
            if (x is 'R' or 'C' || y is 'R' or 'C') { i++; original = i < entries.Length ? entries[i] : null; } // the original path follows
            // Renamed on the disk, the new name told to git with "add -N": nothing is staged, and each of the two is staged or
            // discarded on its own, so they are a new file and a deleted one.
            if (y is 'R' or 'C')
            {
                if (y == 'R' && original is not null) movedAway.Add(original);
                if (x is not ('R' or 'C')) original = null;
                y = 'A';
            }
            string full = Path.GetFullPath(Path.Combine(root, rel));
            files[full] = Letter(x, y);
            list.Add(new GitEntry(full, rel, x, y, original));
        }
        foreach (string rel in movedAway)
        {
            // It has an entry when a change of it is staged.
            int at = list.FindIndex(e => e.RelativePath == rel);
            var entry = at >= 0 ? list[at] with { WorkTree = 'D' } : new GitEntry(Path.GetFullPath(Path.Combine(root, rel)), rel, ' ', 'D');
            if (at >= 0) list[at] = entry; else list.Add(entry);
            files[entry.FullPath] = Letter(entry.Index, entry.WorkTree);
        }
        return new GitStatus(root, branch, files)
        {
            Entries = list, Ahead = ahead, Behind = behind, HasUpstream = upstream, InProgress = OperationInProgress(root),
        };
    }

    private static string Letter(char x, char y)
    {
        if (x == '?' && y == '?') return "?";
        if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D')) return "U";
        if (x == 'R' || y == 'R') return "R";
        if (x == 'A') return "A";
        if (x == 'D' || y == 'D') return "D";
        return "M";
    }

    /// <summary>Human-readable state of a file for tooltips (the UI translates the keys).</summary>
    public static string StatusKey(string letter) => letter switch
    {
        "M" => "Git.Status.Modified",
        "A" => "Git.Status.Added",
        "?" => "Git.Status.Untracked",
        "D" => "Git.Status.Deleted",
        "R" => "Git.Status.Renamed",
        "U" => "Git.Status.Conflict",
        _ => "Git.Status.Clean",
    };

    /// <summary>True when git tracks the file (it is in the index or HEAD).</summary>
    public static async Task<bool> IsTrackedAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var r = await Run(root, ["ls-files", "--error-unmatch", "--", relativePath], ct).ConfigureAwait(false);
        return r.ExitCode == 0;
    }

    public static Task<Result> StageAsync(string root, IEnumerable<string> paths) => RunOnPaths(root, ["add"], paths);

    /// <summary>Takes the files' changes out of the index; the files stay as they are.</summary>
    public static async Task<Result> UnstageAsync(string root, IEnumerable<string> paths) =>
        // "restore --staged" takes the content from HEAD and fails in a repository without a commit.
        await ResolveCommitAsync(root, "HEAD").ConfigureAwait(false) is null
            ? await RunOnPaths(root, ["reset", "--quiet"], paths).ConfigureAwait(false)
            : await RunOnPaths(root, ["restore", "--staged"], paths).ConfigureAwait(false);

    /// <summary>Discards unstaged changes (the work tree gets the staged/HEAD version back).</summary>
    public static async Task<Result> DiscardAsync(string root, IEnumerable<string> paths)
    {
        // Asked again, whatever the list said: a file git knows only by name (see GitEntry.CanDiscard) would be emptied for good.
        var r = await Run(root, ["diff", "--name-only", "--no-renames", "--diff-filter=A", "-z", "--"], CancellationToken.None).ConfigureAwait(false);
        if (r.ExitCode != 0) return r;
        var onlyNames = Encoding.UTF8.GetString(r.Output).Split('\0').ToHashSet(StringComparer.Ordinal);
        var chosen = paths.Where(p => !onlyNames.Contains(p)).ToList();
        return chosen.Count == 0 ? new Result(0, [], "") : await RunOnPaths(root, ["restore", "--worktree"], chosen).ConfigureAwait(false);
    }

    /// <summary>Stops tracking the files but keeps them on disk.</summary>
    public static Task<Result> UntrackAsync(string root, IEnumerable<string> paths) => RunOnPaths(root, ["rm", "--cached", "--quiet"], paths);

    /// <summary>
    /// A command on files. Many of them are given on the standard input (git 2.26): Windows takes a command line of 32 767
    /// characters at most, and "Stage all" of a thousand files did nothing.
    /// </summary>
    private static Task<Result> RunOnPaths(string root, string[] command, IEnumerable<string> paths)
    {
        var files = paths.ToList();
        if (files.Sum(f => f.Length + 3) < 8000) return RunLogged(root, [.. command, "--", .. files]);
        byte[] input = Encoding.UTF8.GetBytes(string.Join('\0', files));
        string shown = "git " + string.Join(' ', command.Append("--").Concat(files.Take(20)).Select(Quote)) + $" … ({files.Count})";
        return RunReported(root, shown, () => Run(root, [.. command, "--pathspec-from-file=-", "--pathspec-file-nul"], CancellationToken.None, input));
    }

    public static Task<Result> CommitAsync(string root, string message) => RunLogged(root, ["commit", "-m", message]);

    public static Task<Result> PushAsync(string root, CancellationToken ct = default) => RunLogged(root, ["push"], ct);

    /// <summary>Downloads the new commits of the current branch's remote; the files do not change.</summary>
    public static Task<Result> FetchAsync(string root, CancellationToken ct = default) => RunLogged(root, ["fetch"], ct);

    /// <summary>
    /// The second half of a pull (after <see cref="FetchAsync"/>): the upstream branch is taken by a fast-forward, a merge
    /// or a rebase. <paramref name="autostash"/>: uncommitted changes to tracked files are stashed before and applied after.
    /// </summary>
    public static Task<Result> IntegrateUpstreamAsync(string root, GitPullMode mode, bool autostash)
    {
        List<string> args = mode switch
        {
            GitPullMode.FastForward => ["merge", "--ff-only"],
            GitPullMode.Merge => ["merge", "--no-edit"],
            _ => ["rebase"],
        };
        if (autostash) args.Add("--autostash");
        args.Add("@{u}");
        return RunLogged(root, args);
    }

    /// <summary>The paths changed between two commits; "HEAD...@{u}": what the upstream branch brings.</summary>
    public static async Task<IReadOnlyList<string>> ChangedPathsAsync(string root, string range, CancellationToken ct = default)
    {
        var r = await Run(root, ["diff", "--name-only", "--no-renames", "-z", range, "--"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Encoding.UTF8.GetString(r.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>The directory of a repository's own files (index, HEAD …); null when it cannot be read.</summary>
    private static string? GitDirectory(string root)
    {
        string git = Path.Combine(root, ".git");
        try
        {
            // A worktree or a submodule: ".git" is a file naming the real directory.
            if (File.Exists(git) && File.ReadAllText(git).Trim() is var link && link.StartsWith("gitdir:", StringComparison.Ordinal))
                git = Path.GetFullPath(link["gitdir:".Length..].Trim(), root);
            return git;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The files git writes when something is staged, committed, reset or checked out, in this program or in a console:
    /// the index, HEAD and its log (a commit and "reset --soft" move only the branch).
    /// </summary>
    public static IReadOnlyList<string> StateFiles(string root) =>
        GitDirectory(root) is { } git ? [Path.Combine(git, "index"), Path.Combine(git, "HEAD"), Path.Combine(git, "logs", "HEAD")] : [];

    /// <summary>The merge, rebase, cherry-pick or revert that waits to be finished (read from the repository's own files).</summary>
    public static GitOperation OperationInProgress(string root)
    {
        if (GitDirectory(root) is not { } git) return GitOperation.None;
        if (Directory.Exists(Path.Combine(git, "rebase-merge")) || Directory.Exists(Path.Combine(git, "rebase-apply"))) return GitOperation.Rebase;
        // After the rebase, which leaves a CHERRY_PICK_HEAD of its own.
        if (File.Exists(Path.Combine(git, "MERGE_HEAD"))) return GitOperation.Merge;
        if (File.Exists(Path.Combine(git, "CHERRY_PICK_HEAD"))) return GitOperation.CherryPick;
        if (File.Exists(Path.Combine(git, "REVERT_HEAD"))) return GitOperation.Revert;
        // Several commits, and the one that stopped was committed by itself (Commit, not Continue): the rest still wait.
        try
        {
            string todo = Path.Combine(git, "sequencer", "todo");
            if (File.Exists(todo) && File.ReadLines(todo).FirstOrDefault(l => l.Length > 0 && l[0] != '#') is { } next)
                return next.StartsWith("revert ", StringComparison.Ordinal) ? GitOperation.Revert : GitOperation.CherryPick;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return GitOperation.None;
    }

    /// <summary>The git command of an operation ("cherry-pick").</summary>
    public static string CommandOf(GitOperation operation) => operation switch
    {
        GitOperation.Rebase => "rebase",
        GitOperation.CherryPick => "cherry-pick",
        GitOperation.Revert => "revert",
        _ => "merge",
    };

    public static Task<Result> AbortAsync(string root, GitOperation operation) => RunLogged(root, [CommandOf(operation), "--abort"]);

    /// <summary>Leaves out the commit an operation stopped at and goes on with the next one (not for a merge).</summary>
    public static Task<Result> SkipAsync(string root, GitOperation operation) => RunLogged(root, [CommandOf(operation), "--skip"]);

    /// <summary>Goes on after the conflicts are resolved and staged (a merge: its commit, with git's message).</summary>
    public static Task<Result> ContinueAsync(string root, GitOperation operation) =>
        RunLogged(root, operation == GitOperation.Merge ? ["commit", "--no-edit"] : [CommandOf(operation), "--continue"]);

    public static bool HasSubmodules(string root) => File.Exists(Path.Combine(root, ".gitmodules"));

    /// <summary>The paths of the repository's submodules with git's mark: '-' not initialized, '+' at another commit.</summary>
    public static async Task<IReadOnlyList<(string Path, char Mark)>> SubmodulesAsync(string root, CancellationToken ct = default)
    {
        if (!HasSubmodules(root)) return [];
        var r = await Run(root, ["submodule", "status"], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return [];
        var list = new List<(string, char)>();
        foreach (var line in Encoding.UTF8.GetString(r.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // "<mark><hash> <path> (<describe>)"; the part in parentheses is missing when not initialized.
            int space = line.IndexOf(' ', 1);
            if (space < 0) continue;
            string path = line[(space + 1)..].TrimEnd('\r');
            int describe = line[0] == '-' ? -1 : path.LastIndexOf(" (", StringComparison.Ordinal);
            list.Add((describe > 0 ? path[..describe] : path, line[0]));
        }
        return list;
    }

    /// <summary><c>git submodule update --init --recursive</c>, of all submodules or of the given ones.</summary>
    public static Task<Result> UpdateSubmodulesAsync(string root, IReadOnlyList<string>? paths = null) =>
        RunLogged(root, paths is null ? ["submodule", "update", "--init", "--recursive"]
            : ["submodule", "update", "--init", "--recursive", "--", .. paths]);

    /// <summary>Takes the submodules' addresses from .gitmodules again (after they changed there).</summary>
    public static Task<Result> SyncSubmodulesAsync(string root) => RunLogged(root, ["submodule", "sync", "--recursive"]);

    /// <summary>Fetch that also forgets the remote branches deleted on the server.</summary>
    public static Task<Result> FetchPruneAsync(string root) => RunLogged(root, ["fetch", "--prune"]);

    public static Task<Result> MergeAsync(string root, string branch, bool autostash) =>
        RunLogged(root, autostash ? ["merge", "--no-edit", "--autostash", branch] : ["merge", "--no-edit", branch]);

    /// <summary><paramref name="force"/>: also when its commits are in no other branch (they are then hard to find).</summary>
    public static Task<Result> DeleteBranchAsync(string root, string branch, bool force) =>
        RunLogged(root, ["branch", force ? "-D" : "-d", branch]);

    /// <summary>Puts the uncommitted changes, new files included, aside.</summary>
    public static Task<Result> StashPushAsync(string root, string message) =>
        RunLogged(root, message.Length == 0 ? ["stash", "push", "--include-untracked"] : ["stash", "push", "--include-untracked", "-m", message]);

    /// <summary>The stashes, the newest first: its name ("stash@{0}") and description.</summary>
    public static async Task<IReadOnlyList<(string Name, string Description)>> StashesAsync(string root, CancellationToken ct = default)
    {
        var r = await Run(root, ["stash", "list", "--format=%gd%x1f%gs"], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return [];
        return Lines(r).Select(l => l.Split('\x1f')).Where(f => f.Length == 2).Select(f => (f[0], f[1])).ToList();
    }

    public static Task<Result> StashApplyAsync(string root, string name) => RunLogged(root, ["stash", "apply", name]);

    /// <summary>Apply and forget; git keeps the stash when it does not apply cleanly.</summary>
    public static Task<Result> StashPopAsync(string root, string name) => RunLogged(root, ["stash", "pop", name]);

    public static Task<Result> StashDropAsync(string root, string name) => RunLogged(root, ["stash", "drop", name]);

    public static async Task<string> LastMessageAsync(string root, CancellationToken ct = default)
    {
        var r = await Run(root, ["log", "-1", "--format=%B"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Encoding.UTF8.GetString(r.Output).TrimEnd() : "";
    }

    /// <summary>Replaces the last commit: with what is staged added to it, and this message.</summary>
    public static Task<Result> AmendAsync(string root, string message) => RunLogged(root, ["commit", "--amend", "-m", message]);

    public static async Task<IReadOnlyList<string>> RemotesAsync(string root, CancellationToken ct = default)
    {
        var r = await Run(root, ["remote"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Lines(r) : [];
    }

    /// <summary>The first push of a branch: it will track the branch it creates on the remote.</summary>
    public static Task<Result> PushSetUpstreamAsync(string root, string remote, string branch) =>
        RunLogged(root, ["push", "--set-upstream", remote, branch]);

    /// <summary>The name, on the remote, of the branch the current one tracks ("main"); null when it tracks none.</summary>
    public static async Task<string?> UpstreamNameAsync(string root, string branch, CancellationToken ct = default)
    {
        var r = await Run(root, ["config", "--get", $"branch.{branch}.merge"], ct).ConfigureAwait(false);
        string name = Encoding.UTF8.GetString(r.Output).Trim();
        return r.ExitCode == 0 && name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name["refs/heads/".Length..] : null;
    }

    /// <summary>Whether git refused the push because the remote branch has commits the local one does not.</summary>
    public static bool IsPushBehindRemote(Result push) =>
        push.ExitCode != 0 && push.Error.Contains("[rejected]", StringComparison.Ordinal)
        && (push.Error.Contains("(non-fast-forward)", StringComparison.Ordinal) || push.Error.Contains("(fetch first)", StringComparison.Ordinal));

    /// <summary>
    /// How many commits of the upstream branch the local branch never had (by its reflog). Zero: the remote only holds
    /// earlier versions of the user's own branch (before an amend or a rebase), so overwriting it loses nobody's work.
    /// Null when git cannot tell.
    /// </summary>
    public static async Task<int?> ForeignUpstreamCommitsAsync(string root, string branch, CancellationToken ct = default)
    {
        var log = await Run(root, ["log", "-g", "-n200", "--format=%H", "refs/heads/" + branch, "--"], ct).ConfigureAwait(false);
        if (log.ExitCode != 0) return null;
        var r = await Run(root, ["rev-list", "--count", "@{u}", "--not", .. Lines(log).Distinct(), "--"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 && int.TryParse(Encoding.UTF8.GetString(r.Output).Trim(), out int n) ? n : null;
    }

    /// <summary>"hash subject" of up to ten commits of a range.</summary>
    public static async Task<IReadOnlyList<string>> SubjectsAsync(string root, string range, CancellationToken ct = default)
    {
        var r = await Run(root, ["log", "-n10", "--format=%h %s", range, "--"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Lines(r) : [];
    }

    /// <summary>
    /// Overwrites the remote branch, but only while it is still at <paramref name="expected"/> (the commit the user was
    /// shown): <c>--force-with-lease</c>.
    /// </summary>
    public static Task<Result> ForcePushAsync(string root, string remoteBranch, string expected) =>
        RunLogged(root, ["push", $"--force-with-lease={remoteBranch}:{expected}"]);

    private static string[] Lines(Result r) =>
        Encoding.UTF8.GetString(r.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The current branch's short name; null when HEAD is detached (or git fails).</summary>
    public static async Task<string?> CurrentBranchAsync(string root, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return null;
        var r = await Run(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct).ConfigureAwait(false);
        string name = Encoding.UTF8.GetString(r.Output).Trim();
        return r.ExitCode == 0 && name.Length > 0 ? name : null;
    }

    /// <summary>Checkout of a local branch.</summary>
    public static Task<Result> SwitchAsync(string root, string branch) => RunLogged(root, ["switch", branch]);

    /// <summary>Checkout of a remote branch: a local branch of the same name that tracks it.</summary>
    public static Task<Result> SwitchTrackingAsync(string root, string remoteBranch) => RunLogged(root, ["switch", "--track", remoteBranch]);

    /// <summary>Checkout of a commit without a branch (detached HEAD).</summary>
    public static Task<Result> SwitchDetachedAsync(string root, string hash) => RunLogged(root, ["switch", "--detach", hash]);

    /// <summary>A new branch at a commit; <paramref name="switchTo"/>: checked out at once.</summary>
    public static Task<Result> CreateBranchAsync(string root, string name, string hash, bool switchTo) =>
        RunLogged(root, switchTo ? ["switch", "-c", name, hash] : ["branch", name, hash]);

    /// <summary>A tag at a commit: annotated when it has a message, lightweight otherwise.</summary>
    public static Task<Result> CreateTagAsync(string root, string name, string hash, string? message) =>
        RunLogged(root, string.IsNullOrWhiteSpace(message) ? ["tag", name, hash] : ["tag", "-a", "-m", message, name, hash]);

    /// <summary>Moves the current branch to a commit (<c>git reset --soft|--mixed|--hard</c>).</summary>
    public static Task<Result> ResetAsync(string root, string hash, GitResetMode mode) =>
        RunLogged(root, ["reset", mode switch { GitResetMode.Soft => "--soft", GitResetMode.Hard => "--hard", _ => "--mixed" }, hash]);

    /// <summary>
    /// New commits that undo the given ones (give them newest first). A merge is undone against its first parent
    /// (<c>-m 1</c>): what it brought into the branch.
    /// </summary>
    public static Task<Result> RevertAsync(string root, IReadOnlyList<GitCommit> commits) =>
        RunLogged(root, ["revert", "--no-edit", .. Mainline(commits), .. commits.Select(c => c.Hash)]);

    /// <summary>The given commits applied again on the current branch (give them oldest first); a merge against its first parent.</summary>
    public static Task<Result> CherryPickAsync(string root, IReadOnlyList<GitCommit> commits) =>
        RunLogged(root, ["cherry-pick", .. Mainline(commits), .. commits.Select(c => c.Hash)]);

    private static string[] Mainline(IReadOnlyList<GitCommit> commits) => commits.Any(c => c.Parents.Count > 1) ? ["-m", "1"] : [];

    /// <summary>A git command the user started (stage, commit, push…), for the console: what ran and what it said.</summary>
    public sealed class Command(string root, string commandLine)
    {
        public string Root { get; } = root;
        public string CommandLine { get; } = commandLine;
        public DateTime Started { get; } = DateTime.Now;

        /// <summary>Null while it runs.</summary>
        public Result? Result { get; internal set; }
    }

    /// <summary>Raised when a command the user started begins and when it ends (on the thread that awaits it).</summary>
    public static event Action<Command>? CommandStarted, CommandFinished;

    private static Task<Result> RunLogged(string root, IReadOnlyList<string> args, CancellationToken ct = default, string? workingDirectory = null) =>
        RunReported(root, "git " + string.Join(' ', args.Select(Quote)), () => Run(workingDirectory ?? root, args, ct));

    /// <summary>Runs a command the user started and reports it to the console (svn's commands too).</summary>
    internal static async Task<Result> RunReported(string root, string commandLine, Func<Task<Result>> run)
    {
        var command = new Command(root, commandLine);
        CommandStarted?.Invoke(command);
        Result r;
        try { r = await run(); }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            r = new Result(-1, [], ex.Message);
        }
        command.Result = r;
        CommandFinished?.Invoke(command);
        return r;
    }

    /// <summary>An argument as typed in a shell (quoted when it has spaces or quotes).</summary>
    internal static string Quote(string arg) =>
        arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";

    /// <summary>File contents at a revision (e.g. "HEAD", ":" for the index, or a commit hash); null if absent.</summary>
    public static async Task<byte[]?> ShowAsync(string root, string revision, string relativePath, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return null;
        string spec = revision == ":" ? ":" + relativePath : $"{revision}:{relativePath}";
        var r = await Run(root, ["show", spec], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? r.Output : null;
    }

    public static async Task<IReadOnlyList<GitCommit>> LogAsync(string root, string? relativePath = null, int max = 500, CancellationToken ct = default, int skip = 0)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return [];
        if (relativePath is null) return await LogAsync(root, new GitLogQuery(), max, skip, ct).ConfigureAwait(false);
        // --raw names the file (a renamed one by its new name in the last field), --numstat counts its lines.
        string[] args = ["log", "--follow", "--raw", "--numstat", $"-n{max}", "--decorate=full",
            "--format=%x1e%H%x1f%an%x1f%aI%x1f%s%x1f%D%x1f%cI", "--", relativePath];
        var r = await Run(root, args, ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return [];
        var commits = new List<GitCommit>();
        foreach (var record in Encoding.UTF8.GetString(r.Output).Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = record.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0) continue;
            var f = lines[0].Split('\x1f');
            if (f.Length < 6) continue;
            DateTimeOffset.TryParse(f[2], out var date);
            string path = lines.FirstOrDefault(l => l.StartsWith(':'))?.Split('\t')[^1] ?? relativePath;
            // "-" for a binary file.
            var counts = lines.Skip(1).FirstOrDefault(l => !l.StartsWith(':'))?.Split('\t');
            commits.Add(new GitCommit(f[0], f[1], date, f[3], path)
            {
                Refs = GitRef.Parse(f[4]),
                CommitDate = DateTimeOffset.TryParse(f[5], out var committed) ? committed : null,
                Stat = counts is [var added, var removed, ..] && int.TryParse(added, out int plus) && int.TryParse(removed, out int minus)
                    ? new GitStat(1, plus, minus) : null,
            });
        }
        return commits;
    }

    /// <summary>
    /// A page of the repository's commits with their refs and their size against the first parent (a merge counts
    /// what it brought in, as its file list shows). A git older than 2.31 (no <c>--diff-merges</c>) gives no size for merges.
    /// </summary>
    public static async Task<IReadOnlyList<GitCommit>> LogAsync(string root, GitLogQuery query, int max, int skip = 0, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return [];
        var args = new List<string> { "log", "--topo-order", $"-n{max}", $"--skip={skip}", "--decorate=full", "--shortstat",
            "--diff-merges=first-parent", "--format=%x1e%H%x1f%an%x1f%aI%x1f%s%x1f%D%x1f%P%x1f%cI" };
        if (!string.IsNullOrEmpty(query.Text))
        {
            args.Add("--regexp-ignore-case");
            args.Add("--fixed-strings");
            args.Add((query.Field == GitLogField.Author ? "--author=" : "--grep=") + query.Text);
        }
        if (query.Since is { } since) args.Add("--since=" + since.ToString("yyyy-MM-dd") + " 00:00:00");
        if (query.Until is { } until) args.Add("--until=" + until.ToString("yyyy-MM-dd") + " 23:59:59");
        string? path = string.IsNullOrEmpty(query.Path) ? null : query.Path.Replace('\\', '/').Trim('/');
        // A file is followed through its renames (git can follow one file only, not a directory).
        if (path is not null && !Directory.Exists(System.IO.Path.Combine(root, path))) args.Add("--follow");
        if (query.AllBranches) args.AddRange(["--branches", "--remotes", "--tags", "HEAD"]);
        else if (!string.IsNullOrEmpty(query.Revision)) args.Add(query.Revision);
        args.Add("--");
        if (path is not null) args.Add(path);
        var r = await Run(root, args, ct).ConfigureAwait(false);
        if (r.ExitCode != 0) r = await Run(root, [.. args.Where(a => a != "--diff-merges=first-parent")], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return [];
        var commits = new List<GitCommit>();
        foreach (var record in Encoding.UTF8.GetString(r.Output).Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            int end = record.IndexOf('\n');
            var f = (end < 0 ? record : record[..end]).Split('\x1f');
            if (f.Length < 5) continue;
            DateTimeOffset.TryParse(f[2], out var date);
            commits.Add(new GitCommit(f[0], f[1], date, f[3], "")
            {
                Refs = GitRef.Parse(f[4]),
                Parents = f.Length > 5 ? f[5].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [],
                Stat = end < 0 ? null : ParseShortStat(record[end..]),
                CommitDate = f.Length > 6 && DateTimeOffset.TryParse(f[6], out var committed) ? committed : null,
            });
        }
        return commits;
    }

    /// <summary>The full hash of a commit named by a (short) hash, a branch or a tag; null when there is none.</summary>
    public static async Task<string?> ResolveCommitAsync(string root, string name, CancellationToken ct = default)
    {
        if (name.Length == 0 || name.StartsWith('-') || !await AvailableAsync().ConfigureAwait(false)) return null;
        var r = await Run(root, ["rev-parse", "--verify", "--quiet", name + "^{commit}"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Encoding.UTF8.GetString(r.Output).Trim() : null;
    }

    /// <summary>The local branches, the remote ones (without their HEAD) and the tags.</summary>
    public static async Task<IReadOnlyList<GitRef>> RefsAsync(string root, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return [];
        var r = await Run(root, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes", "refs/tags"], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return [];
        return Encoding.UTF8.GetString(r.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(GitRef.FromFullName).Where(x => !GitRef.IsRemoteHead(x)).ToList();
    }

    /// <summary>
    /// Adds the lines added and removed to each file, from <c>--numstat -z</c>: "added TAB removed TAB path NUL", or for
    /// a rename "added TAB removed TAB NUL old NUL new NUL"; "-" for a binary file.
    /// </summary>
    internal static List<GitCommitFile> WithLineCounts(List<GitCommitFile> files, string numstat)
    {
        var counts = ParseNumstat(numstat);
        return [.. files.Select(f => counts.TryGetValue(f.Path, out var c)
            ? f with { Insertions = c.Added, Deletions = c.Removed, Binary = c.Added is null && c.Removed is null } : f)];
    }

    /// <summary>Lines added and removed in the changed files: in the index, or in the work tree against the index.</summary>
    internal static async Task<Dictionary<string, LineCount>> LineCountsAsync(string root, bool staged, CancellationToken ct)
    {
        string[] cached = staged ? ["--cached"] : [];
        var r = await Run(root, ["diff", .. cached, "--numstat", "-z", "-M", "--no-ext-diff", "--ignore-submodules=untracked", "--"], ct).ConfigureAwait(false);
        var counts = new Dictionary<string, LineCount>(StringComparer.Ordinal);
        if (r.ExitCode != 0) return counts;
        foreach (var (path, c) in ParseNumstat(Encoding.UTF8.GetString(r.Output)))
            if (c is ({ } added, { } removed)) counts[path] = new LineCount(added, removed);
        return counts;
    }

    private static Dictionary<string, (int? Added, int? Removed)> ParseNumstat(string numstat)
    {
        var counts = new Dictionary<string, (int? Added, int? Removed)>(StringComparer.Ordinal);
        var fields = numstat.Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            var parts = fields[i].TrimStart('\n').Split('\t');
            if (parts.Length < 3) continue;
            string path = parts[2];
            if (path.Length == 0 && i + 2 < fields.Length) { path = fields[i + 2]; i += 2; }  // a rename: old, new
            counts[path] = (int.TryParse(parts[0], out int a) ? a : null, int.TryParse(parts[1], out int d) ? d : null);
        }
        return counts;
    }

    /// <summary>" 3 files changed, 10 insertions(+), 2 deletions(-)" (git prints it in English with LC_ALL=C).</summary>
    internal static GitStat? ParseShortStat(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text,
            @"(\d+) files? changed(?:, (\d+) insertions?\(\+\))?(?:, (\d+) deletions?\(-\))?");
        if (!m.Success) return null;
        static int N(System.Text.RegularExpressions.Group g) => g.Success ? int.Parse(g.Value) : 0;
        return new GitStat(N(m.Groups[1]), N(m.Groups[2]), N(m.Groups[3]));
    }

    /// <summary>Files changed against the first parent, or added in the initial commit.</summary>
    public static async Task<IReadOnlyList<GitCommitFile>?> CommitFilesAsync(string root, string hash, CancellationToken ct = default)
    {
        string[] diff = ["diff-tree", "--root", "--no-commit-id", "-z", "-r", "-M", "--first-parent", "-m", hash, "--"];
        var r = await Run(root, [.. diff[..3], "--name-status", .. diff[3..]], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return null;
        var files = ParseNameStatus(Encoding.UTF8.GetString(r.Output));
        var counts = await Run(root, [.. diff[..3], "--numstat", .. diff[3..]], ct).ConfigureAwait(false);
        return counts.ExitCode == 0 ? WithLineCounts(files, Encoding.UTF8.GetString(counts.Output)) : files;
    }

    /// <summary>The whole commit: message with its body, author and committer with dates, parents; null when unknown.</summary>
    public static async Task<GitCommitDetails?> CommitDetailsAsync(string root, string hash, CancellationToken ct = default)
    {
        var r = await Run(root, ["show", "-s", "-z", "--format=%H%x00%an%x00%ae%x00%aI%x00%cn%x00%cI%x00%P%x00%B", hash, "--"], ct)
            .ConfigureAwait(false);
        if (r.ExitCode != 0) return null;
        var f = Encoding.UTF8.GetString(r.Output).Split('\0');
        if (f.Length < 8) return null;
        DateTimeOffset.TryParse(f[3], out var authored);
        DateTimeOffset.TryParse(f[5], out var committed);
        return new GitCommitDetails(f[0], f[1], f[2], authored, f[4], committed,
            f[6].Split(' ', StringSplitOptions.RemoveEmptyEntries), f[7].TrimEnd('\n'));
    }

    /// <summary>Files that differ between two commits (renames followed), as <see cref="CommitFilesAsync"/> lists them.</summary>
    public static async Task<IReadOnlyList<GitCommitFile>?> DiffFilesAsync(string root, string from, string to, CancellationToken ct = default)
    {
        var r = await Run(root, ["diff", "--name-status", "-z", "-M", from, to, "--"], ct).ConfigureAwait(false);
        if (r.ExitCode != 0) return null;
        var files = ParseNameStatus(Encoding.UTF8.GetString(r.Output));
        var counts = await Run(root, ["diff", "--numstat", "-z", "-M", from, to, "--"], ct).ConfigureAwait(false);
        return counts.ExitCode == 0 ? WithLineCounts(files, Encoding.UTF8.GetString(counts.Output)) : files;
    }

    private static List<GitCommitFile> ParseNameStatus(string output)
    {
        var files = new List<GitCommitFile>();
        var fields = output.Split('\0');
        for (int i = 0; i + 1 < fields.Length;)
        {
            string status = fields[i++];
            string path = fields[i++];
            if (status.Length == 0 || path.Length == 0) break;
            if (status[0] is 'R' or 'C' && i < fields.Length && fields[i].Length > 0)
                files.Add(new GitCommitFile(status, fields[i++], path));
            else files.Add(new GitCommitFile(status, path));
        }
        return files;
    }

    /// <summary>
    /// Who last changed each line of the file (<c>git blame --porcelain</c>), for the file as committed (HEAD) or,
    /// with <paramref name="contents"/>, for that text (the editor's, unsaved lines then show as uncommitted).
    /// One entry per line; null when git cannot tell (an untracked file).
    /// </summary>
    public static async Task<IReadOnlyList<BlameLine>?> BlameAsync(string root, string relativePath, byte[]? contents = null, CancellationToken ct = default)
    {
        if (!await AvailableAsync().ConfigureAwait(false)) return null;
        Result r;
        if (contents is null) r = await Run(root, ["blame", "--porcelain", "--", relativePath], ct).ConfigureAwait(false);
        else
        {
            // The editor's text through a temporary file (git blame --contents reads it).
            string temp = System.IO.Path.GetTempFileName();
            try
            {
                await File.WriteAllBytesAsync(temp, contents, ct).ConfigureAwait(false);
                r = await Run(root, ["blame", "--porcelain", "--contents", temp, "--", relativePath], ct).ConfigureAwait(false);
            }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }
        return r.ExitCode != 0 ? null : ParseBlame(Encoding.UTF8.GetString(r.Output));
    }

    /// <summary>The porcelain format: a header line "hash orig final [count]", the commit's fields once, a TAB line of text.</summary>
    public static List<BlameLine> ParseBlame(string output)
    {
        var lines = new List<BlameLine>();
        var commits = new Dictionary<string, (string Author, DateTimeOffset Date, string Summary)>();
        string? hash = null;
        int final = 0;
        string author = "", summary = "";
        long time = 0;
        string zone = "+0000";
        foreach (var line in output.Split('\n'))
        {
            if (line.StartsWith('\t'))
            {
                if (hash is null) continue;
                if (!commits.TryGetValue(hash, out var info))
                {
                    var offset = TimeSpan.Zero;
                    if (zone.Length == 5 && int.TryParse(zone[1..3], out int h) && int.TryParse(zone[3..], out int m))
                        offset = new TimeSpan(h, m, 0) * (zone[0] == '-' ? -1 : 1);
                    info = (author, DateTimeOffset.FromUnixTimeSeconds(time).ToOffset(offset), summary);
                    commits[hash] = info;
                }
                lines.Add(new BlameLine(final, hash, info.Author, info.Date, info.Summary));
                hash = null;
                continue;
            }
            var parts = line.Split(' ');
            if (parts.Length >= 3 && parts[0].Length == 40 && parts[0].All(Uri.IsHexDigit))
            {
                hash = parts[0];
                int.TryParse(parts[2], out final);
                if (!commits.ContainsKey(hash)) { author = ""; summary = ""; time = 0; zone = "+0000"; }
                continue;
            }
            if (line.StartsWith("author ", StringComparison.Ordinal)) author = line[7..];
            else if (line.StartsWith("author-time ", StringComparison.Ordinal)) long.TryParse(line[12..], out time);
            else if (line.StartsWith("author-tz ", StringComparison.Ordinal)) zone = line[10..];
            else if (line.StartsWith("summary ", StringComparison.Ordinal)) summary = line[8..];
        }
        return lines;
    }

    /// <summary>The first parent of a commit, or null for a root commit.</summary>
    public static async Task<string?> ParentAsync(string root, string hash, CancellationToken ct = default)
    {
        var r = await Run(root, ["rev-parse", "--verify", "--quiet", hash + "^"], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Encoding.UTF8.GetString(r.Output).Trim() : null;
    }

    public readonly record struct Result(int ExitCode, byte[] Output, string Error);

    /// <summary>Runs git on a thread-pool thread: starting a process can take long (antivirus), never on the UI thread.</summary>
    /// <param name="input">Given to git on its standard input.</param>
    /// <param name="indexFile">An index of its own instead of the repository's.</param>
    public static Task<Result> Run(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct, byte[]? input = null, string? indexFile = null) =>
        Task.Run(() => RunCore(workingDirectory, args, ct, input, indexFile), ct);

    /// <summary>Git where it is installed (see <see cref="Files.Executables"/>); by name where PATH has none (it then fails to start).</summary>
    private static readonly Lazy<string> GitPath = new(() => Files.Executables.Find(OperatingSystem.IsWindows() ? "git.exe" : "git") ?? "git");

    /// <summary>
    /// A repository's own configuration (.git/config, which a folder from an archive or a download brings with it) can
    /// name programs that git runs by itself: core.fsmonitor at every status, filter.*.clean on reading changed files,
    /// diff.*.textconv and diff.*.command for every diff, blame and show, gpg.program for every log when
    /// log.showSignature is on. The editor runs status, diff and log on its own, so opening a file of such a folder ran
    /// its program. They are not run: fsmonitor is off (it only makes status faster), signatures are not shown, the
    /// repository's filters are emptied (but the exact git-lfs commands "git lfs install --local" writes there; a
    /// filter whose name holds "=", which "-c" cannot name, stops git in that repository), its signing
    /// programs are git's defaults, and diffs are made without external programs and text conversion (the editor reads
    /// raw diffs). The user's own configuration (global, system) is trusted as it is.
    /// </summary>
    private static readonly string[] BaseGuards = ["-c", "core.fsmonitor=false", "-c", "log.showSignature=false"];

    /// <summary>The options every git call in <paramref name="workingDirectory"/> starts with, or why git is not run there.</summary>
    private static async Task<(List<string> Guards, string? Refusal)> GuardsFor(string workingDirectory, CancellationToken ct)
    {
        var (entry, unreadable) = GitEntry(workingDirectory);
        if (unreadable) return ([], "git is not run here: the folder cannot be read.");
        if (entry is null) return ([.. BaseGuards], null);
        if (!RepositoryChecks.TryGetValue(entry, out var check) || !check.Current())
            RepositoryChecks[entry] = check = await CheckRepositoryAsync(entry, ct).ConfigureAwait(false);
        return ([.. BaseGuards, .. check.Guards], check.Refusal);
    }

    /// <summary>
    /// What a repository's settings were found to need: options that undo what they may not do, or a refusal. Valid while
    /// the files read for it (<see cref="Stamps"/>, missing ones too) are unchanged.
    /// </summary>
    private sealed record RepositoryCheck(List<(string File, DateTime Stamp)> Stamps, List<string> Guards, string? Refusal)
    {
        public bool Current() => Stamps.All(s => StampOf(s.File) == s.Stamp);
    }

    private static DateTime StampOf(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return DateTime.MaxValue; }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RepositoryCheck> RepositoryChecks =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The .git (folder, or file of a worktree or submodule) of the repository <paramref name="directory"/> is in.</summary>
    private static (string? Entry, bool Unreadable) GitEntry(string directory)
    {
        try
        {
            for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
            {
                string git = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git)) return (git, false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return (null, true);
        }
        return (null, false);
    }

    /// <summary>
    /// Reads a repository's settings before git does. Where a path in them is on another computer (the .git file's
    /// gitdir, commondir, objects/info/alternates, an include, core.worktree, core.excludesFile …), git would connect
    /// to it at the first status, and Windows offer it the user's sign-in (NTLM): git is not run in that repository.
    /// The settings of its submodules are read too (status looks into them; options given with -c reach them).
    /// Remote addresses are not paths git reads by itself: a remote on a share is used only by fetch and push.
    /// </summary>
    private static async Task<RepositoryCheck> CheckRepositoryAsync(string entry, CancellationToken ct)
    {
        string root = Path.GetDirectoryName(entry)!;
        var stamps = new List<(string, DateTime)>();
        var guards = new List<string>();
        void Stamp(string path) => stamps.Add((path, StampOf(path)));
        RepositoryCheck Refuse(string where) => new(stamps, [],
            $"git is not run in this repository: its settings name another computer ({where}), to which Windows would send your sign-in.");

        Stamp(entry);
        string gitDir = entry;
        if (File.Exists(entry))
        {
            string? line = ReadLinesOrEmpty(entry).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null || FullPath(line["gitdir:".Length..].Trim(), root) is not { } target) return new(stamps, [], null);
            if (Files.FolderFiles.OnAnotherComputer(target, root)) return Refuse(target);
            gitDir = target;
        }
        string commonDir = gitDir;
        string commonFile = Path.Combine(gitDir, "commondir");
        Stamp(commonFile);
        if (ReadLinesOrEmpty(commonFile).FirstOrDefault() is { Length: > 0 } common && FullPath(common.Trim(), gitDir) is { } commonPath)
        {
            if (Files.FolderFiles.OnAnotherComputer(commonPath, root)) return Refuse(commonPath);
            commonDir = commonPath;
        }
        string objects = Path.Combine(commonDir, "objects");
        string alternates = Path.Combine(objects, "info", "alternates");
        Stamp(alternates);
        foreach (var line in ReadLinesOrEmpty(alternates))
            if (line.Trim().Trim('"') is { Length: > 0 } alternate && alternate[0] != '#'
                && FullPath(alternate, objects) is { } path && Files.FolderFiles.OnAnotherComputer(path, root))
                return Refuse(path);

        var pending = new Queue<string>([Path.Combine(commonDir, "config"), Path.Combine(gitDir, "config.worktree")]);
        string modules = Path.Combine(commonDir, "modules");
        Stamp(modules);
        foreach (var config in SubmoduleConfigs(modules)) pending.Enqueue(config);
        var seen = new HashSet<string>(Files.FolderFiles.PathComparer);
        while (pending.Count > 0 && seen.Count < 100)
        {
            string file = pending.Dequeue();
            if (!seen.Add(file)) continue;
            Stamp(file);
            if (!File.Exists(file)) continue;
            foreach (var (key, value) in await ConfigEntriesAsync(file, ct).ConfigureAwait(false))
            {
                string k = key.ToLowerInvariant();
                if (k == "include.path" || k.StartsWith("includeif.", StringComparison.Ordinal) && k.EndsWith(".path", StringComparison.Ordinal))
                {
                    if (FullPath(value, Path.GetDirectoryName(file)!) is not { } included) continue;
                    if (Files.FolderFiles.OnAnotherComputer(included, root)) return Refuse(included);
                    pending.Enqueue(included);
                    continue;
                }
                if (!IsRemoteAddress(k) && NetworkPathIn(value) is { } network && Files.FolderFiles.OnAnotherComputer(network, root))
                    return Refuse(network);
                if (k.StartsWith("filter.", StringComparison.Ordinal) && k.LastIndexOf('.') is var last
                    && k[(last + 1)..] is "clean" or "smudge" or "process" && !IsLfsFilter(value))
                {
                    // "-c a=b" is split at the first "=": a filter named "x=y" could not be emptied.
                    if (key.Contains('=')) return new(stamps, [], "git is not run in this repository: the name of one of its filters cannot be overridden.");
                    guards.AddRange(["-c", key + "=", "-c", key[..last] + ".required=false"]);
                }
                else if (DefaultSigningProgram(k) is { } program)
                    guards.AddRange(["-c", key + "=" + program]);
            }
        }
        return new(stamps, guards, null);
    }

    /// <summary>
    /// The commands "git lfs install --local" writes, exactly: emptying them would show every LFS file as changed. Any
    /// other text is a shell command line ("git-lfs version; evil" runs both), so only these are kept.
    /// </summary>
    private static bool IsLfsFilter(string value) => value.Trim() is "git-lfs clean -- %f" or "git-lfs smudge -- %f"
        or "git-lfs smudge --skip -- %f" or "git-lfs filter-process" or "git-lfs filter-process --skip";

    /// <summary>A program for signing and checking signatures that a repository may not choose: git's default for the key.</summary>
    private static string? DefaultSigningProgram(string key) => key switch
    {
        "gpg.program" or "gpg.openpgp.program" => "gpg",
        "gpg.x509.program" => "gpgsm",
        "gpg.ssh.program" => "ssh-keygen",
        "gpg.ssh.defaultkeycommand" => "",
        _ => null,
    };

    /// <summary>Keys whose values are addresses of other repositories, used only when the user fetches or pushes.</summary>
    private static bool IsRemoteAddress(string key) =>
        key.StartsWith("remote.", StringComparison.Ordinal) && (key.EndsWith(".url", StringComparison.Ordinal) || key.EndsWith(".pushurl", StringComparison.Ordinal))
        || key.StartsWith("url.", StringComparison.Ordinal) && (key.EndsWith(".insteadof", StringComparison.Ordinal) || key.EndsWith(".pushinsteadof", StringComparison.Ordinal))
        || key.StartsWith("submodule.", StringComparison.Ordinal) && key.EndsWith(".url", StringComparison.Ordinal);

    /// <summary>The path a setting's value names when it is on some computer of the network (\\server\…, //server/…, file://server/…).</summary>
    private static string? NetworkPathIn(string value)
    {
        string v = value.Trim().Trim('"').Replace('\\', '/');
        try
        {
            if (v.StartsWith("//", StringComparison.Ordinal)) return Path.GetFullPath(value.Trim().Trim('"'));
            if (v.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && !v.StartsWith("file:///", StringComparison.Ordinal)
                && Uri.TryCreate(v, UriKind.Absolute, out var uri) && uri.IsUnc)
                return uri.LocalPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return v; }
        return null;
    }

    /// <summary>A path as git reads it in its files: relative to <paramref name="baseDirectory"/>, "~/" the home folder.</summary>
    private static string? FullPath(string path, string baseDirectory)
    {
        path = path.Trim().Trim('"');
        if (path.Length == 0) return null;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        try { return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static IEnumerable<string> ReadLinesOrEmpty(string path)
    {
        try { return File.Exists(path) ? File.ReadLines(path).Take(1000).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The config files of the submodules' repositories (modules/a/config, modules/a/modules/b/config …).</summary>
    private static IEnumerable<string> SubmoduleConfigs(string modules)
    {
        if (!Directory.Exists(modules)) return [];
        try
        {
            return Directory.EnumerateFiles(modules, "config*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 12 })
                .Where(f => Path.GetFileName(f) is "config" or "config.worktree").Take(1000).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// The entries of one config file as written (includes are not followed: they are checked first). Git runs outside
    /// any repository for it, so no repository's settings are read meanwhile.
    /// </summary>
    private static async Task<List<(string Key, string Value)>> ConfigEntriesAsync(string file, CancellationToken ct)
    {
        var psi = StartInfo(Path.GetTempPath(), ["config", "--null", "--list", "--no-includes", "--file", file]);
        psi.Environment["GIT_CEILING_DIRECTORIES"] = Path.GetTempPath();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git");
        var errors = p.StandardError.ReadToEndAsync(ct);
        string output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await errors.ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        // "key LF value NUL" for each entry ("key NUL" for a key without a value).
        var entries = new List<(string, string)>();
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int newline = entry.IndexOf('\n');
            entries.Add(newline >= 0 ? (entry[..newline], entry[(newline + 1)..]) : (entry, ""));
        }
        return entries;
    }

    /// <summary>Flags of a diff-making command for no external program and no text conversion, after its name.</summary>
    private static IReadOnlyList<string> WithoutDiffPrograms(IReadOnlyList<string> args)
    {
        int at = args.Count > 0 && args[0] is "diff" or "log" or "show" or "blame" ? 1
            : args.Count > 1 && args[0] == "stash" && args[1] == "show" ? 2 : -1;
        if (at < 0) return args;
        string[] flags = args[0] == "blame" ? ["--no-textconv"] : ["--no-ext-diff", "--no-textconv"];
        return [.. args.Take(at), .. flags, .. args.Skip(at)];
    }

    private static ProcessStartInfo StartInfo(string workingDirectory, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(GitPath.Value)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0"; // status must not take the index lock
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never wait for a password on a hidden console (push)
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["GIT_EDITOR"] = ":"; // keep git's own message; no editor may open from a hidden process
        return psi;
    }

    /// <summary>
    /// "--literal-pathspecs" for the commands the editor gives file paths: otherwise "*", "?" and "[…]" in a path are
    /// wildcards, and discarding the changes of "notes[1].md" also threw away those of "notes1.md". Only for these:
    /// commands like <c>stash push -u</c> run git again with pathspec magic of their own, which a literal setting (it
    /// passes to them) breaks (untracked files were stashed and left in place).
    /// </summary>
    private static IReadOnlyList<string> LiteralPaths(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] is "add" or "restore" or "reset" or "rm" or "ls-files" or "log" or "blame" or "diff" or "diff-tree"
            ? ["--literal-pathspecs"] : [];

    private static async Task<Result> RunCore(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct, byte[]? input = null, string? indexFile = null)
    {
        var (guards, refusal) = await GuardsFor(workingDirectory, ct).ConfigureAwait(false);
        if (refusal is not null) return new Result(128, [], refusal);
        var psi = StartInfo(workingDirectory, [.. guards, "-c", "core.quotepath=off", "--no-pager", .. LiteralPaths(args), .. WithoutDiffPrograms(args)]);
        if (indexFile is not null) psi.Environment["GIT_INDEX_FILE"] = indexFile;
        psi.RedirectStandardInput = input is not null;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git");
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
        using var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var err = p.StandardError.ReadToEndAsync(ct);
        try
        {
            if (input is not null)
            {
                try
                {
                    await p.StandardInput.BaseStream.WriteAsync(input, ct).ConfigureAwait(false);
                    p.StandardInput.Close();
                }
                catch (IOException) { } // git ended before it read everything: its own message says why
            }
            await Task.WhenAll(copy, err).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (Exception) { }
            throw;
        }
        return new Result(p.ExitCode, ms.ToArray(), await err.ConfigureAwait(false));
    }
}
