namespace EelDitor.Markdown;

/// <summary>
/// Edits of a CSV table, as <see cref="TableEditor"/> makes them for Markdown: only the lines a change touches are
/// written, and in them only the fields it changes; every other field keeps its text exactly as it was (its quotes,
/// its spaces). New values are quoted only when they must be (<see cref="CsvDocument.FieldText"/>).
/// </summary>
public static class CsvEdit
{
    /// <summary>The fields of a line as written (quotes included); a line that does not split gives one field.</summary>
    public static List<string> RawFields(string line, char delimiter) =>
        CsvDocument.SplitLine(line, delimiter) is { } fields ? fields.Select(f => line[f.Start..f.End]).ToList() : [line];

    private static string Join(IEnumerable<string> fields, char delimiter) => string.Join(delimiter, fields);

    /// <summary>The line rewritten from its fields, or no edit when it stays the same.</summary>
    private static IEnumerable<TableEdit> Rewrite(int line, string old, List<string> fields, char delimiter)
    {
        string text = Join(fields, delimiter);
        if (text != old) yield return TableEdit.Replace(line, 0, old.Length, text);
    }

    private static void Pad(List<string> fields, int count)
    {
        while (fields.Count < count) fields.Add("");
    }

    /// <summary>One cell set to <paramref name="value"/> (the row grows when the cell is past its end).</summary>
    public static IReadOnlyList<TableEdit> SetCell(MarkdownTable table, ILineSource src, int line, int column, string value)
    {
        string old = src.GetLine(line);
        var fields = RawFields(old, table.Delimiter);
        // An unchanged value keeps its field as written (quoted or not).
        if (column < fields.Count && CsvDocument.Value(fields[column]) == value) return [];
        Pad(fields, column + 1);
        fields[column] = CsvDocument.FieldText(value, table.Delimiter);
        return Rewrite(line, old, fields, table.Delimiter).ToList();
    }

    /// <summary>The cells of columns first…last in the given lines emptied (the fields stay, empty).</summary>
    public static IReadOnlyList<TableEdit> ClearCells(MarkdownTable table, ILineSource src, IEnumerable<int> lines, int first, int last)
    {
        var edits = new List<TableEdit>();
        foreach (int line in lines)
        {
            if (table.RowAtLine(line) is null) continue;
            string old = src.GetLine(line);
            var fields = RawFields(old, table.Delimiter);
            for (int c = first; c <= last && c < fields.Count; c++) fields[c] = "";
            edits.AddRange(Rewrite(line, old, fields, table.Delimiter));
        }
        return edits;
    }

    /// <summary>A new empty row (as many fields as the table has columns) before or after a row.</summary>
    public static IReadOnlyList<TableEdit> InsertRow(MarkdownTable table, int rowIndex, bool below)
    {
        string row = new(table.Delimiter, Math.Max(0, table.ColumnCount - 1));
        int line = table.Rows[rowIndex].LineIndex;
        return [new TableEdit(below ? TableEditKind.InsertLineAfter : TableEditKind.InsertLineBefore, line, Text: row)];
    }

    public static IReadOnlyList<TableEdit> DeleteRows(MarkdownTable table, IEnumerable<int> lines) =>
        lines.Where(l => table.RowAtLine(l) is not null).Distinct().Select(l => new TableEdit(TableEditKind.DeleteLine, l)).ToList();

    /// <summary>A row swapped with the one above or below it.</summary>
    public static IReadOnlyList<TableEdit> MoveRow(MarkdownTable table, ILineSource src, int rowIndex, int direction)
    {
        int other = rowIndex + direction;
        if (other < 0 || other >= table.Rows.Count) return [];
        int a = table.Rows[rowIndex].LineIndex, b = table.Rows[other].LineIndex;
        string ta = src.GetLine(a), tb = src.GetLine(b);
        return [TableEdit.Replace(a, 0, ta.Length, tb), TableEdit.Replace(b, 0, tb.Length, ta)];
    }

    /// <summary>A new empty column left or right of a column, in every row.</summary>
    public static IReadOnlyList<TableEdit> InsertColumn(MarkdownTable table, ILineSource src, int column, bool right)
    {
        int at = column + (right ? 1 : 0);
        var edits = new List<TableEdit>();
        foreach (var row in table.Rows)
        {
            string old = src.GetLine(row.LineIndex);
            var fields = RawFields(old, table.Delimiter);
            Pad(fields, at);
            fields.Insert(at, "");
            edits.AddRange(Rewrite(row.LineIndex, old, fields, table.Delimiter));
        }
        return edits;
    }

