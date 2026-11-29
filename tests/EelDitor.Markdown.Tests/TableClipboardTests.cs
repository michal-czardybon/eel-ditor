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
}
