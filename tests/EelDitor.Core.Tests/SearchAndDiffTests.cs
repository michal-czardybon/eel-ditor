using EelDitor.Core.Diff;
using EelDitor.Core.Search;

namespace EelDitor.Core.Tests;

public class SearchTests
{
    [Fact]
    public void WholeWordAndCase()
    {
        const string text = "cat Cat category cat_x cat";
        Assert.Equal(5, TextSearch.FindAll(text, new SearchOptions("cat")).Count);
        Assert.Equal(3, TextSearch.FindAll(text, new SearchOptions("cat", WholeWord: true)).Count);
        Assert.Equal(2, TextSearch.FindAll(text, new SearchOptions("cat", MatchCase: true, WholeWord: true)).Count);
    }

    [Fact]
    public void ExtendedModeMatchesLineBreaks()
    {
        var hits = TextSearch.FindAll("a\r\nb", new SearchOptions(@"a\r\nb", Mode: SearchMode.Extended));
        Assert.Single(hits);
    }

    [Fact]
    public void RegexReplaceWithGroups()
    {
        var (text, count) = TextSearch.ReplaceAll("x=1, y=2", new SearchOptions(@"(\w)=(\d)", Mode: SearchMode.Regex), "$2:$1");
        Assert.Equal("1:x, 2:y", text);
        Assert.Equal(2, count);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void RegexLineAnchorsAndDot_KnowEveryLineBreak(string eol)
    {
        string text = $"one;{eol}two{eol}three;";
        static SearchOptions R(string p) => new(p, Mode: SearchMode.Regex);
        Assert.Equal(2, TextSearch.FindAll(text, R(";$")).Count);
        Assert.Equal(["one;", "two", "three;"], TextSearch.FindAll(text, R("^.*$")).Select(h => text.Substring(h.Offset, h.Length)));
        Assert.Equal(3, TextSearch.FindAll(text, R("^t|^o")).Count);
        // Adding at the line ends, or wrapping each line, keeps the line breaks whole.
        Assert.Equal($"one;!{eol}two!{eol}three;!", TextSearch.ReplaceAll(text, R("$"), "!").Text);
        Assert.Equal($"[one;]{eol}[two]{eol}[three;]", TextSearch.ReplaceAll(text, R("^(.+)"), "[$1]").Text);
        Assert.Equal($"one{eol}two{eol}three", TextSearch.ReplaceAll(text, R(";$"), "").Text);
    }

    [Fact]
    public void RegexEscapesClassesAndSingleLine_AreLeftAsWritten()
    {
        static SearchOptions R(string p) => new(p, Mode: SearchMode.Regex);
        Assert.Single(TextSearch.FindAll("cost $5.", R(@"\$5\.")));
        Assert.Single(TextSearch.FindAll("a$b", R("[$]")));
        Assert.Equal(3, TextSearch.FindAll("^.]x", R("[]^.]")).Count);
        Assert.Equal("a\r\nb", TextSearch.FindAll("a\r\nb", R("(?s)a.*b")).Select(h => "a\r\nb".Substring(h.Offset, h.Length)).Single());
    }

    [Fact]
    public void NormalModeReplacementIsLiteral()
    {
        var (text, _) = TextSearch.ReplaceAll("price", new SearchOptions("price"), "$5");
        Assert.Equal("$5", text);
    }

    [Fact]
    public void FindNextWrapsAround()
    {
        var m = TextSearch.FindNext("abc abc", new SearchOptions("abc"), 5, forward: true);
        Assert.Equal(0, m!.Index);
        var back = TextSearch.FindNext("abc abc", new SearchOptions("abc"), 4, forward: false);
        Assert.Equal(0, back!.Index);
    }

    [Fact]
    public void BackwardSearch_SeesTheTextAfterTheCaret()
    {
        // A cut-out text ended at the caret: "foo" of "foobar" passed for a whole word, "$" matched mid-line.
        var word = new SearchOptions("foo", WholeWord: true, WrapAround: false);
        Assert.Null(TextSearch.FindNext("foobar foo", word, 3, forward: false));
        Assert.Equal(7, TextSearch.FindNext("foobar foo", word with { WrapAround = true }, 3, forward: false)!.Index);
        Assert.Null(TextSearch.FindNext("abc\ndef", new SearchOptions("$", Mode: SearchMode.Regex, WrapAround: false), 2, forward: false));
        Assert.Null(TextSearch.FindNext("abcd", new SearchOptions("b(?=d)", Mode: SearchMode.Regex, WrapAround: false), 2, forward: false));
        Assert.Equal(4, TextSearch.FindNext("ab\nab\n", new SearchOptions("b$", Mode: SearchMode.Regex), 6, forward: false)!.Index);
    }

    [Fact]
    public void EmptyMatches_AreLeftBehind_InBothDirections()
    {
        // "^" searched backward selected the same line start each time; "$" searched forward stayed at the text's end.
        const string text = "ab\ncd\nef";
        var start = new SearchOptions("^", Mode: SearchMode.Regex);
        var end = new SearchOptions("$", Mode: SearchMode.Regex);
        Assert.Equal([6, 3, 0, 6], Visit(start, text.Length, forward: false));
        Assert.Equal([2, 5, 8, 2], Visit(end, 0, forward: true));
        Assert.Equal([5, 2, 8, 5], Visit(end, text.Length, forward: false));
        // The only match is found again when the search wraps.
        Assert.Equal(0, TextSearch.FindNext("abc", start, 0, forward: true)!.Index);
        Assert.Equal(0, TextSearch.FindNext("abc", start, 0, forward: false)!.Index);
        Assert.Null(TextSearch.FindNext("abc", start with { WrapAround = false }, 0, forward: false));

        List<int> Visit(SearchOptions options, int from, bool forward)
        {
            var found = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                from = TextSearch.FindNext(text, options, from, forward)!.Index;
                found.Add(from);
            }
            return found;
        }
    }

