using EelDitor.Core.Search;

namespace EelDitor.Core.Tests;

/// <summary>Which files a search in a folder reads, and what one bad file does to it; random texts against a plain search.</summary>
public class SearchInFilesTests
{
    private static string Folder(params (string Name, string Text)[] files)
    {
        string dir = Path.Combine(Path.GetTempPath(), "eel-search-" + Guid.NewGuid().ToString("N"));
        foreach (var (name, text) in files)
        {
            string path = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return dir;
    }

    private static List<string> Names(FileSearchOptions options) =>
        FileSearch.EnumerateFiles(options, CancellationToken.None).Select(f => Path.GetFileName(f)).Order().ToList();

    private static async Task<List<string>> Found(string dir, SearchOptions options)
    {
        var found = new List<string>();
        await FileSearch.SearchAsync(new FileSearchOptions(dir), options, _ => null,
            hits => { lock (found) found.Add(Path.GetFileName(hits[0].FilePath!)); }, CancellationToken.None);
        found.Sort();
        return found;
    }

    [Fact]
    public void AllFilesAmongTheFilters_MeansAllFiles()
    {
        string dir = Folder(("a.cs", ""), ("b.txt", ""), ("noext", ""));
        Assert.Equal(["a.cs"], Names(new(dir, "*.cs")));
        Assert.Equal(["a.cs", "b.txt", "noext"], Names(new(dir, "*.*")));
        Assert.Equal(["a.cs", "b.txt", "noext"], Names(new(dir, "*.cs;*.*")));
        Assert.Equal(["a.cs", "b.txt", "noext"], Names(new(dir, "")));
    }

    [Fact]
    public void ExcludedNames_AreSeparatedAsTheFiltersAre()
    {
        string dir = Folder(("a.cs", ""), ("bin/b.cs", ""), ("obj/c.cs", ""));
        Assert.Equal(["a.cs"], Names(new(dir, Exclude: "bin;obj")));
        Assert.Equal(["a.cs"], Names(new(dir, Exclude: "bin, obj")));
    }

    [Fact]
    public async Task AFileAnotherProgramIsWriting_IsSearched()
    {
        string dir = Folder(("app.log", "needle"), ("other.txt", "needle"));
        using var writer = new FileStream(Path.Combine(dir, "app.log"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Assert.Equal(["app.log", "other.txt"], await Found(dir, new("needle")));
    }

    [Fact]
    public async Task ARegexTimeoutInOneFile_DoesNotEndTheSearchOfTheOthers()
    {
        string dir = Folder(("a.txt", "aaaa"), ("slow.txt", new string('a', 60) + "!"), ("z.txt", "aaaa"));
        Assert.Equal(["a.txt", "z.txt"], await Found(dir, new("^(a+)+$", Mode: SearchMode.Regex)));
    }

    [Fact]
    public async Task ASearch_StopsAtItsLimit_AndSaysSo()
    {
        string dir = Folder([.. Enumerable.Range(0, 30).Select(i => ($"f{i}.txt", new string('e', 1000)))]);
        int listed = 0;
        var outcome = await FileSearch.SearchAsync(new(dir), new("e"), _ => null, hits => Interlocked.Add(ref listed, hits.Count), CancellationToken.None);
        Assert.Equal((FileSearch.MaxHits, FileSearch.MaxHits, true), (listed, outcome.Hits, outcome.Limited));
        outcome = await FileSearch.SearchAsync(new(dir, "f1.txt"), new("e"), _ => null, _ => { }, CancellationToken.None);
        Assert.Equal(new FileSearchOutcome(1, 1000, 0, false), outcome);
    }

    [Fact]
    public void Bytes_AreSearchedForTheText_InUtf8()
    {
        byte[] bytes = [0, 0xFF, .. "Żółw zolw ZOLW"u8, 0];
        Assert.Equal([(10, 4), (15, 4)], TextSearch.FindAllBytes(bytes, new("zolw")).Select(h => (h.Offset, h.Length)));
        Assert.Equal([(10, 4)], TextSearch.FindAllBytes(bytes, new("zolw", MatchCase: true)).Select(h => (h.Offset, h.Length)));
        Assert.Equal([(2, 7)], TextSearch.FindAllBytes(bytes, new("Żółw")).Select(h => (h.Offset, h.Length)));
        Assert.Equal([(0, 2)], TextSearch.FindAllBytes(bytes, new(@"\x00\xFF", Mode: SearchMode.Regex)).Select(h => (h.Offset, h.Length)));
    }

    [Theory]
    [InlineData(@"a.b(c)[d]{e}*+?|^$\", SearchMode.Regex)]
    [InlineData(@"C:\new\table", SearchMode.Extended)]
    [InlineData(@"C:\new\table #1", SearchMode.Regex)]
    [InlineData(@"C:\new", SearchMode.Normal)]
    public void ATextMadeAPattern_FindsItself(string text, SearchMode mode)
    {
        var hit = Assert.Single(TextSearch.FindAll("x " + text + " x", new(SearchOptions.Literal(text, mode), MatchCase: true, Mode: mode)));
        Assert.Equal((2, text.Length), (hit.Offset, hit.Length));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomTexts_AreSearchedAsAPlainSearchWould(int seed)
    {
        var random = new Random(seed);
        const string letters = "aabż \r\n.$";
        string Text(int max) => string.Concat(Enumerable.Range(0, random.Next(1, max)).Select(_ => letters[random.Next(letters.Length)]));
        for (int n = 0; n < 3000; n++)
        {
            string text = Text(30), pattern = Text(3);
            var options = new SearchOptions(pattern, MatchCase: true);
            var all = Enumerable.Range(0, text.Length).Where(i => string.CompareOrdinal(text, i, pattern, 0, pattern.Length) == 0).ToList();
            int from = random.Next(text.Length + 1);
            string at = $"text {System.Text.Json.JsonSerializer.Serialize(text)}, pattern {System.Text.Json.JsonSerializer.Serialize(pattern)}, from {from}";

            int? next = all.Where(i => i >= from).Concat(all).Select(i => (int?)i).FirstOrDefault();
            Assert.True(next == TextSearch.FindNext(text, options, from, forward: true)?.Index, "forward: " + at);
            int? previous = all.Where(i => i + pattern.Length <= from).Reverse().Concat(all.AsEnumerable().Reverse()).Select(i => (int?)i).FirstOrDefault();
            Assert.True(previous == TextSearch.FindNext(text, options, from, forward: false)?.Index, "backward: " + at);

            Assert.True(text.Replace(pattern, "<$1>", StringComparison.Ordinal) == TextSearch.ReplaceAll(text, options, "<$1>").Text, "replace: " + at);
            int end = random.Next(from, text.Length + 1);
            Assert.True(text[from..end].Replace(pattern, "#", StringComparison.Ordinal) == TextSearch.ReplaceIn(text, options, "#", from, end).Text, $"replace to {end}: " + at);

            var hits = TextSearch.FindAll(text, options);
            foreach (var h in hits)
            {
                Assert.True(text.Substring(h.Offset, h.Length) == pattern, "hit: " + at);
                Assert.True(h.Line == 1 + text[..h.Offset].Replace("\r\n", "\n").Count(c => c is '\r' or '\n')
                            - (h.Offset > 0 && text[h.Offset - 1] == '\r' && text[h.Offset] == '\n' ? 1 : 0), "line: " + at);
            }
        }
    }
}
