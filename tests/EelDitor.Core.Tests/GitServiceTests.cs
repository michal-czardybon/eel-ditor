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
        foreach (var commit in history.Take(2))
        {
            var file = Assert.Single((await GitService.CommitFilesAsync(root, commit.Hash))!);
            Assert.Equal(new GitCommitFile("R100", "new name.txt", "a.txt"), file);
        }
        Assert.Equal(new GitCommitFile("A", "a.txt"),
            Assert.Single((await GitService.CommitFilesAsync(root, history[^1].Hash))!));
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
        var files = await GitService.DiffFilesAsync(root, all[2].Hash, all[0].Hash);
        Assert.Equal(["M a.txt", "A b.txt"], files!.Select(f => f.Status + " " + f.Path).OrderByDescending(x => x));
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
}