    [Fact]
    public void SearchInARange_SeesTheTextAroundIt()
    {
        // A cut-out range began and ended at its edges: "foo" of "xfoo" passed for a whole word, "^" and "$" matched there.
        var word = new SearchOptions("foo", WholeWord: true);
        Assert.Equal([5], TextSearch.FindAll("xfoo foo", word, ranges: [(1, 8)]).Select(h => h.Offset));
        Assert.Empty(TextSearch.FindAll("foox foo", word, ranges: [(0, 3)]));
        Assert.Empty(TextSearch.FindAll("abcdef", new SearchOptions("^c", Mode: SearchMode.Regex), ranges: [(2, 6)]));
        Assert.Empty(TextSearch.FindAll("abcdef", new SearchOptions("d$", Mode: SearchMode.Regex), ranges: [(0, 4)]));
        Assert.Equal([3], TextSearch.FindAll("ab\nab", new SearchOptions("^a", Mode: SearchMode.Regex), ranges: [(1, 5)]).Select(h => h.Offset));

        Assert.Equal(5, TextSearch.FindNext("xfoo foo", word, 1, forward: true, [(1, 8)])!.Index);
        Assert.Equal(5, TextSearch.FindNext("xfoo foo", word, 8, forward: false, [(1, 8)])!.Index);
        Assert.Null(TextSearch.FindNext("xfoo foo", word, 1, forward: true, [(1, 4)]));

        Assert.Equal(("foo X", 1), TextSearch.ReplaceIn("xfoo foo", word, "X", 1, 8));
        Assert.Equal(("ab", 0), TextSearch.ReplaceIn("abc", new SearchOptions("b$", Mode: SearchMode.Regex), "X", 0, 2));
        Assert.Equal(("aX\naX", 2), TextSearch.ReplaceIn("ab\nab", new SearchOptions("b$", Mode: SearchMode.Regex), "X", 0, 5));
        Assert.Equal(("bc", 0), TextSearch.ReplaceIn("abcd", new SearchOptions("c", WholeWord: true), "X", 1, 3));
    }

