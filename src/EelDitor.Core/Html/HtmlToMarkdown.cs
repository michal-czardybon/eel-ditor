using System.Text;
using System.Text.RegularExpressions;

namespace EelDitor.Core.Html;

/// <summary>
/// Formatted text from a word processor (Word, Outlook, LibreOffice, Google Docs), as HTML on the clipboard, turned into
/// Markdown as far as Markdown goes: paragraphs, headings, bulleted and numbered lists (nested too, also Word's lists,
/// which are paragraphs with <c>mso-list</c> styles and the number typed in), tables, bold, italic, strikethrough,
/// code, highlight, sub- and superscript, links, quotes, code blocks and rules. Everything else (fonts, colours, sizes,
/// images, footnotes, comments) is left out; the text stays.
/// </summary>
public static partial class HtmlToMarkdown
{
    /// <summary>Whether the HTML comes from a word processor (not a web page): then a paste keeps its formatting.</summary>
    public static bool IsFromWordProcessor(string html) =>
        html.Contains("urn:schemas-microsoft-com:office", StringComparison.OrdinalIgnoreCase)
        || WordGenerator().IsMatch(html)
        || html.Contains("class=Mso", StringComparison.Ordinal) || html.Contains("class=\"Mso", StringComparison.Ordinal)
        || html.Contains("docs-internal-guid", StringComparison.Ordinal);

    [GeneratedRegex("<meta[^>]+name=\"?Generator\"?[^>]+content=\"?(Microsoft Word|LibreOffice|OpenOffice)", RegexOptions.IgnoreCase)]
    private static partial Regex WordGenerator();

