using EelDitor.Core.Html;

namespace EelDitor.Core.Tests;

/// <summary>Formatted text pasted from Word (and other word processors) becomes Markdown.</summary>
public class HtmlToMarkdownTests
{
    // What Word puts on the clipboard (shortened): lists are paragraphs with mso-list styles and the bullet or number
    // typed in a span with mso-list:Ignore inside conditional comments.
    private const string Word = """
        <html xmlns:o="urn:schemas-microsoft-com:office:office" xmlns:w="urn:schemas-microsoft-com:office:word">
        <head><meta name=Generator content="Microsoft Word 15"><style>p.MsoNormal {margin:0cm;}</style></head>
        <body lang=PL>
        <!--StartFragment-->
        <h1>Tytuł</h1>
        <p class=MsoNormal>Zwykły <b>pogrubiony</b> i <i>kursywa</i>
        tekst, <a href="https://example.org/a b">link</a>.<o:p></o:p></p>
        <p class=MsoListParagraphCxSpFirst style='text-indent:-18.0pt;mso-list:l0 level1 lfo1'><![if !supportLists]><span
        style='font-family:Symbol'><span style='mso-list:Ignore'>·<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp;&nbsp;
        </span></span></span><![endif]>Pierwszy<o:p></o:p></p>
        <p class=MsoListParagraphCxSpMiddle style='margin-left:72.0pt;text-indent:-18.0pt;mso-list:l0 level2 lfo1'><![if !supportLists]><span
        style='font-family:"Courier New"'><span style='mso-list:Ignore'>o<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp;
        </span></span></span><![endif]>Zagnieżdżony<o:p></o:p></p>
        <p class=MsoListParagraphCxSpLast style='text-indent:-18.0pt;mso-list:l0 level1 lfo1'><![if !supportLists]><span
        style='font-family:Symbol'><span style='mso-list:Ignore'>·<span>&nbsp;&nbsp;&nbsp; </span></span></span><![endif]>Drugi
        z *gwiazdką*<o:p></o:p></p>
        <p class=MsoNormal><o:p>&nbsp;</o:p></p>
        <p class=MsoListParagraphCxSpFirst style='mso-list:l1 level1 lfo2'><![if !supportLists]><span style='mso-list:Ignore'>1.<span>&nbsp;&nbsp;
        </span></span><![endif]>Jeden<o:p></o:p></p>
        <p class=MsoListParagraphCxSpLast style='mso-list:l1 level1 lfo2'><![if !supportLists]><span style='mso-list:Ignore'>2.<span>&nbsp;&nbsp;
        </span></span><![endif]>Dwa<o:p></o:p></p>
        <table class=MsoTableGrid border=1 cellspacing=0 cellpadding=0>
         <tr><td><p class=MsoNormal><b>Nazwa<o:p></o:p></b></p></td><td><p class=MsoNormal><b>Opis<o:p></o:p></b></p></td></tr>
         <tr><td><p class=MsoNormal>a<o:p></o:p></p></td><td><p class=MsoNormal>b | c<o:p></o:p></p><p class=MsoNormal>d<o:p></o:p></p></td></tr>
        </table>
        <!--EndFragment-->
        </body></html>
        """;

    [Fact]
    public void Word_ListsTablesHeadingsAndStyles()
    {
        Assert.True(HtmlToMarkdown.IsFromWordProcessor(Word));
        Assert.Equal(
            "# Tytuł\n\n" +
            "Zwykły **pogrubiony** i *kursywa* tekst, [link](https://example.org/a%20b).\n\n" +
            "- Pierwszy\n  - Zagnieżdżony\n- Drugi z \\*gwiazdką\\*\n\n" +
            "1. Jeden\n2. Dwa\n\n" +
            "| Nazwa | Opis |\n|---|---|\n| a | b \\| c<br>d |",
            HtmlToMarkdown.Convert(Word));
    }

