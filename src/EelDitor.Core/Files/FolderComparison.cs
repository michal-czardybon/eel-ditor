using System.Collections.Concurrent;
using System.Text;
using EelDitor.Core.Diff;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.Core.Files;

/// <param name="SkipIgnored">Leave out the files git ignores (.gitignore), by the rules of the folder that is in a repository.</param>
/// <param name="SkipBinary">Leave out binary files.</param>
/// <param name="IgnoreWhitespace">Files whose lines differ only in spaces and tabs are the same.</param>
public sealed record FolderCompareOptions(bool SkipIgnored = true, bool SkipBinary = false, bool IgnoreWhitespace = false);

/// <summary>
/// <see cref="FormatOnly"/>: the same text, with other line endings or another encoding. <see cref="Unreadable"/>: one of
/// the files could not be read, so nothing is known.
/// </summary>
public enum ComparedState { Same, FormatOnly, Different, OnlyLeft, OnlyRight, Unreadable }

/// <param name="RelativePath">With "/" between folders, as on the left (on the right when it is only there).</param>
/// <param name="Left">The full path, or null when there is no such file on the left.</param>
public sealed record ComparedFile(string RelativePath, string? Left, string? Right, ComparedState State, bool IsBinary)
{
    public ComparedFile Swapped() => this with
    {
        Left = Right, Right = Left,
        State = State switch { ComparedState.OnlyLeft => ComparedState.OnlyRight, ComparedState.OnlyRight => ComparedState.OnlyLeft, _ => State },
    };
}

/// <param name="Files">Sorted by path.</param>
/// <param name="UnreadableFolders">Folders that could not be listed: their files are missing from <paramref name="Files"/>.</param>
public sealed record FolderComparisonResult(string Left, string Right, IReadOnlyList<ComparedFile> Files, IReadOnlyList<string> UnreadableFolders)
{
    public FolderComparisonResult Swapped() => new(Right, Left, Files.Select(f => f.Swapped()).ToList(), UnreadableFolders);
}

/// <summary>
/// Compares two folders with their subfolders by the content of the files, never by their dates. Folders of version control
/// and of Visual Studio's state are left out, links to folders are not followed.
/// </summary>
public static class FolderComparison
{
    /// <summary>Larger files are only compared byte by byte: whether their texts are the same is not looked into.</summary>
    private const long MaxTextSize = 32 * 1024 * 1024;

    private static readonly HashSet<string> LeftOut = new(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg", ".vs" };

    private static StringComparer Paths => FolderFiles.PathComparer;

    public static async Task<FolderComparisonResult> CompareAsync(string left, string right, FolderCompareOptions options,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        left = Path.GetFullPath(left);
        right = Path.GetFullPath(right);
        var unreadable = new ConcurrentQueue<string>();
        var (leftFiles, rightFiles) = await ListBothAsync(left, right, options.SkipIgnored, unreadable, ct).ConfigureAwait(false);

        var pairs = new List<(string Name, string? Left, string? Right)>();
        foreach (var (name, path) in leftFiles)
            pairs.Add((name, path, rightFiles.GetValueOrDefault(name) ?? Counterpart(right, name)));
        foreach (var (name, path) in rightFiles)
            if (!leftFiles.ContainsKey(name)) pairs.Add((name, Counterpart(left, name), path));

        var found = new ConcurrentBag<ComparedFile>();
        int done = 0;
        await Parallel.ForEachAsync(pairs, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct }, (pair, token) =>
        {
            var file = ComparePair(pair.Name, pair.Left, pair.Right, options, token);
            if (!(options.SkipBinary && file.IsBinary)) found.Add(file);
            progress?.Report((Interlocked.Increment(ref done), pairs.Count));
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        return new(left, right, found.OrderBy(f => f.RelativePath, Paths).ToList(), unreadable.Order(Paths).ToList());

        // Ignored by git there, but not here: it is there all the same.
        static string? Counterpart(string folder, string name) =>
            Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar)) is var path && File.Exists(path) ? path : null;
    }

