using EelDitor.Core.Files;
using EelDitor.Core.Git;

namespace EelDitor.Core.Tests;

public class FolderComparisonTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Write(string dir, string name, string text) => Write(dir, name, System.Text.Encoding.UTF8.GetBytes(text));

    private static void Write(string dir, string name, byte[] bytes)
    {
        string path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static async Task<Dictionary<string, ComparedState>> Compare(string left, string right, FolderCompareOptions? options = null) =>
        (await FolderComparison.CompareAsync(left, right, options ?? new())).Files.ToDictionary(f => f.RelativePath, f => f.State);

    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, r.Error);
    }

    [Fact]
    public async Task FilesAreComparedByContent_InSubfoldersToo()
    {
        string a = NewDir(), b = NewDir();
        foreach (string dir in new[] { a, b }) { Write(dir, "same.txt", "one\n"); Write(dir, "deep/er/same.txt", "x"); }
        File.SetLastWriteTimeUtc(Path.Combine(b, "same.txt"), new DateTime(2001, 1, 1)); // dates do not matter
        Write(a, "deep/other.txt", "12345"); Write(b, "deep/other.txt", "12x45");        // nor does the same size
        Write(a, "left.txt", "l"); Write(b, "new/right.txt", "r");
        Write(a, "eol.txt", "one\ntwo\n"); Write(b, "eol.txt", "one\r\ntwo\r\n");
        Write(a, "bom.txt", "one"); Write(b, "bom.txt", [0xEF, 0xBB, 0xBF, .. "one"u8]);
        Write(a, ".git/config", "a"); Write(b, ".vs/state", "b");

        var found = await Compare(a, b, new(SkipIgnored: false));
        Assert.Equal(new Dictionary<string, ComparedState>
        {
            ["same.txt"] = ComparedState.Same, ["deep/er/same.txt"] = ComparedState.Same, ["deep/other.txt"] = ComparedState.Different,
            ["left.txt"] = ComparedState.OnlyLeft, ["new/right.txt"] = ComparedState.OnlyRight,
            ["eol.txt"] = ComparedState.FormatOnly, ["bom.txt"] = ComparedState.FormatOnly,
        }.OrderBy(p => p.Key), found.OrderBy(p => p.Key));
    }

    [Fact]
    public async Task Options_Whitespace_AndBinaryFiles()
    {
        string a = NewDir(), b = NewDir();
        Write(a, "indent.cs", "a {\n\tb;\n}\n"); Write(b, "indent.cs", "a {\n    b;\n}\n");
        Write(a, "line.cs", "a\nb\n"); Write(b, "line.cs", "a\n\nb\n"); // a line more is a difference, as in the comparison of the file
        Write(a, "pic.bin", [1, 0, 2, 0, 3]); Write(b, "pic.bin", [1, 0, 2, 0, 4]);
        Write(b, "only.bin", [1, 0, 2, 0, 4]);

        var all = await Compare(a, b);
        Assert.Equal(ComparedState.Different, all["indent.cs"]);
        Assert.Equal(ComparedState.Different, all["pic.bin"]);
        var narrowed = await Compare(a, b, new(SkipBinary: true, IgnoreWhitespace: true));
        Assert.Equal(["indent.cs", "line.cs"], narrowed.Keys.Order());
        Assert.Equal(ComparedState.Same, narrowed["indent.cs"]);
        Assert.Equal(ComparedState.Different, narrowed["line.cs"]);

        Assert.Equal(4, FolderComparison.FirstDifference(Path.Combine(a, "pic.bin"), Path.Combine(b, "pic.bin")));
        Assert.Null(FolderComparison.FirstDifference(Path.Combine(b, "pic.bin"), Path.Combine(b, "only.bin")));
    }

    [Fact]
    public void FirstDifference_IsFoundPastTheFirstBuffer_AndAtTheEndOfTheShorterFile()
    {
        string dir = NewDir();
        var bytes = new byte[300_000];
        Write(dir, "a", bytes);
        Write(dir, "b", bytes[..299_990]);
        bytes[200_001] = 7;
        Write(dir, "c", bytes);
        Assert.Equal(299_990, FolderComparison.FirstDifference(Path.Combine(dir, "a"), Path.Combine(dir, "b")));
        Assert.Equal(200_001, FolderComparison.FirstDifference(Path.Combine(dir, "a"), Path.Combine(dir, "c")));
    }

    /// <summary>A copy outside git is judged by the rules of the repository: its bin and obj would all be "only on the right".</summary>
    [Fact]
    public async Task IgnoredFiles_AreLeftOutOnBothSides_WhenOneIsInARepository()
    {
        string a = NewDir(), b = NewDir();
        await Git(a, "init", "-q");
        Write(a, ".gitignore", "bin/\n*.log\n");
        Write(a, "bin/a.dll", "1"); Write(a, "code.cs", "1"); Write(a, "żółć.cs", "1"); Write(a, "kept.log", "1");
        await Git(a, "add", "-f", "kept.log");
        Write(b, ".gitignore", "bin/\n*.log\n");
        Write(b, "bin/b.dll", "1"); Write(b, "sub/bin/c.dll", "1"); Write(b, "sub/x.log", "1"); Write(b, "code.cs", "2"); Write(b, "żółć.cs", "1");
        // Ignored there, but tracked here: it is there all the same.
        Write(b, "kept.log", "1");

        foreach (bool swapped in new[] { false, true })
        {
            var found = swapped ? await Compare(b, a) : await Compare(a, b);
            Assert.Equal(new[] { ".gitignore", "code.cs", "kept.log", "żółć.cs" }.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(ComparedState.Same, found["kept.log"]);
            Assert.Equal(ComparedState.Different, found["code.cs"]);
        }
        Assert.Contains("bin/a.dll", (await Compare(a, b, new(SkipIgnored: false))).Keys);
    }

    /// <summary>Two folders that the repository around them ignores (two releases in "artifacts"): git lists nothing there.</summary>
    [Fact]
    public async Task IgnoredFoldersThemselves_AreCompared_AndRepositoriesInsideToo()
    {
        string root = NewDir();
        await Git(root, "init", "-q");
        Write(root, ".gitignore", "out/\n");
        Write(root, "out/1/a.txt", "1"); Write(root, "out/2/a.txt", "2");
        Assert.Equal(ComparedState.Different, (await Compare(Path.Combine(root, "out", "1"), Path.Combine(root, "out", "2")))["a.txt"]);

        // Of a repository inside the folder git names only the folder.
        string a = NewDir(), b = NewDir();
        foreach (string dir in new[] { a, b })
        {
            await Git(dir, "init", "-q");
            Write(dir, "inner/x.txt", dir);
            await Git(Path.Combine(dir, "inner"), "init", "-q");
        }
        Assert.Equal(ComparedState.Different, (await Compare(a, b))["inner/x.txt"]);
    }

    [Fact]
    public async Task OneFileIsComparedAgain_AndTheSidesSwapped()
    {
        string a = NewDir(), b = NewDir();
        Write(a, "d/x.txt", "1"); Write(b, "d/x.txt", "2"); Write(a, "left.txt", "1");
        var result = (await FolderComparison.CompareAsync(a, b, new())).Swapped();
        Assert.Equal(ComparedState.OnlyRight, result.Files.Single(f => f.RelativePath == "left.txt").State);
        Assert.Equal(Path.Combine(a, "left.txt"), result.Files.Single(f => f.RelativePath == "left.txt").Right);
        Write(b, "d/x.txt", "1");
        Assert.Equal(ComparedState.Same, FolderComparison.CompareAgain(a, b, "d/x.txt", new())!.State);
        File.Delete(Path.Combine(a, "left.txt"));
        Assert.Null(FolderComparison.CompareAgain(a, b, "left.txt", new()));
    }

    [Fact]
    public async Task NewestFile_IsOfTheComparedFiles()
    {
        string a = NewDir();
        await Git(a, "init", "-q");
        Write(a, ".gitignore", "bin/\n"); Write(a, "x/old.txt", "1"); Write(a, "bin/new.dll", "1");
        var old = new DateTime(2020, 5, 1, 12, 0, 0);
        File.SetLastWriteTime(Path.Combine(a, ".gitignore"), old.AddDays(-1));
        File.SetLastWriteTime(Path.Combine(a, "x", "old.txt"), old);
        Assert.Equal(old, await FolderComparison.NewestFileAsync(a, skipIgnored: true));
        Assert.True(await FolderComparison.NewestFileAsync(a, skipIgnored: false) > old);
        Assert.Null(await FolderComparison.NewestFileAsync(NewDir(), skipIgnored: true));
    }
}
