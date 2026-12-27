using System.Text;
using System.Text.RegularExpressions;

namespace EelDitor.Markdown;

/// <summary>
/// Table rows on the clipboard. Copying puts the rows as Markdown (plain text, for editors) and as an HTML table (for
/// Word, Excel, mail); pasting takes rows from Markdown rows or from tab-separated text (Excel), and writes them as
/// Markdown rows. (An HTML table is read by <c>HtmlToMarkdown.TableCells</c>, which keeps its styles as Word paste does.)
/// </summary>
public static partial class TableClipboard
{
    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex SeparatorRegex();

    /// <summary>
    /// Rows of tab-separated text (Excel, Google Sheets), or null for one line without tabs (plain text). Several
    /// lines without tabs are one column (a column copied from Excel): pasted into a table as text, they broke its row.
    /// A cell with line breaks, which Excel puts in quotes, is one cell with "\n" (each of its lines made a row).
    /// </summary>
    public static List<List<string>>? FromTsv(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        var rows = new List<List<string>> { new() };
        bool quoted = false;
        for (int i = 0; ; i++)
        {
            int end;
            if (QuotedEnd(text, i) is var close and > 0)
            {
                rows[^1].Add(text[(i + 1)..close].Replace("\"\"", "\"").Trim());
                quoted = true;
                end = close + 1;
            }
            else
            {
                end = text.AsSpan(i).IndexOfAny('\t', '\n') is var n and >= 0 ? i + n : text.Length;
                rows[^1].Add(text[i..end].Trim());
            }
            if (end >= text.Length) break;
            if (text[end] == '\n') rows.Add([]);
            i = end;
        }
        return rows is [{ Count: 1 }] && !quoted ? null : rows;
    }

    /// <summary>
    /// The closing quote of a field Excel has quoted: one that starts with a quote, holds a line break or a tab, and ends
    /// with a quote before a tab or the end of the line; -1 for any other field, whose quotes are its text.
    /// </summary>
    private static int QuotedEnd(string text, int start)
    {
        if (start >= text.Length || text[start] != '"') return -1;
        bool needed = false;
        int limit = Math.Min(text.Length, start + 70_000); // Excel's longest cell has 32,767 characters
        for (int i = start + 1; i < limit; i++)
        {
            if (text[i] is '\n' or '\t') needed = true;
            if (text[i] != '"') continue;
            if (i + 1 < text.Length && text[i + 1] == '"') { i++; continue; }
            return needed && (i + 1 == text.Length || text[i + 1] is '\t' or '\n') ? i : -1;
        }
        return -1;
    }

    /// <summary>Markdown table rows in <paramref name="text"/> (every non-empty line a row), separators left out; or null.</summary>
    public static List<string>? MarkdownRows(string text, bool requireClosingPipe = false)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0 || !lines.All(l => l.TrimStart().StartsWith('|')
            && (!requireClosingPipe || l.TrimEnd().EndsWith('|') && l.Trim().Length > 1))) return null;
        return lines.Where(l => !SeparatorRegex().IsMatch(l)).ToList();
    }

    /// <summary>A Markdown row with <paramref name="columns"/> cells (missing ones empty; extra ones joined to the last).</summary>
    public static string Row(IReadOnlyList<string> cells, int columns)
    {
        var list = cells.Select(Escape).ToList();
        if (columns > 0 && list.Count > columns)
            list = [.. list.Take(columns - 1), string.Join(" ", list.Skip(columns - 1).Where(c => c.Length > 0))];
        while (list.Count < columns) list.Add("");
        return "| " + string.Join(" | ", list) + " |";
    }

    /// <summary>A cell's text as Markdown table content: a bare | escaped, a line break written as &lt;br&gt;.</summary>
    public static string Escape(string cell)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < cell.Length; i++)
        {
            char c = cell[i];
            if (c == '\\' && i + 1 < cell.Length) { sb.Append(c).Append(cell[++i]); continue; }
            if (c == '|') sb.Append("\\|");
            else if (c == '\n') sb.Append("<br>");
            else if (c != '\r') sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>A separator row for <paramref name="columns"/> columns.</summary>
    public static string Separator(int columns) => "|" + string.Concat(Enumerable.Repeat("---|", Math.Max(1, columns)));

    /// <summary>
    /// An HTML table of rows of cell HTML (the first row as a header when <paramref name="header"/>), with borders, so
    /// Word and Excel paste it as a table.
    /// </summary>
    public static string HtmlTable(IEnumerable<IReadOnlyList<string>> rows, bool header)
    {
        var sb = new StringBuilder("<table border=\"1\" style=\"border-collapse:collapse\">");
        bool first = true;
        foreach (var row in rows)
        {
            string tag = header && first ? "th" : "td";
            sb.Append("<tr>");
            foreach (var cell in row) sb.Append('<').Append(tag).Append(" style=\"padding:2px 6px\">").Append(cell).Append("</").Append(tag).Append('>');
            sb.Append("</tr>");
            first = false;
        }
        return sb.Append("</table>").ToString();
    }

    /// <summary>The Windows clipboard's "HTML Format" (CF_HTML): a header with byte offsets, then the page, as UTF-8.</summary>
    public static byte[] WindowsHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        string before = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->", after = "<!--EndFragment--></body></html>";
        int headerLength = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0, 0, 0));
        int startHtml = headerLength;
        int startFragment = startHtml + Encoding.UTF8.GetByteCount(before);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        int endHtml = endFragment + Encoding.UTF8.GetByteCount(after);
        return Encoding.UTF8.GetBytes(string.Format(header, startHtml, endHtml, startFragment, endFragment) + before + fragment + after);
    }

    /// <summary>
    /// The HTML in a CF_HTML clipboard value (or the text itself when it has no such header): from StartHTML, or from
    /// StartFragment when StartHTML is -1 (allowed: "no context"). Without either the header itself was pasted as text.
    /// </summary>
    public static string HtmlFromClipboard(byte[] data)
    {
        string text = Encoding.UTF8.GetString(data).TrimEnd('\0');
        int html = text.IndexOf('<');
        string header = html >= 0 ? text[..html] : text;
        if (!header.Contains("StartHTML:", StringComparison.Ordinal) && !header.Contains("StartFragment:", StringComparison.Ordinal)) return text;
        var bytes = Encoding.UTF8.GetBytes(text);
        foreach (string name in new[] { "StartHTML", "StartFragment" })
        {
            var m = Regex.Match(header, name + @":(-?\d{1,10})");
            if (m.Success && long.TryParse(m.Groups[1].Value, out long start) && start > 0 && start < bytes.Length)
                return Encoding.UTF8.GetString(bytes, (int)start, bytes.Length - (int)start);
        }
        // A header without usable offsets: the HTML is what follows it.
        return html >= 0 ? text[html..] : text;
    }
}
