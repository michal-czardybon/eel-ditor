using System.Globalization;

namespace EelDitor.Markdown;

/// <summary>A field of a CSV line: [Start, End) is the field as written, its quotes included.</summary>
public readonly record struct CsvField(int Start, int End, bool Quoted);

/// <summary>
/// The rows of a CSV table that differ from the <paramref name="Usual"/> number of fields (line indexes, in order):
/// too few fields, too many, and empty lines.
/// </summary>
public sealed record CsvIssues(int Usual, IReadOnlyList<int> TooFew, IReadOnlyList<int> TooMany, IReadOnlyList<int> Blank)
{
    public int Count => TooFew.Count + TooMany.Count + Blank.Count;

    private bool IsBlank(int line) => Blank is List<int> list ? list.BinarySearch(line) >= 0 : Blank.Contains(line);

    /// <summary>Every irregular line, in order.</summary>
    public IEnumerable<int> Lines => TooFew.Concat(TooMany).Concat(Blank).Order();

    /// <summary>
    /// The cells of a row to mark, [From, To): its missing fields (up to the usual count), its extra fields (past it),
    /// every usual cell of an empty line; null for a regular row.
    /// </summary>
    public (int From, int To)? Flagged(TableRow row)
    {
        int count = row.Cells.Count;
        if (count == 1 && Usual > 1 && IsBlank(row.LineIndex)) return (0, Usual);
        return count < Usual ? (count, Usual) : count > Usual ? (Usual, count) : null;
    }
}

/// <summary>
/// A CSV (or TSV) file as a table for display, with the same model as a Markdown table so the same views draw it
/// (aligned columns without word wrap, a grid with it, the cell editor). One record per line. The source is never
/// changed by display: the quotes around a field and the first of each doubled quote ("") are hidden markup, as
/// "**" is in Markdown; columns are aligned with virtual padding. A file with a quoted field over several lines
/// cannot be shown so: it is shown as plain text (<see cref="Parse"/> says so).
/// </summary>
public static class CsvDocument
{
    /// <summary>The delimiters recognised, in order of preference when the counts tie.</summary>
    public static readonly char[] Delimiters = [',', ';', '\t', '|'];

    /// <summary>
    /// The fields of one line, or null when a quoted field is not closed on it (a field over several lines). A quote
    /// opens a quoted field only at the start of a field; elsewhere it is text (as most programs read it).
    /// </summary>
    public static List<CsvField>? SplitLine(string line, char delimiter)
    {
        var fields = new List<CsvField>();
        int i = 0;
        while (true)
        {
            int start = i;
            if (i < line.Length && line[i] == '"')
            {
                int j = i + 1;
                while (true)
                {
                    if (j >= line.Length) return null;
                    if (line[j] == '"')
                    {
                        if (j + 1 < line.Length && line[j + 1] == '"') { j += 2; continue; }
                        break;
                    }
                    j++;
                }
                // Text after the closing quote (malformed) stays in the field up to the delimiter.
                int end = j + 1;
                while (end < line.Length && line[end] != delimiter) end++;
                fields.Add(new CsvField(start, end, end == j + 1));
                i = end;
            }
            else
            {
                int end = line.IndexOf(delimiter, i);
                if (end < 0) end = line.Length;
                fields.Add(new CsvField(start, end, false));
                i = end;
            }
            if (i >= line.Length) break;
            i++; // the delimiter
            if (i == line.Length) { fields.Add(new CsvField(i, i, false)); break; }
        }
        return fields;
    }

    /// <summary>The value of a field: without its quotes, a doubled quote as one.</summary>
    public static string Value(string fieldText) =>
        fieldText.Length >= 2 && fieldText[0] == '"' && fieldText[^1] == '"'
            ? fieldText[1..^1].Replace("\"\"", "\"")
            : fieldText;

