using System.Diagnostics;
using System.Text;
using EelDitor.Core.Search;
using EelDitor.Core.Text;

namespace EelDitor.Core.Tests;

/// <summary>Search over special characters, Unicode, every line break, long lines, large texts and files in other encodings.</summary>
public class SearchEdgeCaseTests
{
    private static List<string> Found(string text, SearchOptions options) =>
        TextSearch.FindAll(text, options).Select(h => text.Substring(h.Offset, h.Length)).ToList();

    private static List<int> Offsets(string text, SearchOptions options) => TextSearch.FindAll(text, options).Select(h => h.Offset).ToList();

    [Theory]
    [InlineData(".")]
    [InlineData("*")]
    [InlineData("(x)")]
    [InlineData("[y]")]
    [InlineData("{2}")]
    [InlineData("^$")]
    [InlineData("|")]
    [InlineData("\\")]
    [InlineData("+?")]
    [InlineData("#")]
    [InlineData("a b")]
    public void NormalMode_FindsRegexCharactersAsThemselves(string pattern)
    {
        const string text = "a.b*c (x) [y] {2} ^$ | \\ +? # a b";
        Assert.Equal([pattern], Found(text, new SearchOptions(pattern)));
        Assert.Equal([pattern], Found(text, new SearchOptions(pattern, MatchCase: true)));
    }

    [Fact]
    public void ExtendedMode_ReadsItsEscapes_AndLeavesOthersAsWritten()
    {
        static SearchOptions X(string p) => new(p, Mode: SearchMode.Extended);
        const string text = "a\tb A ą \\n \\q \0end";
        Assert.Equal(["a\tb"], Found(text, X(@"a\tb")));
        Assert.Equal(["A"], Found(text, X(@"\x41") with { MatchCase = true }));
        Assert.Equal(["ą"], Found(text, X(@"\u0105")));
        Assert.Equal(["\\n"], Found(text, X(@"\\n")));         // an escaped backslash, then a letter
        Assert.Equal(["\\q"], Found(text, X(@"\q")));          // not an escape: as written
        Assert.Equal(["\0"], Found(text, X(@"\0")));
        Assert.Equal(["\\"], Found("x\\", X("\\")));            // a lone backslash at the end
        Assert.Single(Found("x\\x4", X(@"\x4")));               // too short for \xNN: as written
        // Replacements: escapes in Extended, "$" always literal outside Regex mode.
        Assert.Equal("a\t$1\tb", TextSearch.ReplaceAll("a b", X(" "), @"\t$1\t").Text);
        Assert.Equal("a\nb", TextSearch.ReplaceAll("a b", new SearchOptions(" ", Mode: SearchMode.Regex), @"\n").Text);
        Assert.Equal("a$b", TextSearch.ReplaceAll("a b", new SearchOptions(" ", Mode: SearchMode.Regex), "$$").Text);
    }

    [Fact]
    public void WithoutMatchCase_PolishAndOtherLettersMatchTheirCapitals()
    {
        const string text = "Żółw ŻÓŁW żółw Ελλάδα ΕΛΛΆΔΑ Привет ПРИВЕТ";
        Assert.Equal(3, Found(text, new SearchOptions("żółw")).Count);
        Assert.Equal(["żółw"], Found(text, new SearchOptions("żółw", MatchCase: true)));
        Assert.Equal(2, Found(text, new SearchOptions("ελλάδα")).Count);
        Assert.Equal(2, Found(text, new SearchOptions("привет")).Count);
        Assert.Equal(["ŻÓŁW"], Found(text, new SearchOptions("ŻÓŁW", MatchCase: true)));
    }

    [Fact]
    public void WholeWord_KnowsLettersOfEveryAlphabet_AndDigits()
    {
        Assert.Equal([7], Offsets("żółwik żółw", new SearchOptions("żółw", WholeWord: true)));
        Assert.Equal([12], Offsets("приветствие привет", new SearchOptions("привет", WholeWord: true)));
        Assert.Equal([3], Offsets("10 1 a1", new SearchOptions("1", WholeWord: true)));
        Assert.Empty(Offsets("x_cat", new SearchOptions("cat", WholeWord: true)));
        Assert.Equal([2], Offsets("a-cat-b", new SearchOptions("cat", WholeWord: true)));
    }

