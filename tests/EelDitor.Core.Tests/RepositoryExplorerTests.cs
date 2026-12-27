using System.Diagnostics;
using System.Text;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;

namespace EelDitor.Core.Tests;

/// <summary>
/// Random work on a repository: files written, deleted, moved, folders made and removed; some of the changes chosen and
/// committed. After each commit the repository holds exactly the chosen changes. More rounds: EELDITOR_EXPLORE_COUNT.
/// </summary>
public class RepositoryExplorerTests
{
    private static readonly string[] Names = ["a.txt", "b b.txt", "żółw.txt", "x@2.txt", "[c].txt", "привет.txt", "#d.txt", "-e.txt"];
    private static readonly string[] Folders = ["", "src/", "src/głęboko/", "in@1/", "do c/"];

    private static int Rounds => int.TryParse(Environment.GetEnvironmentVariable("EELDITOR_EXPLORE_COUNT"), out int n) ? n : 6;

    private static string Tool(string name) => Path.Combine(Path.GetDirectoryName(Executables.Find("svn.exe") ?? Executables.Find("svn")
        ?? @"C:\Program Files\TortoiseSVN\bin\svn.exe")!, OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static string Dir(string name) => Directory.CreateTempSubdirectory("eel-" + name).FullName;

    private static Dictionary<string, string> Files(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(f => !f.StartsWith(".svn/") && !f.StartsWith(".git/"))
        .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(root, f)), StringComparer.Ordinal);