    [GeneratedRegex(@"mso-list\s*:\s*l\d+\s+level(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MsoListLevel();

    [GeneratedRegex(@"^\s*(\d+|[a-zA-Z]|[ivxlcdmIVXLCDM]+)[.)]")]
    private static partial Regex OrderedMarker();

    [Flags]
    private enum Style { None = 0, Bold = 1, Italic = 2, Strike = 4, Code = 8, Mark = 16, Sub = 32, Sup = 64 }

    /// <summary>A piece of inline text with one style; Text "\n" is a line break.</summary>
    private readonly record struct Span(string Text, Style Style, string? Link);

    private sealed record MdBlock(string Kind, string Text, int Level = 0, bool Ordered = false, int Number = 0)
    {
        /// <summary>The cells of a "table" block (for a table inside a table cell).</summary>
        public List<List<string>>? Rows { get; init; }

        /// <summary>What a "quote" block holds (for a quote inside a table cell or a list item).</summary>
        public List<MdBlock>? Inner { get; init; }
    }

    /// <summary>The Markdown for the HTML; lines separated by "\n".</summary>
    public static string Convert(string html)
    {
        var root = HtmlParser.Parse(html);
        var body = root.Find("body") ?? root;
        var blocks = new List<MdBlock>();
        Blocks(body, blocks, listLevel: 0);
        return Write(blocks);
    }

    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
        { "head", "style", "script", "title", "xml", "meta", "link", "img", "svg", "object", "iframe", "video", "audio", "canvas", "button", "input", "select", "textarea" };

    private static readonly HashSet<string> BlockNames = new(StringComparer.Ordinal)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "table", "blockquote", "pre", "hr", "section",
        "article", "header", "footer", "main", "nav", "aside", "figure", "figcaption", "dl", "dt", "dd", "address", "center",
    };

    private static bool IsBlock(HtmlNode n) => n is HtmlElement e && BlockNames.Contains(e.Name);

    /// <summary>The blocks of an element's children; inline content between blocks makes a paragraph.</summary>
    private static void Blocks(HtmlElement parent, List<MdBlock> blocks, int listLevel)
    {
        var inline = new List<HtmlNode>();
        void FlushInline()
        {
            if (inline.Count == 0) return;
            string text = Inline(inline);
            inline.Clear();
            if (text.Trim().Length > 0) blocks.Add(new MdBlock("p", EscapeLineStart(text.Trim())));
        }
        foreach (var node in parent.Children)
        {
            if (node is HtmlElement { Name: var skip } && Skipped.Contains(skip)) continue;
            if (!IsBlock(node))
            {
                // An inline element around blocks (Google Docs wraps the whole text in <b style="font-weight:normal">)
                // is only a container.
                if (node is HtmlElement wrapper && wrapper.Descendants().Any(IsBlock))
                {
                    FlushInline();
                    Blocks(wrapper, blocks, listLevel);
                }
                else inline.Add(node);
                continue;
            }
            FlushInline();
            Block((HtmlElement)node, blocks, listLevel);
        }
        FlushInline();
    }

    private static void Block(HtmlElement e, List<MdBlock> blocks, int listLevel)
    {
        switch (e.Name)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                string heading = Inline(e.Children, Style.Bold).Trim().Replace("\n", " ");
                if (heading.Length > 0) blocks.Add(new MdBlock("h", heading, e.Name[1] - '0'));
                return;
            case "p" or "div" when MsoListLevel().Match(e.Attr("style") ?? "") is { Success: true } m:
                WordListItem(e, int.Parse(m.Groups[1].Value), blocks);
                return;
            case "p":
                string text = Inline(e.Children).Trim();
                if (text.Length > 0) blocks.Add(new MdBlock("p", EscapeLineStart(text)));
                return;
            case "ul" or "ol":
            {
                int number = int.TryParse(e.Attr("start"), out int start) ? start : 1;
                foreach (var li in e.Elements.Where(c => c.Name == "li"))
                {
                    var (own, nested) = (li.Children.Where(c => c is not HtmlElement { Name: "ul" or "ol" }).ToList(),
                        li.Elements.Where(c => c.Name is "ul" or "ol").ToList());
                    // The item's own text (its paragraphs joined), then its nested lists one level deeper.
                    var parts = new List<MdBlock>();
                    var holder = new HtmlElement("div");
                    foreach (var c in own) holder.Children.Add(c);
                    Blocks(holder, parts, listLevel + 1);
                    // A table in an item goes after it (on one line with the item's text its rows showed as pipes).
                    string item = string.Join(" ", parts.Where(p => p.Kind != "table")
                        .Select(p => (p.Kind is "pre" or "quote" ? CellText([p]) : p.Text).Replace("\n", " "))).Trim();
                    blocks.Add(new MdBlock("li", item, listLevel + 1, e.Name == "ol", number++));
                    blocks.AddRange(parts.Where(p => p.Kind == "table"));
                    foreach (var list in nested) Block(list, blocks, listLevel + 1);
                }
                return;
            }
            case "li":
                blocks.Add(new MdBlock("li", Inline(e.Children).Trim(), listLevel + 1));
                return;
            case "table":
                if (Table(e) is { } table) blocks.Add(table);
                return;
            case "blockquote":
            {
                var inner = new List<MdBlock>();
                Blocks(e, inner, listLevel);
                string quote = Write(inner);
                if (quote.Length > 0) blocks.Add(new MdBlock("quote", string.Join("\n", quote.Split('\n').Select(l => l.Length > 0 ? "> " + l : ">"))) { Inner = inner });
                return;
            }
            case "pre":
                string code = e.InnerText.Replace("\r\n", "\n").Trim('\n');
                if (code.Length > 0) blocks.Add(new MdBlock("pre", code));
                return;
            case "hr":
                blocks.Add(new MdBlock("raw", "---"));
                return;
            default:
                Blocks(e, blocks, listLevel);
                return;
        }
    }

    /// <summary>
    /// A paragraph Word marks as a list item: the number or bullet Word typed in (in a span with
    /// <c>mso-list:Ignore</c>) tells a numbered list from a bulleted one and is left out of the text.
    /// </summary>
    private static void WordListItem(HtmlElement p, int level, List<MdBlock> blocks)
    {
        string? marker = null;
        var ignore = p.Descendants().FirstOrDefault(d => (d.Attr("style") ?? "").Replace(" ", "").Contains("mso-list:Ignore", StringComparison.OrdinalIgnoreCase));
        if (ignore is not null)
        {
            marker = ignore.InnerText.Replace('\u00A0', ' ').Trim();
            ignore.Parent?.Children.Remove(ignore);
        }
        var ordered = marker is not null && OrderedMarker().Match(marker) is { Success: true } om ? om : null;
        int number = ordered is not null && int.TryParse(ordered.Groups[1].Value, out int n) ? n : 0;
        blocks.Add(new MdBlock("li", Inline(p.Children).Trim(), Math.Max(1, level), ordered is not null, number));
    }

