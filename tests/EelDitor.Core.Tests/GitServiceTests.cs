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
}
