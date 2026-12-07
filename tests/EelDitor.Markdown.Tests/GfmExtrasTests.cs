namespace EelDitor.Markdown.Tests;

/// <summary>
/// GitHub Markdown that was missing: setext headings, character references, &lt;kbd&gt;, &lt;details&gt; with
/// &lt;summary&gt;, HTML comments and math.
/// </summary>
public class GfmExtrasTests
{
    private static LineRender Line(string text, int index) => MarkdownDocument.Parse(text).GetLine(index);

    [Fact]
    public void SetextHeadings_AreHeadings_WithTheirUnderlineDrawnAsALine()
    {
        // "===" was left as text, and "---" under a paragraph became a rule in the preview.
        var doc = MarkdownDocument.Parse("Title\n=====\n\nSection\nin two lines\n---\n\ntext");
        Assert.Equal((MdLineKind.Heading, 1), (doc.GetLine(0).Kind, doc.GetLine(0).HeadingLevel));
        Assert.Equal((MdLineKind.Rule, 1), (doc.GetLine(1).Kind, doc.GetLine(1).HeadingLevel));
        Assert.Equal((MdLineKind.Heading, 2), (doc.GetLine(3).Kind, doc.GetLine(3).HeadingLevel));
        Assert.Equal((MdLineKind.Heading, 2), (doc.GetLine(4).Kind, doc.GetLine(4).HeadingLevel));
        Assert.Equal((MdLineKind.Rule, 2), (doc.GetLine(5).Kind, doc.GetLine(5).HeadingLevel));
        Assert.Contains(doc.GetLine(0).Styles, s => s.Style.HasFlag(MdStyle.Heading));
        Assert.Equal("<h1>Title</h1>\n<h2>Section\nin two lines</h2>\n<p>text</p>\n", MarkdownHtml.Body("Title\n=====\n\nSection\nin two lines\n---\n\ntext"));
    }

    [Theory]
    [InlineData("- item\n---")]          // a list item: the rule ends the list
    [InlineData("> quote\n---")]
    [InlineData("text\n- - -")]          // spaces inside: a rule
    [InlineData("\n---")]
    public void AnUnderlineUnderNoParagraph_IsARule(string text)
    {
        var doc = MarkdownDocument.Parse(text);
        Assert.Equal(MdLineKind.Rule, doc.GetLine(1).Kind);
        Assert.Equal(0, doc.GetLine(1).HeadingLevel);
        Assert.NotEqual(MdLineKind.Heading, doc.GetLine(0).Kind);
    }

    [Fact]
    public void CharacterReferences_AreFound_OutsideCode_AndExportedAsWritten()
    {
        // The preview showed "AT&amp;T" (encoded twice).
        const string text = "AT&amp;T &copy; &#169; &#x41; &nope; & `&amp;`";
        var r = Line(text, 0);
        Assert.Equal(["&", "©", "©", "A"], r.Entities.Select(e => e.Text));
        Assert.Equal(text.IndexOf("&amp;", StringComparison.Ordinal), r.Entities[0].Start);
        Assert.Equal("<p>AT&amp;T &copy; &#169; &#x41; &amp;nope; &amp; <code>&amp;amp;</code></p>\n", MarkdownHtml.Body(text));
    }

    [Fact]
    public void Kbd_IsAKey_InTheTextAndTheExport()
    {
        var r = Line("Press <kbd>Ctrl</kbd>+<kbd>C</kbd>", 0);
        Assert.Equal("Press Ctrl+C", r.Display("Press <kbd>Ctrl</kbd>+<kbd>C</kbd>"));
        Assert.Contains(r.Styles, s => s.Style.HasFlag(MdStyle.Kbd));
        Assert.Equal("<p>Press <kbd>Ctrl</kbd>+<kbd>C</kbd></p>\n", MarkdownHtml.Body("Press <kbd>Ctrl</kbd>+<kbd>C</kbd>"));
    }

