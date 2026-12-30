using System.Text;
using EelDitor.Core.Diff;
using EelDitor.Core.Text;

namespace EelDitor.Core.Git;

/// <summary>How staging (or unstaging) a part of a file's changes ended.</summary>
public enum PartialOutcome
{
    Done,
    /// <summary>The file or the index is no longer what the comparison showed: nothing was done.</summary>
    Changed,
    /// <summary>Not possible for this file (binary, UTF-16, a filter such as git-lfs, a link, a conflict): only as a whole.</summary>
    Unsupported,
    /// <summary>Git refused; the console shows why.</summary>
    Failed,
}

/// <summary>
/// Staging parts of a file. The new content of the index is built here (<see cref="PartialContent"/>) and given to git
/// as an object: no patch, which git would have to fit in. What the file's lines are for git (line endings, filters)
/// comes from git itself: the file is added to a copy of the index, and its lines are taken from there.
/// </summary>
public static partial class GitService
{
    /// <summary>
    /// Stages the chosen changes of a file. <paramref name="indexText"/> and <paramref name="fileText"/> are the sides of the
    /// comparison the choice was made in (the file as saved); when they are no longer true nothing is staged.
    /// </summary>
    /// <param name="edits">The chosen changes, as edits of the index's text (<see cref="PartialContent"/>, to the left).</param>
    /// <param name="encoding">The encoding the comparison reads the versions in; null: detected.</param>
    public static async Task<PartialOutcome> StagePartAsync(string root, string path, string indexText, string fileText,
        IReadOnlyList<PartialEdit> edits, TextEncoding? encoding = null)
    {
        // Deleted meanwhile, its text still in the editor: that would stage a deletion, not the part.
        if (!File.Exists(Path.Combine(root, path))) return PartialOutcome.Changed;
        if (await IndexEntryAsync(root, path, null) is not { } entry) return PartialOutcome.Unsupported;
        byte[]? target = entry.Hash is null ? [] : await BlobAsync(root, entry.Hash);
        if (await AsAddedAsync(root, path) is not { } added || await BlobAsync(root, added.Hash!) is not { } file || target is null)
            return PartialOutcome.Failed;
        if (!IsFile(added.Mode)) return PartialOutcome.Unsupported;
        if (!Same(target, indexText, encoding)) return PartialOutcome.Changed;
        if (!Same(file, fileText, encoding))
        {
            // Shown as it is on disk, but git stores something else (git-lfs, a filter): its lines are not these.
            byte[] onDisk;
            try { onDisk = await File.ReadAllBytesAsync(Path.Combine(root, path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return PartialOutcome.Changed; }
            return Same(onDisk, fileText, encoding) ? PartialOutcome.Unsupported : PartialOutcome.Changed;
        }
        if (PartialContent.Apply(target, file, edits, EncodingOf(entry.Hash is null ? file : target, encoding)) is not { } content)
            return PartialOutcome.Unsupported;
        // Nothing is left out: the file is staged as it is always staged.
        if (content.AsSpan().SequenceEqual(file)) return Outcome(await StageAsync(root, [path]));
        return await WriteIndexAsync(root, path, entry.Hash is null ? added.Mode : entry.Mode, content);
    }

    /// <summary>Takes the chosen staged changes of a file back out of the index (the file itself is not touched).</summary>
    /// <param name="headPath">The file's path in HEAD (another one when it was renamed).</param>
    /// <param name="edits">The chosen changes, as edits of the index's text (to the right).</param>
    public static async Task<PartialOutcome> UnstagePartAsync(string root, string path, string headPath, string headText, string indexText,
        IReadOnlyList<PartialEdit> edits, TextEncoding? encoding = null)
    {
        if (await IndexEntryAsync(root, path, null) is not { } entry) return PartialOutcome.Unsupported;
        if (entry.Hash is null) return PartialOutcome.Changed;
        byte[]? head = await ShowAsync(root, "HEAD", headPath);
        if (await BlobAsync(root, entry.Hash) is not { } target) return PartialOutcome.Failed;
        if (!Same(target, indexText, encoding) || !Same(head ?? [], headText, encoding)) return PartialOutcome.Changed;
        if (PartialContent.Apply(target, head ?? [], edits, EncodingOf(target, encoding)) is not { } content) return PartialOutcome.Unsupported;
        // Nothing staged is left: as unstaging the whole file (a new file is untracked again, not staged empty).
        if (path == headPath && content.AsSpan().SequenceEqual(head ?? [])) return Outcome(await UnstageAsync(root, [path]));
        return await WriteIndexAsync(root, path, entry.Mode, content);
    }

    private static PartialOutcome Outcome(Result r) => r.ExitCode == 0 ? PartialOutcome.Done : PartialOutcome.Failed;

    /// <summary>A regular file, not a symbolic link or a submodule.</summary>
    private static bool IsFile(string mode) => mode.StartsWith("100", StringComparison.Ordinal);

    private static bool Same(byte[] content, string shown, TextEncoding? encoding)
    {
        string text = TextFile.Decode(content, encoding).Text;
        return LineDiff.SplitLines(text).AsSpan().SequenceEqual(LineDiff.SplitLines(shown));
    }

    private static Encoding EncodingOf(byte[] content, TextEncoding? encoding) =>
        (encoding ?? TextFile.Decode(content, null).Encoding).GetStrictEncoding();

    private static async Task<byte[]?> BlobAsync(string root, string hash)
    {
        var r = await Run(root, ["cat-file", "blob", hash], CancellationToken.None).ConfigureAwait(false);
        return r.ExitCode == 0 ? r.Output : null;
    }

    /// <summary>The file's entry in the index (its hash is null when it has none); null for a conflict, a link or a submodule.</summary>
    private static async Task<(string Mode, string? Hash)?> IndexEntryAsync(string root, string path, string? indexFile)
    {
        var r = await Run(root, ["ls-files", "--stage", "-z", "--", path], CancellationToken.None, indexFile: indexFile).ConfigureAwait(false);
        if (r.ExitCode != 0) return null;
        string[] entries = Encoding.UTF8.GetString(r.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length == 0) return ("100644", null);
        // "100644 <hash> <stage>\t<path>"
        string[] parts = entries[0].Split('\t')[0].Split(' ');
        return entries.Length == 1 && parts.Length == 3 && parts[2] == "0" && IsFile(parts[0]) ? (parts[0], parts[1]) : null;
    }

    /// <summary>
    /// The entry the file would have if it were staged now: added to a copy of the index. Line endings (core.autocrlf
    /// looks at what the index holds), attributes and filters are then exactly git's.
    /// </summary>
    private static async Task<(string Mode, string? Hash)?> AsAddedAsync(string root, string path)
    {
        var where = await Run(root, ["rev-parse", "--git-path", "index"], CancellationToken.None).ConfigureAwait(false);
        if (where.ExitCode != 0) return null;
        string index = Path.GetFullPath(Path.Combine(root, Encoding.UTF8.GetString(where.Output).Trim()));
        string directory = Directory.CreateTempSubdirectory("eel-index-").FullName;
        try
        {
            string copy = Path.Combine(directory, "index");
            if (File.Exists(index)) await Task.Run(() => File.Copy(index, copy)).ConfigureAwait(false);
            var add = await Run(root, ["add", "--", path], CancellationToken.None, indexFile: copy).ConfigureAwait(false);
            if (add.ExitCode != 0) return null;
            return await IndexEntryAsync(root, path, copy).ConfigureAwait(false) is { Hash: not null } entry ? entry : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<PartialOutcome> WriteIndexAsync(string root, string path, string mode, byte[] content)
    {
        var written = await Run(root, ["hash-object", "-w", "--stdin"], CancellationToken.None, content);
        if (written.ExitCode != 0) return PartialOutcome.Failed;
        string hash = Encoding.ASCII.GetString(written.Output).Trim();
        return Outcome(await RunLogged(root, ["update-index", "--add", "--cacheinfo", $"{mode},{hash},{path}"]));
    }
}
