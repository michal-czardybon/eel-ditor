using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.Core.Files;

/// <summary>
/// The files of a folder dropped onto the window, with its subfolders: in a git repository the files git does not
/// ignore (so bin, obj, node_modules and the like stay out when .gitignore says so); elsewhere every file outside
/// hidden folders (.git, .vs, .idea, .venv). Sorted by path.
/// </summary>
public static class FolderFiles
{
    /// <summary>How many bytes are read to tell text from binary (as <see cref="TextFile.LooksBinary"/> looks at the start).</summary>
    private const int Sample = 64 * 1024;

    public static async Task<IReadOnlyList<string>> ListAsync(string folder, CancellationToken ct = default)
    {
        folder = Path.GetFullPath(folder);
        if (GitService.FindRoot(folder) is not null && await GitService.AvailableAsync().ConfigureAwait(false))
        {
            var r = await GitService.Run(folder, ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--deduplicate"], ct)
                .ConfigureAwait(false);
            if (r.ExitCode == 0)
                return System.Text.Encoding.UTF8.GetString(r.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Select(rel => Path.GetFullPath(Path.Combine(folder, rel)))
                    .Where(File.Exists)                         // deleted from the work tree, still in the index
                    .Distinct(PathComparer)
                    .Order(PathComparer).ToList();
        }
        return await Task.Run(() => Enumerate(folder), ct).ConfigureAwait(false);
    }

    /// <summary>Every file under <paramref name="folder"/> outside hidden folders; links to folders are not followed.</summary>
    public static IReadOnlyList<string> Enumerate(string folder)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            try
            {
                files.AddRange(Directory.EnumerateFiles(dir));
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (Path.GetFileName(sub).StartsWith('.') || IsLink(sub)) continue;
                    pending.Push(sub);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return files.Order(PathComparer).ToList();
    }

    /// <summary>The file's start has the marks of a binary file (NUL bytes that no text encoding explains). Unreadable: true.</summary>
    public static bool IsBinary(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[(int)Math.Min(stream.Length, Sample)];
            stream.ReadExactly(buffer);
            return TextFile.LooksBinary(buffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// A folder that is a link (a junction, a symbolic link): walks of a folder do not go in. One pointing to a folder
    /// above made the walk endless (opening a solution, a search in files), one pointing elsewhere took files outside
    /// the folder into it (and "Replace in files" changed them).
    /// </summary>
    public static bool IsLink(string directory)
    {
        try { return File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    /// <summary>
    /// A path on another computer than <paramref name="baseDirectory"/>'s (\\server\share\…, //server/…): Windows
    /// connects to it as soon as it is looked at and offers the user's sign-in (NTLM), so a file from anywhere naming
    /// one could make the editor send it anywhere. A path on the share the base itself is on is not another computer.
    /// </summary>
    public static bool OnAnotherComputer(string fullPath, string? baseDirectory) =>
        IsNetworkPath(fullPath)
        && !(NetworkRoot(fullPath) is { } root && string.Equals(root, NetworkRoot(baseDirectory), StringComparison.OrdinalIgnoreCase));

    /// <summary>Two slashes of either kind: Windows takes them mixed too.</summary>
    private static bool IsNetworkPath(string path) => path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/';

    /// <summary>
    /// "server/share" of a network path, also of its long form (\\?\UNC\server\share), or null: a local path, or a path
    /// that names no share (\\server), which is on no share the base is on. Not <see cref="Path.GetPathRoot(string)"/>:
    /// on macOS and Linux it is "/" for every //server/share.
    /// </summary>
    private static string? NetworkRoot(string? path)
    {
        if (path is null || !IsNetworkPath(path)) return null;
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).AsSpan();
        if (parts.Length > 1 && parts[0] is "?" or "." && parts[1].Equals("UNC", StringComparison.OrdinalIgnoreCase)) parts = parts[2..];
        return parts.Length >= 2 ? parts[0] + "/" + parts[1] : null;
    }

    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