    /// <summary>Columns first…last removed from every row; nothing when that would leave no column.</summary>
    public static IReadOnlyList<TableEdit> DeleteColumns(MarkdownTable table, ILineSource src, int first, int last)
    {
        if (table.ColumnCount - (last - first + 1) <= 0) return [];
        var edits = new List<TableEdit>();
        foreach (var row in table.Rows)
        {
            string old = src.GetLine(row.LineIndex);
            var fields = RawFields(old, table.Delimiter);
            if (first >= fields.Count) continue;
            fields.RemoveRange(first, Math.Min(last, fields.Count - 1) - first + 1);
            if (fields.Count == 0) fields.Add("");
            edits.AddRange(Rewrite(row.LineIndex, old, fields, table.Delimiter));
        }
        return edits;
    }

    /// <summary>A column swapped with the one left or right of it.</summary>
    public static IReadOnlyList<TableEdit> MoveColumn(MarkdownTable table, ILineSource src, int column, int direction)
    {
        int other = column + direction;
        if (other < 0 || other >= table.ColumnCount) return [];
        var edits = new List<TableEdit>();
        foreach (var row in table.Rows)
        {
            string old = src.GetLine(row.LineIndex);
            var fields = RawFields(old, table.Delimiter);
            Pad(fields, Math.Max(column, other) + 1);
            (fields[column], fields[other]) = (fields[other], fields[column]);
            // Fields added only to swap are not kept at the end of the row.
            while (fields.Count > RawFields(old, table.Delimiter).Count && fields[^1].Length == 0) fields.RemoveAt(fields.Count - 1);
            edits.AddRange(Rewrite(row.LineIndex, old, fields, table.Delimiter));
        }
        return edits;
    }

    /// <summary>
    /// The repair of irregular rows (<see cref="CsvDocument.Check"/>), made only when asked: rows with too few fields
    /// get empty ones, extra fields are removed when they are all empty, empty lines are deleted. A row with text in
    /// its extra fields stays as it is: only its author knows where that text belongs.
    /// </summary>
    public static IReadOnlyList<TableEdit> Repair(MarkdownTable table, ILineSource src, CsvIssues issues)
    {
        var edits = new List<TableEdit>();
        foreach (int line in issues.TooFew)
        {
            string old = src.GetLine(line);
            var fields = RawFields(old, table.Delimiter);
            Pad(fields, issues.Usual);
            edits.AddRange(Rewrite(line, old, fields, table.Delimiter));
        }
        foreach (int line in issues.TooMany)
        {
            string old = src.GetLine(line);
            var fields = RawFields(old, table.Delimiter);
            if (!fields.Skip(issues.Usual).All(f => CsvDocument.Value(f).Trim().Length == 0)) continue;
            fields.RemoveRange(issues.Usual, fields.Count - issues.Usual);
            edits.AddRange(Rewrite(line, old, fields, table.Delimiter));
        }
        edits.AddRange(issues.Blank.Select(line => new TableEdit(TableEditKind.DeleteLine, line)));
        return edits;
    }

    /// <summary>
    /// Values pasted from the cell at <paramref name="firstLine"/>/<paramref name="firstColumn"/>: the rows and columns
    /// they reach are written (rows added after the last one when needed).
    /// </summary>
    public static IReadOnlyList<TableEdit> PasteCells(MarkdownTable table, ILineSource src, int firstLine, int firstColumn, IReadOnlyList<List<string>> values)
    {
        var edits = new List<TableEdit>();
        for (int r = 0; r < values.Count; r++)
        {
            int line = firstLine + r;
            var row = values[r];
            if (table.RowAtLine(line) is not null)
            {
                string old = src.GetLine(line);
                var fields = RawFields(old, table.Delimiter);
                Pad(fields, firstColumn + row.Count);
                for (int c = 0; c < row.Count; c++)
                    if (CsvDocument.Value(fields[firstColumn + c]) != row[c]) fields[firstColumn + c] = CsvDocument.FieldText(row[c], table.Delimiter);
                edits.AddRange(Rewrite(line, old, fields, table.Delimiter));
            }
            else
            {
                var fields = Enumerable.Repeat("", firstColumn).Concat(row.Select(v => CsvDocument.FieldText(v, table.Delimiter))).ToList();
                Pad(fields, table.ColumnCount);
                // After the last row; the column orders the new rows (edits are applied from the highest down).
                edits.Add(new TableEdit(TableEditKind.InsertLineAfter, table.LastLine, Column: r + 1, Text: Join(fields, table.Delimiter)));
            }
        }
        return edits;
    }
}
