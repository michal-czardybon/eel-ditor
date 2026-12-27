using EelDitor.Markdown;

namespace EelDitor.Markdown.Tests;

public class TableClipboardTests
{
    [Fact]
    public void FromExcelTsv_AndMarkdownRows()
    {
        Assert.Equal([["a", "b"], ["1", "2"]], TableClipboard.FromTsv("a\tb\r\n1\t2\r\n")!);
        Assert.Null(TableClipboard.FromTsv("zwykły tekst"));
        Assert.Null(TableClipboard.FromTsv("zwykły tekst\r\n"));
        // A cell with a line break (Alt+Enter), as Excel writes it; other quotes are the cell's text.
        Assert.Equal([["a", "one\ntwo \"x\"", "c"], ["1", "2", "3"]], TableClipboard.FromTsv("a\t\"one\ntwo \"\"x\"\"\"\tc\r\n1\t2\t3\r\n")!);
        Assert.Equal([["one\ntwo"]], TableClipboard.FromTsv("\"one\ntwo\"\r\n")!);
        Assert.Equal([["\"a\" b", "\"c\""], ["\"d", ""]], TableClipboard.FromTsv("\"a\" b\t\"c\"\n\"d\t")!);
        Assert.Equal([["x"], ["y"]], TableClipboard.FromTsv("x\r\ny\r\n")!);   // one column from Excel
        Assert.Equal(["| a | b |", "| 1 | 2 |"], TableClipboard.MarkdownRows("| a | b |\n|---|---|\n| 1 | 2 |\n")!);
        Assert.Null(TableClipboard.MarkdownRows("| a |\nnie wiersz"));
    }

    [Fact]
    public void ExtraCells_GoToTheLastColumn() =>
        Assert.Equal("| a | b c |", TableClipboard.Row(["a", "b", "c"], 2));

    [Fact]
    public void WindowsHtml_OffsetsPointAtTheFragment()
    {
        string fragment = TableClipboard.HtmlTable([["<b>zażółć</b>", "x"]], header: true);
        byte[] data = TableClipboard.WindowsHtml(fragment);
        string text = System.Text.Encoding.UTF8.GetString(data);
        int Offset(string name) => int.Parse(System.Text.RegularExpressions.Regex.Match(text, name + @":(\d+)").Groups[1].Value);
        int start = Offset("StartFragment"), end = Offset("EndFragment");
        Assert.Equal(fragment, System.Text.Encoding.UTF8.GetString(data, start, end - start));
        Assert.Equal(data.Length, Offset("EndHTML"));
        Assert.Contains("<th", TableClipboard.HtmlFromClipboard(data));
    }

    /// <summary>
    /// CF_HTML allows StartHTML:-1 (no context): the header was then taken for HTML and its "Version:0.9 StartHTML:-1 …"
    /// pasted as text. The fragment is read instead.
    /// </summary>
    [Fact]
    public void WindowsHtml_WithoutContext_IsReadFromTheFragment()
    {
        const string fragment = "<b>zażółć</b>";
        string Header(int startFragment, int endFragment) =>
            $"Version:0.9\r\nStartHTML:-1\r\nEndHTML:-1\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n";
        int headerLength = System.Text.Encoding.UTF8.GetByteCount(Header(0, 0));
        int end = headerLength + System.Text.Encoding.UTF8.GetByteCount(fragment);
        byte[] data = System.Text.Encoding.UTF8.GetBytes(Header(headerLength, end) + fragment);

        string html = TableClipboard.HtmlFromClipboard(data);

        Assert.Equal(fragment, html);
    }

    /// <summary>Text that is not CF_HTML is HTML as it is.</summary>
    [Fact]
    public void PlainHtml_IsTakenAsItIs() =>
        Assert.Equal("<p>StartHTML: means nothing here</p>", TableClipboard.HtmlFromClipboard(System.Text.Encoding.UTF8.GetBytes("<p>StartHTML: means nothing here</p>")));
}
