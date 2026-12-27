using EelDitor.Core.Git;

namespace EelDitor.Core.Svn;

/// <summary>What is the same for both systems: the repository a file is in, git's or Subversion's.</summary>
public static class Repositories
{
    /// <summary>The root of the nearest git repository or svn working copy with <paramref name="path"/> in it, or null.</summary>
    public static string? FindRoot(string path)
    {
        string? dir = File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) : Path.GetFullPath(path);
        for (; dir is not null; dir = Path.GetDirectoryName(dir))
            if (IsGit(dir) || Directory.Exists(Path.Combine(dir, ".svn"))) return dir;
        return null;
    }

    private static bool IsGit(string root) => Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git"));

    /// <summary>A folder that is both (git used beside svn) stays git's, as before svn was supported.</summary>
    public static bool IsSvn(string root) => Directory.Exists(Path.Combine(root, ".svn")) && !IsGit(root);

    /// <summary>Whether the program for this repository is there (true while git is still looked for).</summary>
    public static bool KnownAvailable(string root) => IsSvn(root) ? SvnService.IsAvailable : GitService.KnownAvailable;
}