    [Fact]
    public void WholeWord_WithPunctuationAtTheEdge_FindsItBesideAWord()
    {
        // "inc=" as a whole word was never found in "inc=5": the check after the "=" wanted no letter or digit there,
        // as if "=" were the end of a word. Only the edges that are letters or digits are word edges (as in VS Code and
        // Notepad++): "inc=" is found in "inc=5", not in "xinc=5".
        var word = new SearchOptions("inc=", WholeWord: true);
        Assert.Equal([2, 16], Offsets("a inc=5 xinc=3 (inc=\"7\")", word));
        Assert.Equal([3], Offsets("inc=5", new SearchOptions("=5", WholeWord: true)));
        Assert.Empty(Offsets("inc=5x", new SearchOptions("=5", WholeWord: true)));
        Assert.Equal([1], Offsets("a(b)c", new SearchOptions("(b)", WholeWord: true)));
        Assert.Equal([0, 3], Offsets("==a==", new SearchOptions("==", WholeWord: true)));
        // The same in Extended and Regex mode, and backward.
        Assert.Equal([2], Offsets("a inc=5 xinc=3", word with { Mode = SearchMode.Extended }));
        Assert.Equal([2], Offsets("a inc=5 xinc=3", new SearchOptions(@"inc=\d", WholeWord: true, Mode: SearchMode.Regex)));
        Assert.Equal(2, TextSearch.FindNext("a inc=5 xinc=3", word, 14, forward: false)!.Index);
        // A word still is not found inside a longer one.
        Assert.Equal([5], Offsets("cats cat", new SearchOptions("cat", WholeWord: true)));
    }

