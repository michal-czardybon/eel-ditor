using System.Text;

namespace EelDitor.Markdown.Tests;

/// <summary>A CSV file of which only the changed rows are read again is the same as one read whole.</summary>
public class CsvReparseTests
{
    private static readonly string[] Values = ["", "", "1", "22", "3.5", "-4", "a", "bb", "long value", "\"q;x\"", "\"a \"\"b\"\"\"", " ", "7777777", "żółw", "表"];

    private static string Describe(MarkdownDocument d)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < d.LineCount; i++)
        {
            var r = d.GetLine(i);
            sb.AppendLine($"{i}: {r.Kind} {r.TableIndex} H:{string.Join(",", r.Hidden)} S:{string.Join(",", r.Styles)} P:{string.Join(",", r.Paddings)}");
        }
        foreach (var t in d.Tables)
            sb.AppendLine($"T{t.FirstLine}-{t.LastLine} {t.Syntax} {t.Delimiter} {string.Join(",", t.Alignments)} "
                + string.Join(";", t.Rows.Select(r => $"{r.LineIndex} {r.Kind} {string.Join(",", r.Cells)}")));
        return sb.ToString();
    }

    [Fact]
    public void AfterRandomChanges_IsTheSameAsReadWhole()
    {
        int partly = 0, whole = 0;
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            int columns = random.Next(1, 5);
            string Field(int c) => seed % 2 == 0 && c == 0 ? Values[random.Next(0, 6)] : Values[random.Next(Values.Length)];
            string Row() => string.Join(";", Enumerable.Range(0, random.Next(12) == 0 ? columns + 1 : columns).Select(Field));
            var lines = Enumerable.Range(0, random.Next(2, 30)).Select(_ => Row()).ToList();
            if (seed % 3 != 0) lines[0] = string.Join(";", Enumerable.Range(0, columns).Select(c => $"name{c}"));
            if (seed % 4 == 0) lines.Add("");
            bool? header = (seed % 5) switch { 0 => true, 1 => false, _ => null };
            var model = CsvDocument.Parse(new ArrayLineSource([.. lines]), ';', header, out _);
            for (int step = 0; step < 30; step++)
            {
                int at = random.Next(lines.Count), count = Math.Min(random.Next(1, 3), lines.Count - at);
                for (int i = at; i < at + count; i++)
                {
                    var fields = lines[i].Split(';');
                    if (random.Next(10) == 0) lines[i] = Row();
                    else { fields[random.Next(fields.Length)] = Field(0); lines[i] = string.Join(";", fields); }
                }
                var source = new ArrayLineSource([.. lines]);
                var expected = CsvDocument.Parse(source, ';', header, out _);
                if (CsvDocument.Reparse(source, model, at, lines.Count - at - count) is { } part)
                {
                    partly++;
                    Assert.True(Describe(expected) == Describe(part), $"seed {seed}, step {step}\n{string.Join("\n", lines)}\n--- expected\n{Describe(expected)}\n--- actual\n{Describe(part)}");
                    model = part;
                }
                else { whole++; model = expected; }
            }
        }
        Assert.True(partly > 1000, $"{partly} partly, {whole} whole");
    }
}
