using System.Text;
using EelDitor.Core.Diff;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.Core.Tests;

/// <summary>Staging a part of a file's changes: the content built for the index, and real git in a temporary repository.</summary>
public sealed class PartialStagingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EelDitor.GitTests", Guid.NewGuid().ToString("N"));

    public PartialStagingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private static readonly Encoding Utf8 = TextEncoding.Utf8.GetStrictEncoding();
    private static byte[] B(string s) => Utf8.GetBytes(s);

    private static string Apply(string target, string other, IReadOnlyList<PartialEdit> edits) =>
        Utf8.GetString(PartialContent.Apply(B(target), B(other), edits, Utf8)!);

    /// <summary>Stages the lines of the file (right side) and of the index (left side) chosen.</summary>
    private static string Stage(string index, string file, int[] left, int[] right) =>
        Apply(index, file, PartialContent.Edits(LineDiff.Compute(index, file), left.Contains, right.Contains, toLeft: true));

    [Fact]
    public void OneLineOfAChangedBlock_GoesAlone_WithTheLineItReplaces()
    {
        const string index = "a\nfirst value = 1\nsecond value = 2\nz\n", file = "a\nfirst value = 10\nsecond value = 20\nz\n";
        Assert.Equal("a\nfirst value = 10\nsecond value = 2\nz\n", Stage(index, file, [], [1]));
        Assert.Equal("a\nfirst value = 1\nsecond value = 20\nz\n", Stage(index, file, [2], []));
        Assert.Equal(file, Stage(index, file, [], [1, 2]));
        Assert.Equal(index, Stage(index, file, [0], [0, 3]));
    }

    [Fact]
    public void AddedAndRemovedLines_AreChosenOneByOne()
    {
        Assert.Equal("a\ny\nb\n", Stage("a\nb\n", "a\nx\ny\nz\nb\n", [], [2]));
        Assert.Equal("a\nx\nz\nb\n", Stage("a\nx\ny\nz\nb\n", "a\nb\n", [2], []));
    }

    [Theory]
    [InlineData("a\n", "a", "a")]                       // the last line break removed
    [InlineData("a", "a\n", "a\n")]                     // …and added
    [InlineData("a", "a\nb", "a\nb")]
    [InlineData("", "a\r\nb\r\n", "a\r\nb\r\n")]        // a new file
    [InlineData("a\r\nb\r\n", "a\nx\nb\n", "a\r\nx\r\nb\r\n")] // line endings are not mixed
    [InlineData("a\nb\n", "a\r\nx\r\nb\r\n", "a\nx\nb\n")]
    [InlineData("\uFEFFa\nb\n", "\uFEFFnew\na\nb\n", "\uFEFFnew\na\nb\n")] // the mark stays first
    [InlineData("\uFEFFa\nb\n", "new\na\nb\n", "\uFEFFnew\na\nb\n")]
    public void EverythingChosen_GivesTheFile_InTheIndexsLineEndings(string index, string file, string expected) =>
        Assert.Equal(expected, Stage(index, file, [.. Enumerable.Range(0, 9)], [.. Enumerable.Range(0, 9)]));

    [Fact]
    public void BlocksStagedInAnyOrder_EndAsTheFile_AndUnstagedAsHead()
    {
        var random = new Random(7);
        string[] words = ["alpha beta", "alpha gamma", "delta", "", "epsilon one", "epsilon two", "zeta"];
        string Text() => string.Join('\n', Enumerable.Range(0, random.Next(0, 9)).Select(_ => words[random.Next(words.Length)])) + (random.Next(2) == 0 ? "\n" : "");
        for (int i = 0; i < 3000; i++)
        {
            string head = Text(), file = Text(), index = head;
            for (int step = 0; index != file; step++)
            {
                Assert.True(step < 60, $"{head}\n---\n{file}");
                var diff = LineDiff.Compute(index, file);
                var b = diff.Blocks[random.Next(diff.Blocks.Count)];
                string next = Apply(index, file, PartialContent.Edits(diff, l => l >= b.OldStart && l < b.OldStart + b.OldCount,
                    r => r >= b.NewStart && r < b.NewStart + b.NewCount, toLeft: true));
                Assert.NotEqual(index, next);
                index = next;
            }
            for (int step = 0; index != head; step++)
            {
                Assert.True(step < 60, $"{head}\n---\n{file}");
                var diff = LineDiff.Compute(head, index);
                var b = diff.Blocks[random.Next(diff.Blocks.Count)];
                index = Apply(index, head, PartialContent.Edits(diff, l => l >= b.OldStart && l < b.OldStart + b.OldCount,
                    r => r >= b.NewStart && r < b.NewStart + b.NewCount, toLeft: false));
            }
        }
    }

    [Fact]
    public void OneChangedWordOfAParagraph_GoesAlone_BothWays()
    {
        const string old = "Zażółć gęślą jaźń, a potem idź spać do domu.\nKoniec.\n", now = "Zażółć nową jaźń, a potem idź szybko spać do lasu.\nKoniec.\n";
        var changes = WordDiff.Compute(old, now).Reverts;
        Assert.Equal(3, changes.Count);
        string Staged(int i) => Apply(old, now, PartialContent.Edits(old, now, changes[i], toLeft: true));
        Assert.Equal("Zażółć nową jaźń, a potem idź spać do domu.\nKoniec.\n", Staged(0));
        Assert.Equal("Zażółć gęślą jaźń, a potem idź szybko spać do domu.\nKoniec.\n", Staged(1));
        Assert.Equal("Zażółć gęślą jaźń, a potem idź spać do lasu.\nKoniec.\n", Staged(2));
        Assert.Equal("Zażółć nową jaźń, a potem idź szybko spać do domu.\nKoniec.\n",
            Apply(now, old, PartialContent.Edits(old, now, changes[2], toLeft: false)));
    }

    [Fact]
    public void WordsStagedOneByOne_EndWithNoWordsChanged()
    {
        var random = new Random(3);
        string[] words = ["ala", "ma", "kota", "psa", "i", "dom"];
        string Text() => string.Join('\n', Enumerable.Range(0, random.Next(1, 4)).Select(_ => string.Join(' ', Enumerable.Range(0, random.Next(1, 8)).Select(_ => words[random.Next(words.Length)])))) + "\n";
        for (int i = 0; i < 2000; i++)
        {
            string index = Text(), file = Text(), start = index;
            for (int step = 0; WordDiff.Compute(index, file).Reverts is { Count: > 0 } changes; step++)
            {
                Assert.True(step < 60, $"{start}\n---\n{file}");
                index = Apply(index, file, PartialContent.Edits(index, file, changes[random.Next(changes.Count)], toLeft: true));
            }
            Assert.Equal(file.Split(), index.Split(), StringComparer.Ordinal);
        }
    }

    [Fact]
    public void BinaryContent_AndALineItsEncodingDoesNotGiveBack_AreLeftAlone()
    {
        Assert.Null(PartialContent.Apply([1, 0, 2], B("a"), [], Utf8));
        byte[] broken = [(byte)'a', 0xFF, (byte)' ', (byte)'b', (byte)'\n'];
        Assert.Null(PartialContent.Apply(broken, B("x"), [new PartialEdit(0, 1, [new PartialLine(-1, "a b")])], Utf8));
        // Its other lines can be staged: they are copied as bytes.
        Assert.Equal(broken, PartialContent.Apply(broken, B("x"), [], Utf8));
    }

    // ---------------------------------------------------------------- git

    private async Task<string> Git(params string[] args)
    {
        var r = await GitService.Run(_root, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
        return Utf8.GetString(r.Output);
    }

    private async Task InitAsync(string autocrlf = "false")
    {
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.email", "test@example.invalid");
        await Git("config", "user.name", "Test");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", autocrlf);
    }

    private void Write(string name, string text) => File.WriteAllBytes(Path.Combine(_root, name), B(text));

    private async Task CommitAsync(string name, string text)
    {
        Write(name, text);
        await Git("add", "--", name);
        await Git("commit", "-q", "-m", "x");
    }

    private Task<PartialOutcome> StageLines(string name, string index, string file, params int[] right) =>
        GitService.StagePartAsync(_root, name, index, file, PartialContent.Edits(LineDiff.Compute(index, file), _ => false, right.Contains, toLeft: true));

    private async Task<GitEntry?> Entry(string name) => (await GitService.StatusAsync(_root))!.Entries.FirstOrDefault(e => e.RelativePath == name);

    private const string Old = "first = 1\nmiddle\nlast = 1\n", New = "first = 2\nmiddle\nlast = 2\n", Half = "first = 2\nmiddle\nlast = 1\n";

    [Fact]
    public async Task APart_IsCommitted_AndTheRestStaysInTheFile()
    {
        if (!GitService.IsAvailable) return;
        await InitAsync();
        const string name = "zażółć [1], x.txt"; // brackets, a comma, a space
        await CommitAsync(name, Old);
        Write(name, New);
        Assert.Equal(PartialOutcome.Done, await StageLines(name, Old, New, 0));
        Assert.Equal(Half, await Git("show", ":" + name));
        Assert.Equal(('M', 'M'), ((await Entry(name))!.Index, (await Entry(name))!.WorkTree));
        await Git("commit", "-q", "-m", "half");
        Assert.Equal(Half, await Git("show", "HEAD:" + name));
        Assert.Equal(New, File.ReadAllText(Path.Combine(_root, name)));
        // The rest: the file is then staged whole.
        Assert.Equal(PartialOutcome.Done, await StageLines(name, Half, New, 2));
        Assert.Equal(('M', ' '), ((await Entry(name))!.Index, (await Entry(name))!.WorkTree));
    }

    [Fact]
    public async Task APart_IsTakenBackFromTheIndex_AndTheLastPartLeavesNothingStaged()
    {
        if (!GitService.IsAvailable) return;
        await InitAsync();
        await CommitAsync("a.txt", Old);
        Write("a.txt", New);
        await Git("add", "a.txt");
        Task<PartialOutcome> Unstage(string index, int line) => GitService.UnstagePartAsync(_root, "a.txt", "a.txt", Old, index,
            PartialContent.Edits(LineDiff.Compute(Old, index), _ => false, l => l == line, toLeft: false));
        Assert.Equal(PartialOutcome.Done, await Unstage(New, 2));
        Assert.Equal(Half, await Git("show", ":a.txt"));
        Assert.Equal(PartialOutcome.Done, await Unstage(Half, 0));
        Assert.Equal((' ', 'M'), ((await Entry("a.txt"))!.Index, (await Entry("a.txt"))!.WorkTree));
        Assert.Equal(New, File.ReadAllText(Path.Combine(_root, "a.txt")));
    }

    [Fact]
    public async Task ANewFile_CanBeStagedInPart_AndUnstagedWhole()
    {
        if (!GitService.IsAvailable) return;
        await InitAsync();
        await CommitAsync("other.txt", "x\n");
        Write("new.txt", "a\nb\nc\n");
        Assert.Equal(PartialOutcome.Done, await StageLines("new.txt", "", "a\nb\nc\n", 1));
        Assert.Equal(('A', 'M'), ((await Entry("new.txt"))!.Index, (await Entry("new.txt"))!.WorkTree));
        string index = await Git("show", ":new.txt");
        Assert.Equal("b\n", index);
        Assert.Equal(PartialOutcome.Done, await GitService.UnstagePartAsync(_root, "new.txt", "new.txt", "", index,
            PartialContent.Edits(LineDiff.Compute("", index), _ => true, _ => true, toLeft: false)));
        Assert.True((await Entry("new.txt"))!.IsUntracked);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task WindowsLineEndings_GoToTheIndexAsGitStoresThem(string autocrlf)
    {
        if (!GitService.IsAvailable) return;
        await InitAsync(autocrlf);
        string Crlf(string s) => s.Replace("\n", "\r\n");
        await CommitAsync("a.txt", Crlf(Old));
        Write("a.txt", Crlf(New));
        Assert.Equal(PartialOutcome.Done, await StageLines("a.txt", Old, New, 0));
        Assert.Equal(autocrlf == "true" ? Half : Crlf(Half), await Git("show", ":a.txt"));
        Assert.Equal(PartialOutcome.Done, await StageLines("a.txt", Half, New, 2));
        Assert.Equal(' ', (await Entry("a.txt"))!.WorkTree);
    }

    [Fact]
    public async Task AStaleComparison_StagesNothing()
    {
        if (!GitService.IsAvailable) return;
        await InitAsync();
        await CommitAsync("a.txt", Old);
        Write("a.txt", New + "more\n");
        Assert.Equal(PartialOutcome.Changed, await StageLines("a.txt", Old, New, 0)); // the file changed
        Write("a.txt", New);
        Assert.Equal(PartialOutcome.Changed, await StageLines("a.txt", Half, New, 2)); // the index is another one
        Assert.Equal(' ', (await Entry("a.txt"))!.Index);
    }

    [Fact]
    public async Task AFileGitStoresThroughAFilter_IsNotStagedInPart()
    {
        if (!GitService.IsAvailable) return;
        await InitAsync();
        await CommitAsync(".gitattributes", "a.txt ident\n");
        await CommitAsync("a.txt", Old);
        string file = New + "$Id: 0123 $\n";
        Write("a.txt", file);
        Assert.Equal(PartialOutcome.Unsupported, await StageLines("a.txt", Old, file, 0));
        Assert.Equal(' ', (await Entry("a.txt"))!.Index);
    }
}

public class CloneAddressTests
{
    [Theory]
    [InlineData("https://github.com/a/repo.git", "repo", true)]
    [InlineData("git clone https://github.com/a/repo", "repo", true)]
    [InlineData(" git@host.example:group/repo.git ", "repo", true)]
    [InlineData("ssh://git@host/x/repo.git/", "repo", true)]
    [InlineData("\"C:\\Work\\my repo\"", "my repo", false)]
    [InlineData("https://example.com/page", "page", false)]
    [InlineData("just some copied text", "just some copied text", false)]
    [InlineData("", null, false)]
    [InlineData("..", null, false)]
    public void TheFolder_IsNamedAsGitNamesIt_AndOnlyARepositorysAddressIsOffered(string text, string? name, bool offered)
    {
        Assert.Equal(name, GitService.CloneName(text));
        Assert.Equal(offered, GitService.LooksLikeRepositoryAddress(text));
    }

    [Theory]
    [InlineData("my copy", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("name.", false)]
    public void AFolderName_IsOneFolder(string name, bool valid) => Assert.Equal(valid, GitService.IsFolderName(name));

    [Fact]
    public async Task ARepositoryThatIsNotThere_GivesGitsMessage_NotBranches()
    {
        if (!GitService.IsAvailable) return;
        var (branches, main, error) = await GitService.RemoteBranchesAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Assert.Empty(branches);
        Assert.Null(main);
        Assert.NotEmpty(error!);
    }
}
