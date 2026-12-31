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

    /// <summary>Digits with an optional sign and one decimal point or comma: a number in every culture IsNumber reads.</summary>
    internal static bool IsPlainNumber(ReadOnlySpan<char> v)
    {
        int i = v.Length > 0 && v[0] is '-' or '+' ? 1 : 0, digits = 0;
        bool point = false;
        for (; i < v.Length; i++)
        {
            if (char.IsAsciiDigit(v[i])) digits++;
            else if (v[i] is '.' or ',' && !point && digits > 0 && i + 1 < v.Length) point = true;
            else return false;
        }
        return digits > 0;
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
    public static MarkdownDocument Parse(ILineSource source, char delimiter, bool? header, out bool multiLine) =>
        Parse(source, delimiter, header, out multiLine, out _);

    /// <summary>
    /// More fields than this in a row and the file is shown as text (<paramref name="tooWide"/> in
    /// <see cref="Parse(ILineSource, char, bool?, out bool, out (int Line, int Fields)?)"/>): a grid of 50 000 columns is
    /// no table to read, and building its rows took seconds at each key press. As text, its lines are drawn only to
    /// their first characters.
    /// </summary>
    public const int MaxColumns = 1000;

    /// <param name="tooWide">The first row with more than <see cref="MaxColumns"/> fields (0-based line, fields), or null.</param>
    public static MarkdownDocument Parse(ILineSource source, char delimiter, bool? header, out bool multiLine, out (int Line, int Fields)? tooWide)
    {
        int n = source.LineCount;
        var lines = new LineRender[n];
        var split = new List<CsvField>?[n];
        // Each line read from the document once (it was read in four passes: a large file took seconds to open).
        var texts = new string[n];
        multiLine = false;
        tooWide = null;
        for (int i = 0; i < n; i++)
        {
            texts[i] = source.GetLine(i);
            split[i] = SplitLine(texts[i], delimiter);
            if (split[i] is null) multiLine = true;
            else if (tooWide is null && split[i]!.Count > MaxColumns) tooWide = (i, split[i]!.Count);
        }
        if (multiLine) tooWide = null;
        // The last line of a file that ends with a line break is no record.
        int last = n - 1;
        while (last >= 0 && texts[last].Length == 0) last--;
        if (multiLine || tooWide is not null || last < 0)
        {
            for (int i = 0; i < n; i++) lines[i] = new LineRender { Kind = MdLineKind.Normal };
            return new MarkdownDocument(lines, []);
        }

        // The values of a row made when asked (the header check reads the first rows; it made every value of the file).
        bool hasHeader = header ?? LooksLikeHeader(new RowValues(texts, split, last + 1));
        var table = new MarkdownTable { FirstLine = 0, Syntax = TableSyntax.Csv, Delimiter = delimiter };
        table.Rows.Capacity = last + 1;
        int columns = 0;
        for (int i = 0; i <= last; i++) columns = Math.Max(columns, split[i]!.Count);
        int[] widths = new int[columns], widest = new int[columns];
        // Columns of numbers are aligned to the right (display only): a column is one while every value in it is a
        // number, and it has one. The first row with a value, and the first with one that is no number; -1: none.
        var valueAt = new List<int>();
        var textAt = new List<int>();
        for (int i = 0; i <= last; i++)
        {
            string text = texts[i];
            var kind = i == 0 && hasHeader ? MdLineKind.TableHeader : MdLineKind.TableBody;
            var (row, render) = Row(i, text, split[i]!, kind, widths, table.Alignments);
            Widen(row, text, render, widths, widest);
            for (int c = 0; kind == MdLineKind.TableBody && c < split[i]!.Count; c++)
            {
                if (textAt.Count <= c) { textAt.Add(-1); valueAt.Add(-1); }
                if (textAt[c] >= 0) continue;
                var (hasValue, number) = ValueKind(text, split[i]![c]);
                if (hasValue && valueAt[c] < 0) valueAt[c] = i;
                if (hasValue && !number) textAt[c] = i;
            }
            table.Rows.Add(row);
            lines[i] = render;
        }
        for (int i = last + 1; i < n; i++) lines[i] = LineRender.Plain;

        for (int c = 0; c < columns; c++)
            table.Alignments.Add(c < textAt.Count && valueAt[c] >= 0 && textAt[c] < 0 ? ColumnAlignment.Right : ColumnAlignment.None);
        // The names of the columns tell a header by themselves when each has one (LooksLikeHeader).
        bool headerKnown = header is not null || last > 0 && split[0]!.All(f => Value(texts[0][f.Start..f.End]).Trim().Length > 0);
        return new MarkdownDocument(lines, [table]) { Csv = new CsvColumns(widths, widest, [.. valueAt], [.. textAt], headerKnown, texts) };
    }

    /// <summary>
    /// What is known of the columns of a table: their widths, how many cells are that wide, the first row with a value and the
    /// first with a value that is no number (-1: none), whether the rows below the first say nothing about the header, and the lines.
    /// </summary>
    internal sealed record CsvColumns(int[] Widths, int[] Widest, int[] ValueAt, int[] TextAt, bool HeaderKnown, string[] Texts);

    /// <summary>
    /// The model after a change of some rows that leaves the others as they are, but maybe with other widths of the columns (0.4 s
    /// at each change of a file of 1.8 MB when read whole). Null: the file is to be read whole, as the number of fields or the
    /// alignment of a column changed. <paramref name="before"/> and <paramref name="after"/> are the numbers of lines at the start
    /// and at the end that did not change. The result is the same as <see cref="Parse(ILineSource, char, bool?, out bool)"/>'s.
    /// </summary>
    public static MarkdownDocument? Reparse(ILineSource source, MarkdownDocument old, int before, int after)
    {
        int n = source.LineCount;
        if (old.Csv is not { HeaderKnown: true } known || old.Tables is not [var table] || n != old.LineCount) return null;
        before = Math.Clamp(before, 0, n);
        int end = Math.Max(before, n - Math.Max(0, after));
        // Many rows changed at once: as quick to read whole. The last row decides where the table ends, the first is the header.
        if (end - before > 1000 || end >= table.Rows.Count || before == 0) return null;

        int[] widths = [.. known.Widths], widest = [.. known.Widest];
        string[] texts = [.. known.Texts];
        var rows = new List<TableRow>(table.Rows);
        var changed = new LineRender[end - before];
        for (int i = before; i < end; i++)
        {
            string text = source.GetLine(i);
            var was = table.Rows[i];
            if (SplitLine(text, table.Delimiter) is not { } fields || fields.Count != was.Cells.Count) return null;
            var (row, render) = Row(i, text, fields, was.Kind, widths, table.Alignments);
            for (int c = 0; c < fields.Count; c++)
            {
                var (hasValue, number) = ValueKind(text, fields[c]);
                bool isText = hasValue && !number;
                if (known.TextAt[c] == i && !isText) return null; // maybe a column of numbers now
                if (known.TextAt[c] < 0 && (isText || hasValue && known.ValueAt[c] < 0 || !hasValue && known.ValueAt[c] == i)) return null;
                if (was.Cells[c].HasClosingPipe && TableLayout.CellWidth(texts[i], was.Cells[c], old.GetLine(i).Hidden) == known.Widths[c]) widest[c]--;
            }
            (rows[i], texts[i]) = (row, text);
            changed[i - before] = render;
        }
        for (int i = before; i < end; i++) Widen(rows[i], texts[i], changed[i - before], widths, widest);
        var lines = old.LinesWith(before, changed);
        // The widest cell of a column got narrower: another one is the widest now.
        for (int c = 0; c < widest.Length; c++)
        {
            if (widest[c] > 0 || known.Widest[c] == 0) continue;
            widths[c] = 0;
            foreach (var row in rows)
                if (c < row.Cells.Count) Widen(row, texts[row.LineIndex], lines[row.LineIndex], widths, widest, c, c + 1);
        }

        var now = new MarkdownTable { FirstLine = 0, Syntax = TableSyntax.Csv, Delimiter = table.Delimiter, Rows = rows, Alignments = table.Alignments };
        var columns = known with { Widths = widths, Widest = widest, Texts = texts };
        if (widths.AsSpan().SequenceEqual(known.Widths)) return MarkdownDocument.OfCsv(lines, now, columns, (before, end));
        for (int i = 0; i < rows.Count; i++)
            if (i < before || i >= end) lines[i] = lines[i].PaddedAs(new LazyPaddings(rows[i], texts[i], widths, table.Alignments));
        return MarkdownDocument.OfCsv(lines, now, columns, null);
    }

    /// <summary>Counts the cells of a row, from column <paramref name="from"/> to before <paramref name="to"/>, in the widths of the columns.</summary>
    private static void Widen(TableRow row, string text, LineRender render, int[] widths, int[] widest, int from = 0, int to = int.MaxValue)
    {
        for (int c = from; c < row.Cells.Count && c < to; c++)
        {
            // A row's last field has no delimiter after it: it is not aligned.
            if (!row.Cells[c].HasClosingPipe) continue;
            int width = TableLayout.CellWidth(text, row.Cells[c], render.Hidden);
            if (width > widths[c]) (widths[c], widest[c]) = (width, 1);
            else if (width == widths[c]) widest[c]++;
        }
    }

    /// <summary>Whether a field has a value, and whether it is a number.</summary>
    private static (bool HasValue, bool Number) ValueKind(string text, CsvField f)
    {
        // A plain number (most cells of a number column) is known without making its value.
        var raw = text.AsSpan(f.Start, f.End - f.Start).Trim();
        if (!f.Quoted && IsPlainNumber(raw)) return (true, true);
        string value = Value(text[f.Start..f.End]);
        return value.Trim().Length == 0 ? (false, false) : (true, IsNumber(value));
    }

    private static (TableRow Row, LineRender Render) Row(int index, string text, List<CsvField> fields, MdLineKind kind,
        int[] widths, List<ColumnAlignment> alignments)
    {
        var row = new TableRow { LineIndex = index, Kind = kind, HasLeadingPipe = false };
        row.Cells.Capacity = fields.Count;
        var render = new LineRender { Kind = kind, TableIndex = 0, CsvPaddings = new LazyPaddings(row, text, widths, alignments) };
        foreach (var f in fields)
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
        return (row, render);
    }

    /// <summary>The values of the rows, each row's made when it is first asked for.</summary>
    private sealed class RowValues(string[] texts, List<CsvField>?[] split, int count) : IReadOnlyList<IReadOnlyList<string>>
    {
        private readonly IReadOnlyList<string>?[] _rows = new IReadOnlyList<string>?[count];

        public int Count => count;

        public IReadOnlyList<string> this[int index] =>
            _rows[index] ??= split[index]!.Select(f => Value(texts[index][f.Start..f.End])).ToList();

        public IEnumerator<IReadOnlyList<string>> GetEnumerator()
        {
            for (int i = 0; i < count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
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