    [Fact]
    public void Details_FoldTheMarkdownBetweenThem_WithTheirSummary()
    {
        const string text = "<details>\n<summary>More **info**</summary>\n\nHidden *text*\n\n</details>";
        var doc = MarkdownDocument.Parse(text);
        Assert.Contains(doc.GetLine(0).Styles, s => s.Style.HasFlag(MdStyle.HtmlTag));          // shown dimmed
        Assert.Equal("More info", doc.GetLine(1).Display("<summary>More **info**</summary>"));   // tags hidden, bold
        Assert.Equal("<details>\n<summary>More info</summary>\n<p>Hidden <em>text</em></p>\n</details>\n", MarkdownHtml.Body(text));
        Assert.Equal("<details open>\n<summary>Inline</summary>\n<p>Body</p>\n</details>\n",
            MarkdownHtml.Body("<details open><summary>Inline</summary>\n\nBody\n</details>"));
    }

    [Fact]
    public void HtmlComments_AreDimmedInTheText_AndLeftOutOfTheExport()
    {
        var r = Line("Text<!-- note -->more", 0);
        Assert.Contains(r.Styles, s => s.Style.HasFlag(MdStyle.Comment) && s.Start == 4);
        Assert.Equal("<p>Textmore</p>\n", MarkdownHtml.Body("Text<!-- note -->more"));

        var doc = MarkdownDocument.Parse("<!--\nhidden\n**not bold**\n-->\nAfter");
        Assert.True(doc.GetLine(0).CommentContinues);
        Assert.Equal([MdLineKind.Comment, MdLineKind.Comment, MdLineKind.Comment, MdLineKind.Normal], Enumerable.Range(1, 4).Select(i => doc.GetLine(i).Kind));
        Assert.Equal("<p>After</p>\n", MarkdownHtml.Body("<!--\nhidden\n**not bold**\n-->\nAfter"));
    }

    [Theory]
    [InlineData("a $x^2$ b", "x^2")]
    [InlineData("a $$E=mc^2$$ b", "E=mc^2")]
    [InlineData("a $`\\sqrt{2}`$ b", "\\sqrt{2}")]
    public void Math_InALine_HidesItsDollars(string text, string tex)
    {
        var r = Line(text, 0);
        var math = Assert.Single(r.Styles, s => s.Style.HasFlag(MdStyle.Math));
        Assert.Equal(tex, text[math.Start..math.End]);
        Assert.Equal("a " + tex + " b", r.Display(text));
    }

    [Theory]
    [InlineData("costs $5 and $10")]
    [InlineData("US$7 or $HOME")]
    [InlineData("a $ b $ c")]
    [InlineData("escaped \\$x\\$")]
    public void Dollars_ThatAreNotMath_StayText(string text) =>
        Assert.DoesNotContain(Line(text, 0).Styles, s => s.Style.HasFlag(MdStyle.Math));

    [Fact]
    public void MathBlocks_AreMathLines_AndExportedAsMath()
    {
        const string text = "$$\n\\frac{a}{b} \\le \\alpha\n$$\n\ntext";
        var doc = MarkdownDocument.Parse(text);
        Assert.Equal([MdLineKind.MathDelimiter, MdLineKind.Math, MdLineKind.MathDelimiter], Enumerable.Range(0, 3).Select(i => doc.GetLine(i).Kind));
        Assert.Equal("<div class=\"math\"><sup><i>a</i></sup>⁄<sub><i>b</i></sub> ≤ α</div>\n<p>text</p>\n", MarkdownHtml.Body(text));
        Assert.Equal("<div class=\"math\">ℝ → ∞</div>\n", MarkdownHtml.Body("```math\n\\mathbb{R} \\to \\infty\n```"));
        Assert.Contains("<span class=\"math display\">", MarkdownHtml.Body("a $$x$$ b"));    // no div inside a paragraph
    }

    [Theory]
    [InlineData("x^2", "<i>x</i><sup>2</sup>")]
    [InlineData("x_{i+1}", "<i>x</i><sub><i>i</i> + 1</sub>")]
    [InlineData("\\sqrt{2}", "√(2)")]
    [InlineData("\\sqrt[3]{x}", "<sup>3</sup>√(<i>x</i>)")]
    [InlineData("\\sin x", "sin\u2009<i>x</i>")]
    [InlineData("\\text{if } x", "if <i>x</i>")]
    [InlineData("\\left( a \\right)", "(<i>a</i>)")]
    [InlineData("a - b", "<i>a</i> − <i>b</i>")]
    [InlineData("\\unknown", "\\unknown")]
    public void TexHtml_ShowsCommonMath(string tex, string html) =>
        Assert.Equal($"<span class=\"math\">{html}</span>", TexHtml.ToHtml(tex, display: false));
}