    [Fact]
    public void GoogleDocs_StylesFromCss_AndAWrapperAroundTheBlocks()
    {
        const string html = """
            <meta charset="utf-8"><b style="font-weight:normal;" id="docs-internal-guid-1234"><p dir="ltr"><span style="font-weight:700;">Mocny</span><span style="font-weight:400;"> zwykły </span><span style="font-style:italic;">pochyły</span></p><ol><li dir="ltr"><p dir="ltr"><span>Raz</span></p></li><li dir="ltr"><p dir="ltr"><span>Dwa</span></p><ul><li><p><span>pod</span></p></li></ul></li></ol></b>
            """;
        Assert.True(HtmlToMarkdown.IsFromWordProcessor(html));
        Assert.Equal("**Mocny** zwykły *pochyły*\n\n1. Raz\n2. Dwa\n   - pod", HtmlToMarkdown.Convert(html));
    }

    [Fact]
    public void AWebPage_IsNotAWordProcessor() =>
        Assert.False(HtmlToMarkdown.IsFromWordProcessor("<html><body><p>Hello <b>web</b></p></body></html>"));

    private static string InWord(string body) => "<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><body>" + body + "</body></html>";

    [Theory]
    // A style over a line break: the editor reads Markdown line by line, so it is closed and opened again.
    [InlineData("<p class=MsoNormal><b>one<br>two</b> rest</p>", "**one**\n**two** rest")]
    [InlineData("<p class=MsoNormal><b>Title<br></b>next</p>", "**Title**\nnext")]
    // Punctuation at the edge of a style, next to a letter: outside the markers ("**Uwaga:**tekst" closes nothing).
    [InlineData("<p class=MsoNormal><b>Uwaga:</b>tekst</p>", "**Uwaga**:tekst")]
    [InlineData("<p class=MsoNormal>słowo<b>(a)</b></p>", "słowo(**a)**")]
    [InlineData("<p class=MsoNormal><b>„cytat”</b>dalej</p>", "**„cytat**”dalej")]
    // Sub/superscript with spaces and a highlight inside a word: tags, which work anywhere.
    [InlineData("<p class=MsoNormal>x<sub>a b</sub> y</p>", "x<sub>a b</sub> y")]
    [InlineData("<p class=MsoNormal>H<sub>2</sub>O</p>", "H~2~O")]
    [InlineData("<p class=MsoNormal><s>a</s><sub>b</sub></p>", "~~a~~<sub>b</sub>")]
    [InlineData("<p class=MsoNormal>x<mark>hl</mark>y</p>", "x<mark>hl</mark>y")]
    // Text that Markdown would read as markup stays text.
    [InlineData("<p class=MsoNormal>a==b ~x~ 2^3^</p>", "a\\==b \\~x\\~ 2\\^3\\^")]
    [InlineData("<p class=MsoNormal>text &lt;br&gt; here</p>", "text \\<br> here")]
    [InlineData("<p class=MsoNormal>---</p>", "\\---")]
    [InlineData("<p class=MsoNormal>a<br># b</p>", "a\n\\# b")]
    [InlineData("<p class=MsoNormal><code>a`b</code></p>", "``a`b``")]
    // A character reference written as text showed as its character, and dollars around a word as math.
    [InlineData("<p class=MsoNormal>Write &amp;copy; or &amp;#169; &amp; more</p>", "Write \\&copy; or \\&#169; & more")]
    [InlineData("<p class=MsoNormal>Variables $a$ and <b>$b$</b>, US$5, $ 3</p>", "Variables \\$a$ and **\\$b$**, US$5, $ 3")]
    public void WordStyles_AreWrittenSoThatTheirMarkersWork(string body, string markdown) =>
        Assert.Equal(markdown, HtmlToMarkdown.Convert(InWord(body)));

