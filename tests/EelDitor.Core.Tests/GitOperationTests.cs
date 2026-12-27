using EelDitor.Core.Git;

namespace EelDitor.Core.Tests;

public class GitOperationTests
{
    private static async Task Git(string dir, bool ok, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(!ok || r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    [Fact]
    public async Task AStoppedCherryPickOrRevert_IsSeen_AlsoWhenItsCommitWasMadeByHand()
    {
        if (!GitService.IsAvailable) return;
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        await Git(dir, true, "init", "-q", "-b", "main");
        await Git(dir, true, "config", "user.email", "t@example.invalid");
        await Git(dir, true, "config", "user.name", "T");
        async Task Commit(string text)
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), text);
            await Git(dir, true, "add", ".");
            await Git(dir, true, "commit", "-q", "-m", text);
        }
        await Commit("one");
        await Git(dir, true, "switch", "-q", "-c", "side");
        await Commit("two");
        await Commit("three");
        await Commit("four");
        await Git(dir, true, "switch", "-q", "main");
        await Commit("other");

        await Git(dir, false, "cherry-pick", "side~2", "side~1", "side");
        Assert.Equal(GitOperation.CherryPick, GitService.OperationInProgress(dir));
        await Commit("resolved");
        Assert.Equal(GitOperation.CherryPick, GitService.OperationInProgress(dir)); // two more wait
        await GitService.AbortAsync(dir, GitOperation.CherryPick); // git may refuse after a commit made by hand
        await Git(dir, false, "cherry-pick", "--quit");
        Assert.Equal(GitOperation.None, GitService.OperationInProgress(dir));

        await Commit("later");
        await Git(dir, false, "revert", "--no-edit", "HEAD~1");
        Assert.Equal(GitOperation.Revert, GitService.OperationInProgress(dir));
        Assert.Equal(0, (await GitService.SkipAsync(dir, GitOperation.Revert)).ExitCode);
        Assert.Equal(GitOperation.None, GitService.OperationInProgress(dir));
    }

    [Theory]
    [InlineData("https://me:secret@host/x.git", "https://me:…@host/x.git")]
    [InlineData("https://host:8080/x.git", "https://host:8080/x.git")]
    [InlineData("git@host:x.git", "git@host:x.git")]
    [InlineData("ssh://git@host:22/x@y.git", "ssh://git@host:22/x@y.git")]
    public void AnAddress_IsShownWithoutItsPassword(string address, string shown) => Assert.Equal(shown, GitService.WithoutPassword(address));
}
