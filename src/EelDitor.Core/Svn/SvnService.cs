using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using EelDitor.Core.Git;
using Result = EelDitor.Core.Git.GitService.Result;

namespace EelDitor.Core.Svn;

/// <summary>One revision of the repository's history.</summary>
public sealed record SvnRevision(long Number, string Author, DateTimeOffset Date, string Message, IReadOnlyList<SvnChange> Changes)
{
    public string Subject => Message.TrimStart().Split('\n')[0].TrimEnd();
}

/// <summary>A path changed in a revision ("/trunk/a.txt": from the repository's root), and where it was copied from.</summary>
public sealed record SvnChange(char Action, string Path, string? CopiedFrom, long CopiedRevision, bool IsDirectory);

/// <summary>A sign-in asked from the user; svn keeps it (as TortoiseSVN does), so it is asked for once.</summary>
public sealed record SvnLogin(string User, string Password);

/// <summary>
/// Subversion through its command line client, as <see cref="GitService"/> is for git; its status, revisions and blame come
/// as git's do, so the rest of the editor shows both alike. There is no index: what is committed is chosen in the Git tab.
/// </summary>
public static partial class SvnService
{
    private static readonly Lazy<string?> SvnPath = new(Find);

    /// <summary>Svn's own settings and remembered passwords somewhere else than the user's (tests).</summary>
    public static string? ConfigDirectory { get; set; }

    /// <summary>TortoiseSVN has the command line client only when that option of its installer was chosen.</summary>
    public static bool IsAvailable => SvnPath.Value is not null;

