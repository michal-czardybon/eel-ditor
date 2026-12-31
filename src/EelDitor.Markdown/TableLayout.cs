namespace EelDitor.Markdown;

/// <summary>What the paddings of a row of a CSV file are worked out from.</summary>
internal sealed record LazyPaddings(TableRow Row, string Text, int[] Widths, List<ColumnAlignment> Alignments)
{
    // A space after each delimiter, so the columns do not touch (display only). Not after a delimiter that ends
    // the line ("a;b;"): a padding at the line's end lies outside a grid row, which then was no longer one element
    // (a double click there selected the whole row as a word).
    public List<Padding> Make(List<HiddenRange> hidden)
    {
        var paddings = new List<Padding>();
        TableLayout.PadRow(Alignments, Row, Text, hidden, paddings, Widths, 0, gapAfterDelimiter: 1);
        return paddings;
    }
}

/// <summary>Computes virtual padding that visually aligns table columns without editing the source.</summary>
public static class TableLayout
{
    /// <summary>The paddings that align the columns.</summary>
    public static void ComputePaddings(MarkdownTable table, ILineSource source, LineRender[] lines)
    {
        int columns = table.Rows.Max(r => r.Cells.Count);
        var widths = new int[columns];
        int prefixWidth = 0;

        foreach (var row in table.Rows)
        {
            string text = source.GetLine(row.LineIndex);
            var render = lines[row.LineIndex];
            if (row.HasLeadingPipe) prefixWidth = Math.Max(prefixWidth, TextWidth.Of(text.AsSpan(0, row.LeadingPipe)));
            for (int c = 0; c < row.Cells.Count; c++)
            {
                if (!row.Cells[c].HasClosingPipe) continue;
                widths[c] = Math.Max(widths[c], CellWidth(text, row.Cells[c], render));
            }
        }

        foreach (var row in table.Rows)
            PadRow(table.Alignments, row, source.GetLine(row.LineIndex), lines[row.LineIndex].Hidden, lines[row.LineIndex].Paddings, widths, prefixWidth, 0);
    }

    /// <summary>
    /// The paddings of one row of a table whose columns are so wide. <paramref name="gapAfterDelimiter"/>: also so many cells after each
    /// delimiter that does not end the line (CSV, whose delimiters have no spaces around them), merged with an
    /// alignment padding at the same place, so the paddings of a line stay in order.
    /// </summary>
    internal static void PadRow(List<ColumnAlignment> alignments, TableRow row, string text, List<HiddenRange> hidden, List<Padding> render, int[] widths, int prefixWidth, int gapAfterDelimiter)
    {
        if (row.HasLeadingPipe)
        {
            int w = TextWidth.Of(text.AsSpan(0, row.LeadingPipe));
            if (w < prefixWidth) render.Add(new Padding(row.LeadingPipe, prefixWidth - w, ' '));
        }

        for (int c = 0; c < row.Cells.Count; c++)
        {
            var cell = row.Cells[c];
            if (!cell.HasClosingPipe) continue;
            if (gapAfterDelimiter > 0 && cell.ClosingPipe + 1 < text.Length)
            {
                // After this cell's own paddings (all before its delimiter), before the next cell's.
                AddPaddingsOf(c);
                Add(render, gapAfterDelimiter > 0, new Padding(cell.ClosingPipe + 1, gapAfterDelimiter, ' '));
                continue;
            }
            AddPaddingsOf(c);
        }

        void AddPaddingsOf(int c)
        {
            var cell = row.Cells[c];
            int missing = widths[c] - CellWidth(text, cell, hidden);
            if (missing <= 0) return;

            if (row.Kind == MdLineKind.TableSeparator)
            {
                int lastDash = text.LastIndexOf('-', cell.End - 1, cell.End - cell.Start);
                int at = lastDash >= cell.Start ? lastDash + 1 : cell.End;
                Add(render, gapAfterDelimiter > 0, new Padding(at, missing, '-'));
                return;
            }

            int contentStart = cell.ContentStart(text), contentEnd = cell.ContentEnd(text);
            // Padding after the content goes at the cell's last space (before the pipe), not right after the
            // content: a space just typed after the content then shows where it is typed, before the padding.
            int padAfter = contentEnd < cell.End - 1 && text[cell.End - 1] == ' ' ? cell.End - 1 : contentEnd;
            bool empty = contentStart >= contentEnd;
            var align = c < alignments.Count ? alignments[c] : ColumnAlignment.None;
            if (empty)
            {
                Add(render, gapAfterDelimiter > 0, new Padding(cell.End, missing, ' '));
            }
            else if (align == ColumnAlignment.Right)
            {
                Add(render, gapAfterDelimiter > 0, new Padding(contentStart, missing, ' '));
            }
            else if (align == ColumnAlignment.Center)
            {
                int left = missing / 2;
                if (left > 0) Add(render, gapAfterDelimiter > 0, new Padding(contentStart, left, ' '));
                Add(render, gapAfterDelimiter > 0, new Padding(padAfter, missing - left, ' '));
            }
            else
            {
                Add(render, gapAfterDelimiter > 0, new Padding(padAfter, missing, ' '));
            }
        }
    }

    /// <summary>Adds a padding; with <paramref name="merge"/>, one at the same place as the last one widens it.</summary>
    private static void Add(List<Padding> list, bool merge, Padding padding)
    {
        if (merge && list.Count > 0 && list[^1].Offset == padding.Offset && list[^1].Fill == padding.Fill)
            list[^1] = list[^1] with { Width = list[^1].Width + padding.Width };
        else list.Add(padding);
    }

    /// <summary>Displayed width of a cell: source width minus hidden markup.</summary>
    public static int CellWidth(string line, TableCell cell, LineRender render) =>
        TextWidth.Of(line.AsSpan(cell.Start, cell.End - cell.Start)) - render.HiddenCount(cell.Start, cell.End);

    /// <summary>For the few hidden ranges of a row being laid out: no index of them is needed.</summary>
    internal static int CellWidth(string line, TableCell cell, List<HiddenRange> hidden)
    {
        int width = TextWidth.Of(line.AsSpan(cell.Start, cell.End - cell.Start));
        foreach (var h in hidden) width -= Math.Max(0, Math.Min(h.End, cell.End) - Math.Max(h.Start, cell.Start));
        return width;
    }
}