    private static string Show(Dictionary<string, string> files) => string.Join("\n", files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "=" + f.Value));

    /// <summary>The files with git's names of their contents: the index and the commits are compared by one command each.</summary>
    private static Dictionary<string, string> Hashes(string root) => Files(root).ToDictionary(f => f.Key, f => Convert.ToHexStringLower(
        System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes($"blob {Encoding.UTF8.GetByteCount(f.Value)}\0{f.Value}"))), StringComparer.Ordinal);

    /// <summary>One change; what was done, for the message of a failure.</summary>
    private static string Change(Random random, string root, int number)
    {
        var files = Files(root).Keys.Order(StringComparer.Ordinal).ToList();
        string any = files.Count > 0 ? files[random.Next(files.Count)] : "";
        string fresh = Folders[random.Next(Folders.Length)] + Names[random.Next(Names.Length)];
        switch (random.Next(files.Count == 0 ? 1 : 6))
        {
            case 0 or 1 or 2:
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, fresh))!);
                File.WriteAllText(Path.Combine(root, fresh), "v" + number);
                return "write " + fresh;
            case 3:
                File.WriteAllText(Path.Combine(root, any), "w" + number);
                return "write " + any;
            case 4:
                File.Delete(Path.Combine(root, any));
                return "delete " + any;
            default:
                string folder = any.Contains('/') ? any[..any.LastIndexOf('/')] : "";
                if (folder.Length == 0) return "nothing";
                Directory.Delete(Path.Combine(root, folder), recursive: true);
                return "delete folder " + folder;
        }
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public async Task Svn_ACommitTakesTheChosenChanges_AndNothingElse(int seed)
    {
        if (!SvnService.IsAvailable || !File.Exists(Tool("svnadmin"))) return;
        SvnService.ConfigDirectory ??= Dir("svn-config");
        string dir = Dir("svn-explore"), url = new Uri(Path.Combine(dir, "repo")).AbsoluteUri, root = Path.Combine(dir, "wc"), other = Path.Combine(dir, "other");
        Process.Start(new ProcessStartInfo(Tool("svnadmin"), ["create", Path.Combine(dir, "repo")]) { CreateNoWindow = true })!.WaitForExit();
        foreach (string to in new[] { root, other }) Assert.Equal(0, (await SvnService.CheckoutAsync(url, to)).ExitCode);
        var random = new Random(seed);
        var log = new List<string>();
        for (int round = 0; round < Rounds; round++)
        {
            // After a commit of a file its folder is older than it, and svn deletes only a folder that is up to date.
            Assert.Equal(0, (await SvnService.UpdateAsync(root)).ExitCode);
            for (int i = random.Next(1, 6); i > 0; i--) log.Add(Change(random, root, log.Count));
            var before = Files(other);
            var (status, error) = await SvnService.StatusAsync(root);
            Assert.True(status is not null, error);
            var chosen = status!.Entries.Where(e => random.Next(3) > 0
                // A file gone from the disk has no short name: svn cannot be told one in letters outside the code page (it is refused).
                && !(e.WorkTree == 'D' && e.RelativePath.Contains("привет"))).ToList();
            if (chosen.Count == 0) continue;
            log.Add("commit " + string.Join(", ", chosen.Select(e => e.WorkTree + e.RelativePath)));
            string Said() => $"seed {seed}:\n" + string.Join("\n", log);

            var expected = new Dictionary<string, string>(before, StringComparer.Ordinal);
            var disk = Files(root);
            foreach (var e in chosen)
            {
                bool Under(string f) => f == e.RelativePath || f.StartsWith(e.RelativePath + "/", StringComparison.Ordinal);
                foreach (string gone in expected.Keys.Where(Under).ToList()) if (e.WorkTree == 'D' || !e.IsDirectory) expected.Remove(gone);
                if (e.WorkTree != 'D') foreach (var f in disk.Where(f => Under(f.Key))) expected[f.Key] = f.Value;
            }
            var r = await SvnService.CommitAsync(root, "round " + round, chosen);
            Assert.True(r.ExitCode == 0, r.Error + Said());
            r = await SvnService.UpdateAsync(other);
            Assert.True(r.ExitCode == 0, r.Error + Said());
            Assert.True(Show(expected) == Show(Files(other)), $"expected\n{Show(expected)}\n\nis\n{Show(Files(other))}\n\n{Said()}");
            Assert.True(Show(disk) == Show(Files(root)), "the user's files changed: " + Said());
            // What was not chosen is still listed.
            var left = (await SvnService.StatusAsync(root)).Status!.Entries.Select(e => e.RelativePath).ToHashSet();
            Assert.True(left.SetEquals(status.Entries.Except(chosen).Select(e => e.RelativePath)), "left: " + string.Join(", ", left) + "\n" + Said());
        }
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public async Task Git_StageUnstageAndCommit_TakeTheChosenFiles_AndNothingElse(int seed)
    {
        if (!GitService.IsAvailable) return;
        string root = Dir("git-explore");
        async Task<string> Git(params string[] args)
        {
            var r = await GitService.Run(root, args, default);
            Assert.True(r.ExitCode == 0, string.Join(' ', args) + ": " + r.Error);
            return Encoding.UTF8.GetString(r.Output);
        }
        await Git("init", "-q");
        await Git("config", "user.email", "t@example.invalid");
        await Git("config", "user.name", "T");
        await Git("config", "core.autocrlf", "false");
        async Task<Dictionary<string, string>> Tree(string of)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            // "mode sha stage<TAB>name", or "mode blob sha<TAB>name".
            string names = of == ":" ? await Git("ls-files", "-s", "-z") : await Git("ls-tree", "-r", "-z", of);
            foreach (string line in names.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                files[line[(line.IndexOf('\t') + 1)..]] = line.Split(' ', '\t').First(p => p.Length == 40);
            return files;
        }
        var random = new Random(seed);
        var log = new List<string>();
        string Said() => $"seed {seed}:\n" + string.Join("\n", log);
        File.WriteAllText(Path.Combine(root, "first.txt"), "1");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "first");
        for (int round = 0; round < Rounds; round++)
        {
            for (int i = random.Next(1, 6); i > 0; i--) log.Add(Change(random, root, log.Count));
            var disk = Hashes(root);
            var index = await Tree(":");
            var head = await Tree("HEAD");
            var status = await GitService.StatusAsync(root);
            var stage = status!.Entries.Where(e => e.HasUnstaged && random.Next(3) > 0).Select(e => e.RelativePath).ToList();
            log.Add("stage " + string.Join(", ", stage));
            if (stage.Count > 0) Assert.Equal(0, (await GitService.StageAsync(root, stage)).ExitCode);
            foreach (string path in stage) if (disk.TryGetValue(path, out var text)) index[path] = text; else index.Remove(path);
            Assert.True(Show(index) == Show(await Tree(":")), "stage: " + Said());

            status = await GitService.StatusAsync(root);
            var unstage = status!.Entries.Where(e => e.HasStaged && e.OriginalPath is null && random.Next(4) == 0).Select(e => e.RelativePath).ToList();
            log.Add("unstage " + string.Join(", ", unstage));
            if (unstage.Count > 0) Assert.Equal(0, (await GitService.UnstageAsync(root, unstage)).ExitCode);
            foreach (string path in unstage) if (head.TryGetValue(path, out var text)) index[path] = text; else index.Remove(path);
            Assert.True(Show(index) == Show(await Tree(":")), "unstage: " + Said());
            Assert.True(Show(disk) == Show(Hashes(root)), "the user's files changed: " + Said());

            status = await GitService.StatusAsync(root);
            if (status!.Entries.Any(e => e.HasStaged))
            {
                var r = await GitService.CommitAsync(root, "round " + round);
                Assert.True(r.ExitCode == 0, r.Error + Said());
                Assert.True(Show(index) == Show(await Tree("HEAD")), "commit: " + Said());
            }
            // Discard one: back to the index, the others stay.
            status = await GitService.StatusAsync(root);
            if (status!.Entries.FirstOrDefault(e => !e.IsUntracked && e.HasUnstaged) is { } entry)
            {
                log.Add("discard " + entry.RelativePath);
                Assert.Equal(0, (await GitService.DiscardAsync(root, [entry.RelativePath])).ExitCode);
                disk[entry.RelativePath] = index[entry.RelativePath];
                Assert.True(Show(disk) == Show(Hashes(root)), "discard: " + Said());
            }
        }
    }
}