    /// <summary>One file again (after it was saved); null when it is on neither side any more.</summary>
    public static ComparedFile? CompareAgain(string left, string right, string relativePath, FolderCompareOptions options)
    {
        string? At(string folder) => Path.Combine(folder, relativePath.Replace('/', Path.DirectorySeparatorChar)) is var path && File.Exists(path) ? path : null;
        string? l = At(left), r = At(right);
        return l is null && r is null ? null : ComparePair(relativePath, l, r, options, CancellationToken.None);
    }

    /// <summary>When the newest file in the folder was written; null without any file. (A folder's own date changes only with its list of files.)</summary>
    public static async Task<DateTime?> NewestFileAsync(string folder, bool skipIgnored, CancellationToken ct = default)
    {
        var (files, _) = await ListBothAsync(Path.GetFullPath(folder), null, skipIgnored, new(), ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            DateTime? newest = null;
            foreach (string path in files.Values)
            {
                ct.ThrowIfCancellationRequested();
                try { if (File.GetLastWriteTime(path) is var time && (newest is null || time > newest)) newest = time; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return newest;
        }, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- listing

    /// <summary>
    /// The files of both folders by their relative paths. A folder in no repository (a copy, an unpacked archive) is judged by
    /// the ignore rules of the other one: its bin and obj would otherwise all be "only here".
    /// </summary>
    private static async Task<(Dictionary<string, string> Left, Dictionary<string, string> Right)> ListBothAsync(
        string left, string? right, bool skipIgnored, ConcurrentQueue<string> unreadable, CancellationToken ct)
    {
        bool git = skipIgnored && await GitService.AvailableAsync().ConfigureAwait(false);
        var leftByGit = git ? await ListByGitAsync(left, unreadable, ct).ConfigureAwait(false) : null;
        var rightByGit = git && right is not null ? await ListByGitAsync(right, unreadable, ct).ConfigureAwait(false) : null;
        async Task<Dictionary<string, string>> Walked(string folder, string? rules)
        {
            var files = await Task.Run(() => Walk(folder, unreadable, ct), ct).ConfigureAwait(false);
            if (rules is not null)
                foreach (string name in await IgnoredAsync(rules, files.Keys, ct).ConfigureAwait(false)) files.Remove(name);
            return files;
        }
        return (leftByGit ?? await Walked(left, rightByGit is null ? null : right).ConfigureAwait(false),
            right is null ? [] : rightByGit ?? await Walked(right, leftByGit is null ? null : left).ConfigureAwait(false));
    }

    /// <summary>The files git knows or would add; null when the folder is in no repository, or is itself ignored in the one around it.</summary>
    private static async Task<Dictionary<string, string>?> ListByGitAsync(string folder, ConcurrentQueue<string> unreadable, CancellationToken ct)
    {
        if (GitService.FindRoot(folder) is not { } root) return null;
        if (!Paths.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(folder))
            && (await IgnoredAsync(root, [GitService.RelativePath(root, folder)], ct).ConfigureAwait(false)).Count > 0) return null;
        var listed = await GitService.Run(folder, ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--deduplicate"], ct).ConfigureAwait(false);
        if (listed.ExitCode != 0) return null;
        var files = new Dictionary<string, string>(Paths);
        foreach (string entry in Encoding.UTF8.GetString(listed.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            string name = entry.TrimEnd('/'), path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            if (name.Split('/').Any(LeftOut.Contains)) continue;
            if (File.Exists(path)) { files[name] = path; continue; }
            // A submodule, or another repository inside this one: git names only its folder.
            if (!Directory.Exists(path) || FolderFiles.IsLink(path)) continue;
            bool own = Path.Exists(Path.Combine(path, ".git"));
            var inner = (own ? await ListByGitAsync(path, unreadable, ct).ConfigureAwait(false) : null) ?? await Task.Run(() => Walk(path, unreadable, ct), ct).ConfigureAwait(false);
            foreach (var (innerName, innerPath) in inner) files[name + "/" + innerName] = innerPath;
        }
        return files;
    }

    /// <summary>Which of the paths (relative to <paramref name="folder"/>, whether they exist or not) git ignores there.</summary>
    private static async Task<IReadOnlyList<string>> IgnoredAsync(string folder, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        if (names.Count == 0) return [];
        var r = await GitService.Run(folder, ["check-ignore", "-z", "--stdin"], ct, Encoding.UTF8.GetBytes(string.Join('\0', names) + "\0")).ConfigureAwait(false);
        return Encoding.UTF8.GetString(r.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static Dictionary<string, string> Walk(string folder, ConcurrentQueue<string> unreadable, CancellationToken ct)
    {
        var files = new Dictionary<string, string>(Paths);
        var pending = new Stack<(string Path, string Name)>();
        pending.Push((folder, ""));
        while (pending.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir.Path)) files[dir.Name + Path.GetFileName(file)] = file;
                foreach (string sub in Directory.EnumerateDirectories(dir.Path))
                    if (!LeftOut.Contains(Path.GetFileName(sub)) && !FolderFiles.IsLink(sub)) pending.Push((sub, dir.Name + Path.GetFileName(sub) + "/"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable.Enqueue(dir.Path); }
        }
        return files;
    }

    // ---------------------------------------------------------------- comparing

    private static ComparedFile ComparePair(string name, string? left, string? right, FolderCompareOptions options, CancellationToken ct)
    {
        try
        {
            if (left is null || right is null)
                return new(name, left, right, left is null ? ComparedState.OnlyRight : ComparedState.OnlyLeft, IsBinary((left ?? right)!));
            long size = Math.Max(new FileInfo(left).Length, new FileInfo(right).Length);
            if (FirstDifference(left, right, ct) is null) return new(name, left, right, ComparedState.Same, IsBinary(left));
            if (IsBinary(left) || IsBinary(right)) return new(name, left, right, ComparedState.Different, true);
            return new(name, left, right, size > MaxTextSize ? ComparedState.Different
                : CompareTexts(TextFile.Decode(TextFile.ReadShared(left)), TextFile.Decode(TextFile.ReadShared(right)), options.IgnoreWhitespace), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(name, left, right, ComparedState.Unreadable, false);
        }
    }

    private static ComparedState CompareTexts(LoadedText left, LoadedText right, bool ignoreWhitespace)
    {
        var a = LineDiff.SplitLines(left.Text);
        var b = LineDiff.SplitLines(right.Text);
        if (a.AsSpan().SequenceEqual(b)) return ignoreWhitespace && left.Encoding == right.Encoding ? ComparedState.Same : ComparedState.FormatOnly;
        return ignoreWhitespace && LineDiff.SameButWhitespace(a, b) ? ComparedState.Same : ComparedState.Different;
    }

    public static bool IsBinary(string path)
    {
        using var stream = OpenShared(path);
        var head = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return TextFile.LooksBinary(read == head.Length ? head : head[..read]);
    }

    /// <summary>The place of the first byte that differs (the end of the shorter file when it is the beginning of the longer); null: the same.</summary>
    public static long? FirstDifference(string left, string right, CancellationToken ct = default)
    {
        using var a = OpenShared(left);
        using var b = OpenShared(right);
        var one = new byte[128 * 1024];
        var two = new byte[128 * 1024];
        for (long at = 0; ;)
        {
            ct.ThrowIfCancellationRequested();
            int n = a.ReadAtLeast(one, one.Length, throwOnEndOfStream: false), m = b.ReadAtLeast(two, two.Length, throwOnEndOfStream: false);
            int same = one.AsSpan(0, n).CommonPrefixLength(two.AsSpan(0, m));
            if (same < n || same < m) return at + same;
            if (n < one.Length) return null;
            at += n;
        }
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
}
