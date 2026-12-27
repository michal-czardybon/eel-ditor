using System.Text;
using EelDitor.Core.Svn;
using EelDitor.Core.Text;

namespace EelDitor.Core.Git;

/// <summary>Lines added and removed in one file.</summary>
public readonly record struct LineCount(int Added, int Removed);

/// <summary>
/// Lines added and removed in the changed files of a repository, by path relative to its root: in the work tree, and in git
/// also in the index. A binary file is not there, nor a new file too large or too many to be read just for this.
/// </summary>
public sealed record LineCounts(IReadOnlyDictionary<string, LineCount> WorkTree, IReadOnlyDictionary<string, LineCount> Staged)
{
    private const int MaxNewFiles = 500;
    private const long MaxNewFileSize = 2 * 1024 * 1024;

    public LineCount? Of(GitEntry entry, bool staged) => (staged ? Staged : WorkTree).TryGetValue(entry.RelativePath, out var count) ? count : null;

    public static async Task<LineCounts> ReadAsync(GitStatus status, CancellationToken ct = default)
    {
        Task<Dictionary<string, LineCount>> workTree, staged;
        if (status.IsSvn)
        {
            workTree = SvnService.LineCountsAsync(status, ct);
            staged = Task.FromResult(new Dictionary<string, LineCount>());
        }
        else
        {
            workTree = status.Entries.Any(e => e.HasUnstaged && !e.IsUntracked) ? GitService.LineCountsAsync(status.Root, staged: false, ct) : Task.FromResult(new Dictionary<string, LineCount>());
            staged = status.Entries.Any(e => e.HasStaged) ? GitService.LineCountsAsync(status.Root, staged: true, ct) : Task.FromResult(new Dictionary<string, LineCount>());
        }
        var created = Task.Run(() => New(status, ct), ct);
        await Task.WhenAll(workTree, staged, created).ConfigureAwait(false);
        foreach (var (path, count) in created.Result) workTree.Result[path] = count;
        return new LineCounts(workTree.Result, staged.Result);
    }

    /// <summary>New files: git and svn say nothing about them, all their lines are added.</summary>
    private static Dictionary<string, LineCount> New(GitStatus status, CancellationToken ct)
    {
        var counts = new Dictionary<string, LineCount>(StringComparer.Ordinal);
        foreach (var e in status.Entries.Where(e => e.IsUntracked && !e.IsDirectory).Take(MaxNewFiles))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var file = new FileInfo(e.FullPath);
                if (!file.Exists || file.Length > MaxNewFileSize) continue;
                byte[] bytes = File.ReadAllBytes(e.FullPath);
                if (TextFile.LooksBinary(bytes)) continue;
                counts[e.RelativePath] = new LineCount(Lines(bytes), 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return counts;
    }

    /// <summary>As git counts them: a last line without a line end is a line too.</summary>
    private static int Lines(byte[] bytes)
    {
        int lines = bytes.AsSpan().Count((byte)'\n');
        return bytes.Length > 0 && bytes[^1] != '\n' ? lines + 1 : lines;
    }

    /// <summary>
    /// Counts the lines of a unified diff (svn has no numstat). The length of each part is in its heading, so a removed line
    /// "-- x", written "--- x", is not taken for the heading of a file. <paramref name="path"/> reads a file's name.
    /// </summary>
    internal static Dictionary<string, LineCount> OfDiff(ReadOnlySpan<byte> diff, Func<byte[], string?> path)
    {
        var counts = new Dictionary<string, LineCount>(StringComparer.Ordinal);
        string? file = null;
        int oldLeft = 0, newLeft = 0;
        while (diff.Length > 0)
        {
            int end = diff.IndexOf((byte)'\n');
            var line = end < 0 ? diff : diff[..end];
            diff = end < 0 ? default : diff[(end + 1)..];
            if (oldLeft > 0 || newLeft > 0)
            {
                byte sign = line.Length > 0 ? line[0] : (byte)' ';
                if (sign == '\\') continue; // "\ No newline at end of file"
                if (sign != '+') oldLeft--;
                if (sign != '-') newLeft--;
                if (file is not null && sign is (byte)'+' or (byte)'-')
                {
                    var c = counts.GetValueOrDefault(file!);
                    counts[file!] = sign == '+' ? c with { Added = c.Added + 1 } : c with { Removed = c.Removed + 1 };
                }
            }
            else if (line.StartsWith("Index: "u8)) file = path(line[7..].TrimEnd((byte)'\r').ToArray());
            else if (line.StartsWith("@@ -"u8))
            {
                var m = System.Text.RegularExpressions.Regex.Match(Encoding.ASCII.GetString(line), @"^@@ -\d+(?:,(\d+))? \+\d+(?:,(\d+))? @@");
                if (!m.Success) continue;
                static int N(System.Text.RegularExpressions.Group g) => g.Success && int.TryParse(g.Value, out int n) ? n : 1;
                (oldLeft, newLeft) = (N(m.Groups[1]), N(m.Groups[2]));
            }
        }
        return counts;
    }
}
