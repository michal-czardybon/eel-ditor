using System.Text;

namespace EelDitor.Markdown.Tests;

/// <summary>
/// A document read again only around a change is the same as one read whole. Random changes of texts made of everything that
/// reaches over lines: fences, comments, math, tables, setext headings, front matter.
/// </summary>
public class ReparseTests
{
    private static readonly string[] Lines =
    [
        "", "", "", " ", "text", "text with **bold** and `code`", "# heading", "===", "---", "```", "```cs", "~~~", "$$", "<!--", "-->", "a <!-- b", "b --> c",
        "| a | b |", "|---|---|", "| 1 | **2** |", "| long cell text | x |", "a | b", "- [ ] task", "- [x] done", "- item", "  - nested", "> quote", "    four", "\t",
        "[^1]: note", "[^1]", "![i](a.png)", "&amp; &copy;", "...", "x^2^ $a$ ==h==", "https://a.b/c",
    ];

    private static string Describe(LineRender r) =>
        $"{r.Kind} {r.HeadingLevel} {r.TaskColumn} {r.TaskStart} {r.TaskChecked} {r.TableIndex} {r.CommentContinues} {r.FootnoteDefinition} "
        + $"H:{string.Join(",", r.Hidden)} S:{string.Join(",", r.Styles)} P:{string.Join(",", r.Paddings)} I:{string.Join(",", r.Images)} "
        + $"E:{string.Join(",", r.Entities)} B:{string.Join(",", r.Breaks)}";

    private static string Describe(MarkdownDocument d)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < d.LineCount; i++) sb.AppendLine($"{i}: {Describe(d.GetLine(i))}");
        foreach (var t in d.Tables)
            sb.AppendLine($"T{t.FirstLine}-{t.LastLine} {string.Join(",", t.Alignments)} "
                + string.Join(";", t.Rows.Select(r => $"{r.LineIndex} {r.Kind} {r.HasLeadingPipe} {r.LeadingPipe} {string.Join(",", r.Cells)}")));
        return sb.ToString();
    }

    [Fact]
    public void AfterRandomChanges_IsTheSameAsReadWhole()
    {
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var lines = Enumerable.Range(0, random.Next(1, 60)).Select(_ => Lines[random.Next(Lines.Length)]).ToList();
            if (seed % 5 == 0) lines.InsertRange(0, ["---", "title: x", "", "---"]);
            var model = MarkdownDocument.Parse(new ArrayLineSource([.. lines]));
            for (int step = 0; step < 25; step++)
            {
                var was = lines.ToList();
                int at = random.Next(lines.Count), removed = Math.Min(random.Next(0, 4), lines.Count - at), added = random.Next(0, 4);
                if (removed == lines.Count && added == 0) added = 1;
                lines.RemoveRange(at, removed);
                lines.InsertRange(at, Enumerable.Range(0, added).Select(_ => Lines[random.Next(Lines.Length)]));
                int after = lines.Count - at - added;
                // The part taken for changed may be larger than what changed.
                int before = Math.Max(0, at - random.Next(0, 2));
                after = Math.Max(0, after - random.Next(0, 2));

                var source = new ArrayLineSource([.. lines]);
                var old = model;
                model = MarkdownDocument.Reparse(source, old, before, after);
                string expected = Describe(MarkdownDocument.Parse(source)), actual = Describe(model);
                Assert.True(expected == actual, $"seed {seed}, step {step}\n{string.Join("\n", lines)}\n--- expected\n{expected}\n--- actual\n{actual}");

                // A line said to be shown as before is.
                for (int i = 0; i < lines.Count; i++)
                {
                    int from = i < before ? i : i >= lines.Count - after ? i - (lines.Count - was.Count) : -1;
                    if (from < 0 || !model.ShownAsBefore(i)) continue;
                    Assert.Equal(was[from], lines[i]);
                    var (a, b) = (old.GetLine(from), model.GetLine(i));
                    Assert.Equal((a.Kind, a.HeadingLevel, string.Join(",", a.Hidden), string.Join(",", a.Styles), string.Join(",", a.Paddings)),
                        (b.Kind, b.HeadingLevel, string.Join(",", b.Hidden), string.Join(",", b.Styles), string.Join(",", b.Paddings)));
                    if (old.TableAtLine(from) is { } table) Assert.Same(table.Content, model.TableAtLine(i)!.Content);
                }
            }
        }
    }

    [Fact]
    public void ALetterInALongDocument_ReadsOneParagraph()
    {
        var lines = Enumerable.Range(0, 5000).Select(i => i % 3 == 2 ? "" : $"paragraph {i} with **bold**").ToArray();
        var model = MarkdownDocument.Parse(new ArrayLineSource(lines));
        lines[3000] += "x";
        model = MarkdownDocument.Reparse(new ArrayLineSource(lines), model, 3000, 1999);
        Assert.Equal((3000, 3003), model.ReadLines);
        Assert.True(model.ShownAsBefore(3001));
    }
}