    [Fact]
    public void SearchInSeveralRanges_FindsOnlyInsideThem_InOrder_AndWrapsAround()
    {
        // The lines of a block selection over "ya": "a" at 1, 4, 7, 10, of which 4 and 10 are in the block. The block's
        // surrounding range (3, 11) holds 7 too.
        const string text = "xa ya\nxa ya";
        (int, int)[] block = [(3, 5), (9, 11)];
        var a = new SearchOptions("a");
        Assert.Equal([4, 10], TextSearch.FindAll(text, a, ranges: block).Select(h => h.Offset));
        Assert.Equal(4, TextSearch.FindNext(text, a, 0, forward: true, block)!.Index);
        Assert.Equal(10, TextSearch.FindNext(text, a, 5, forward: true, block)!.Index);
        Assert.Equal(4, TextSearch.FindNext(text, a, 11, forward: true, block)!.Index); // wraps
        Assert.Null(TextSearch.FindNext(text, a with { WrapAround = false }, 11, forward: true, block));
        Assert.Equal(4, TextSearch.FindNext(text, a, 10, forward: false, block)!.Index);
        Assert.Equal(10, TextSearch.FindNext(text, a, 4, forward: false, block)!.Index); // wraps
    }

    [Fact]
    public void HitsReportLineAndColumn()
    {
        var h = Assert.Single(TextSearch.FindAll("one\r\ntwo\nthree", new SearchOptions("ree")));
        Assert.Equal((3, 3, "three"), (h.Line, h.Column, h.LineText));
    }