    /// <summary>
    /// A value written as a field: quoted only when it must be (it holds the delimiter, a quote or a line break, or
    /// starts with a quote), with its quotes doubled.
    /// </summary>
    public static string FieldText(string value, char delimiter) =>
        value.IndexOf(delimiter) >= 0 || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    /// <summary>The delimiter of a file: tab for .tsv, else the one that splits the first lines most consistently.</summary>
    public static char DetectDelimiter(ILineSource source, string? extension = null)
    {
        if (string.Equals(extension, ".tsv", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".tab", StringComparison.OrdinalIgnoreCase))
            return '\t';
        var sample = new List<string>();
        for (int i = 0; i < source.LineCount && sample.Count < 50; i++)
            if (source.GetLine(i).Length > 0) sample.Add(source.GetLine(i));
        char best = ',';
        double bestScore = 0;
        foreach (char d in Delimiters)
        {
            var counts = sample.Select(l => SplitLine(l, d)?.Count ?? 0).Where(c => c > 0).ToList();
            if (counts.Count == 0) continue;
            int mode = counts.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
            if (mode < 2) continue;
            // Lines with the usual number of fields, more fields counting a little more.
            double score = counts.Count(c => c == mode) + mode / 100.0;
            if (score > bestScore) { bestScore = score; best = d; }
        }
        return best;
    }

    private static bool IsNumber(string value)
    {
        string v = value.Trim();
        return v.Length > 0 && (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            || double.TryParse(v.Replace(" ", "").Replace(' '.ToString(), ""), NumberStyles.Float, CultureInfo.GetCultureInfo("pl-PL"), out _));
    }

