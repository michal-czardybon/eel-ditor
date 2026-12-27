using System.Text.RegularExpressions;

namespace EelDitor.Core.Git;

public static partial class GitService
{
    /// <summary>
    /// Clones a repository into <paramref name="target"/> (a new folder). The command is reported as of that folder. A
    /// password is asked for by git's own credential helper, or not at all. <paramref name="branch"/> is the one checked out
    /// (null: the server's default); the others are fetched all the same.
    /// </summary>
    public static Task<Result> CloneAsync(string address, string target, string? branch = null, CancellationToken ct = default)
    {
        string parent = Path.GetDirectoryName(target) ?? target;
        try { Directory.CreateDirectory(parent); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult(new Result(-1, [], ex.Message)); }
        string[] options = branch is null ? [] : ["--branch=" + branch];
        return RunLogged(target, ["clone", .. options, "--", address, target], ct, workingDirectory: parent);
    }

    /// <summary>
    /// The branches of a repository that is not cloned yet, asked from its server, and the default one (null when the server
    /// names none). An error is git's message.
    /// </summary>
    public static async Task<(IReadOnlyList<string> Branches, string? Default, string? Error)> RemoteBranchesAsync(
        string address, string? workingDirectory = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(workingDirectory)) workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Result r;
        try { r = await Run(workingDirectory, ["ls-remote", "--symref", "--", address, "HEAD", "refs/heads/*"], ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return ([], null, ex.Message); }
        if (r.ExitCode != 0) return ([], null, r.Error.Trim());
        const string heads = "refs/heads/";
        var branches = new List<string>();
        string? main = null;
        foreach (string line in System.Text.Encoding.UTF8.GetString(r.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Split('\t') is not [var what, var name]) continue;
            if (what.StartsWith("ref: " + heads, StringComparison.Ordinal)) { if (name == "HEAD") main = what[("ref: " + heads).Length..]; }
            else if (name.StartsWith(heads, StringComparison.Ordinal)) branches.Add(name[heads.Length..]);
        }
        return (branches, main, null);
    }

    /// <summary>The address as typed or pasted: also a whole command copied from a web page ("git clone https://…").</summary>
    public static string CloneAddress(string text)
    {
        text = text.Trim();
        if (text.StartsWith("git clone ", StringComparison.Ordinal)) text = text["git clone ".Length..].Trim();
        return text.Trim('"', '\'');
    }

    /// <summary>The name of the folder git makes for an address (its last part, without ".git"), or null for no address.</summary>
    public static string? CloneName(string address)
    {
        string path = CloneAddress(address).TrimEnd('/', '\\');
        string name = path[(path.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return IsFolderName(name) ? name : null;
    }

    /// <summary>A name one new folder can have: no path, and not one that Windows would silently shorten.</summary>
    public static bool IsFolderName(string name) =>
        name.Length > 0 && !name.EndsWith('.') && name.Trim().Length == name.Length && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    /// <summary>Copied text that is surely an address of a repository (not of any web page).</summary>
    public static bool LooksLikeRepositoryAddress(string text) => RepositoryAddress().IsMatch(CloneAddress(text));

    [GeneratedRegex(@"^(?:(?:https?|ssh|git)://\S+\.git/?|[\w.-]+@[\w.-]+:\S+|https?://(?:www\.)?(?:github\.com|gitlab\.com|bitbucket\.org|codeberg\.org)/[^/\s]+/[^/\s?#]+/?)$")]
    private static partial Regex RepositoryAddress();
}