    /// <summary>
    /// The rows of the first table in <paramref name="html"/> (Word, Excel, a web page) with each cell as Markdown:
    /// lines of a cell separated by "\n", a bare "|" left as it is (the caller writes the row). <c>Header</c>: the
    /// source marks the first row as a header (<c>&lt;th&gt;</c> or <c>&lt;thead&gt;</c>). Null when there is no table.
    /// It is the same conversion as <see cref="Convert"/>, so a table pasted into a table keeps its styles as well.
    /// </summary>
    public static (List<List<string>> Rows, bool Header)? TableCells(string html)
    {
        var root = HtmlParser.Parse(html);
        if (root.Find("table") is not { } table) return null;
        var rows = TableRows(table);
        if (rows.Count == 0) return null;
        return (rows.Select(r => r.Cells).ToList(), rows[0].Header);
    }

    /// <summary>
    /// The HTML as the content of one table cell (formatted text pasted into a cell): its paragraphs, list items,
    /// headings and a table's rows as lines ("\n"), with inline Markdown only; the caller writes the lines as
    /// &lt;br&gt; and escapes "|".
    /// </summary>
    public static string ConvertForCell(string html)
    {
        var root = HtmlParser.Parse(html);
        var parts = new List<MdBlock>();
        Blocks(root.Find("body") ?? root, parts, 0);
        return CellText(parts);
    }

    /// <summary>
    /// Blocks as the lines of a cell: a list item with its bullet or number, a table a line per row, code as a code span per
    /// line and a quote as its text (a fence or a "&gt;" works only at the start of a line of its own, and showed as text).
    /// </summary>
    private static string CellText(List<MdBlock> parts) => string.Join("\n", parts.Select(b => b.Kind switch
    {
        "li" => (b.Ordered ? b.Number + ". " : "• ") + b.Text,
        "table" => string.Join("\n", b.Rows!.Select(r => string.Join(" · ", r.Where(c => c.Length > 0))).Where(l => l.Length > 0)),
        "pre" => string.Join("\n", b.Text.Split('\n').Select(l => l.Trim().Length > 0 ? CodeSpan(l.TrimEnd()) : "")),
        "quote" => CellText(b.Inner!),
        _ => b.Text,
    }));

    /// <summary>
    /// The rows of the first table as plain text, for values that hold no Markdown (CSV): the lines of a cell joined by spaces.
    /// <c>Alone</c>: there is no text besides the table. Null when there is no table.
    /// </summary>
    public static (List<List<string>> Rows, bool Alone)? TableText(string html)
    {
        var root = HtmlParser.Parse(html);
        if (root.Find("table") is not { } table) return null;
        var rows = TableRows(table, plain: true).Select(r => r.Cells).ToList();
        if (rows.Count == 0) return null;
        return (rows, PlainText(root.Find("body") ?? root, except: table).Length == 0);
    }

    /// <summary>The text of an element without markup, in one line.</summary>
    private static string PlainText(HtmlElement e, HtmlElement? except = null)
    {
        var sb = new StringBuilder();
        void Add(HtmlNode node)
        {
            if (node is HtmlText t) sb.Append(t.Text);
            if (node is not HtmlElement x || Skipped.Contains(x.Name) || ReferenceEquals(x, except)) return;
            bool apart = x.Name is "br" or "tr" or "td" or "th" || BlockNames.Contains(x.Name);
            if (apart) sb.Append(' ');
            foreach (var c in x.Children) Add(c);
            if (apart) sb.Append(' ');
        }
        foreach (var c in e.Children) Add(c);
        return Regex.Replace(sb.ToString().Replace('\u00A0', ' '), @"\s+", " ").Trim();
    }

