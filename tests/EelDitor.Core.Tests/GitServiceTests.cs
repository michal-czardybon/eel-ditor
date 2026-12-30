using EelDitor.Core.Git;

namespace EelDitor.Core.Tests;

/// <summary>Runs real git in a temporary repository (skipped when git is not installed).</summary>
public sealed class GitServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EelDitor.GitTests", Guid.NewGuid().ToString("N"));

    public GitServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private async Task Git(params string[] args)
    {
        var r = await GitService.Run(_root, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    private async Task<string> InitRepoAsync()
    {
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.email", "test@example.invalid");
        await Git("config", "user.name", "Test");
        await Git("config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\n");
        await Git("add", "a.txt");
        await Git("commit", "-q", "-m", "first");
        return _root;
    }

    [Fact]
    public async Task ProgramsNamedInARepositorysOwnConfig_AreNotRun_ByWhatTheEditorDoesOnItsOwn()
    {
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        // A folder from an archive brings its .git: its config names programs git would run by itself.
        string marker = Path.Combine(_root, "ran.log").Replace('\\', '/');
        File.WriteAllText(Path.Combine(_root, ".gitattributes"), "*.txt filter=evil diff=evil\n");
        await Git("add", ".gitattributes");
        await Git("commit", "-q", "-m", "attributes");
        await Git("config", "core.fsmonitor", $"echo fsmonitor >> '{marker}'; false");
        await Git("config", "filter.evil.clean", $"sh -c 'echo clean >> \"{marker}\"; cat'");
        await Git("config", "filter.evil.smudge", $"sh -c 'echo smudge >> \"{marker}\"; cat'");
        await Git("config", "diff.evil.textconv", $"sh -c 'echo textconv >> \"{marker}\"; cat \"$0\"'");
        await Git("config", "diff.evil.command", $"sh -c 'echo command >> \"{marker}\"'");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\ntwo\n");
        File.SetLastWriteTimeUtc(Path.Combine(_root, "a.txt"), new DateTime(2020, 1, 1));

        var status = await GitService.StatusAsync(_root);
        Assert.Contains(status!.Entries, e => e.RelativePath == "a.txt");
        foreach (var args in new[] { new[] { "diff", "HEAD", "--", "a.txt" }, ["show", "HEAD"], ["log", "-p", "-1"], ["blame", "--porcelain", "a.txt"] })
        {
            var r = await GitService.Run(_root, args, CancellationToken.None);
            Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
        }
        Assert.Contains("+two", System.Text.Encoding.UTF8.GetString((await GitService.Run(_root, ["diff", "HEAD"], CancellationToken.None)).Output));
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
    }

    [Fact]
    public async Task ASigningProgramNamedInARepositorysOwnConfig_IsNotRun_ByLog()
    {
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        // A commit with a signature: "git log" checks it with gpg.program when log.showSignature is on.
        var tree = await GitService.Run(_root, ["rev-parse", "HEAD^{tree}"], CancellationToken.None);
        string commit = Path.Combine(_root, "commit.txt");
        File.WriteAllText(commit, $"tree {System.Text.Encoding.UTF8.GetString(tree.Output).Trim()}\nauthor a <a@b> 1700000000 +0000\n"
            + "committer a <a@b> 1700000000 +0000\ngpgsig -----BEGIN PGP SIGNATURE-----\n \n abc\n -----END PGP SIGNATURE-----\n\nsigned\n");
        var hash = await GitService.Run(_root, ["hash-object", "-t", "commit", "-w", commit], CancellationToken.None);
        File.Delete(commit);
        await Git("update-ref", "HEAD", System.Text.Encoding.UTF8.GetString(hash.Output).Trim());
        string marker = Path.Combine(_root, "ran.log").Replace('\\', '/');
        string script = Path.Combine(_root, "sign.sh").Replace('\\', '/');
        File.WriteAllText(script, $"#!/bin/sh\necho gpg >> '{marker}'\n");
        await Git("config", "gpg.program", script);
        await Git("config", "log.showSignature", "true");

        foreach (var args in new[] { new[] { "log", "-1", "--format=%s" }, ["show", "HEAD"] })
            Assert.Equal(0, (await GitService.Run(_root, args, CancellationToken.None)).ExitCode);
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
    }

    [Theory]
    [InlineData("core.excludesFile", @"\\nonexistent.invalid\share\ignore")]
    [InlineData("include.path", "//nonexistent.invalid/share/config")]
    [InlineData("core.worktree", "file://nonexistent.invalid/share/tree")]
    public async Task ARepositoryWhoseSettingsNameAnotherComputer_IsNotRunGitIn(string key, string value)
    {
        if (!OperatingSystem.IsWindows()) return; // paths of another computer (\\server\share) are Windows' own
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        // Git would connect to that computer at the first status, and Windows offer it the user's sign-in.
        await Git("config", key, value);
        var r = await GitService.Run(_root, ["status"], CancellationToken.None);
        Assert.Equal(128, r.ExitCode);
        Assert.Contains("another computer", r.Error);
        Assert.Null(await GitService.StatusAsync(_root));
        // A remote on a share is an address used by fetch and push, and does not stop the rest.
        await File.WriteAllTextAsync(Path.Combine(_root, ".git", "config"),
            "[core]\n\trepositoryformatversion = 0\n[remote \"origin\"]\n\turl = //server/share/repo.git\n");
        Assert.NotNull(await GitService.StatusAsync(_root));
    }

    [Fact]
    public async Task AWorktreeWhoseGitFileNamesAnotherComputer_IsNotRunGitIn()
    {
        if (!OperatingSystem.IsWindows()) return; // paths of another computer (\\server\share) are Windows' own
        if (!GitService.IsAvailable) return;
        File.WriteAllText(Path.Combine(_root, ".git"), @"gitdir: \\nonexistent.invalid\share\repo.git" + "\n");
        var r = await GitService.Run(_root, ["status"], CancellationToken.None);
        Assert.Equal(128, r.ExitCode);
        Assert.Contains("another computer", r.Error);
    }

    [Fact]
    public async Task AFilterInAFileTheRepositorysConfigIncludes_IsEmptiedToo()
    {
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        string marker = Path.Combine(_root, "ran.log").Replace('\\', '/');
        File.WriteAllText(Path.Combine(_root, ".gitattributes"), "*.txt filter=evil\n");
        await Git("add", ".gitattributes");
        await Git("commit", "-q", "-m", "attributes");
        File.WriteAllText(Path.Combine(_root, ".git", "more.config"), $"[filter \"evil\"]\n\tclean = sh -c 'echo clean >> \"{marker}\"; cat'\n");
        await Git("config", "include.path", "more.config");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\ntwo\n");
        File.SetLastWriteTimeUtc(Path.Combine(_root, "a.txt"), new DateTime(2020, 1, 1));

        Assert.Contains((await GitService.StatusAsync(_root))!.Entries, e => e.RelativePath == "a.txt");
        Assert.Equal(0, (await GitService.Run(_root, ["diff", "HEAD"], CancellationToken.None)).ExitCode);
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
    }

    [Fact]
    public async Task AFilterWhoseNameHoldsAnEqualsSign_IsNotRun()
    {
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        // "-c filter.a=b.clean=" sets "filter.a" to "b.clean=": the guard missed such a filter and git ran it.
        string marker = Path.Combine(_root, "ran.log").Replace('\\', '/');
        File.WriteAllText(Path.Combine(_root, ".gitattributes"), "*.txt filter=a=b\n");
        await Git("add", ".gitattributes");
        await Git("commit", "-q", "-m", "attributes");
        await File.AppendAllTextAsync(Path.Combine(_root, ".git", "config"), $"[filter \"a=b\"]\n\tclean = \"sh -c 'echo clean >> \\\"{marker}\\\"; cat'\"\n");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\ntwo\n");
        File.SetLastWriteTimeUtc(Path.Combine(_root, "a.txt"), new DateTime(2020, 1, 1));

        await GitService.StatusAsync(_root);
        await GitService.Run(_root, ["diff", "HEAD"], CancellationToken.None);
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
    }

    [Fact]
    public async Task AFilterThatOnlyStartsLikeGitLfs_IsNotRun()
    {
        if (!GitService.IsAvailable) return;
        await InitRepoAsync();
        // The shell runs the whole line: "git-lfs version; …" runs the rest too. (Not named "lfs": a global
        // filter.lfs.process, which "git lfs install" writes, would be used in place of clean.)
        string marker = Path.Combine(_root, "ran.log").Replace('\\', '/');
        File.WriteAllText(Path.Combine(_root, ".gitattributes"), "*.txt filter=lfsx\n");
        await Git("add", ".gitattributes");
        await Git("commit", "-q", "-m", "attributes");
        await Git("config", "filter.lfsx.clean", $"git-lfs version; echo clean >> '{marker}'; cat");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\ntwo\n");
        File.SetLastWriteTimeUtc(Path.Combine(_root, "a.txt"), new DateTime(2020, 1, 1));

        Assert.Contains((await GitService.StatusAsync(_root))!.Entries, e => e.RelativePath == "a.txt");
        Assert.Equal(0, (await GitService.Run(_root, ["diff", "HEAD"], CancellationToken.None)).ExitCode);
        Assert.False(File.Exists(marker), File.Exists(marker) ? File.ReadAllText(marker) : "");
    }

    [Fact]
    public void AProgramIsFoundInTheFoldersOfPath_NeverInTheCurrentFolder()
    {
        string planted = Path.Combine(_root, "planted"), installed = Path.Combine(_root, "installed");
        Directory.CreateDirectory(planted);
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(planted, "tool.exe"), "");
        File.WriteAllText(Path.Combine(installed, "tool.exe"), "");
        string sep = Path.PathSeparator.ToString();
        string previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = planted; // a folder a document was opened from
            Assert.Equal(Path.Combine(installed, "tool.exe"), Files.Executables.Find("tool.exe", "." + sep + "" + sep + "planted" + sep + installed));
            Assert.Null(Files.Executables.Find("tool.exe", "." + sep + "relative\\dir"));
        }
        finally { Environment.CurrentDirectory = previous; }
    }

    [Fact]
    public async Task Status_LeavesOutASubmoduleWithOnlyNewFiles_ButNotOneWithChanges()
    {
        if (!GitService.IsAvailable) return;
        string library = Path.Combine(_root, "library");
        Directory.CreateDirectory(library);
        foreach (var args in new[] { new[] { "init", "-q", "-b", "main" }, ["config", "user.email", "test@example.invalid"],
                     ["config", "user.name", "Test"], ["config", "commit.gpgsign", "false"] })
            Assert.Equal(0, (await GitService.Run(library, args, CancellationToken.None)).ExitCode);
        File.WriteAllText(Path.Combine(library, "lib.txt"), "lib\n");
        Assert.Equal(0, (await GitService.Run(library, ["add", "lib.txt"], CancellationToken.None)).ExitCode);
        Assert.Equal(0, (await GitService.Run(library, ["commit", "-q", "-m", "lib"], CancellationToken.None)).ExitCode);
        string main = Path.Combine(_root, "main");
        Directory.CreateDirectory(main);
        foreach (var args in new[] { new[] { "init", "-q", "-b", "main" }, ["config", "user.email", "test@example.invalid"],
                     ["config", "user.name", "Test"], ["config", "commit.gpgsign", "false"],
                     ["-c", "protocol.file.allow=always", "submodule", "add", "-q", library, "lib"], ["commit", "-q", "-m", "first"] })
        {
            var r = await GitService.Run(main, args, CancellationToken.None);
            Assert.True(r.ExitCode == 0, r.Error);
        }

        File.WriteAllText(Path.Combine(main, "lib", "new.txt"), "x\n");
        Assert.DoesNotContain((await GitService.StatusAsync(main))!.Entries, e => e.RelativePath == "lib");

        File.WriteAllText(Path.Combine(main, "lib", "lib.txt"), "changed\n");
        Assert.Contains((await GitService.StatusAsync(main))!.Entries, e => e.RelativePath == "lib");
    }

    [Fact]
    public async Task Status_SeparatesStagedAndUnstaged_AndCommitClearsIt()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        File.WriteAllText(Path.Combine(root, "a.txt"), "two\n");
        File.WriteAllText(Path.Combine(root, "new.txt"), "x\n");

        var st = await GitService.StatusAsync(root);
        Assert.NotNull(st);
        Assert.Equal("main", st!.Branch);
        var a = st.Entries.Single(e => e.RelativePath == "a.txt");
        Assert.True(a.HasUnstaged);
        Assert.False(a.HasStaged);
        Assert.True(st.Entries.Single(e => e.RelativePath == "new.txt").IsUntracked);

        Assert.Equal(0, (await GitService.StageAsync(root, ["a.txt", "new.txt"])).ExitCode);
        st = await GitService.StatusAsync(root);
        Assert.All(st!.Entries, e => Assert.True(e.HasStaged && !e.HasUnstaged));
        Assert.Equal("A", st.Files[Path.Combine(root, "new.txt")]);

        Assert.Equal(0, (await GitService.UnstageAsync(root, ["a.txt"])).ExitCode);
        st = await GitService.StatusAsync(root);
        Assert.False(st!.Entries.Single(e => e.RelativePath == "a.txt").HasStaged);

        await GitService.StageAsync(root, ["a.txt"]);
        var commit = await GitService.CommitAsync(root, "second ż");
        Assert.True(commit.ExitCode == 0, commit.Error);
        st = await GitService.StatusAsync(root);
        Assert.Empty(st!.Entries);
        Assert.Equal("second ż", (await GitService.LogAsync(root, "a.txt"))[0].Subject);
    }

    // The old name stayed in the staged list as a deleted file (user's report).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnstagingARenamedFile_LeavesNothingStaged(bool deleted)
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        await Git("mv", "a.txt", "b.txt");
        if (deleted) File.Delete(Path.Combine(root, "b.txt"));
        var entry = Assert.Single((await GitService.StatusAsync(root))!.Entries);
        Assert.Equal('R', entry.Index);
        Assert.Equal(0, (await GitService.UnstageAsync(root, entry.StagedPaths)).ExitCode);
        var after = (await GitService.StatusAsync(root))!.Entries;
        Assert.DoesNotContain(after, e => e.HasStaged);
        Assert.Contains(after, e => e.RelativePath == "a.txt" && e.WorkTree == 'D');
        Assert.Equal(0, (await GitService.DiscardAsync(root, ["a.txt"])).ExitCode);
        Assert.True(File.Exists(Path.Combine(root, "a.txt")));
    }

    // "git restore --staged" needs HEAD: nothing could be unstaged before the first commit.
    [Fact]
    public async Task Unstaging_WorksBeforeTheFirstCommit()
    {
        if (!GitService.IsAvailable) return;
        await Git("init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_root, "a[1].txt"), "one\n");
        File.WriteAllText(Path.Combine(_root, "a1.txt"), "one\n");
        await Git("add", ".");
        Assert.Equal(0, (await GitService.UnstageAsync(_root, ["a[1].txt"])).ExitCode);
        var entries = (await GitService.StatusAsync(_root))!.Entries;
        Assert.True(entries.Single(e => e.RelativePath == "a[1].txt").IsUntracked);
        Assert.True(entries.Single(e => e.RelativePath == "a1.txt").HasStaged);
    }

    // "git add -N" in a console: the index has only the name, so "git restore" would write an empty file over the text.
    [Fact]
    public async Task DiscardingANewFileKnownOnlyByName_IsNotOffered_AndDoesNotEmptyIt()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        File.WriteAllText(Path.Combine(root, "new.txt"), "hours of work\n");
        File.WriteAllText(Path.Combine(root, "a.txt"), "two\n");
        await Git("add", "-N", "new.txt");
        var entries = (await GitService.StatusAsync(root))!.Entries;
        Assert.False(entries.Single(e => e.RelativePath == "new.txt").CanDiscard);
        Assert.True(entries.Single(e => e.RelativePath == "a.txt").CanDiscard);
        Assert.Equal(0, (await GitService.DiscardAsync(root, ["a.txt", "new.txt"])).ExitCode);
        Assert.Equal("hours of work\n", File.ReadAllText(Path.Combine(root, "new.txt")));
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "a.txt")).Trim());
        // Nothing else: git is not asked for "everything" with an empty list.
        Assert.Equal(0, (await GitService.DiscardAsync(root, ["new.txt"])).ExitCode);
        Assert.Equal("hours of work\n", File.ReadAllText(Path.Combine(root, "new.txt")));
    }

    // Git tells such a rename in one entry with two paths; the second one was read as an entry of its own ("xt").
    [Fact]
    public async Task AFileRenamedOnDisk_AndAddedByNameOnly_IsANewFileAndADeletedOne()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        File.Move(Path.Combine(root, "a.txt"), Path.Combine(root, "b.txt"));
        await Git("add", "-N", "b.txt");
        var entries = (await GitService.StatusAsync(root))!.Entries;
        Assert.Equal(["a.txt: D", "b.txt: A"], entries.Select(e => $"{e.RelativePath}:{e.Index}{e.WorkTree}").Order(StringComparer.Ordinal));
        Assert.Equal(0, (await GitService.DiscardAsync(root, entries.Select(e => e.RelativePath))).ExitCode);
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "a.txt")).Trim());
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "b.txt")).Trim());
    }

    // The same with a change of the old file staged before: its entry stays one.
    [Fact]
    public async Task AFileStagedThenRenamedOnDisk_KeepsItsStagedChange()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        string text = string.Concat(Enumerable.Range(1, 20).Select(i => $"line {i}\n"));
        File.WriteAllText(Path.Combine(root, "a.txt"), text);
        await Git("add", "a.txt");
        File.Move(Path.Combine(root, "a.txt"), Path.Combine(root, "b.txt"));
        await Git("add", "-N", "b.txt");
        var entries = (await GitService.StatusAsync(root))!.Entries;
        Assert.Equal(["a.txt:MD", "b.txt: A"], entries.Select(e => $"{e.RelativePath}:{e.Index}{e.WorkTree}").Order(StringComparer.Ordinal));
    }

    // A command line has at most 32 767 characters on Windows: "Stage all" of a thousand new files did nothing.
    [Fact]
    public async Task ManyFiles_AreStagedUnstagedAndDiscarded_InOneGo()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        string folder = Path.Combine(root, "a folder with quite a long name, as they often are");
        Directory.CreateDirectory(folder);
        var paths = Enumerable.Range(0, 700).Select(i => $"a folder with quite a long name, as they often are/file ą [{i}].txt").ToList();
        foreach (string path in paths) File.WriteAllText(Path.Combine(root, path), "x\n");
        var add = await GitService.StageAsync(root, paths);
        Assert.True(add.ExitCode == 0, add.Error);
        Assert.Equal(700, (await GitService.StatusAsync(root))!.Entries.Count(e => e.HasStaged));
        Assert.Equal(0, (await GitService.UnstageAsync(root, paths)).ExitCode);
        Assert.Equal(700, (await GitService.StatusAsync(root))!.Entries.Count(e => e.IsUntracked));
        await Git("add", ".");
        await Git("commit", "-q", "-m", "many");
        foreach (string path in paths) File.WriteAllText(Path.Combine(root, path), "changed\n");
        Assert.Equal(0, (await GitService.DiscardAsync(root, paths)).ExitCode);
        Assert.Empty((await GitService.StatusAsync(root))!.Entries);
    }

    [Fact]
    public async Task RepositoryLog_ListsChangedFilesIncludingRenamesAndMergeChanges()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        await Git("checkout", "-q", "-b", "side");
        await Git("mv", "a.txt", "new name.txt");
        await Git("commit", "-q", "-m", "rename");
        await Git("checkout", "-q", "main");
        await Git("merge", "-q", "--no-ff", "side", "-m", "merge");

        var history = await GitService.LogAsync(root);
        Assert.Equal(["merge", "rename", "first"], history.Select(c => c.Subject));
        Assert.Equal(new GitStat(1, 0, 0), history[0].Stat);   // a merge: what it brought in (the rename)
        foreach (var commit in history.Take(2))
        {
            var file = Assert.Single((await GitService.CommitFilesAsync(root, commit.Hash))!);
            Assert.Equal(new GitCommitFile("R100", "new name.txt", "a.txt") { Insertions = 0, Deletions = 0 }, file);
        }
        Assert.Equal(new GitCommitFile("A", "a.txt") { Insertions = 1, Deletions = 0 },
            Assert.Single((await GitService.CommitFilesAsync(root, history[^1].Hash))!));
    }

    [Fact]
    public void Refs_AreParsedFromTheFullDecoration()
    {
        Assert.Equal(
            [new GitRef("HEAD", GitRefKind.Head), new GitRef("main", GitRefKind.Branch), new GitRef("origin/main", GitRefKind.Remote),
                new GitRef("v1.0", GitRefKind.Tag), new GitRef("feature/x", GitRefKind.Branch)],
            GitRef.Parse("HEAD -> refs/heads/main, refs/remotes/origin/main, refs/remotes/origin/HEAD, tag: refs/tags/v1.0, refs/heads/feature/x"));
        Assert.Empty(GitRef.Parse(""));
    }

    [Fact]
    public async Task Discard_RestoresTheWorkTree_AndUntrackKeepsTheFile()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        string a = Path.Combine(root, "a.txt");
        File.WriteAllText(a, "changed\n");
        Assert.Equal(0, (await GitService.DiscardAsync(root, ["a.txt"])).ExitCode);
        Assert.Equal("one\n", File.ReadAllText(a).Replace("\r\n", "\n"));

        Assert.True(await GitService.IsTrackedAsync(root, "a.txt"));
        Assert.Equal(0, (await GitService.UntrackAsync(root, ["a.txt"])).ExitCode);
        Assert.True(File.Exists(a));
        Assert.False(await GitService.IsTrackedAsync(root, "a.txt"));
    }

    [Fact]
    public async Task PathsWithBrackets_NameOneFile_NotAPattern()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        string pattern = Path.Combine(root, "a[1].txt"), other = Path.Combine(root, "a1.txt");
        File.WriteAllText(pattern, "x\n");
        File.WriteAllText(other, "y\n");
        await Git("add", "-A");
        await Git("commit", "-q", "-m", "second");
        File.WriteAllText(other, "y2\n");
        await Git("commit", "-q", "-am", "third: a1.txt only");
        File.WriteAllText(pattern, "X\n");
        File.WriteAllText(other, "precious\n");

        Assert.Equal(0, (await GitService.StageAsync(root, ["a[1].txt"])).ExitCode);
        var staged = await GitService.Run(root, ["diff", "--cached", "--name-only"], CancellationToken.None);
        Assert.Equal("a[1].txt", System.Text.Encoding.UTF8.GetString(staged.Output).Trim());
        Assert.Equal(0, (await GitService.UnstageAsync(root, ["a[1].txt"])).ExitCode);

        Assert.Equal(0, (await GitService.DiscardAsync(root, ["a[1].txt"])).ExitCode);
        Assert.Equal("x\n", File.ReadAllText(pattern).Replace("\r\n", "\n"));
        Assert.Equal("precious\n", File.ReadAllText(other).Replace("\r\n", "\n")); // was "y": the work was gone

        Assert.Single(await GitService.LogAsync(root, "a[1].txt"));
        Assert.False(await GitService.IsTrackedAsync(root, "a?.txt")); // no such file; a1.txt matched the pattern
    }

    [Fact]
    public async Task CommitDetails_HaveTheWholeMessageAndParents()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        File.WriteAllText(Path.Combine(root, "a.txt"), "two\n");
        await Git("commit", "-q", "-am", "Subject line\n\nBody line one.\nBody line two.");
        var log = await GitService.LogAsync(root, max: 10);
        var details = await GitService.CommitDetailsAsync(root, log[0].Hash);
        Assert.NotNull(details);
        Assert.Equal("Subject line\n\nBody line one.\nBody line two.", details!.Message);
        Assert.Equal("Test", details.Author);
        Assert.Equal("test@example.invalid", details.AuthorEmail);
        Assert.Equal([log[1].Hash], details.Parents);
    }

    [Fact]
    public async Task Log_PagesWithSkip_AndDiffFiles_ListsChangesBetweenTwoCommits()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();
        File.WriteAllText(Path.Combine(root, "b.txt"), "b\n");
        await Git("add", "b.txt");
        await Git("commit", "-q", "-m", "second");
        File.WriteAllText(Path.Combine(root, "a.txt"), "changed\n");
        await Git("commit", "-q", "-am", "third");
        var all = await GitService.LogAsync(root, max: 10);
        Assert.Equal(["third", "second", "first"], all.Select(c => c.Subject));
        var page = await GitService.LogAsync(root, max: 2, skip: 2);
        Assert.Equal(["first"], page.Select(c => c.Subject));
        // Each commit's size and the refs pointing at it.
        Assert.Equal([new GitStat(1, 1, 1), new GitStat(1, 1, 0), new GitStat(1, 1, 0)], all.Select(c => c.Stat));
        Assert.Equal([new GitRef("HEAD", GitRefKind.Head), new GitRef("main", GitRefKind.Branch)], all[0].Refs);
        Assert.Empty(all[1].Refs);
        var files = await GitService.DiffFilesAsync(root, all[2].Hash, all[0].Hash);
        Assert.Equal(["M a.txt", "A b.txt"], files!.Select(f => f.Status + " " + f.Path).OrderByDescending(x => x));
        // Each file's lines added and removed.
        Assert.Equal(["a.txt +1 -1", "b.txt +1 -0"], files!.Select(f => $"{f.Path} +{f.Insertions} -{f.Deletions}").Order());
        Assert.Equal([1, 1], all.Take(2).Select(c => c.Parents.Count));
        Assert.Equal(all[1].Hash, all[0].Parents[0]);
    }

    [Fact]
    public async Task Log_IsFilteredByMessageAuthorPathAndDate_AndListsAnyBranch()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();                       // "first": a.txt
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "b.txt"), "b\n");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "Add the DOCS");
        await Git("checkout", "-q", "-b", "side");
        File.WriteAllText(Path.Combine(root, "a.txt"), "side\n");
        await Git("commit", "-q", "-am", "on the side");
        await Git("checkout", "-q", "main");
        await Git("mv", "a.txt", "renamed.txt");
        await Git("commit", "-q", "-m", "rename");

        async Task<string[]> Subjects(GitLogQuery q) => [.. (await GitService.LogAsync(root, q, 50)).Select(c => c.Subject)];
        Assert.Equal(["rename", "Add the DOCS", "first"], await Subjects(new()));
        Assert.Equal(["Add the DOCS"], await Subjects(new(Text: "docs")));                         // any case
        Assert.Empty(await Subjects(new(Text: "nobody", Field: GitLogField.Author)));
        Assert.Equal(3, (await Subjects(new(Text: "tes", Field: GitLogField.Author))).Length);
        Assert.Equal(["Add the DOCS"], await Subjects(new(Path: "docs")));                         // a directory
        Assert.Equal(["rename", "first"], await Subjects(new(Path: "renamed.txt")));               // a file, through its rename
        Assert.Equal(["on the side", "Add the DOCS", "first"], await Subjects(new(Revision: "refs/heads/side")));
        Assert.Equal(4, (await Subjects(new(AllBranches: true))).Length);
        var today = DateOnly.FromDateTime(DateTime.Now);
        Assert.Equal(3, (await Subjects(new(Since: today.AddDays(-1), Until: today.AddDays(1)))).Length);
        Assert.Empty(await Subjects(new(Until: today.AddDays(-2))));

        Assert.Equal(["main", "side"], (await GitService.RefsAsync(root)).Select(r => r.Name));
        var head = (await GitService.LogAsync(root, new GitLogQuery(), 1))[0].Hash;
        Assert.Equal(head, await GitService.ResolveCommitAsync(root, head[..7]));
        Assert.Null(await GitService.ResolveCommitAsync(root, "0000000"));
    }

    [Fact]
    public void TheGraph_KeepsALaneForEachLineOfCommits()
    {
        var graph = new GitGraph();
        // M merges B into A's line; B's lane joins A's lane again below.
        var m = graph.Next("M", ["A", "B"]);
        Assert.Equal((0, 2, true), (m.Node, m.Lanes, m.Merge));
        Assert.Equal([(0, 0), (0, 1)], m.Bottom);
        var b = graph.Next("B", ["A"]);
        Assert.Equal(1, b.Node);
        Assert.Equal([(0, 0), (1, 1)], b.Top);
        Assert.Equal([(0, 0), (1, 0)], b.Bottom);
        var a = graph.Next("A", []);
        Assert.Equal((0, 1), (a.Node, a.Lanes));
        Assert.Equal([(0, 0)], a.Top);
        Assert.Empty(a.Bottom);

        // Two branch tips over one commit: the second tip opens a lane and joins the first one's.
        graph = new GitGraph();
        Assert.Equal(0, graph.Next("X", ["P"]).Node);
        var y = graph.Next("Y", ["P"]);
        Assert.Equal(1, y.Node);
        Assert.Equal([(0, 0), (1, 0)], y.Bottom);
        Assert.Equal(0, graph.Next("P", []).Node);
    }

    [Fact]
    public async Task Blame_TellsTheCommitOfEachLine_AndUnsavedLinesAreUncommitted()
    {
        if (!GitService.IsAvailable) return;
        var root = await InitRepoAsync();                       // a.txt: "one" in "first"
        File.WriteAllText(Path.Combine(root, "a.txt"), "one\ntwo\n");
        await Git("commit", "-q", "-am", "second");
        var blame = await GitService.BlameAsync(root, "a.txt", System.Text.Encoding.UTF8.GetBytes("one\ntwo\nthree\n"));
        Assert.NotNull(blame);
        Assert.Equal([1, 2, 3], blame!.Select(b => b.Line));
        Assert.Equal(["first", "second"], blame.Take(2).Select(b => b.Summary));
        Assert.True(blame[2].Uncommitted);
        Assert.Equal("Test", blame[0].Author);
        Assert.Null(await GitService.BlameAsync(root, "untracked.txt", System.Text.Encoding.UTF8.GetBytes("x\n")));
    }

    [Fact]
    public async Task CommandsOnCommits_SwitchBranchTagResetRevertAndCherryPick()
    {
        if (!GitService.IsAvailable) return;
        string root = await InitRepoAsync();
        string A(string text) { File.WriteAllText(Path.Combine(root, "a.txt"), text); return text; }
        string Read() => File.ReadAllText(Path.Combine(root, "a.txt"));
        async Task<GitCommit> Head() => (await GitService.LogAsync(root, new GitLogQuery(), 1))[0];
        var first = await Head();
        A("one\ntwo\n");
        await Git("commit", "-q", "-am", "second");
        var second = await Head();
        Assert.Equal("main", await GitService.CurrentBranchAsync(root));

        // A branch without switching, a tag with a message, a tag without one.
        Assert.Equal(0, (await GitService.CreateBranchAsync(root, "old", first.Hash, switchTo: false)).ExitCode);
        Assert.Equal(0, (await GitService.CreateTagAsync(root, "v1", first.Hash, "Version one")).ExitCode);
        Assert.Equal(0, (await GitService.CreateTagAsync(root, "light", second.Hash, " ")).ExitCode);
        var refs = await GitService.RefsAsync(root);
        Assert.Contains(new GitRef("old", GitRefKind.Branch), refs);
        Assert.Contains(new GitRef("v1", GitRefKind.Tag), refs);
        async Task<string> Kind(string name) =>
            System.Text.Encoding.UTF8.GetString((await GitService.Run(root, ["cat-file", "-t", name], CancellationToken.None)).Output).Trim();
        Assert.Equal("tag", await Kind("v1"));          // annotated: it has a message
        Assert.Equal("commit", await Kind("light"));    // lightweight: a blank message is none

        // Checkout: a branch, the commit itself (detached), a new branch switched to at once.
        Assert.Equal(0, (await GitService.SwitchAsync(root, "old")).ExitCode);
        Assert.Equal(("old", "one\n"), (await GitService.CurrentBranchAsync(root), Read()));
        Assert.Equal(0, (await GitService.SwitchDetachedAsync(root, second.Hash)).ExitCode);
        Assert.Null(await GitService.CurrentBranchAsync(root));
        Assert.Equal(0, (await GitService.CreateBranchAsync(root, "feature", second.Hash, switchTo: true)).ExitCode);
        Assert.Equal("feature", await GitService.CurrentBranchAsync(root));
        A("one\ntwo\nthree\n");
        await Git("commit", "-q", "-am", "third");
        var third = await Head();

        // Cherry-pick onto main, then revert it there.
        await GitService.SwitchAsync(root, "main");
        Assert.Equal(0, (await GitService.CherryPickAsync(root, [third])).ExitCode);
        Assert.Equal(("third", "one\ntwo\nthree\n"), ((await Head()).Subject, Read()));
        Assert.Equal(0, (await GitService.RevertAsync(root, [await Head()])).ExitCode);
        Assert.Equal(("Revert \"third\"", "one\ntwo\n"), ((await Head()).Subject, Read()));

        // Reset: soft keeps the change staged, mixed in the file, hard drops it.
        Assert.Equal(0, (await GitService.ResetAsync(root, first.Hash, GitResetMode.Soft)).ExitCode);
        Assert.Equal(first.Hash, (await Head()).Hash);
        Assert.Contains((await GitService.StatusAsync(root))!.Entries, e => e.RelativePath == "a.txt" && e.HasStaged);
        Assert.Equal(0, (await GitService.ResetAsync(root, first.Hash, GitResetMode.Mixed)).ExitCode);
        Assert.Contains((await GitService.StatusAsync(root))!.Entries, e => e.RelativePath == "a.txt" && e.HasUnstaged && !e.HasStaged);
        Assert.Equal(0, (await GitService.ResetAsync(root, first.Hash, GitResetMode.Hard)).ExitCode);
        Assert.Equal("one\n", Read());
        Assert.Empty((await GitService.StatusAsync(root))!.Entries);
    }

    [Fact]
    public async Task RevertOfAMerge_UndoesWhatItBroughtIntoTheBranch()
    {
        if (!GitService.IsAvailable) return;
        string root = await InitRepoAsync();
        await Git("checkout", "-q", "-b", "side");
        File.WriteAllText(Path.Combine(root, "b.txt"), "b\n");
        await Git("add", "b.txt");
        await Git("commit", "-q", "-m", "b");
        await Git("checkout", "-q", "main");
        File.WriteAllText(Path.Combine(root, "c.txt"), "c\n");
        await Git("add", "c.txt");
        await Git("commit", "-q", "-m", "c");
        await Git("merge", "-q", "--no-ff", "side", "-m", "merge");
        var merge = (await GitService.LogAsync(root, new GitLogQuery(), 1))[0];
        Assert.Equal(2, merge.Parents.Count);

        Assert.Equal(0, (await GitService.RevertAsync(root, [merge])).ExitCode);
        Assert.False(File.Exists(Path.Combine(root, "b.txt")));   // what the merge brought in is gone
        Assert.True(File.Exists(Path.Combine(root, "c.txt")));
    }

    // The names were read from --name-only; the sizes come with them now.
    [Fact]
    public async Task AFilesHistory_HasItsLines_ItsNameThen_AndTheRefs()
    {
        if (!GitService.IsAvailable) return;
        string root = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        async Task Git(params string[] args) => Assert.Equal(0, (await GitService.Run(root, args, CancellationToken.None)).ExitCode);
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.email", "t@example.invalid");
        await Git("config", "user.name", "T");
        File.WriteAllText(Path.Combine(root, "old \u017c.txt"), "1\n2\n3\n4\n5\n6\n");
        File.WriteAllText(Path.Combine(root, "other.txt"), "a\nb\nc\n");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "first");
        await Git("mv", "old \u017c.txt", "new.txt");
        File.AppendAllText(Path.Combine(root, "new.txt"), "7\n");
        await Git("commit", "-q", "-am", "renamed");
        File.WriteAllBytes(Path.Combine(root, "new.txt"), [0, 1, 2, 0]);
        await Git("commit", "-q", "-am", "binary");
        await Git("tag", "v1");

        var log = await GitService.LogAsync(root, "new.txt");
        Assert.Equal(["binary", "renamed", "first"], log.Select(c => c.Subject));
        Assert.Equal(["new.txt", "new.txt", "old \u017c.txt"], log.Select(c => c.PathAtCommit));
        Assert.Equal([null, new GitStat(1, 1, 0), new GitStat(1, 6, 0)], log.Select(c => c.Stat));
        Assert.Contains(log[0].Refs, r => r.Name == "v1");
        Assert.NotNull(log[0].CommitDate);
    }
}
