using System.Text;
using System.Text.RegularExpressions;

namespace EelDitor.Core.Git;

/// <summary>What a rebase of the current branch would do, for the question before it.</summary>
/// <param name="Own">The commits made again: those of the branch that the other one does not have.</param>
/// <param name="Pushed">How many of them are on a server already (their new versions will be other commits).</param>
/// <param name="Missing">The commits of the other branch that the current one does not have (0: nothing to do).</param>
public sealed record GitRebasePlan(int Own, int Pushed, int Missing);

public static partial class GitService
{
    // ---------------------------------------------------------------- rebase, branches

    /// <summary>Null when git cannot tell (no such branch, no commit yet).</summary>
    public static async Task<GitRebasePlan?> RebasePlanAsync(string root, string onto, CancellationToken ct = default)
    {
        async Task<int?> Count(params string[] range)
        {
            var r = await Run(root, ["rev-list", "--count", .. range, "--"], ct).ConfigureAwait(false);
            return r.ExitCode == 0 && int.TryParse(Encoding.UTF8.GetString(r.Output).Trim(), out int n) ? n : null;
        }
        if (await Count("HEAD", "^" + onto).ConfigureAwait(false) is not { } own
            || await Count("HEAD", "^" + onto, "--not", "--remotes").ConfigureAwait(false) is not { } unpushed
            || await Count(onto, "^HEAD").ConfigureAwait(false) is not { } missing) return null;
        return new GitRebasePlan(own, own - unpushed, missing);
    }

    /// <summary>The commits of the current branch made again on top of another one.</summary>
    public static Task<Result> RebaseAsync(string root, string onto, bool autostash) =>
        RunLogged(root, autostash ? ["rebase", "--autostash", onto] : ["rebase", onto]);

    public static Task<Result> RenameBranchAsync(string root, string branch, string name) => RunLogged(root, ["branch", "-m", branch, name]);

    /// <summary>The branch tracks no remote one any more; the one on the server stays.</summary>
    public static Task<Result> UnsetUpstreamAsync(string root, string branch) => RunLogged(root, ["branch", "--unset-upstream", branch]);

    // ---------------------------------------------------------------- a new repository

    /// <summary>
    /// Makes a repository of a folder. Its first branch is the user's <c>init.defaultBranch</c>; when none is set "main",
    /// as servers name it (git's own "master" then differs from the branch of the repository made on the server).
    /// </summary>
    public static async Task<Result> InitAsync(string folder)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Result(-1, [], ex.Message); }
        var configured = await Run(folder, ["config", "--get", "init.defaultBranch"], CancellationToken.None).ConfigureAwait(true);
        return await RunLogged(folder, configured.ExitCode == 0 ? ["init"] : ["init", "--initial-branch=main"]).ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- remotes, tags

    /// <summary>The remotes with their addresses, as this repository's configuration has them.</summary>
    public static async Task<IReadOnlyList<(string Name, string Address)>> RemoteAddressesAsync(string root, CancellationToken ct = default)
    {
        var names = await RemotesAsync(root, ct).ConfigureAwait(false);
        var list = new List<(string, string)>();
        foreach (string name in names)
        {
            var r = await Run(root, ["config", "--get-all", $"remote.{name}.url"], ct).ConfigureAwait(false);
            list.Add((name, r.ExitCode == 0 ? Lines(r).FirstOrDefault() ?? "" : ""));
        }
        return list;
    }

    /// <summary>An address to be shown: without the password or token some hold ("https://user:token@host").</summary>
    public static string WithoutPassword(string address) => PasswordInAddress().Replace(address, "$1:…@");

    [GeneratedRegex(@"(?<=^[A-Za-z][A-Za-z0-9+.-]*://)([^/@:\s]*):[^/@\s]*@")]
    private static partial Regex PasswordInAddress();

    public static Task<Result> AddRemoteAsync(string root, string name, string address) => RunLogged(root, ["remote", "add", "--", name, address]);

    public static Task<Result> SetRemoteAddressAsync(string root, string name, string address) => RunLogged(root, ["remote", "set-url", "--", name, address]);

    /// <summary>Forgets a remote and what is known of its branches; the server is not touched.</summary>
    public static Task<Result> RemoveRemoteAsync(string root, string name) => RunLogged(root, ["remote", "remove", name]);

    public static Task<Result> FetchRemoteAsync(string root, string name) => RunLogged(root, ["fetch", "--prune", name]);

    /// <summary>Whether the server has a branch of this name now (asked from it); null when it cannot be reached.</summary>
    public static async Task<bool?> RemoteHasBranchAsync(string root, string remote, string branch, CancellationToken ct = default)
    {
        var r = await Run(root, ["ls-remote", "--heads", remote, "refs/heads/" + branch], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? Lines(r).Any(l => l.EndsWith("\trefs/heads/" + branch, StringComparison.Ordinal)) : null;
    }

    /// <summary>The local branch tracks an existing one of the same name (known here after a fetch).</summary>
    public static Task<Result> SetUpstreamAsync(string root, string remote, string branch) =>
        RunLogged(root, ["branch", $"--set-upstream-to={remote}/{branch}", branch]);

    /// <summary>Only this tag: <c>--tags</c> would send every local one.</summary>
    public static Task<Result> PushTagAsync(string root, string remote, string tag) => RunLogged(root, ["push", remote, "refs/tags/" + tag]);
}