    [Fact]
    public void CharactersOutsideTheBasicPlane_AreFoundWhole_WithTheirColumns()
    {
        const string text = "a😀b 😀\n𝔸x";
        var hits = TextSearch.FindAll(text, new SearchOptions("😀"));
        Assert.Equal([(1, 2, 2), (1, 6, 2)], hits.Select(h => (h.Line, h.Column, h.Length)));
        var math = Assert.Single(TextSearch.FindAll(text, new SearchOptions("x")));
        Assert.Equal((2, 3), (math.Line, math.Column));
        Assert.Equal(["😀b"], Found(text, new SearchOptions("😀B")));
        Assert.Equal("a🙂b 🙂\n𝔸x", TextSearch.ReplaceAll(text, new SearchOptions("😀"), "🙂").Text);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void HitsKnowTheirLineAndColumn_WithEveryLineBreak(string eol)
    {
        string text = $"one{eol}{eol}two x{eol}x{eol}last x";
        var hits = TextSearch.FindAll(text, new SearchOptions("x"));
        Assert.Equal([(3, 5, "two x"), (4, 1, "x"), (5, 6, "last x")], hits.Select(h => (h.Line, h.Column, h.LineText)));
        // A match over a line break: on the line it starts on, its preview ends with the line.
        var over = Assert.Single(TextSearch.FindAll(text, new SearchOptions($"x{eol}x", Mode: SearchMode.Normal)));
        Assert.Equal((3, 5, "two x", 4, 1), (over.Line, over.Column, over.LineText, over.LineMatchStart, over.LineMatchLength));
    }

    [Fact]
    public void MixedLineBreaks_CountAsTheEditorCountsThem()
    {
        const string text = "a\rb\r\nc\nd\n\re x";
        var hit = Assert.Single(TextSearch.FindAll(text, new SearchOptions("x")));
        Assert.Equal((6, 3), (hit.Line, hit.Column));
    }

    [Fact]
    public void AMatchInALongLine_IsPreviewedWithTheTextAroundIt()
    {
        string line = new string('a', 50_000) + "\tNEEDLE\t" + new string('b', 50_000);
        string text = "first\n" + line + "\nlast";
        var hit = Assert.Single(TextSearch.FindAll(text, new SearchOptions("needle")));
        Assert.Equal((2, 50_002), (hit.Line, hit.Column));
        Assert.InRange(hit.LineText.Length, 1, 300);
        Assert.Equal("NEEDLE", hit.LineText.Substring(hit.LineMatchStart, hit.LineMatchLength));
        Assert.Equal(' ', hit.LineText[hit.LineMatchStart - 1]); // tabs are shown as spaces, in the same places

        // At the very start and at the very end of the long line.
        var start = Assert.Single(TextSearch.FindAll("Q" + new string('a', 10_000), new SearchOptions("q")));
        Assert.Equal((0, 1), (start.LineMatchStart, start.LineMatchLength));
        var end = Assert.Single(TextSearch.FindAll(new string('a', 10_000) + "Q", new SearchOptions("q")));
        Assert.Equal("Q", end.LineText.Substring(end.LineMatchStart, end.LineMatchLength));
        // A match longer than the preview is cut at its end.
        var longMatch = TextSearch.FindAll(new string('z', 5_000), new SearchOptions(new string('z', 1_000)))[0];
        Assert.Equal(300, longMatch.LineMatchLength);
    }

    [Fact]
    public void ManyHits_StopAtTheLimit_AndALargeTextIsSearchedQuickly()
    {
        Assert.Equal(TextSearch.MaxHitsPerFile, TextSearch.FindAll(new string('a', 30_000), new SearchOptions("a")).Count);

        // About 40 MB of text, one match near its end: found forward, backward and by wrapping around.
        var sb = new StringBuilder();
        const string module = "<Module Name=\"mod\" inc=\"1\" path=\"C:\\x\\y.dll\"/>\r\n";
        while (sb.Length < 40_000_000) sb.Append(module);
        sb.Append("x ");
        int at = sb.Length;
        sb.Append("Żółw y\r\n").Append(module).Append(module);
        string text = sb.ToString();
        var clock = Stopwatch.StartNew();
        Assert.Equal(at, TextSearch.FindNext(text, new SearchOptions("żółw"), 0, forward: true)!.Index);
        Assert.Equal(at, TextSearch.FindNext(text, new SearchOptions("żółw"), text.Length, forward: false)!.Index);
        Assert.Equal(at, TextSearch.FindNext(text, new SearchOptions("żółw", WholeWord: true), at + 1, forward: true)!.Index);
        Assert.Single(TextSearch.FindAll(text, new SearchOptions("ŻÓŁW")));
        Assert.Equal(TextSearch.MaxHitsPerFile, TextSearch.FindAll(text, new SearchOptions("inc=", WholeWord: true)).Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void EmptyAndInvalidPatterns_FindNothing_OrSayWhy()
    {
        Assert.Empty(TextSearch.FindAll("abc", new SearchOptions("")));
        Assert.Null(TextSearch.FindNext("abc", new SearchOptions(""), 0, forward: true));
        Assert.Equal(("abc", 0), TextSearch.ReplaceAll("abc", new SearchOptions(""), "x"));
        Assert.Empty(TextSearch.FindAll("", new SearchOptions("a")));
        Assert.ThrowsAny<ArgumentException>(() => new SearchOptions("a(", Mode: SearchMode.Regex).ToRegex());
        Assert.Single(TextSearch.FindAll("a(", new SearchOptions("a(")));
    }

    [Fact]
    public async Task FilesInOtherEncodings_AreSearchedAsText_AndBinaryFilesAreLeftOut()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cp-search-enc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        TextEncoding.EnsureInitialized();
        try
        {
            const string words = "Zażółć gęślą jaźń, żółw i źrebię.\r\nDruga linia z żółwiem.\r\n";
            File.WriteAllText(Path.Combine(dir, "utf8.txt"), words, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "utf8bom.txt"), words, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, "utf16.txt"), words, Encoding.Unicode);
            File.WriteAllText(Path.Combine(dir, "utf16be.txt"), words, Encoding.BigEndianUnicode);
            File.WriteAllBytes(Path.Combine(dir, "cp1250.txt"), Encoding.GetEncoding(1250).GetBytes(string.Concat(Enumerable.Repeat(words, 20))));
            File.WriteAllBytes(Path.Combine(dir, "image.bin"), [.. Encoding.UTF8.GetBytes("żółw"), 0, 1, 2, 0, 3]);
            // A file of one long line, with the word far into it.
            File.WriteAllText(Path.Combine(dir, "long.json"), "{\"a\":\"" + new string('x', 2_000_000) + " żółw\"}");

            var hits = new List<SearchHit>();
            var (files, count, _, _) = await FileSearch.SearchAsync(new FileSearchOptions(dir), new SearchOptions("ŻÓŁW", WholeWord: true),
                _ => null, found => { lock (hits) hits.AddRange(found); }, CancellationToken.None);
            Assert.Equal(7, files);
            var byFile = hits.GroupBy(h => Path.GetFileName(h.FilePath!)).ToDictionary(g => g.Key, g => g.ToList());
            Assert.Equal(["cp1250.txt", "long.json", "utf16.txt", "utf16be.txt", "utf8.txt", "utf8bom.txt"], byFile.Keys.Order());
            Assert.All(new[] { "utf8.txt", "utf8bom.txt", "utf16.txt", "utf16be.txt" }, f => Assert.Equal((1, 20), (byFile[f].Single().Line, byFile[f].Single().Column)));
            Assert.Equal(20, byFile["cp1250.txt"].Count);
            Assert.Equal("żółw", byFile["long.json"].Single().LineText.Substring(byFile["long.json"].Single().LineMatchStart, 4));
            Assert.Equal(25, count);

            // "żółwiem" is not the whole word, but without Whole word it is found too.
            hits.Clear();
            await FileSearch.SearchAsync(new FileSearchOptions(dir, "utf8.txt"), new SearchOptions("żółw"),
                _ => null, found => { lock (hits) hits.AddRange(found); }, CancellationToken.None);
            Assert.Equal([1, 2], hits.Select(h => h.Line));

            // An open file is searched as it is in the editor, not as it is on disk.
            hits.Clear();
            string utf8 = Path.Combine(dir, "utf8.txt");
            await FileSearch.SearchAsync(new FileSearchOptions(dir, "*.txt"), new SearchOptions("żółw", WholeWord: true),
                p => p == utf8 ? "nic\nnic" : null, found => { lock (hits) hits.AddRange(found); }, CancellationToken.None);
            Assert.DoesNotContain(hits, h => h.FilePath == utf8);
        }
        finally { Directory.Delete(dir, true); }
    }
}
