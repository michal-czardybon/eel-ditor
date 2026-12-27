using System.Net;
using Avalonia.Input;
using Avalonia.Input.Platform;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// Copy and paste of the cells of a CSV file. Copy puts the values as tab-separated text (Excel, and this editor,
/// read it as cells) and as an HTML table (Word). Paste writes values into cells, quoting them only when they must
/// be; outside the cells, and as text in the text view, it is typed text.
/// </summary>
public partial class MainWindow
{
    private async Task<bool> CopyCsvCellsAsync(IClipboard clipboard, MarkdownTable table, (List<int> Lines, int FirstCell, int LastCell) block)
    {
        var doc = Editor.Document;
        var rows = new List<List<string>>();
        foreach (int n in block.Lines)
        {
            string line = doc.GetText(doc.GetLineByNumber(n));
            var fields = CsvEdit.RawFields(line, table.Delimiter);
            rows.Add(Enumerable.Range(block.FirstCell, block.LastCell - block.FirstCell + 1)
                .Select(c => c < fields.Count ? CsvDocument.Value(fields[c]) : "").ToList());
        }
        string nl = NewLineAt(block.Lines[0]);
        // Tabs and line breaks inside a value would split it: they become spaces in the tab-separated text.
        string tsv = string.Join(nl, rows.Select(r => string.Join('\t', r.Select(v => v.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '))))) + nl;
        bool header = table.HasHeader && block.Lines.Contains(table.FirstLine + 1);
        string html = TableClipboard.HtmlTable(rows.Select(r => (IReadOnlyList<string>)r.Select(WebUtility.HtmlEncode).ToList()), header);
        var item = new DataTransferItem();
        item.SetText(tsv);
        if (WindowsHtmlFormat is { } windows) item.Set(windows, TableClipboard.WindowsHtml(html));
        else item.Set(OtherHtmlFormat, html);
        var transfer = new DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer);
        SetStatusMessage(Loc.T("Table.Copied", rows.Count));
        return true;
    }

    /// <summary>
    /// Pasting into a CSV file: cells (tab-separated text, Markdown rows, an HTML table) overwrite from the selected or
    /// current cell, the table growing as needed; one line of text in a grid replaces the current cell's value; any
    /// other text is pasted as text (in the text view a CSV file is edited as text).
    /// </summary>
    private async Task PasteIntoCsvAsync(string? html, string? text)
    {
        var view = _markdown!;
        if (MarkdownCommands.TableAtCaret(Editor, view) is var (table, row, column) && table.Syntax == TableSyntax.Csv)
        {
            if (CsvValues(html, text) is { Count: > 0 } values)
            {
                var selection = SelectedCellBlock();
                int target = selection is { } block ? block.Lines.Min() - 1 : table.Rows[row].LineIndex;
                int firstColumn = selection?.FirstCell ?? column;
                ApplyWithCellSelectionUndo(() =>
                {
                    view.GridSelection.Clear();
                    Editor.TextArea.ClearSelection();
                    MarkdownCommands.Apply(Editor.Document, CsvEdit.PasteCells(table, view.Source, target, firstColumn, values));
                    SetStatusMessage(Loc.T("Table.Pasted", values.Count));
                });
                return;
            }
            if (view.TablesAsGrid && !string.IsNullOrEmpty(text))
            {
                // One value into the current cell (a grid row is not edited as text).
                string value = text.TrimEnd('\r', '\n').Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                MarkdownCommands.Apply(Editor.Document, CsvEdit.SetCell(table, view.Source, table.Rows[row].LineIndex, column, value));
                return;
            }
        }
        await PasteTextAsync();
    }

    /// <summary>Cells on the clipboard as values: tab-separated text, Markdown rows, or an HTML table; null otherwise.</summary>
    private static List<List<string>>? CsvValues(string? html, string? text)
    {
        var table = html is not null ? HtmlToMarkdown.TableText(html) : null;
        // Word writes the paragraphs of a cell as lines of the text, which made rows of their own: then the table counts.
        if (text is not null && TableClipboard.FromTsv(text) is { } tsv && !(table is { Alone: true } t && t.Rows.Count < tsv.Count))
            return tsv.Select(r => r.Select(v => v.Replace('\n', ' ')).ToList()).ToList();
        if (text is not null && TableClipboard.MarkdownRows(text) is { Count: > 0 } markdown)
            return markdown.Select(line => RowContents(line).Select(MarkdownCellValue).ToList()).Where(r => r.Count > 0).ToList();
        return table?.Rows;
    }

    /// <summary>The text of a Markdown cell as a CSV value: its line breaks as spaces, its escaped pipes as pipes.</summary>
    private static string MarkdownCellValue(string cell) =>
        System.Text.RegularExpressions.Regex.Replace(cell, @"<br\s*/?>", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Replace("\\|", "|").Replace('\n', ' ').Trim();
}
