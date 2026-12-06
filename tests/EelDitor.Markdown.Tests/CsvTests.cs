using EelDitor.Markdown;

namespace EelDitor.Markdown.Tests;

public class CsvTests
{
    private static string Shown(string line, LineRender render) => InlineStyleEdit.Visible(line, render).Text;

    [Theory]
    [InlineData("a,b,c", new[] { "a", "b", "c" })]
    [InlineData("a,,c,", new[] { "a", "", "c", "" })]
    [InlineData("\"Kowalski, Jan\",5", new[] { "\"Kowalski, Jan\"", "5" })]
    [InlineData("\"say \"\"hi\"\"\",x", new[] { "\"say \"\"hi\"\"\"", "x" })]
    [InlineData(" a , b ", new[] { " a ", " b " })]
    [InlineData("", new[] { "" })]
    public void Fields_AreSplitOutsideQuotes(string line, string[] fields) =>
        Assert.Equal(fields, CsvEdit.RawFields(line, ','));

    [Fact]
    public void AQuotedFieldNotClosedOnItsLine_GoesOverSeveralLines() =>
        Assert.Null(CsvDocument.SplitLine("a,\"two", ','));

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a, b", "\"a, b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData(" spaced ", " spaced ")]
    public void Values_AreQuotedOnlyWhenTheyMust(string value, string field)
    {
        Assert.Equal(field, CsvDocument.FieldText(value, ','));
        Assert.Equal(value, CsvDocument.Value(field));
    }

    [Theory]
    [InlineData("a,b\n1,2", ',')]
    [InlineData("a;b;c\n1,5;2;3", ';')]
    [InlineData("a\tb\n1\t2", '\t')]
    [InlineData("a|b\n1|2", '|')]
    public void TheDelimiter_IsDetected(string text, char delimiter) =>
        Assert.Equal(delimiter, CsvDocument.DetectDelimiter(new StringLineSource(text)));

    [Fact]
    public void Parse_HidesTheQuotes_AlignsTheColumns_AndBoldsAHeader()
    {
        const string text = "Name,Age\n\"Kowalski, Jan\",42\n\"say \"\"hi\"\"\",7\n";
        var doc = CsvDocument.Parse(new StringLineSource(text), ',', null, out bool multi);
        Assert.False(multi);
        var table = Assert.Single(doc.Tables);
        Assert.Equal(TableSyntax.Csv, table.Syntax);
        Assert.Null(table.Separator);
        Assert.True(table.HasHeader);                             // text above numbers
        Assert.Equal(3, table.Rows.Count);                        // the empty last line is no record
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(ColumnAlignment.Right, table.Alignments[1]); // a column of numbers
        var lines = text.Split('\n');
        Assert.Equal("Kowalski, Jan,42", Shown(lines[1], doc.GetLine(1)));
        Assert.Equal("say \"hi\",7", Shown(lines[2], doc.GetLine(2)));
        Assert.Contains(doc.GetLine(0).Styles, s => s.Style.HasFlag(MdStyle.Bold));
        Assert.NotEmpty(doc.GetLine(1).Paddings);                 // columns aligned (display only)
        Assert.True(table.Rows[1].Cells[0].Literal);
    }

    [Theory]
    [InlineData("1,2\n3,4", false)]          // numbers: no header
    [InlineData("a,b\nc,d", true)]           // names over text
    [InlineData("a,a\nc,d", false)]          // repeated name
    [InlineData("a,\nc,d", false)]           // empty name
    [InlineData("ID,,,Name,Kind\n1,x,y,z,w\n2,p,q,r,s", true)]  // some names missing, a text name over numbers
    [InlineData("a,,,b\nc,d,e,f", false)]    // half the names missing, no numbers: a data row
    [InlineData("a;b;\n1;2;\n3;4;", true)]   // every line ends with the delimiter: the empty last column is no name
    public void TheHeader_IsGuessed(string text, bool header) =>
        Assert.Equal(header, CsvDocument.Parse(new StringLineSource(text), ',', null, out _).Tables[0].HasHeader);