    /// <summary>
    /// The rows of a table. A merged cell has its text in its first place and leaves the others empty: without them the cells
    /// after it, and those of the rows below a cell merged downwards, moved to the wrong columns.
    /// </summary>
    private static List<(List<string> Cells, bool Header, bool AllBold)> TableRows(HtmlElement table, bool plain = false)
    {
        static int Span(HtmlElement td, string name, int max) => int.TryParse(td.Attr(name), out int n) ? Math.Clamp(n, 1, max) : 1;
        var covered = new Dictionary<int, int>(); // column → how many of the next rows a cell above takes
        var rows = new List<(List<string> Cells, bool Header, bool AllBold)>();
        foreach (var tr in table.Descendants().Where(d => d.Name == "tr" && ReferenceEquals(Closest(d, "table"), table)))
        {
            var cells = new List<string>();
            bool header = tr.Parent?.Name == "thead", allBold = true, any = false;
            int column = 0;
            var down = new List<(int Column, int Rows)>();
            foreach (var td in tr.Elements.Where(c => c.Name is "td" or "th"))
            {
                header |= td.Name == "th";
                while (covered.ContainsKey(column)) column++;
                while (cells.Count < column) cells.Add("");
                int across = Span(td, "colspan", 100), below = Span(td, "rowspan", 1000) - 1;
                for (int c = 0; c < across; c++, column++) if (below > 0) down.Add((column, below));
                if (plain) { cells.Add(PlainText(td)); continue; }
                // A cell's paragraphs and list items are lines of the cell (<br> in Markdown); a table inside the cell
                // gives a line per row (a Markdown cell cannot hold a table).
                var parts = new List<MdBlock>();
                Blocks(td, parts, 0);
                string text = CellText(parts);
                if (parts.Count == 0) text = Inline(td.Children).Trim();
                if (text.Length > 0) { any = true; allBold &= IsAllBold(text); }
                cells.Add(text);
            }
            foreach (int c in covered.Keys.ToList()) if (--covered[c] <= 0) covered.Remove(c);
            foreach (var (c, n) in down) covered[c] = Math.Max(n, covered.GetValueOrDefault(c));
            if (cells.Count > 0) rows.Add((cells, header, any && allBold));
        }
        return rows;
    }

    private static MdBlock? Table(HtmlElement table)
    {
        var rows = TableRows(table);
        if (rows.Count == 0) return null;
        int columns = rows.Max(r => r.Cells.Count);
        // The first row is the header when marked as one, or when it is all bold (Word's header rows usually are).
        bool hasHeader = rows[0].Header || rows.Count > 1 && rows[0].AllBold;
        var lines = new List<string>();
        var head = hasHeader ? rows[0].Cells.Select(c => rows[0].AllBold && !rows[0].Header ? Unbold(c) : c).ToList() : [];
        lines.Add(Row(head, columns));
        lines.Add("|" + string.Concat(Enumerable.Repeat("---|", columns)));
        foreach (var r in rows.Skip(hasHeader ? 1 : 0)) lines.Add(Row(r.Cells, columns));
        return new MdBlock("table", string.Join("\n", lines)) { Rows = rows.Select(r => r.Cells).ToList() };
    }

    private static HtmlElement? Closest(HtmlElement e, string name)
    {
        for (var p = e.Parent; p is not null; p = p.Parent) if (p.Name == name) return p;
        return null;
    }

    /// <summary>
    /// Every line of the cell is one bold span ("**a**", not "**a** i **b**", whose outer stars taken off would leave
    /// "a** i **b").
    /// </summary>
    private static bool IsAllBold(string text) => text.Split('\n').All(l => l.Length > 4 && l.StartsWith("**", StringComparison.Ordinal)
        && l.EndsWith("**", StringComparison.Ordinal) && !l[2..^2].Contains("**", StringComparison.Ordinal));

    /// <summary>The text of a header's cell without its stars; an empty one (the corner of a table) has none.</summary>
    private static string Unbold(string text) => text.Length == 0 ? "" : string.Join("\n", text.Split('\n').Select(l => l[2..^2]));

    private static string Row(List<string> cells, int columns)
    {
        var list = cells.Select(c => c.Replace("|", "\\|").Replace("\n", "<br>").Trim()).ToList();
        while (list.Count < columns) list.Add("");
        return "| " + string.Join(" | ", list) + " |";
    }