    [Fact]
    public void ABoldHeaderRowWithAnEmptyCorner_IsTheHeader()
    {
        // As Word writes it: the paste failed on the empty cell and nothing happened (user's report).
        const string html = "<html xmlns:w=\"urn:schemas-microsoft-com:office:word\"><body><table>"
            + "<tr><td><p class=MsoNormal><b><o:p>&nbsp;</o:p></b></p></td><td><p class=MsoNormal><b>polski</b></p></td><td></td></tr>"
            + "<tr><td><p class=MsoNormal>1</p></td><td><p class=MsoNormal>stół</p></td><td><p class=MsoNormal>x</p></td></tr></table></body></html>";
        Assert.Equal("|  | polski |  |\n|---|---|---|\n| 1 | stół | x |", HtmlToMarkdown.Convert(html).Trim());
    }

    [Fact]
    public void AHeaderRowPartlyBold_IsNotUnbolded()
    {
        // The outer stars of "**Imię** i **nazwisko**" taken off left "Imię** i **nazwisko" in the header.
        string md = HtmlToMarkdown.Convert(InWord("<table><tr><td><b>Imię</b> i <b>nazwisko</b></td><td><b>Wiek</b></td></tr><tr><td>Jan</td><td>3</td></tr></table>"));
        Assert.Equal("|  |  |\n|---|---|\n| **Imię** i **nazwisko** | **Wiek** |\n| Jan | 3 |", md);
    }

    [Theory]
    // Merged cells: the others stay in their columns (they moved to the left, "b2" under "A").
    [InlineData("<table><tr><td rowspan=2>A</td><td>b1</td><td>c1</td></tr><tr><td>b2</td><td>c2</td></tr><tr><td>a3</td><td>b3</td><td>c3</td></tr></table>",
        "| A | b1 | c1 |\n|  | b2 | c2 |\n| a3 | b3 | c3 |")]
    [InlineData("<table><tr><td colspan=2>A</td><td>c1</td></tr><tr><td>a2</td><td>b2</td><td>c2</td></tr></table>", "| A |  | c1 |\n| a2 | b2 | c2 |")]
    [InlineData("<table><tr><td>a1</td><td rowspan=2 colspan=2>B</td><td>d1</td></tr><tr><td>a2</td><td>d2</td></tr></table>", "| a1 | B |  | d1 |\n| a2 |  |  | d2 |")]
    // Code and a quote in a cell: a fence and ">" showed as text there.
    [InlineData("<table><tr><td><pre>x = 1\ny = 2</pre></td><td><blockquote><p>q1</p><p>q2</p></blockquote></td></tr></table>", "| `x = 1`<br>`y = 2` | q1<br>q2 |")]
    public void TablesFromWord_KeepTheirColumnsAndText(string table, string rows) =>
        Assert.EndsWith("---|\n" + rows, HtmlToMarkdown.Convert(InWord(table)));

    [Fact]
    public void Code_InAListItem_AndWithAFenceInside()
    {
        Assert.Equal("- a `x = 1` `y = 2`", HtmlToMarkdown.Convert(InWord("<ul><li>a<pre>x = 1\ny = 2</pre></li></ul>")));
        Assert.Equal("````\n```\na\n```\n````", HtmlToMarkdown.Convert(InWord("<pre>```\na\n```</pre>")));
    }

    [Fact]
    public void AnAddressWithBrackets_StaysALink() => // only the closing one was escaped, which left the link open
        Assert.Equal("[t](https://pl.wikipedia.org/wiki/Tabela_%28HTML%29)", HtmlToMarkdown.Convert(InWord("<p class=MsoNormal><a href=\"https://pl.wikipedia.org/wiki/Tabela_(HTML)\">t</a></p>")));