    [Fact]
    public void TheSpaceAfterADelimiter_JoinsTheAlignmentOfANumberColumn()
    {
        // "x,1,p" over "y,22,q": the number is aligned right (one cell) after the space that follows the comma.
        var doc = CsvDocument.Parse(new StringLineSource("a,b,c\nx,1,p\ny,22,q"), ',', null, out _);
        Assert.Equal([new Padding(2, 2, ' '), new Padding(4, 1, ' ')], doc.GetLine(1).Paddings);
        Assert.Equal([new Padding(2, 1, ' '), new Padding(5, 1, ' ')], doc.GetLine(2).Paddings);
    }

    [Fact]
    public void AGridThatMayBeWiderThanTheWindow_KeepsWholeWords()
    {
        // Three columns of long words in a narrow window: fitted, words are cut to 4 cells; a CSV grid scrolls
        // sideways instead, so each column keeps its words (up to 12 cells) and at least 6 (or its whole text).
        var source = new StringLineSource("Name,Description,Kind\nKowalski,international cooperation,x\nNowak,abcdefghijklmnopqrstuvwxyz long,y");
        var doc = CsvDocument.Parse(source, ',', null, out _);
        var columns = TableWrap.ColumnTexts(doc.Tables[0], source, doc.GetLine);
        Assert.Equal([8, 12, 4], TableWrap.ColumnWidths(columns, 30, mayOverflow: true));
        Assert.True(TableWrap.ColumnWidths(columns, 30).Sum() <= 30 - 10);
    }

    [Fact]
    public void OneOddValue_DoesNotWidenAColumn_AndAHeaderBreaksAfterAHyphen()
    {
        // A column of small numbers with one "not a number" in it, named "keyboard-intensity": the column is as wide
        // as a typical cell's word or a part of the name ("keyboard-"), not as the odd value or the whole name.
        var text = "id,keyboard-intensity\n" + string.Join("\n", Enumerable.Range(0, 40).Select(i => $"{i},{i % 7}"))
            + "\n41,nieliczbowaniezgodność";
        var source = new StringLineSource(text);
        var doc = CsvDocument.Parse(source, ',', null, out _);
        var columns = TableWrap.ColumnTexts(doc.Tables[0], source, doc.GetLine);
        Assert.Equal([2, 9], TableWrap.ColumnWidths(columns, 16, mayOverflow: true));   // the minimum, wider than the window
        Assert.Equal(["keyboard-", "intensity"], TableWrap.WrapCell("keyboard-intensity", 9));
        Assert.Equal(["-12345", "6"], TableWrap.WrapCell("-123456", 6));   // a leading minus is no break
    }

    [Fact]
    public void AFieldOverSeveralLines_ShowsTheFileAsText()
    {
        var doc = CsvDocument.Parse(new StringLineSource("a,\"one\ntwo\",b"), ',', null, out bool multi);
        Assert.True(multi);
        Assert.Empty(doc.Tables);
    }

    private static string Apply(string text, IReadOnlyList<TableEdit> edits)
    {
        var lines = text.Split('\n').ToList();
        foreach (var e in edits.OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            switch (e.Kind)
            {
                case TableEditKind.Replace: lines[e.Line] = lines[e.Line].Remove(e.Column, e.Length).Insert(e.Column, e.Text); break;
                case TableEditKind.InsertLineAfter: lines.Insert(e.Line + 1, e.Text); break;
                case TableEditKind.InsertLineBefore: lines.Insert(e.Line, e.Text); break;
                case TableEditKind.DeleteLine: lines.RemoveAt(e.Line); break;
            }
        }
        return string.Join("\n", lines);
    }

    private static (MarkdownTable Table, StringLineSource Source) Table(string text) =>
        (CsvDocument.Parse(new StringLineSource(text), ',', null, out _).Tables[0], new StringLineSource(text));