    [Fact]
    public async Task FileSearchHonoursFiltersAndExcludes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cp-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "a.cs"), "needle");
        File.WriteAllText(Path.Combine(dir, "sub", "b.cs"), "x\nneedle needle");
        File.WriteAllText(Path.Combine(dir, "c.txt"), "needle");
        File.WriteAllText(Path.Combine(dir, "bin", "d.cs"), "needle");
        File.WriteAllBytes(Path.Combine(dir, "e.cs"), [0x6E, 0, 0x65, 0x65, 0x64, 0x6C, 0x65]);
        try
        {
            var hits = new List<SearchHit>();
            var (files, count, _, _) = await FileSearch.SearchAsync(new FileSearchOptions(dir, "*.cs", "bin"), new SearchOptions("needle"),
                _ => null, found => { lock (hits) hits.AddRange(found); }, CancellationToken.None);
            Assert.Equal(3, count);
            Assert.Equal(3, files);
            Assert.DoesNotContain(hits, h => h.FilePath!.Contains("bin"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class DiffTests
{
    [Fact]
    public void DetectsInsertDeleteModify()
    {
        var d = LineDiff.Compute("a\nb\nc\nd", "a\nB\nc\nd\ne");
        Assert.Contains(d.Blocks, b => b.Kind == DiffKind.Modified && b.OldStart == 1 && b.NewStart == 1);
        Assert.Contains(d.Blocks, b => b.Kind == DiffKind.Inserted && b.NewStart == 4);
        Assert.NotEmpty(d.NewInline);
    }

    [Fact]
    public void IgnoresLineTerminatorDifferences()
    {
        Assert.True(LineDiff.Compute("a\r\nb", "a\nb").Identical);
    }

    [Fact]
    public void MapsLinesAcrossInsertedBlock()
    {
        var d = LineDiff.Compute("a\nb\nc", "a\nx\ny\nb\nc");
        Assert.Equal(1, d.MapNewToOld(3)); // b
        Assert.Equal(2, d.MapNewToOld(4)); // c
        Assert.Equal(4, d.MapOldToNew(2));
    }

    [Fact]
    public void CounterpartPairsModifiedLinesAndIsNullForInsertions()
    {
        var d = LineDiff.Compute("a\nb\nc\nd", "a\nB\nx\nc\nd\ne");
        Assert.Equal(0, d.Counterpart(0, fromNew: true));     // unchanged
        Assert.Equal(1, d.Counterpart(1, fromNew: true));     // B ↔ b
        Assert.Null(d.Counterpart(2, fromNew: true));         // x only on the right
        Assert.Equal(2, d.Counterpart(3, fromNew: true));     // c
        Assert.Null(d.Counterpart(5, fromNew: true));         // e appended
        Assert.Equal(1, d.Counterpart(1, fromNew: false));
        Assert.Equal(4, d.Counterpart(3, fromNew: false));    // d
        Assert.NotNull(d.BlockAt(2, fromNew: true));
        Assert.Null(d.BlockAt(0, fromNew: true));
    }

    [Fact]
    public void AChangedBlock_PairsSimilarLines_NotTheFirstWithTheFirst()
    {
        // A line inserted above two changed ones: by position, the comment was compared with "int a".
        var d = LineDiff.Compute("int a = 1;\nint b = 2;\nend", "// the counters\nint a = 10;\nint b = 20;\nend");
        var block = Assert.Single(d.Blocks);
        Assert.Equal(DiffKind.Modified, block.Kind);
        Assert.Null(d.Counterpart(0, fromNew: true));           // the comment: inserted
        Assert.False(d.IsPaired(0, fromNew: true));
        Assert.Equal(0, d.Counterpart(1, fromNew: true));       // int a ↔ int a
        Assert.Equal(1, d.Counterpart(2, fromNew: true));       // int b ↔ int b
        Assert.Equal(2, d.Counterpart(1, fromNew: false));
        Assert.DoesNotContain(d.NewInline, c => c.Line == 0);   // no character changes marked in an inserted line
        Assert.Equal([new InlineChange(1, 9, 1), new InlineChange(2, 9, 1)], d.NewInline);
        Assert.Equal(1, d.MapNewToOld(2));
    }

    [Fact]
    public void AChangedBlock_WithNothingAlike_StillPairsInOrder()
    {
        var d = LineDiff.Compute("x\nalpha\ny", "x\n12345\n67890\ny");
        Assert.Equal(1, d.Counterpart(1, fromNew: true));
        Assert.Null(d.Counterpart(2, fromNew: true));
    }

    [Fact]
    public void AnInsertedMethod_EndsWithItsOwnBlankLine()
    {
        // The plain diff may show "}", "", "h() {" inserted (the previous method's end): the same lines, misplaced.
        var d = LineDiff.Compute("f() {\n}\n\ng() {\n}\n", "f() {\n}\n\nh() {\n}\n\ng() {\n}\n");
        var block = Assert.Single(d.Blocks);
        Assert.Equal(DiffKind.Inserted, block.Kind);
        Assert.Equal((3, 3, 3), (block.NewStart, block.NewCount, block.OldStart));
    }

    [Fact]
    public void ADeletedBlock_StartsAfterABlankLine()
    {
        var d = LineDiff.Compute("a\n\nb\n\nc", "a\n\nc");
        var block = Assert.Single(d.Blocks);
        Assert.Equal(DiffKind.Deleted, block.Kind);
        Assert.Equal((2, 2), (block.OldStart, block.OldCount));  // "b", "" — not "", "b"
    }

    /// <summary>Was: the first blank line of a new file matched the empty text and cut its one change in two.</summary>
    [Theory]
    [InlineData("a\n\nb\n\nc\n", false)]
    [InlineData("a\r\n\r\nb\r\n", true)]
    [InlineData("\na\n", false)]
    public void LineDiff_AgainstAnEmptyText_IsOneChange(string text, bool ignoreWhitespace)
    {
        int lines = EelDitor.Core.Diff.LineDiff.SplitLines(text).Length - 1;
        var added = Assert.Single(EelDitor.Core.Diff.LineDiff.Compute("", text, ignoreWhitespace).Blocks);
        Assert.Equal((0, lines), (added.OldCount, added.NewCount));
        var removed = Assert.Single(EelDitor.Core.Diff.LineDiff.Compute(text, "", ignoreWhitespace).Blocks);
        Assert.Equal((lines, 0), (removed.OldCount, removed.NewCount));
    }
}