    /// <summary>The blocks as Markdown: blank lines between blocks, list items of one list together.</summary>
    private static string Write(List<MdBlock> blocks)
    {
        var sb = new StringBuilder();
        var counters = new Dictionary<int, int>();
        var indents = new List<int>(); // the text indent of each open list level
        MdBlock? previous = null;
        foreach (var b in blocks)
        {
            // Items of one list go together; a list of the other kind (bullets after numbers) is a new list.
            bool listContinues = b.Kind == "li" && previous?.Kind == "li"
                && !(b.Level == 1 && previous.Level == 1 && b.Ordered != previous.Ordered);
            if (sb.Length > 0) sb.Append(listContinues ? "\n" : "\n\n");
            if (b.Kind != "li" || !listContinues) { counters.Clear(); indents.Clear(); }
            switch (b.Kind)
            {
                case "h":
                    sb.Append(new string('#', Math.Clamp(b.Level, 1, 6))).Append(' ').Append(b.Text);
                    break;
                case "li":
                {
                    int level = Math.Max(1, b.Level);
                    foreach (var deeper in counters.Keys.Where(k => k > level).ToList()) counters.Remove(deeper);
                    // A nested item starts under the text of the nearest item above it of a lower level.
                    if (indents.Count > level - 1) indents.RemoveRange(level - 1, indents.Count - (level - 1));
                    int indent = level == 1 || indents.Count == 0 ? 0 : indents[^1];
                    string marker;
                    if (b.Ordered)
                    {
                        int number = b.Number > 0 && !counters.ContainsKey(level) ? b.Number
                            : counters.TryGetValue(level, out int last) ? last + 1 : Math.Max(1, b.Number);
                        counters[level] = number;
                        marker = number + ". ";
                    }
                    else { counters.Remove(level); marker = "- "; }
                    indents.Add(indent + marker.Length);
                    string pad = new(' ', indent);
                    sb.Append(pad).Append(marker).Append(b.Text.Replace("\n", "\n" + new string(' ', indent + marker.Length)));
                    break;
                }
                case "pre":
                    string fence = new('`', Math.Max(3, LongestBackticks(b.Text) + 1));
                    sb.Append(fence).Append('\n').Append(b.Text).Append('\n').Append(fence);
                    break;
                default:
                    sb.Append(b.Text);
                    break;
            }
            previous = b;
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- inline content

    private static string Inline(IEnumerable<HtmlNode> nodes, Style hidden = Style.None)
    {
        var spans = new List<Span>();
        foreach (var n in nodes) Collect(n, Style.None, null, spans);
        return Serialize(spans, hidden);
    }

    private static void Collect(HtmlNode node, Style style, string? link, List<Span> spans)
    {
        if (node is HtmlText t)
        {
            string text = Regex.Replace(t.Text.Replace('\u00A0', ' '), @"\s+", " ");
            if (text.Length > 0) spans.Add(new Span(text, style, link));
            return;
        }
        if (node is not HtmlElement e || Skipped.Contains(e.Name)) return;
        string css = (e.Attr("style") ?? "").Replace(" ", "").ToLowerInvariant();
        if (css.Contains("mso-list:ignore") || css.Contains("display:none")) return;
        switch (e.Name)
        {
            case "br": spans.Add(new Span("\n", style, link)); return;
            case "b" or "strong": style |= Style.Bold; break;
            case "i" or "em" or "cite" or "dfn": style |= Style.Italic; break;
            case "s" or "strike" or "del": style |= Style.Strike; break;
            case "code" or "kbd" or "samp" or "tt": style |= Style.Code; break;
            case "mark": style |= Style.Mark; break;
            case "sub": style |= Style.Sub; break;
            case "sup": style |= Style.Sup; break;
            case "a" when e.Attr("href") is { Length: > 0 } href && !href.StartsWith('#') && !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase):
                link = href;
                break;
        }
        // Styles given by CSS (Google Docs, LibreOffice): bold by weight, italic, strikethrough; "normal" undoes them.
        if (css.Contains("font-weight:bold") || css.Contains("font-weight:700") || css.Contains("font-weight:600")) style |= Style.Bold;
        else if (css.Contains("font-weight:normal") || css.Contains("font-weight:400")) style &= ~Style.Bold;
        if (css.Contains("font-style:italic")) style |= Style.Italic;
        else if (css.Contains("font-style:normal")) style &= ~Style.Italic;
        if (css.Contains("line-through")) style |= Style.Strike;
        if (css.Contains("vertical-align:super")) style |= Style.Sup;
        if (css.Contains("vertical-align:sub")) style |= Style.Sub;
        foreach (var c in e.Children) Collect(c, style, link, spans);
    }

    private static readonly (Style Style, string Marker)[] Markers =
        [(Style.Bold, "**"), (Style.Italic, "*"), (Style.Strike, "~~"), (Style.Mark, "=="), (Style.Sub, "~"), (Style.Sup, "^")];

    private static readonly (Style Style, string Tag)[] Tags = [(Style.Mark, "mark"), (Style.Sub, "sub"), (Style.Sup, "sup")];

    /// <summary>Punctuation as Markdown's emphasis rules count it (symbols too, like the editor's parser).</summary>
    private static bool IsPunct(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    /// <summary>A character that neither opens nor closes emphasis next to it: not a space, not punctuation.</summary>
    private static bool IsWordChar(char c) => !char.IsWhiteSpace(c) && !IsPunct(c);

    /// <summary>
    /// The spans as Markdown: neighbouring spans of the same style and link are one run; markers hug the text (spaces
    /// go outside them); styles in <paramref name="hidden"/> are not written (a heading is bold by itself). Every
    /// marker written must work as one, or it would show as text in the editor, which reads Markdown line by line:
    /// - a style is closed before a line break and opened again after it ("**one**\n**two**");
    /// - punctuation at the edge of a style next to a letter goes outside the markers ("**Uwaga:**tekst" does not
    ///   close the bold, "**Uwaga**:tekst" does);
    /// - highlight inside a word, and sub/superscript with spaces or next to "~"/"^", are written as tags
    ///   (&lt;mark&gt;, &lt;sub&gt;, &lt;sup&gt;), which work anywhere.
    /// </summary>
    private static string Serialize(List<Span> spans, Style hidden)
    {
        // Runs of one style and link; a line break is a run of its own.
        var runs = new List<(string Text, Style Style, string? Link)>();
        foreach (var span in spans)
        {
            bool br = span.Text == "\n";
            var style = br ? Style.None : span.Style & ~hidden;
            string? link = br ? null : span.Link;
            if (!br && runs.Count > 0 && runs[^1].Text != "\n" && runs[^1].Style == style && runs[^1].Link == link)
                runs[^1] = (runs[^1].Text + span.Text, style, link);
            else runs.Add((span.Text, style, link));
        }
        // The first character a run is written with (its first marker), as the run before it sees it.
        static char FirstWritten((string Text, Style Style, string? Link) r) =>
            r.Text == "\n" || r.Text.StartsWith(' ') ? ' '
            : r.Link is not null ? '['
            : r.Style == Style.None ? r.Text[0]
            : '*';

        var sb = new StringBuilder();
        for (int k = 0; k < runs.Count; k++)
        {
            var (text, style, link) = runs[k];
            if (text == "\n") { sb.Append('\n'); continue; }
            string trimmed = text.Trim(' ');
            if (trimmed.Length == 0 || style == Style.None && link is null)
            {
                sb.Append(style.HasFlag(Style.Code) ? text : Escape(text));
                continue;
            }
            string lead = text[..(text.Length - text.TrimStart(' ').Length)], trail = text[text.TrimEnd(' ').Length..];
            sb.Append(lead);
            // What is written right before and after this run's markers.
            char before = lead.Length > 0 || sb.Length == 0 ? ' ' : sb[^1];
            char after = trail.Length > 0 || k + 1 >= runs.Count ? ' ' : FirstWritten(runs[k + 1]);
            if (link is not null) (before, after) = ('[', ']');

            // Tags where a marker would not work.
            var tagged = Style.None;
            if (style.HasFlag(Style.Mark) && (IsWordChar(before) || IsWordChar(after))) tagged |= Style.Mark;
            bool spaced = trimmed.Any(char.IsWhiteSpace);
            if (style.HasFlag(Style.Sub) && (spaced || trimmed.Contains('~') || style.HasFlag(Style.Strike) || before == '~' || after == '~'
                || k + 1 < runs.Count && trail.Length == 0 && runs[k + 1].Style.HasFlag(Style.Strike)))
                tagged |= Style.Sub;
            if (style.HasFlag(Style.Sup) && (spaced || trimmed.Contains('^') || before == '^' || after == '^')) tagged |= Style.Sup;
            var delimited = style & (Style.Bold | Style.Italic | Style.Strike | Style.Mark | Style.Sub | Style.Sup) & ~tagged;
            // The delimiters are inside the tags, which they then touch.
            char innerBefore = tagged != Style.None ? '>' : before, innerAfter = tagged != Style.None ? '<' : after;

            string body = trimmed, outerLead = "", outerTrail = "";
            if (delimited != Style.None && !style.HasFlag(Style.Code))
            {
                // Punctuation at an edge, next to a letter outside: it goes outside the markers.
                int s = 0, e = body.Length;
                if (IsWordChar(innerBefore)) while (s < e && IsPunct(body[s])) s++;
                if (IsWordChar(innerAfter)) while (e > s && IsPunct(body[e - 1])) e--;
                outerLead = body[..s];
                outerTrail = body[e..];
                body = body[s..e];
            }
            else if (delimited != Style.None && (IsWordChar(innerBefore) || IsWordChar(innerAfter)))
                delimited = Style.None; // code inside a word: the backtick next to the letter would not open the style

            if (body.Length == 0)
            {
                // Only punctuation: it cannot be styled next to the letters around it.
                sb.Append(Escape(outerLead + outerTrail)).Append(trail);
                continue;
            }
            string written = style.HasFlag(Style.Code) ? CodeSpan(body) : Escape(body);
            foreach (var (st, marker) in Markers)
                if (delimited.HasFlag(st)) written = marker + written + marker;
            foreach (var (st, tag) in Tags)
                if (tagged.HasFlag(st)) written = "<" + tag + ">" + written + "</" + tag + ">";
            if (link is not null) written = "[" + written + "](" + link.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29") + ")";
            sb.Append(Escape(outerLead)).Append(written).Append(Escape(outerTrail)).Append(trail);
        }
        // Line breaks: no spaces around them; a line after a break must not start a heading, a list or a quote.
        var lines = Regex.Replace(sb.ToString(), @" *\n *", "\n").Split('\n');
        for (int n = 1; n < lines.Length; n++) lines[n] = EscapeLineStart(lines[n]);
        return string.Join("\n", lines);
    }

    private static int LongestBackticks(string code) => Regex.Matches(code, "`+").Select(m => m.Length).DefaultIfEmpty(0).Max();

    /// <summary>A code span: as many backticks as needed to hold the ones inside.</summary>
    private static string CodeSpan(string code)
    {
        string fence = new('`', LongestBackticks(code) + 1);
        string pad = code.StartsWith('`') || code.EndsWith('`') ? " " : "";
        return fence + pad + code + pad + fence;
    }

    /// <summary>
    /// Characters Markdown would read as markup, in plain text: emphasis, code, links, sub/superscript, a highlight
    /// "==", "&lt;" before a tag name ("&lt;br&gt;" written in a Word document is text, not a line break), "&amp;" of
    /// a character reference ("&amp;copy;" written on a page showed ©) and a "$" that could open math ("$a$").
    /// </summary>
    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            // A "_" inside a word is never emphasis (CommonMark): load_from_sqlite stays as it is, without backslashes.
            if (c == '_' && IntraWord(text, i)) { sb.Append(c); continue; }
            if (c is '*' or '_' or '`' or '\\' or '[' or ']' or '~' or '^'
                || c == '=' && i + 1 < text.Length && text[i + 1] == '=' && (i == 0 || text[i - 1] != '=')
                || c == '<' && i + 1 < text.Length && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] == '/')
                || c == '&' && CharacterReference().IsMatch(text, i)
                // Math opens at a "$" before a non-space, not after a letter, a digit or another "$" ("US$5").
                || c == '$' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])
                    && (i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '$'))
                sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The run of "_" at <paramref name="i"/> has a letter or digit on both sides.</summary>
    private static bool IntraWord(string text, int i)
    {
        int from = i, to = i;
        while (from > 0 && text[from - 1] == '_') from--;
        while (to + 1 < text.Length && text[to + 1] == '_') to++;
        return from > 0 && char.IsLetterOrDigit(text[from - 1]) && to + 1 < text.Length && char.IsLetterOrDigit(text[to + 1]);
    }

    /// <summary>What may be a character reference (<c>&amp;copy;</c>, <c>&amp;#169;</c>, <c>&amp;#xA9;</c>) at the match start.</summary>
    [GeneratedRegex(@"\G&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{0,31});")]
    private static partial Regex CharacterReference();

    /// <summary>
    /// A paragraph starting like a heading, a quote, a list item or a rule gets a backslash, so it stays a paragraph.
    /// </summary>
    private static string EscapeLineStart(string text) =>
        Regex.IsMatch(text, @"^(#{1,6}(\s|$)|>|[-+]\s|\d+[.)](\s|$)|-{3,}\s*$|={3,}\s*$)")
            ? (char.IsDigit(text[0]) ? Regex.Replace(text, @"^(\d+)([.)])", "$1\\$2") : "\\" + text) : text;
}
