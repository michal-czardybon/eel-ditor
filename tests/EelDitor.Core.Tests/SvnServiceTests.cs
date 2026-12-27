using System.Diagnostics;
using System.Text;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;

namespace EelDitor.Core.Tests;

/// <summary>Subversion with real repositories in local folders, and one behind a server that asks for a password.</summary>
public class SvnServiceTests
{
    private static string Tool(string name) => Path.Combine(Path.GetDirectoryName(Executables.Find("svn.exe") ?? Executables.Find("svn")
        ?? @"C:\Program Files\TortoiseSVN\bin\svn.exe")!, OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static bool Available => SvnService.IsAvailable && File.Exists(Tool("svnadmin"));

    static SvnServiceTests() => SvnService.ConfigDirectory = Directory.CreateTempSubdirectory("eel-svn-config").FullName;

    /// <summary>A new repository and a working copy of it, in a folder with Polish letters and a space.</summary>
    private static async Task<(string Root, string Url)> CheckedOut(string? url = null, SvnLogin? login = null)
    {
        string dir = Path.Combine(Directory.CreateTempSubdirectory("eel-svn").FullName, "próba żółw");
        Directory.CreateDirectory(dir);
        if (url is null)
        {
            string repository = Path.Combine(Path.GetDirectoryName(dir)!, "repo");
            Process.Start(new ProcessStartInfo(Tool("svnadmin"), ["create", repository]) { CreateNoWindow = true })!.WaitForExit();
            url = new Uri(repository).AbsoluteUri;
        }
        string root = Path.Combine(dir, "wc");
        Ok(await SvnService.CheckoutAsync(url, root, login));
        return (root, url);
    }

    private static void Ok(GitService.Result r) => Assert.True(r.ExitCode == 0, r.Error + Encoding.UTF8.GetString(r.Output));

    private static async Task<GitStatus> Status(string root)
    {
        var (status, error) = await SvnService.StatusAsync(root);
        Assert.True(status is not null, error);
        return status!;
    }

    private static string Letters(GitStatus s) => string.Join(' ', s.Entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal)
        .Select(e => (e.IsUntracked ? '?' : e.WorkTree) + e.RelativePath));