    [Fact]
    public void TableText_HasNoMarkup()
    {
        var (rows, alone) = HtmlToMarkdown.TableText(InWord("<table><tr><td><p><b>1. a_b*</b></p><p>c</p></td><td rowspan=2>x</td><td>&nbsp;</td></tr></table>"))!.Value;
        Assert.Equal([["1. a_b* c", "x", ""]], rows);
        Assert.True(alone);
        Assert.False(HtmlToMarkdown.TableText(InWord("<p>text</p><table><tr><td>a</td></tr></table>"))!.Value.Alone);
    }

    [Fact]
    public void ATableInACell_GivesALinePerRow()
    {
        string md = HtmlToMarkdown.Convert("<table><tr><td>a<table><tr><td>b</td><td>c</td></tr><tr><td>d</td></tr></table></td></tr></table>");
        Assert.Equal("|  |\n|---|\n| a<br>b · c<br>d |", md);
    }

    [Fact]
    public void TableCells_FromWord_KeepStylesAndLines()
    {
        // The shape Word puts on the clipboard: paragraphs, spans, &nbsp;, bold, a line break.
        const string html = """
            <html><body><!--StartFragment--><table class=MsoTableGrid border=1>
            <tr><td width=100><p class=MsoNormal><b><span lang=PL>Słowo</span></b><o:p></o:p></p></td>
                <td><p class=MsoNormal>Znaczenie&nbsp;1</p><p class=MsoNormal>druga linia</p></td></tr>
            <tr><td><p>a | b</p></td><td><p><i>kursywa</i> i tekst</p></td></tr>
            <tr><td><b>Hello </b>world</td><td><em> e </em>f</td></tr>
            </table><!--EndFragment--></body></html>
            """;
        var (rows, header) = HtmlToMarkdown.TableCells(html)!.Value;
        Assert.False(header);
        Assert.Equal(["**Słowo**", "Znaczenie 1\ndruga linia"], rows[0]);
        Assert.Equal(["a | b", "*kursywa* i tekst"], rows[1]);
        // The regex reader this replaced wrote "**Hello **world" and "* e *f", whose stars showed.
        Assert.Equal(["**Hello** world", "*e* f"], rows[2]);
    }

    [Theory]
    [InlineData("<table><tr><td>a</td></tr></table>", false)]                       // Word: no header
    [InlineData("<table><tr><th>a</th></tr><tr><td>b</td></tr></table>", true)]
    [InlineData("<table><thead><tr><td>a</td></tr></thead></table>", true)]
    public void TableCells_HeaderOnlyWhenMarked(string html, bool header) => Assert.Equal(header, HtmlToMarkdown.TableCells(html)!.Value.Header);

    [Fact]
    public void ConvertForCell_GivesLinesOfInlineMarkdown() =>
        Assert.Equal("**X**\nY\n• one", HtmlToMarkdown.ConvertForCell(InWord("<p class=MsoNormal><b>X</b></p><p class=MsoNormal>Y</p><ul><li>one</li></ul>")));

    [Fact]
    public void ATableWithoutAHeader_GetsAnEmptyOne()
    {
        string md = HtmlToMarkdown.Convert("<table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>");
        Assert.Equal("|  |  |\n|---|---|\n| a | b |\n| c | d |", md);
    }

    [Theory]
    [InlineData("<p>call load_from_sqlite(sqlite_conn, pg_conn) now</p>", "call load_from_sqlite(sqlite_conn, pg_conn) now")]
    [InlineData("<p>MAX__VALUE and v1_2</p>", "MAX__VALUE and v1_2")]
    [InlineData("<p>__init__.py and _private and trailing_</p>", "\\_\\_init\\_\\_.py and \\_private and trailing\\_")]
    [InlineData("<p>2*3*4</p>", "2\\*3\\*4")]
    public void AnUnderscoreInsideAWord_GetsNoBackslash(string html, string expected)
    {
        // Obsidian users' report: every "_" of code pasted from a web page got a backslash (in the file and its diff),
        // though inside a word it is never emphasis (docs/CODE_REVIEW.md, 31).
        Assert.Equal(expected, HtmlToMarkdown.Convert(html));
    }
}