    /// <summary>
    /// Whether the first row looks like a header: all its fields have text, none is a number and none repeats, and
    /// (when the file has number columns) a column of numbers has a name above it.
    /// </summary>
    public static bool LooksLikeHeader(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (rows.Count < 2 || rows[0].Count == 0) return false;
        var first = rows[0].ToList();
        // Lines that all end with the delimiter ("a;b;") have an empty last column: it is no column name.
        while (first.Count > 1 && first[^1].Length == 0 && rows.All(r => r.Count < first.Count || r[first.Count - 1].Trim().Length == 0))
            first.RemoveAt(first.Count - 1);
        var names = first.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        if (names.Count == 0 || first.Any(IsNumber)) return false;
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count) return false;
        if (names.Count == first.Count) return true;
        // Some columns without a name (a spreadsheet's merged header cells): a header still, when most columns have
        // one and a column of numbers has a text name above it; without that, an empty field marks a data row.
        if (names.Count * 2 <= first.Count) return false;
        for (int c = 0; c < first.Count; c++)
        {
            if (first[c].Trim().Length == 0) continue;
            var body = rows.Skip(1).Where(r => c < r.Count && r[c].Trim().Length > 0).Select(r => r[c]).ToList();
            if (body.Count > 0 && body.All(IsNumber)) return true;
        }
        return false;
    }

    /// <summary>
    /// The display model of a CSV file; <paramref name="header"/> null guesses it (<see cref="LooksLikeHeader"/>).
    /// <paramref name="multiLine"/>: a quoted field goes over several lines, so the file is shown as plain text.
    /// </summary>
    public static MarkdownDocument Parse(ILineSource source, char delimiter, bool? header, out bool multiLine)
    {
        int n = source.LineCount;
        var lines = new LineRender[n];
        var split = new List<CsvField>?[n];
        multiLine = false;
        for (int i = 0; i < n; i++)
        {
            split[i] = SplitLine(source.GetLine(i), delimiter);
            if (split[i] is null) multiLine = true;
        }
        // The last line of a file that ends with a line break is no record.
        int last = n - 1;
        while (last >= 0 && source.GetLine(last).Length == 0) last--;
        if (multiLine || last < 0)
        {
            for (int i = 0; i < n; i++) lines[i] = new LineRender { Kind = MdLineKind.Normal };
            return new MarkdownDocument(lines, []);
        }

        var values = Enumerable.Range(0, last + 1)
            .Select(i => (IReadOnlyList<string>)split[i]!.Select(f => Value(source.GetLine(i)[f.Start..f.End])).ToList()).ToList();
        bool hasHeader = header ?? LooksLikeHeader(values);
        var table = new MarkdownTable { FirstLine = 0, Syntax = TableSyntax.Csv, Delimiter = delimiter };
        int columns = 0;
        for (int i = 0; i <= last; i++)
        {
            string text = source.GetLine(i);
            var kind = i == 0 && hasHeader ? MdLineKind.TableHeader : MdLineKind.TableBody;
            var row = new TableRow { LineIndex = i, Kind = kind, HasLeadingPipe = false };
            var render = new LineRender { Kind = kind, TableIndex = 0 };
            foreach (var f in split[i]!)
            {
                int closing = f.End < text.Length ? f.End : -1;
                row.Cells.Add(new TableCell(f.Start, f.End, closing) { Literal = true });
                if (f.Quoted)
                {
                    render.Hidden.Add(new HiddenRange(f.Start, 1));
                    for (int k = f.Start + 1; k < f.End - 2; k++)
                        if (text[k] == '"' && text[k + 1] == '"') { render.Hidden.Add(new HiddenRange(k, 1)); k++; }
                    render.Hidden.Add(new HiddenRange(f.End - 1, 1));
                }
                // A header cell is bold as a whole, as in a Markdown table.
                if (kind == MdLineKind.TableHeader && f.End > f.Start) render.Styles.Add(new StyledRange(f.Start, f.End, MdStyle.Bold));
            }
            columns = Math.Max(columns, row.Cells.Count);
            table.Rows.Add(row);
            lines[i] = render;
        }
        for (int i = last + 1; i < n; i++) lines[i] = new LineRender { Kind = MdLineKind.Normal };

        // Columns of numbers are aligned to the right (display only).
        for (int c = 0; c < columns; c++)
        {
            var body = values.Skip(hasHeader ? 1 : 0).Where(r => c < r.Count && r[c].Trim().Length > 0).Select(r => r[c]).ToList();
            table.Alignments.Add(body.Count > 0 && body.All(IsNumber) ? ColumnAlignment.Right : ColumnAlignment.None);
        }
        // A space after each delimiter, so the columns do not touch (display only). Not after a delimiter that ends
        // the line ("a;b;"): a padding at the line's end lies outside a grid row, which then was no longer one element
        // (a double click there selected the whole row as a word).
        TableLayout.ComputePaddings(table, source, lines, gapAfterDelimiter: 1);
        return new MarkdownDocument(lines, [table]);
    }

    /// <summary>The first line that opens a quoted field not closed on it (why a file is shown as text), or null.</summary>
    public static int? FirstOpenQuote(ILineSource source, char delimiter)
    {
        for (int i = 0; i < source.LineCount; i++)
            if (SplitLine(source.GetLine(i), delimiter) is null) return i;
        return null;
    }

    /// <summary>
    /// The rows of a CSV table that do not have the usual number of fields (the most common count; the larger one on
    /// a tie). Empty lines are counted on their own (when the usual count is more than one: in a file of one column an
    /// empty line is an empty value). Display and checking only: nothing is changed.
    /// </summary>
    public static CsvIssues Check(MarkdownTable table, ILineSource source)
    {
        var counts = new Dictionary<int, int>();
        foreach (var row in table.Rows)
            if (!IsBlank(row, source)) counts[row.Cells.Count] = counts.GetValueOrDefault(row.Cells.Count) + 1;
        int usual = counts.Count == 0 ? 1 : counts.OrderByDescending(p => p.Value).ThenByDescending(p => p.Key).First().Key;
        List<int> few = [], many = [], blank = [];
        foreach (var row in table.Rows)
        {
            if (IsBlank(row, source)) { if (usual > 1) blank.Add(row.LineIndex); }
            else if (row.Cells.Count < usual) few.Add(row.LineIndex);
            else if (row.Cells.Count > usual) many.Add(row.LineIndex);
        }
        return new CsvIssues(usual, few, many, blank);
    }

    private static bool IsBlank(TableRow row, ILineSource source) =>
        row.Cells.Count == 1 && string.IsNullOrWhiteSpace(source.GetLine(row.LineIndex));

    /// <summary>The model of one line as a row of a CSV table (for checking an edit of that line), or null.</summary>
    public static LineRender? ParseLine(string line, char delimiter, bool header)
    {
        var doc = Parse(new StringLineSource(line + "\nx"), delimiter, header, out bool multiLine);
        return multiLine ? null : doc.GetLine(0);
    }
}