    [Fact]
    public void Edits_TouchOnlyTheFieldsTheyChange()
    {
        const string text = "Name,Note\n\"Kowalski, Jan\", spaced \nB,x";
        var (t, src) = Table(text);
        // A value with the delimiter is quoted; the other fields of the line stay as written.
        Assert.Equal("Name,Note\n\"Kowalski, Jan\",\"a, b\"\nB,x", Apply(text, CsvEdit.SetCell(t, src, 1, 1, "a, b")));
        Assert.Empty(CsvEdit.SetCell(t, src, 1, 0, "Kowalski, Jan"));   // same value: nothing written
        Assert.Equal("Name,Note,\n\"Kowalski, Jan\", spaced ,\nB,x,", Apply(text, CsvEdit.InsertColumn(t, src, 1, right: true)));
        Assert.Equal("Note\n spaced \nx", Apply(text, CsvEdit.DeleteColumns(t, src, 0, 0)));
        Assert.Equal("Note,Name\n spaced ,\"Kowalski, Jan\"\nx,B", Apply(text, CsvEdit.MoveColumn(t, src, 0, 1)));
        Assert.Equal("Name,Note\n,\nB,x", Apply(text, CsvEdit.ClearCells(t, src, [1], 0, 1)));
        Assert.Equal("Name,Note\n\"Kowalski, Jan\", spaced \n,\nB,x", Apply(text, CsvEdit.InsertRow(t, 1, below: true)));
        Assert.Equal("Name,Note\nB,x\n\"Kowalski, Jan\", spaced ", Apply(text, CsvEdit.MoveRow(t, src, 1, 1)));
        Assert.Equal("Name,Note\nB,x", Apply(text, CsvEdit.DeleteRows(t, [1])));
    }

    [Fact]
    public void IrregularRows_AreFound_AndRepairedOnlyWhereNoTextIsLost()
    {
        const string text = "a,b,c\n1,2\n\n3,4,5\n6,7,8,\n9,10,11,x\n12,13,14";
        var (t, src) = Table(text);
        var issues = CsvDocument.Check(t, src);
        Assert.Equal(3, issues.Usual);
        Assert.Equal([1], issues.TooFew);
        Assert.Equal([4, 5], issues.TooMany);
        Assert.Equal([2], issues.Blank);
        Assert.Equal([1, 2, 4, 5], issues.Lines);
        Assert.Equal((2, 3), issues.Flagged(t.Rows[1]));   // the missing field
        Assert.Equal((0, 3), issues.Flagged(t.Rows[2]));   // an empty line, all of it
        Assert.Equal((3, 4), issues.Flagged(t.Rows[5]));   // the extra field
        Assert.Null(issues.Flagged(t.Rows[3]));
        // Padded, the empty extra field removed, the empty line deleted; the extra "x" is left for the author.
        Assert.Equal("a,b,c\n1,2,\n3,4,5\n6,7,8\n9,10,11,x\n12,13,14", Apply(text, CsvEdit.Repair(t, src, issues)));
    }

    [Fact]
    public void InAFileOfOneColumn_AnEmptyLineIsAnEmptyValue()
    {
        var (t, src) = Table("name\nAnna\n\nJan");
        Assert.Equal(0, CsvDocument.Check(t, src).Count);
    }

    [Fact]
    public void TheLineOfAnUnclosedQuote_IsFound() =>
        Assert.Equal(1, CsvDocument.FirstOpenQuote(new StringLineSource("a,b\nc,\"d\ne\""), ','));

    [Fact]
    public void Paste_OverwritesFromACell_AndAddsRows()
    {
        const string text = "a,b\n1,2";
        var (t, src) = Table(text);
        var edits = CsvEdit.PasteCells(t, src, 1, 1, [["x;y", "z"], ["p, q", "r"], ["s", "t"]]);
        Assert.Equal("a,b\n1,x;y,z\n,\"p, q\",r\n,s,t", Apply(text, edits));
    }
}