    private static void Write(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static async Task Commit(string root, string message, Func<GitEntry, bool>? which = null) =>
        Ok(await SvnService.CommitAsync(root, message, (await Status(root)).Entries.Where(which ?? (_ => true)).ToList()));

    private static string Text(byte[]? bytes) => Encoding.UTF8.GetString(bytes ?? []).ReplaceLineEndings("\n");

    [Fact]
    public async Task NamesInAnyLetters_AreCommitted_AndNoOthers()
    {
        // svn reads its arguments in a code page: Polish letters lost their marks, and Cyrillic ones became "??????", a
        // wildcard that took other files of that length.
        if (!Available) return;
        var (root, _) = await CheckedOut();
        string[] names = ["zażółć gęślą.txt", "привет.txt", "abcdef.txt", "logo@2x.txt", "x[1] & 'y'.txt", "żółw/ćma.txt", "日本.txt", "in@1/привет.txt"];
        foreach (string name in names) Write(root, name, "1\n");
        var before = await Status(root);
        Assert.All(before.Entries, e => Assert.True(e.IsUntracked));
        Assert.Contains(before.Entries, e => e.RelativePath == "żółw" && e.IsDirectory);

        await Commit(root, "Опис: zażółć\ndruga linia", e => e.RelativePath != "abcdef.txt");
        Assert.Equal("?abcdef.txt", Letters(await Status(root)));
        foreach (string name in names.Where(n => n != "abcdef.txt"))
        {
            Write(root, name, "2\n");
            Assert.Equal("1\n", Text(await SvnService.ShowAsync(root, "BASE", name)));
        }
        Assert.Equal(names.Length - 1, (await Status(root)).Entries.Count(e => e.WorkTree == 'M'));
        var (log, _) = await SvnService.LogAsync(root, "zażółć gęślą.txt");
        Assert.Equal("Опис: zażółć\ndruga linia", Assert.Single(log).Message);
        Assert.Contains(log[0].Changes, c => c.Path == "/привет.txt" && c.Action == 'A');
        Ok(await SvnService.RevertAsync(root, ["привет.txt", "logo@2x.txt"]));
        Assert.Equal("1\n", Text(File.ReadAllBytes(Path.Combine(root, "привет.txt"))));
        Assert.Equal(names.Length - 3, (await Status(root)).Entries.Count(e => e.WorkTree == 'M'));
    }

    [Fact]
    public async Task ChangedLines_AreCountedForEachFile()
    {
        if (!Available) return;
        var (root, _) = await CheckedOut();
        foreach (string name in new[] { "żółw.txt", "gone.txt", "sub/b.txt" }) Write(root, name, "1\n-- 2\n3\n");
        await Commit(root, "start");
        Write(root, "żółw.txt", "1\n3\n++ 4\n5"); // the removed line is written "--- 2", an added one "+++ 4"
        File.Delete(Path.Combine(root, "gone.txt"));
        Write(root, "sub/b.txt", "1\n-- 2\n3\n4\n");
        Write(root, "new.txt", "a\nb\n");
        File.WriteAllBytes(Path.Combine(root, "new.bin"), new byte[100]);
        var status = await Status(root);
        var counts = await LineCounts.ReadAsync(status);
        LineCount? Of(string path) => counts.Of(status.Entries.Single(e => e.RelativePath == path), staged: false);
        Assert.Equal(new LineCount(2, 1), Of("żółw.txt"));
        Assert.Equal(new LineCount(1, 0), Of("sub/b.txt"));
        Assert.Equal(new LineCount(2, 0), Of("new.txt"));
        Assert.Null(Of("new.bin"));
        Assert.Null(Of("gone.txt")); // missing, not deleted with svn: it has no diff
    }

    [Fact]
    public async Task OnlyTheChosenFiles_AreCommitted_WithWhatTheyNeed()
    {
        if (!Available) return;
        var (root, url) = await CheckedOut();
        foreach (string name in new[] { "a.txt", "b.txt", "old/x.txt", "old/y.txt" }) Write(root, name, "1\n");
        await Commit(root, "start");
        Ok(await SvnService.UpdateAsync(root));

        // Two files of a new folder, one chosen: the folder goes with it, the other file stays.
        Write(root, "new/one.txt", "1\n");
        Write(root, "new/two.txt", "1\n");
        Ok(await SvnService.AddAsync(root, ["new"]));
        Write(root, "a.txt", "2\n");
        Write(root, "b.txt", "2\n");
        await Commit(root, "part", e => e.RelativePath is "new/one.txt" or "a.txt");
        Assert.Equal("Mb.txt Anew/two.txt", Letters(await Status(root)));

        // A deleted folder is one change; a file missing from the disk is deleted by the commit.
        Directory.Delete(Path.Combine(root, "old"), true);
        File.Delete(Path.Combine(root, "a.txt"));
        var status = await Status(root);
        Assert.Equal("Da.txt Mb.txt Anew/two.txt Dold", Letters(status));
        Assert.All(status.Entries.Where(e => e.WorkTree == 'D'), e => Assert.True(e.IsMissing));
        await Commit(root, "deleted", e => e.WorkTree == 'D');
        Assert.Equal("Mb.txt Anew/two.txt", Letters(await Status(root)));

        var (other, _) = await CheckedOut(url);
        Assert.Equal(["b.txt", "one.txt"], Directory.GetFiles(other, "*.txt", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.Equal("1\n", Text(File.ReadAllBytes(Path.Combine(other, "b.txt"))));
    }

    [Fact]
    public async Task AConflict_IsLeftInTheFile_WithBothSides_UntilResolved()
    {
        if (!Available) return;
        var (mine, url) = await CheckedOut();
        Write(mine, "a.txt", "1\n2\n3\n");
        await Commit(mine, "start");
        var (theirs, _) = await CheckedOut(url);
        Write(theirs, "a.txt", "1\ntheirs\n3\n");
        await Commit(theirs, "theirs");
        Write(mine, "a.txt", "1\nmine\n3\n");
        var refused = await SvnService.CommitAsync(mine, "mine", (await Status(mine)).Entries);
        Assert.True(SvnService.IsOutOfDate(refused), refused.Error);

        Ok(await SvnService.UpdateAsync(mine));
        var status = await Status(mine);
        Assert.Equal("Ua.txt", Letters(status)); // not a.txt.mine, a.txt.r1…
        Assert.True(status.Entries[0].IsConflict);
        Assert.Single(Conflicts.Find(File.ReadAllLines(Path.Combine(mine, "a.txt"))));
        var sides = await SvnService.ConflictSidesAsync(mine, "a.txt");
        Assert.Equal("1\nmine\n3\n", Text(sides.Mine));
        Assert.Equal("1\ntheirs\n3\n", Text(sides.Theirs));

        Write(mine, "a.txt", "1\nboth\n3\n");
        Ok(await SvnService.ResolveAsync(mine, ["a.txt"]));
        Assert.Equal("Ma.txt", Letters(await Status(mine)));
        var blame = await SvnService.BlameAsync(mine, "a.txt");
        Assert.Equal(["r1", "0", "r1"], blame!.Select(l => l.Hash));
        Assert.Equal([false, true, false], blame!.Select(l => l.Uncommitted));
        await Commit(mine, "both");
        Assert.Empty((await Status(mine)).Entries);
        var (log, _) = await SvnService.LogAsync(mine);
        Assert.Equal([3L, 2L, 1L], log.Select(r => r.Number));
        Assert.Equal("1\ntheirs\n3\n", Text(await SvnService.ShowAsync(mine, "r2", "a.txt")));
        Assert.Equal("1\ntheirs\n3\n", Text(await SvnService.ShowUrlAsync(mine, (await Status(mine)).RepositoryUrl, "/a.txt", 2)));
    }

    [Fact]
    public async Task ACommitted_Revision_IsReadFromTheAnswer()
    {
        if (!Available) return;
        var (root, _) = await CheckedOut();
        Write(root, "a7.txt", "1\n");
        var r = await SvnService.CommitAsync(root, "x", (await Status(root)).Entries);
        Assert.Equal("1", SvnService.CommittedRevision(r));
    }

    [Fact]
    public async Task AServerThatAsksForAPassword_GetsIt_AndSvnRemembersIt()
    {
        if (!Available || !File.Exists(Tool("svnserve"))) return;
        string dir = Directory.CreateTempSubdirectory("eel-svnserve").FullName;
        string repository = Path.Combine(dir, "repo");
        Process.Start(new ProcessStartInfo(Tool("svnadmin"), ["create", repository]) { CreateNoWindow = true })!.WaitForExit();
        File.WriteAllText(Path.Combine(repository, "conf", "svnserve.conf"), "[general]\nanon-access = none\nauth-access = write\npassword-db = passwd\n");
        File.WriteAllText(Path.Combine(repository, "conf", "passwd"), "[users]\neel = tajne haslo\n");
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = Process.Start(new ProcessStartInfo(Tool("svnserve"), ["-d", "--foreground", "--listen-host", "127.0.0.1", "--listen-port", port.ToString(), "-r", dir]) { CreateNoWindow = true })!;
        try
        {
            string url = $"svn://127.0.0.1:{port}/repo", target = Path.Combine(dir, "wc");
            GitService.Result r = default;
            for (int i = 0; i < 50; i++)
            {
                r = await SvnService.CheckoutAsync(url, target);
                if (SvnService.NeedsLogin(r)) break;
                await Task.Delay(100); // the server is starting
            }
            Assert.True(SvnService.NeedsLogin(r), r.Error);
            Assert.True(SvnService.NeedsLogin(await SvnService.CheckoutAsync(url, target, new SvnLogin("eel", "zle"))));
            Ok(await SvnService.CheckoutAsync(url, target, new SvnLogin("eel", "tajne haslo")));
            if (OperatingSystem.IsWindows()) Ok(await SvnService.UpdateAsync(target)); // elsewhere it depends on a key ring
        }
        finally { server.Kill(); }
    }

    /// <summary>A svnserve on this computer that lets everyone write; the address of its repository.</summary>
    private static async Task WithServer(Func<string, string, Task> test)
    {
        string dir = Directory.CreateTempSubdirectory("eel-svnserve").FullName, repository = Path.Combine(dir, "repo");
        Process.Start(new ProcessStartInfo(Tool("svnadmin"), ["create", repository]) { CreateNoWindow = true })!.WaitForExit();
        File.WriteAllText(Path.Combine(repository, "conf", "svnserve.conf"), "[general]\nanon-access = write\n");
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = Process.Start(new ProcessStartInfo(Tool("svnserve"), ["-d", "--foreground", "--listen-host", "127.0.0.1", "--listen-port", port.ToString(), "-r", dir]) { CreateNoWindow = true })!;
        try
        {
            string url = $"svn://127.0.0.1:{port}/repo";
            for (int i = 0; i < 50 && (await SvnService.CheckoutAsync(url, Path.Combine(dir, "mine"))).ExitCode != 0; i++) await Task.Delay(100);
            Ok(await SvnService.CheckoutAsync(url, Path.Combine(dir, "theirs")));
            await test(Path.Combine(dir, "mine"), Path.Combine(dir, "theirs"));
        }
        finally { server.Kill(); }
    }

    [Fact]
    public async Task ACommitBehindARealServer_IsRecognized_WhateverChangedThere()
    {
        if (!Available || !File.Exists(Tool("svnserve"))) return;
        await WithServer(async (mine, theirs) =>
        {
            foreach (string f in new[] { "changed.txt", "deleted.txt", "both.txt", "folder/in.txt" }) Write(theirs, f, "1\n");
            await Commit(theirs, "start");
            Ok(await SvnService.UpdateAsync(mine));
            Write(theirs, "changed.txt", "2\n");
            File.Delete(Path.Combine(theirs, "deleted.txt"));
            File.Delete(Path.Combine(theirs, "both.txt"));
            Directory.Delete(Path.Combine(theirs, "folder"), true);
            Write(theirs, "new.txt", "theirs\n");
            await Commit(theirs, "theirs");
            Write(mine, "changed.txt", "mine\n");
            Write(mine, "deleted.txt", "mine\n");
            File.Delete(Path.Combine(mine, "both.txt"));
            Write(mine, "folder/in.txt", "mine\n");
            Write(mine, "folder/fresh.txt", "mine\n");
            Write(mine, "new.txt", "mine\n");
            Assert.Equal([1L], (await SvnService.LogAsync(mine, "deleted.txt")).Revisions.Select(r => r.Number)); // not on the server any more
            var entries = (await Status(mine)).Entries;
            var missed = new List<string>();
            foreach (var e in entries)
            {
                var r = await SvnService.CommitAsync(mine, "mine", [e]);
                if (!SvnService.IsOutOfDate(r)) missed.Add($"{e.RelativePath}: {r.ExitCode} {r.Error}");
            }
            Assert.True(missed.Count == 0, string.Join("\n", missed));
            Ok(await SvnService.UpdateAsync(mine));
            var after = await Status(mine);
            Assert.Contains(after.Entries, e => e.RelativePath == "changed.txt" && e.IsConflict);
            Assert.Contains(after.Entries, e => e.RelativePath == "deleted.txt" && e.IsConflict); // edited here, deleted there
            Ok(await SvnService.ResolveAsync(mine, after.Entries.Where(e => e.IsConflict).Select(e => e.RelativePath).ToList()));
            Assert.DoesNotContain((await Status(mine)).Entries, e => e.IsConflict);
        });
    }

    [Fact]
    public async Task HistoryOfAFile_FollowsItsRename_AndIsThereForADeletedOne()
    {
        if (!Available) return;
        var (root, url) = await CheckedOut();
        Write(root, "stary@1 z.txt", "1\n");
        Write(root, "del.txt", "1\n");
        Write(root, "dir ć/in.txt", "1\n");
        await Commit(root, "one");
        Run(root, "move", "stary@1 z.txt@", "nowy@2 z.txt"); // the new name is taken as it is
        var moved = Assert.Single((await Status(root)).Entries);
        Assert.Equal('R', moved.WorkTree);
        Assert.Equal("stary@1 z.txt", moved.OriginalPath);
        Assert.Single((await SvnService.LogAsync(root, moved.OriginalPath)).Revisions); // before the commit
        Assert.Equal("1\n", Text(await SvnService.ShowAsync(root, "BASE", moved.RelativePath))); // the comparison of a row
        await Commit(root, "two");
        Write(root, "nowy@2 z.txt", "2\n");
        await Commit(root, "three");
        var (revisions, result) = await SvnService.LogAsync(root, "nowy@2 z.txt");
        Ok(result);
        Assert.Equal([3L, 2, 1], revisions.Select(r => r.Number));
        Assert.Equal("1\n", Text(await SvnService.ShowAsync(root, "r1", "nowy@2 z.txt")));
        Assert.Equal(["r3"], (await SvnService.BlameAsync(root, "nowy@2 z.txt"))!.Select(l => l.Hash));
        Assert.Equal([1L], (await SvnService.LogAsync(root, "dir ć")).Revisions.Select(r => r.Number));
        File.Delete(Path.Combine(root, "del.txt"));
        Assert.Equal([1L], (await SvnService.LogAsync(root, "del.txt")).Revisions.Select(r => r.Number));
        Assert.Equal("1\n", Text(await SvnService.ShowAsync(root, "BASE", "del.txt")));
        // Pages: the next one goes on below the last revision, also below the first of the file.
        Assert.Equal([2L], (await SvnService.LogAsync(root, "nowy@2 z.txt", max: 1, from: 2)).Revisions.Select(r => r.Number));
        Assert.Equal("1\n", Text(await SvnService.ShowUrlAsync(root, url, "/stary@1 z.txt", 1)));
    }

    /// <summary>svn itself, for what the editor has no command for. Only for plain ASCII names.</summary>
    private static void Run(string root, params string[] args)
    {
        var start = new ProcessStartInfo(Tool("svn")) { CreateNoWindow = true, WorkingDirectory = root, RedirectStandardError = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
    }

    [Fact]
    public async Task UnusualStates_AreListedAndCommitted()
    {
        if (!Available) return;
        var (root, url) = await CheckedOut();
        foreach (string f in new[] { "prop.txt", "left.txt", "replaced.txt", "bin.dat", "moved/a.txt", "moved/b.txt", "gone/deep/x.txt" }) Write(root, f, "1\n");
        await Commit(root, "start");
        Ok(await SvnService.UpdateAsync(root));
        Run(root, "propset", "svn:eol-style", "native", "prop.txt");
        Run(root, "propset", "svn:ignore", "*.log", ".");
        Run(root, "propset", "svn:externals", url + "/gone/deep ext", "gone");
        Run(root, "changelist", "ignore-on-commit", "left.txt");
        Write(root, "left.txt", "2\n");
        Write(root, "x.log", "ignored\n");
        Run(root, "delete", "replaced.txt");
        Write(root, "replaced.txt", "new one\n");
        Run(root, "add", "replaced.txt");
        Run(root, "move", "moved", "renamed");
        Write(root, "renamed/b.txt", "2\n");
        File.WriteAllBytes(Path.Combine(root, "bin.dat"), [0, 1, 2, 255, 0]);
        var status = await Status(root);
        Assert.Equal("M. Mbin.dat Mgone Mleft.txt Mprop.txt Rrenamed Mrenamed/b.txt Mreplaced.txt", Letters(status));
        Assert.True(status.Entries.Single(e => e.RelativePath == "prop.txt").OnlyProperties);
        Assert.True(status.Entries.Single(e => e.RelativePath == "left.txt").LeftOut);
        await Commit(root, "all but one", e => !e.LeftOut);
        Assert.Equal("Mleft.txt", Letters(await Status(root)));
        Assert.Equal([0, 1, 2, 255, 0], await SvnService.ShowAsync(root, "BASE", "bin.dat"));
        Ok(await SvnService.UpdateAsync(root)); // brings the external
        Assert.True(File.Exists(Path.Combine(root, "gone", "ext", "x.txt")));
        Assert.Equal("Mleft.txt", Letters(await Status(root)));
        Ok(await SvnService.RevertAsync(root, ["left.txt"]));
        Assert.Empty((await Status(root)).Entries);
        // A new folder in a new folder: ticking one takes all of it; reverting an added one leaves the files.
        Write(root, "n1/n2/f.txt", "1\n");
        Ok(await SvnService.AddAsync(root, ["n1"]));
        Assert.Equal("An1 An1/n2 An1/n2/f.txt", Letters(await Status(root)));
        await Commit(root, "deep", e => e.RelativePath == "n1/n2/f.txt");
        Assert.Empty((await Status(root)).Entries);
    }

    [Fact]
    public void TheNearestRepository_IsFound_WhicheverItIs()
    {
        string dir = Directory.CreateTempSubdirectory("eel-roots").FullName;
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "svn", ".svn"));
        Directory.CreateDirectory(Path.Combine(dir, "svn", "inner"));
        Directory.CreateDirectory(Path.Combine(dir, "both", ".svn"));
        Directory.CreateDirectory(Path.Combine(dir, "both", ".git"));
        Assert.Equal(dir, Repositories.FindRoot(Path.Combine(dir, "x")));
        Assert.False(Repositories.IsSvn(dir));
        Assert.Equal(Path.Combine(dir, "svn"), Repositories.FindRoot(Path.Combine(dir, "svn", "inner")));
        Assert.True(Repositories.IsSvn(Path.Combine(dir, "svn")));
        Assert.False(Repositories.IsSvn(Path.Combine(dir, "both")));
    }

    [Theory]
    [InlineData("https://svn.example.org/repos/eel/trunk", "eel")]
    [InlineData("https://svn.example.org/repos/eel/branches/v%201/", "v 1")]
    [InlineData("svn://host/trunk", "trunk")]
    [InlineData("https://svn.example.org", null)]
    public void TheFolderOfACheckout_IsNamedAfterTheProject(string address, string? name) =>
        Assert.Equal(name, SvnService.CheckoutName(address));
}
