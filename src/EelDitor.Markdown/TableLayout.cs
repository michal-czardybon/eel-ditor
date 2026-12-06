namespace EelDitor.Markdown;

/// <summary>Computes virtual padding that visually aligns table columns without editing the source.</summary>
public static class TableLayout
{
    /// <summary>
    /// The paddings that align the columns. <paramref name="gapAfterDelimiter"/>: also so many cells after each
    /// delimiter that does not end the line (CSV, whose delimiters have no spaces around them), merged with an
    /// alignment padding at the same place, so the paddings of a line stay in order.
    /// </summary>
    public static void ComputePaddings(MarkdownTable table, ILineSource source, LineRender[] lines, int gapAfterDelimiter = 0)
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
        {
            string text = source.GetLine(row.LineIndex);
            var render = lines[row.LineIndex];

            if (row.HasLeadingPipe)
            {
                int w = TextWidth.Of(text.AsSpan(0, row.LeadingPipe));
                if (w < prefixWidth) render.Paddings.Add(new Padding(row.LeadingPipe, prefixWidth - w, ' '));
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
                int missing = widths[c] - CellWidth(text, cell, render);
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
                var align = c < table.Alignments.Count ? table.Alignments[c] : ColumnAlignment.None;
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
    }

    /// <summary>Adds a padding; with <paramref name="merge"/>, one at the same place as the last one widens it.</summary>
    private static void Add(LineRender render, bool merge, Padding padding)
    {
        var list = render.Paddings;
        if (merge && list.Count > 0 && list[^1].Offset == padding.Offset && list[^1].Fill == padding.Fill)
            list[^1] = list[^1] with { Width = list[^1].Width + padding.Width };
        else list.Add(padding);
    }

    /// <summary>Displayed width of a cell: source width minus hidden markup.</summary>
    public static int CellWidth(string line, TableCell cell, LineRender render) =>
        TextWidth.Of(line.AsSpan(cell.Start, cell.End - cell.Start)) - render.HiddenCount(cell.Start, cell.End);
}
