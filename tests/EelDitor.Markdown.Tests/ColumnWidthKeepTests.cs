using EelDitor.Markdown;

namespace EelDitor.Markdown.Tests;

/// <summary>
/// Typing into a column of a table as wide as the window: the best layout for each new text could make the column
/// narrower than a moment before, which looked as if more text shrank the column. With the column kept (the cell
/// being edited), its width never goes down while text is added.
/// </summary>
public class ColumnWidthKeepTests
{
    private static int[] Widths(int available, List<string[]> bodies, string last, (int, int)? keep)
    {
        var lines = new List<string> { "| A | B | C | D |", "|---|---|---|---|" };
        for (int k = 0; k < bodies.Count; k++) lines.Add($"| {bodies[k][0]} | {bodies[k][1]} | {bodies[k][2]} | {(k == 0 ? last : "")} |");
        string text = string.Join("\n", lines);
        var doc = MarkdownDocument.Parse(text);
        return TableWrap.ColumnWidths(TableWrap.ColumnTexts(doc.Tables[0], new StringLineSource(text), doc.GetLine), available, keep);
    }

    [Theory]
    // Tables where, without the kept column, the width went down on the way (found by a search over many tables).
    [InlineData(80, 2, 0)]
    [InlineData(80, 2, 1)]
    [InlineData(100, 4, 3)]
    [InlineData(120, 1, 5)]
    [InlineData(160, 4, 7)]
    public void AddingTextToAKeptColumn_NeverMakesItNarrower(int available, int rows, int seed)
    {
        var r = new Random(seed * 31 + rows);
        string Words(int n) => string.Join(" ", Enumerable.Range(0, n).Select(_ => new string('w', r.Next(2, 11))));
        var bodies = Enumerable.Range(0, rows).Select(_ => new[] { Words(r.Next(3, 30)), Words(r.Next(3, 60)), Words(r.Next(1, 20)) }).ToList();
        string last = "";
        int widest = 0;
        for (int i = 0; i < 60; i++)
        {
            last += (last.Length > 0 ? " " : "") + new string('x', r.Next(2, 11));
            var widths = Widths(available, bodies, last, (3, widest));
            Assert.True(widths[3] >= widest, $"step {i}: {widths[3]} < {widest}");
            Assert.True(TableWrap.GridWidth(widths) <= available);   // still within the window
            widest = widths[3];
        }
    }
}