    private static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return Files.Executables.Find("svn");
        if (Files.Executables.Find("svn.exe") is { } onPath) return onPath;
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TortoiseSVN", "bin", "svn.exe");
        return File.Exists(installed) ? installed : null;
    }

    /// <summary>TortoiseSVN, for what the editor leaves to it (switch, merge); null when it is not installed.</summary>
    public static string? TortoisePath { get; } = FindTortoise();

    private static string? FindTortoise()
    {
        if (!OperatingSystem.IsWindows()) return null;
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TortoiseSVN", "bin", "TortoiseProc.exe");
        return File.Exists(path) ? path : null;
    }

    // ---------------------------------------------------------------- status

    /// <summary>The changed and new files. An error is svn's message (an old working copy, a locked one).</summary>
    public static async Task<(GitStatus? Status, string? Error)> StatusAsync(string root, CancellationToken ct = default)
    {
        if (!IsAvailable) return (null, null);
        // Externals are working copies of their own: they are not committed with this one.
        var status = Run(root, ["status", "--xml", "--ignore-externals"], ct);
        var info = Run(root, ["info", "--xml"], ct);
        await Task.WhenAll(status, info).ConfigureAwait(false);
        if (Xml(status.Result) is not { } xml || Xml(info.Result)?.Descendants("entry").FirstOrDefault() is not { } about)
            return (null, (status.Result.Error + info.Result.Error).Trim());

        var entries = Entries(root, xml);
        var files = new Dictionary<string, string>(Files.FolderFiles.PathComparer);
        foreach (var e in entries) files[e.FullPath] = e.IsUntracked ? "?" : e.WorkTree.ToString();
        string url = (string?)about.Element("url") ?? "";
        string relative = Uri.UnescapeDataString((string?)about.Element("relative-url") ?? "").TrimStart('^', '/');
        return (new GitStatus(root, relative.Length > 0 ? relative : "/", files)
        {
            Entries = entries, IsSvn = true, Url = url, Revision = (long?)about.Attribute("revision") ?? 0,
            RepositoryUrl = (string?)about.Element("repository")?.Element("root") ?? url,
        }, null);
    }

    /// <summary>Lines added and removed in the changed files (from svn's diff, made without the server).</summary>
    internal static async Task<Dictionary<string, LineCount>> LineCountsAsync(GitStatus status, CancellationToken ct)
    {
        var known = status.Entries.Where(e => !e.IsUntracked && !e.OnlyProperties).Select(e => e.RelativePath).ToHashSet(StringComparer.Ordinal);
        if (known.Count == 0) return [];
        var r = await Run(status.Root, ["diff", "--internal-diff"], ct).ConfigureAwait(false);
        // The names are in the encoding of the system's language, or of its console: the one that gives a known name is right.
        Text.TextEncoding.EnsureInitialized();
        Encoding[] encodings = [Encoding.UTF8, Encoding.GetEncoding(SvnText.Locale.CodePage),
            Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage is > 0 and var oem ? oem : 437)];
        return LineCounts.OfDiff(r.Output, name => encodings.Select(e => e.GetString(name).Replace('\\', '/')).FirstOrDefault(known.Contains));
    }

    private static List<GitEntry> Entries(string root, XDocument xml)
    {
        var entries = new List<GitEntry>();
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in xml.Descendants("entry"))
        {
            if (e.Element("wc-status") is not { } s || (string?)e.Attribute("path") is not { } path) continue;
            string relative = path.Replace('\\', '/'), item = (string?)s.Attribute("item") ?? "";
            string? movedFrom = ((string?)s.Attribute("moved-from"))?.Replace('\\', '/');
            bool conflict = item == "conflicted" || (string?)s.Attribute("props") == "conflicted" || (string?)s.Attribute("tree-conflicted") == "true";
            char letter = conflict ? 'U' : item switch
            {
                "unversioned" => '?',
                "added" => movedFrom is null ? 'A' : 'R',
                "deleted" or "missing" => 'D',
                "modified" or "replaced" or "obstructed" => 'M',
                "normal" or "none" when (string?)s.Attribute("props") == "modified" => 'M',
                _ => ' ', // external, ignored, incomplete
            };
            if (letter == ' ') continue;
            // The old half of a move goes with the new one.
            if (letter == 'D' && s.Attribute("moved-to") is not null) { hidden.Add(relative); continue; }
            string full = Path.GetFullPath(Path.Combine(root, relative));
            entries.Add(new GitEntry(full, relative, letter == '?' ? '?' : ' ', letter, movedFrom)
            {
                IsDirectory = Directory.Exists(full),
                IsMissing = item == "missing",
                OnlyProperties = item is "normal" or "none",
                LeftOut = (string?)e.Parent?.Attribute("name") == "ignore-on-commit",
            });
        }
        // A deleted folder is one change: its files cannot be left in the repository without it.
        var deleted = entries.Where(e => e.WorkTree == 'D').Select(e => e.RelativePath).Concat(hidden).ToHashSet(StringComparer.Ordinal);
        entries.RemoveAll(e => e.WorkTree == 'D' && Parents(e.RelativePath).Any(deleted.Contains));
        // "a.txt.mine", "a.txt.r5": svn's own files beside one in conflict.
        var conflicts = entries.Where(e => e.IsConflict).Select(e => e.RelativePath).ToList();
        entries.RemoveAll(e => e.IsUntracked && conflicts.Any(c => e.RelativePath.StartsWith(c + ".", StringComparison.Ordinal)
            && ConflictSuffix().IsMatch(e.RelativePath[c.Length..])));
        return entries;
    }

    [GeneratedRegex(@"^\.(mine|working|prej|r\d+|merge-(left|right)\.r\d+)$")]
    private static partial Regex ConflictSuffix();

    private static IEnumerable<string> Parents(string relative)
    {
        for (int at = relative.LastIndexOf('/'); at > 0; at = relative.LastIndexOf('/', at - 1)) yield return relative[..at];
    }

    // ---------------------------------------------------------------- commands on files

    public static Task<Result> AddAsync(string root, IReadOnlyList<string> paths) => OnPathsAsync(root, ["add", "--parents"], paths);

    public static Task<Result> RevertAsync(string root, IReadOnlyList<string> paths) => OnPathsAsync(root, ["revert"], paths);

    /// <summary>The conflicts in these files are settled as the files are now.</summary>
    public static Task<Result> ResolveAsync(string root, IReadOnlyList<string> paths) => OnPathsAsync(root, ["resolve", "--accept", "working"], paths);

    /// <summary>
    /// Commits exactly the <paramref name="chosen"/> entries: new files are added first, missing ones deleted. With them
    /// go only those svn needs: a new folder above a file, the old half of a move, the files of a folder just added.
    /// </summary>
    public static async Task<Result> CommitAsync(string root, string message, IReadOnlyList<GitEntry> chosen, SvnLogin? login = null)
    {
        var created = chosen.Where(e => e.IsUntracked).Select(e => e.RelativePath).ToList();
        if (created.Count > 0 && await AddAsync(root, created).ConfigureAwait(false) is { ExitCode: not 0 } notAdded) return notAdded;
        var missing = chosen.Where(e => e.IsMissing).Select(e => e.RelativePath).ToList();
        if (missing.Count > 0 && await OnPathsAsync(root, ["delete"], missing).ConfigureAwait(false) is { ExitCode: not 0 } notDeleted) return notDeleted;

        var targets = chosen.Select(e => e.RelativePath).Concat(chosen.Select(e => e.OriginalPath).OfType<string>()).ToHashSet(StringComparer.Ordinal);
        var (status, error) = await StatusAsync(root).ConfigureAwait(false);
        if (status is null) return new Result(1, [], error ?? "");
        var added = status.Entries.Where(e => e.WorkTree is 'A' or 'R').Select(e => e.RelativePath).ToHashSet(StringComparer.Ordinal);
        foreach (string path in added) if (Parents(path).Any(created.Contains)) targets.Add(path);
        foreach (string path in targets.ToList()) targets.UnionWith(Parents(path).Where(added.Contains));

        string text = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(text, message.ReplaceLineEndings("\n"), new UTF8Encoding(false)).ConfigureAwait(false);
            // "empty": only what is listed, not everything changed inside a listed folder.
            return await OnPathsAsync(root, ["commit", "--depth=empty", "--encoding", "UTF-8", "-F", text], [.. targets.Order(StringComparer.Ordinal)], login,
                shown: ["commit", "-m", message]).ConfigureAwait(false);
        }
        finally { TryDelete(text); }
    }

    /// <summary>The number of the revision a commit made, from what svn said.</summary>
    public static string? CommittedRevision(Result r) =>
        Numbers().Matches(Encoding.UTF8.GetString(r.Output)) is { Count: > 0 } all ? all[^1].Value : null;

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();

    /// <summary>Takes the new revisions; conflicts are left in the files, to be settled in the editor.</summary>
    public static Task<Result> UpdateAsync(string root, SvnLogin? login = null) => RunLogged(root, ["update", "--accept", "postpone"], login);

    /// <summary>Unlocks a working copy whose command was interrupted.</summary>
    public static Task<Result> CleanupAsync(string root) => RunLogged(root, ["cleanup"], null);

    /// <summary>Checks out a folder of a repository into <paramref name="target"/> (a new folder).</summary>
    public static Task<Result> CheckoutAsync(string address, string target, SvnLogin? login = null)
    {
        string parent = Path.GetDirectoryName(target) ?? target;
        try { Directory.CreateDirectory(parent); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult(new Result(-1, [], ex.Message)); }
        string name = Path.GetFileName(target);
        return SvnText.Argument(name) is { } folder && SvnText.Argument(address) is { } from
            ? RunLogged(target, ["checkout", "--", Peg(from), Peg(folder)], login, workingDirectory: parent, shown: ["checkout", address, target])
            : Task.FromResult(CannotName(name));
    }

    /// <summary>The name for a checked out folder: the last part of the address that is not "trunk".</summary>
    public static string? CheckoutName(string address)
    {
        var parts = address.Trim().TrimEnd('/').Split("://", 2)[^1].Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        if (parts.Count > 1 && parts[^1] == "trunk") parts.RemoveAt(parts.Count - 1);
        return parts.Count > 0 && Uri.UnescapeDataString(parts[^1]) is var name && GitService.IsFolderName(name) ? name : null;
    }

    public static bool IsAddress(string text) => Address().IsMatch(text.Trim());

    [GeneratedRegex(@"^(https?|svn|svn\+\w+|file)://\S", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    // ---------------------------------------------------------------- contents and history

    /// <summary>A file of the working copy at a revision ("BASE": as it was last updated); null when it was not there.</summary>
    public static async Task<byte[]?> ShowAsync(string root, string revision, string relativePath, SvnLogin? login = null, CancellationToken ct = default)
    {
        if (SvnText.PathArgument(root, relativePath) is not { } path) return null;
        var r = await Run(root, ["cat", "-r", revision.TrimStart('r'), "--", Peg(path)], ct, login).ConfigureAwait(false);
        return r.ExitCode == 0 ? r.Output : null;
    }

    /// <summary>A file by its path in the repository ("/trunk/a.txt") at a revision.</summary>
    public static async Task<byte[]?> ShowUrlAsync(string root, string repositoryUrl, string path, long revision, CancellationToken ct = default)
    {
        string url = repositoryUrl.TrimEnd('/') + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var r = await Run(root, ["cat", "--", url + "@" + revision.ToString(CultureInfo.InvariantCulture)], ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? r.Output : null;
    }

    /// <summary>The newest revisions of a file, or of the whole working copy, from <paramref name="from"/> (null: the newest) back.</summary>
    public static async Task<(IReadOnlyList<SvnRevision> Revisions, Result Result)> LogAsync(string root, string? relativePath = null, int max = 100,
        long? from = null, SvnLogin? login = null, CancellationToken ct = default)
    {
        string? path = relativePath is null ? "." : SvnText.PathArgument(root, relativePath);
        if (path is null) return ([], CannotName(relativePath!));
        Task<Result> From(string revision) => Run(root, ["log", "--xml", "-v", "-l", max.ToString(CultureInfo.InvariantCulture),
            "-r", revision + ":1", "--", Peg(path)], ct, login);
        var r = await From(from?.ToString(CultureInfo.InvariantCulture) ?? "HEAD").ConfigureAwait(false);
        // Deleted or renamed on the server since the last update: its history up to then.
        if (from is null && relativePath is not null && r.ExitCode != 0 && (r.Error.Contains("E160013") || r.Error.Contains("E195012")))
            r = await From("BASE").ConfigureAwait(false);
        if (Xml(r) is not { } xml) return ([], r);
        return (xml.Descendants("logentry").Select(e => new SvnRevision((long?)e.Attribute("revision") ?? 0, (string?)e.Element("author") ?? "",
            Date(e.Element("date")), ((string?)e.Element("msg") ?? "").Trim(),
            e.Descendants("path").Select(p => new SvnChange(((string?)p.Attribute("action") ?? "M")[0], p.Value, (string?)p.Attribute("copyfrom-path"),
                (long?)p.Attribute("copyfrom-rev") ?? 0, (string?)p.Attribute("kind") == "dir")).ToList())).ToList(), r);
    }

    /// <summary>Who last changed each line of the file on disk; its lines not committed yet have no author.</summary>
    public static async Task<IReadOnlyList<BlameLine>?> BlameAsync(string root, string relativePath, CancellationToken ct = default)
    {
        if (SvnText.PathArgument(root, relativePath) is not { } path) return null;
        var r = await Run(root, ["blame", "--xml", "--", Peg(path)], ct).ConfigureAwait(false);
        return Xml(r)?.Descendants("entry").Select(e => e.Element("commit") is { } c
            ? new BlameLine((int?)e.Attribute("line-number") ?? 0, "r" + (string?)c.Attribute("revision"), (string?)c.Element("author") ?? "", Date(c.Element("date")), "")
            : new BlameLine((int?)e.Attribute("line-number") ?? 0, "0", "", default, "")).ToList();
    }

    /// <summary>The two sides of a file in conflict, kept by svn beside it: the user's and the one that came.</summary>
    public static async Task<(byte[]? Mine, byte[]? Theirs)> ConflictSidesAsync(string root, string relativePath, CancellationToken ct = default)
    {
        if (SvnText.PathArgument(root, relativePath) is not { } path) return (null, null);
        var conflict = Xml(await Run(root, ["info", "--xml", "--", Peg(path)], ct).ConfigureAwait(false))?.Descendants("conflict").FirstOrDefault();
        byte[]? Read(string element)
        {
            try { return (string?)conflict?.Element(element) is { Length: > 0 } file ? File.ReadAllBytes(Path.GetFullPath(file, root)) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        return (Read("prev-wc-file"), Read("cur-base-file"));
    }

    private static DateTimeOffset Date(XElement? e) =>
        DateTimeOffset.TryParse(e?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : default;

    private static XDocument? Xml(Result r)
    {
        if (r.ExitCode != 0) return null;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(r.Output), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false });
            return XDocument.Load(reader);
        }
        catch (XmlException) { return null; }
    }

    // ---------------------------------------------------------------- running svn

    /// <summary>The server wants a user name and a password (none is remembered, or the remembered one is refused).</summary>
    public static bool NeedsLogin(Result r) => r.ExitCode != 0 && (r.Error.Contains("E170001") || r.Error.Contains("E215004"));

    /// <summary>
    /// A commit refused because the server has newer versions: they are taken first (update). Svn says it in many ways: a file
    /// deleted there is "not found", one added there "already exists", and servers other than a local folder have a code of their own.
    /// </summary>
    public static bool IsOutOfDate(Result r) => r.ExitCode != 0 && OutOfDateCodes.Any(r.Error.Contains);

    private static readonly string[] OutOfDateCodes = ["E155011", "E160013", "E160020", "E160024", "E160028", "E170004"];

    /// <summary>"@" in a name would start a revision ("logo@2x.png"): an empty one after it ends the name.</summary>
    private static string Peg(string target) => target.Contains('@') ? target + "@" : target;

    private static Result CannotName(string path) =>
        new(1, [], $"svn cannot be given the name \"{path}\": it has letters outside the code page of this system ({SvnText.Locale.WebName}).");

    /// <summary>A command on files, listed in a file: a command line has room for some hundreds of them, and letters are lost in it.</summary>
    private static async Task<Result> OnPathsAsync(string root, IReadOnlyList<string> args, IReadOnlyList<string> paths, SvnLogin? login = null, IReadOnlyList<string>? shown = null)
    {
        using var lines = new MemoryStream();
        foreach (string path in paths)
        {
            if (SvnText.Target(root, path) is not { } name)
                return await GitService.RunReported(root, CommandLine([.. shown ?? args, path]), () => Task.FromResult(CannotName(path))).ConfigureAwait(false);
            lines.Write(SvnText.Locale.GetBytes(Peg(name))); // the "@" at the end is not a part of the name looked up above
            lines.WriteByte((byte)'\n');
        }
        string file = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(file, lines.ToArray()).ConfigureAwait(false);
            string more = paths.Count > 20 ? $"… (+{paths.Count - 20})" : "";
            return await RunLogged(root, [.. args, "--targets", file], login, shown: [.. shown ?? args, .. paths.Take(20), .. more.Length > 0 ? [more] : Array.Empty<string>()]).ConfigureAwait(false);
        }
        finally { TryDelete(file); }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string CommandLine(IEnumerable<string> args) => "svn " + string.Join(' ', args.Select(GitService.Quote));

    /// <param name="shown">The command as the console shows it: with the names, not the temporary files that carry them.</param>
    private static Task<Result> RunLogged(string root, IReadOnlyList<string> args, SvnLogin? login, string? workingDirectory = null, IReadOnlyList<string>? shown = null) =>
        GitService.RunReported(root, CommandLine(shown ?? args), async () =>
        {
            var r = await Run(workingDirectory ?? root, args, CancellationToken.None, login).ConfigureAwait(false);
            return r with { Output = Encoding.UTF8.GetBytes(SvnText.Locale.GetString(r.Output)) }; // the console reads UTF-8
        });

    private static Task<Result> Run(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct, SvnLogin? login = null) =>
        Task.Run(() => RunCore(workingDirectory, args, ct, login), ct);

    private static async Task<Result> RunCore(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct, SvnLogin? login)
    {
        if (SvnPath.Value is not { } svn) return new Result(-1, [], "svn was not found.");
        var psi = new ProcessStartInfo(svn)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = SvnText.Locale,
        };
        psi.ArgumentList.Add(args[0]);
        psi.ArgumentList.Add("--non-interactive"); // never wait for an answer on a hidden console
        if (ConfigDirectory is { } config) { psi.ArgumentList.Add("--config-dir"); psi.ArgumentList.Add(config); }
        if (login is not null)
        {
            // The password on standard input: a command line can be read by other programs.
            foreach (string a in new[] { "--username", SvnText.Argument(login.User) ?? login.User, "--password-from-stdin" }) psi.ArgumentList.Add(a);
        }
        foreach (string a in args.Skip(1)) psi.ArgumentList.Add(a);
        // Started from the Dock or a menu there may be no locale: svn then refuses every name that is not ASCII.
        if (!OperatingSystem.IsWindows() && !new[] { "LC_ALL", "LC_CTYPE", "LANG" }.Any(n => Environment.GetEnvironmentVariable(n)?.Contains("UTF", StringComparison.OrdinalIgnoreCase) == true))
            psi.Environment["LC_ALL"] = OperatingSystem.IsMacOS() ? "en_US.UTF-8" : "C.UTF-8";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("svn");
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
        using var output = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(output, ct);
        var error = p.StandardError.ReadToEndAsync(ct);
        try
        {
            try
            {
                // Without a line end: svn would take it for a part of the password.
                if (login is not null) await p.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(login.Password), ct).ConfigureAwait(false);
                p.StandardInput.Close();
            }
            catch (IOException) { } // it ended without reading
            await Task.WhenAll(copy, error).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (Exception) { }
            throw;
        }
        return new Result(p.ExitCode, output.ToArray(), error.Result);
    }
}
