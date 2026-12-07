namespace EelDitor.Markdown;

/// <summary>
/// A pragmatic subset of CommonMark inline parsing: code spans, links, images, footnote references and
/// emphasis (<c>**</c>, <c>__</c>, <c>*</c>, <c>_</c>, <c>~~</c>, <c>==</c>), sub/superscript (<c>~x~</c>, <c>^x^</c>), the HTML tags
/// <c>sub sup s del mark kbd summary br</c>, <c>&lt;details&gt;</c> (shown dimmed), HTML comments, character
/// references (<c>&amp;amp;</c>) and math (<c>$…$</c>, <c>$$…$$</c>, <c>$`…`$</c>, GitHub). Produces hidden marker
/// ranges and styled ranges.
/// </summary>
public static class InlineParser
{
    /// <param name="CanClose">The run could close emphasis too (it is between two letters, say).</param>
    private readonly record struct Delim(int Pos, int Length, char Ch, bool CanClose = false);

    public static void Parse(string line, int start, int end, LineRender into, MdStyle baseStyle = MdStyle.None)
    {
        // Pass 1: code spans and links are opaque to emphasis.
        var opaque = new List<(int Start, int End)>();
        int i = start;
        while (i < end)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < end)
            {
                // A backslash escape (CommonMark): the backslash itself is not displayed.
                if (char.IsAsciiLetterOrDigit(line[i + 1]) == false && line[i + 1] > ' ' && line[i + 1] < 127) into.Hidden.Add(new HiddenRange(i, 1));
                i += 2;
                continue;
            }
            if (c == '`')
            {
                int run = CountRun(line, i, end, '`');
                int close = FindBacktickRun(line, i + run, end, run);
                if (close >= 0)
                {
                    into.Hidden.Add(new HiddenRange(i, run));
                    into.Hidden.Add(new HiddenRange(close, run));
                    into.Styles.Add(new StyledRange(i + run, close, baseStyle | MdStyle.Code));
                    opaque.Add((i, close + run));
                    i = close + run;
                    continue;
                }
                i += run;
                continue;
            }
            if (c == '<' && string.CompareOrdinal(line, i, "<!--", 0, 4) == 0 && i + 4 <= end)
            {
                // An HTML comment: dimmed in the text, left out of the preview; it may go on over the next lines.
                int close = line.IndexOf("-->", i + 4, end - i - 4, StringComparison.Ordinal);
                int commentEnd = close >= 0 ? close + 3 : end;
                into.Styles.Add(new StyledRange(i, commentEnd, MdStyle.Comment));
                if (close < 0) into.CommentContinues = true;
                opaque.Add((i, commentEnd));
                i = commentEnd;
                continue;
            }
            if (c == '<' && DetailsTagLength(line, i, end) is int details and > 0)
            {
                // <details>, <details open>, </details>: a block of HTML, shown as written (dimmed).
                into.Styles.Add(new StyledRange(i, i + details, MdStyle.HtmlTag));
                opaque.Add((i, i + details));
                i += details;
                continue;
            }
            if (c == '&' && TryEntity(line, i, end, out int entityLength, out string? entityText))
            {
                // &amp;, &copy;, &#169;: shown (outside tables) and exported as the character.
                into.Entities.Add(new Entity(i, entityLength, entityText!));
                opaque.Add((i, i + entityLength));
                i += entityLength;
                continue;
            }
            if (c == '$' && TryMath(line, i, start, end, out int mathOpen, out int mathClose, out int mathCloseLength))
            {
                // Math (GitHub): the dollars (and backticks) are hidden, the TeX source is shown in the math style.
                into.Hidden.Add(new HiddenRange(i, mathOpen));
                into.Hidden.Add(new HiddenRange(mathClose, mathCloseLength));
                into.Styles.Add(new StyledRange(i + mathOpen, mathClose, baseStyle | MdStyle.Math));
                opaque.Add((i, mathClose + mathCloseLength));
                i = mathClose + mathCloseLength;
                continue;
            }
            if (c == '<' && BreakTagLength(line, i, end) is int tag and > 0)
            {
                into.Breaks.Add(new HiddenRange(i, tag));
                opaque.Add((i, i + tag));
                i += tag;
                continue;
            }
            if (c == '<' && TryHtmlStyleTag(line, i, end, out int openLength, out int closeStart, out int closeLength, out var htmlStyle))
            {
                // <sub>, <sup>, <s>, <del>, <mark>, <kbd>, <summary>: the tags are hidden, the content keeps parsing
                // (emphasis inside).
                into.Hidden.Add(new HiddenRange(i, openLength));
                into.Hidden.Add(new HiddenRange(closeStart, closeLength));
                into.Styles.Add(new StyledRange(i + openLength, closeStart, baseStyle | htmlStyle));
                opaque.Add((i, i + openLength));
                opaque.Add((closeStart, closeStart + closeLength));
                i += openLength;
                continue;
            }
            if (c is '~' or '^' && TryScript(line, i, start, end, c) is int scriptClose and > 0)
            {
                // Pandoc / markdown-it: H~2~O, x^2^. One marker on each side, no spaces inside.
                into.Hidden.Add(new HiddenRange(i, 1));
                into.Hidden.Add(new HiddenRange(scriptClose, 1));
                into.Styles.Add(new StyledRange(i + 1, scriptClose, baseStyle | (c == '~' ? MdStyle.Subscript : MdStyle.Superscript)));
                opaque.Add((i, i + 1));
                opaque.Add((scriptClose, scriptClose + 1));
                i = scriptClose + 1;
                continue;
            }
            if (c == '!' && i + 1 < end && line[i + 1] == '['
                && TryParseLink(line, i + 1, end, out int altEnd, out int srcStart, out int srcEnd, out int imageEnd, image: true))
            {
                string target = line[srcStart..srcEnd].Trim();
                if (target.StartsWith('<') && target.IndexOf('>') is int gt and > 0) target = target[1..gt]; // <path with spaces>
                else if (target.IndexOf(' ') is int space and > 0) target = target[..space]; // drop an optional "title"
                if (altEnd > i + 2)
                {
                    into.Hidden.Add(new HiddenRange(i, 2));
                    into.Hidden.Add(new HiddenRange(altEnd, imageEnd - altEnd));
                    into.Styles.Add(new StyledRange(i + 2, altEnd, baseStyle | MdStyle.Image, target));
                    into.Images.Add(new ImageRef(i, altEnd, imageEnd - altEnd, target, line[(i + 2)..altEnd]));
                }
                else
                {
                    // No alt text: show the path, hide "![](" and ")".
                    into.Hidden.Add(new HiddenRange(i, 4));
                    into.Hidden.Add(new HiddenRange(srcEnd, imageEnd - srcEnd));
                    into.Styles.Add(new StyledRange(srcStart, srcEnd, baseStyle | MdStyle.Image, target));
                    into.Images.Add(new ImageRef(i, srcEnd, imageEnd - srcEnd, target, ""));
                }
                opaque.Add((i, imageEnd));
                i = imageEnd;
                continue;
            }
            if (c == '[' && i + 1 < end && line[i + 1] == '^' && TryParseFootnote(line, i, end, out int labelEnd))
            {
                bool definition = i == 0 && labelEnd + 1 < line.Length && line[labelEnd + 1] == ':' && baseStyle == MdStyle.None;
                into.Hidden.Add(new HiddenRange(i, 2));
                into.Hidden.Add(new HiddenRange(labelEnd, 1));
                into.Styles.Add(new StyledRange(i + 2, labelEnd, (definition ? MdStyle.None : baseStyle) | MdStyle.Footnote,
                    definition ? null : line[(i + 2)..labelEnd]));
                opaque.Add((i, labelEnd + 1));
                i = labelEnd + 1;
                continue;
            }
            if (c == '[' && TryParseLink(line, i, end, out int textEnd, out int urlStart, out int urlEnd, out int linkEnd))
            {
                into.Hidden.Add(new HiddenRange(i, 1));
                into.Hidden.Add(new HiddenRange(textEnd, linkEnd - textEnd));
                into.Styles.Add(new StyledRange(i + 1, textEnd, baseStyle | MdStyle.Link, line[urlStart..urlEnd]));
                // Emphasis inside link text is allowed; only the destination part is opaque.
                opaque.Add((textEnd, linkEnd));
                i = linkEnd;
                continue;
            }
            if (c == '<' && TryAutolink(line, i, end, out int autoEnd, out string? autoUrl))
            {
                // <https://example.org>, <name@example.org>: the angle brackets are hidden.
                into.Hidden.Add(new HiddenRange(i, 1));
                into.Hidden.Add(new HiddenRange(autoEnd - 1, 1));
                into.Styles.Add(new StyledRange(i + 1, autoEnd - 1, baseStyle | MdStyle.Link, autoUrl));
                opaque.Add((i, autoEnd));
                i = autoEnd;
                continue;
            }
            if (c is 'h' or 'H' or 'w' or 'W' or 'm' or 'M' && UrlFinder.At(line, i, end) is { } bare)
            {
                // A bare address (GFM autolink extension): shown as written, opaque to emphasis (a_b_c in a URL).
                into.Styles.Add(new StyledRange(bare.Start, bare.End, baseStyle | MdStyle.Link, bare.Url));
                opaque.Add((bare.Start, bare.End));
                i = bare.End;
                continue;
            }
            i++;
        }

        // Pass 2: emphasis, skipping opaque regions.
        opaque.Sort();
        var stack = new List<Delim>();
        i = start;
        int oi = 0;
        while (i < end)
        {
            while (oi < opaque.Count && opaque[oi].End <= i) oi++;
            if (oi < opaque.Count && i >= opaque[oi].Start) { i = opaque[oi].End; continue; }

            char c = line[i];
            if (c == '\\' && i + 1 < end) { i += 2; continue; }
            if (c is not ('*' or '_' or '~' or '=')) { i++; continue; }

            int run = CountRun(line, i, end, c);
            if (c is '~' or '=' && run != 2) { i += run; continue; }

            char before = i > start ? line[i - 1] : ' ';
            char after = i + run < end ? line[i + run] : ' ';
            bool leftFlanking = !char.IsWhiteSpace(after) && !(IsPunct(after) && !char.IsWhiteSpace(before) && !IsPunct(before));
            bool rightFlanking = !char.IsWhiteSpace(before) && !(IsPunct(before) && !char.IsWhiteSpace(after) && !IsPunct(after));
            bool canOpen = leftFlanking, canClose = rightFlanking;
            if (c is '_' or '=') // no intra-word emphasis: a==b, snake_case
            {
                canOpen = leftFlanking && (!rightFlanking || IsPunct(before));
                canClose = rightFlanking && (!leftFlanking || IsPunct(after));
            }

            int pos = i, remaining = run;
            if (canClose)
            {
                // Match against openers from the top of the stack.
                for (int s = stack.Count - 1; s >= 0 && remaining > 0; s--)
                {
                    var op = stack[s];
                    if (op.Ch != c) continue;
                    // CommonMark's "rule of 3" where a lone marker meets a double one: when either run could both
                    // open and close, "*" does not close "**" and "**" does not close "*" ("**ab*x*cd**": the
                    // first "*" opens the italic instead of half closing the bold; "***ab**cd**ef***" keeps "cd"
                    // italic only). Longer runs are matched as before ("**a****b**" is two bold spans).
                    if (c is '*' or '_' && (op.CanClose || canOpen) && op.Length + run == 3 && (op.Length == 1 || run == 1)) continue;
                    int use = c is '~' or '=' || (op.Length >= 2 && remaining >= 2) ? 2 : 1;
                    MdStyle style = c switch { '~' => MdStyle.Strike, '=' => MdStyle.Highlight, _ => use == 2 ? MdStyle.Bold : MdStyle.Italic };
                    int openerMarkStart = op.Pos + op.Length - use;
                    into.Hidden.Add(new HiddenRange(openerMarkStart, use));
                    into.Hidden.Add(new HiddenRange(pos, use));
                    into.Styles.Add(new StyledRange(op.Pos + op.Length, pos, baseStyle | style));
                    // Discard openers above the matched one (they cannot close across).
                    stack.RemoveRange(s + 1, stack.Count - s - 1);
                    if (op.Length - use > 0) stack[s] = op with { Length = op.Length - use };
                    else { stack.RemoveAt(s); }
                    pos += use;
                    remaining -= use;
                    s = stack.Count; // restart search from the (new) top
                }
            }
            if (remaining > 0 && canOpen) stack.Add(new Delim(pos, remaining, c, canClose));
            i += run;
        }

        into.Hidden.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    /// <summary>Length of a <c>&lt;br&gt;</c>, <c>&lt;br/&gt;</c> or <c>&lt;br /&gt;</c> tag (any case) at <paramref name="i"/>, or 0.</summary>
    public static int BreakTagLength(string s, int i, int end)
    {
        if (i + 4 > end || s[i] != '<' || (s[i + 1] | 0x20) != 'b' || (s[i + 2] | 0x20) != 'r') return 0;
        int j = i + 3;
        while (j < end && s[j] == ' ') j++;
        if (j < end && s[j] == '/') j++;
        return j < end && s[j] == '>' ? j + 1 - i : 0;
    }

    /// <summary>
    /// A CommonMark autolink at <paramref name="i"/>: <c>&lt;scheme:…&gt;</c> (http, https, mailto) or
    /// <c>&lt;name@host&gt;</c> (opened as mailto:), no spaces inside. <paramref name="linkEnd"/> is after the <c>&gt;</c>.
    /// </summary>
    public static bool TryAutolink(string s, int i, int end, out int linkEnd, out string? url)
    {
        linkEnd = -1;
        url = null;
        int close = -1;
        for (int j = i + 1; j < end; j++)
        {
            char c = s[j];
            if (c == '>') { close = j; break; }
            if (char.IsWhiteSpace(c) || c == '<') return false;
        }
        if (close < i + 3) return false;
        string body = s[(i + 1)..close];
        string[] schemes = ["https://", "http://", "mailto:"];
        if (schemes.Any(p => body.Length > p.Length && body.StartsWith(p, StringComparison.OrdinalIgnoreCase))) url = body;
        else if (body.IndexOf('@') is int at and > 0 && at < body.Length - 1 && body[(at + 1)..].Contains('.') && body.IndexOf(':') < 0 && body.IndexOf('/') < 0)
            url = "mailto:" + body;
        else return false;
        linkEnd = close + 1;
        return true;
    }

    private static readonly (string Name, MdStyle Style)[] HtmlStyleTags =
        [("sub", MdStyle.Subscript), ("sup", MdStyle.Superscript), ("del", MdStyle.Strike), ("s", MdStyle.Strike), ("mark", MdStyle.Highlight),
         ("kbd", MdStyle.Kbd), ("summary", MdStyle.Bold)];

    /// <summary>Length of a <c>&lt;details&gt;</c>, <c>&lt;details open&gt;</c> or <c>&lt;/details&gt;</c> tag (any case) at <paramref name="i"/>, or 0.</summary>
    public static int DetailsTagLength(string s, int i, int end)
    {
        int j = i + 1;
        if (j < end && s[j] == '/') j++;
        if (j + 7 > end || string.Compare(s, j, "details", 0, 7, StringComparison.OrdinalIgnoreCase) != 0) return 0;
        j += 7;
        if (s[i + 1] != '/' && j < end && s[j] == ' ')
        {
            while (j < end && s[j] == ' ') j++;
            if (j + 4 <= end && string.Compare(s, j, "open", 0, 4, StringComparison.OrdinalIgnoreCase) == 0) j += 4;
            while (j < end && s[j] == ' ') j++;
        }
        return j < end && s[j] == '>' ? j + 1 - i : 0;
    }

    /// <summary>
    /// An HTML character reference at <paramref name="i"/>: <c>&amp;name;</c> (a name HTML knows), <c>&amp;#123;</c> or
    /// <c>&amp;#x7B;</c>; <paramref name="text"/> is what it stands for.
    /// </summary>
    public static bool TryEntity(string s, int i, int end, out int length, out string? text)
    {
        length = 0;
        text = null;
        int j = i + 1;
        if (j < end && s[j] == '#')
        {
            j++;
            bool hex = j < end && (s[j] | 0x20) == 'x';
            if (hex) j++;
            int digits = j;
            while (j < end && j - digits < 7 && (hex ? char.IsAsciiHexDigit(s[j]) : char.IsAsciiDigit(s[j]))) j++;
            if (j == digits) return false;
        }
        else
        {
            if (j >= end || !char.IsAsciiLetter(s[j])) return false;
            while (j < end && j - i <= 32 && char.IsAsciiLetterOrDigit(s[j])) j++;
        }
        if (j >= end || s[j] != ';') return false;
        string entity = s[i..(j + 1)];
        string decoded = System.Net.WebUtility.HtmlDecode(entity);
        if (decoded == entity || decoded.Length == 0) return false;   // not a reference HTML knows
        length = entity.Length;
        text = decoded;
        return true;
    }

    /// <summary>
    /// Math at <paramref name="i"/> (GitHub): <c>$$…$$</c>, <c>$`…`$</c> or <c>$…$</c>, where a single dollar opens
    /// only before a non-space (and not after a letter or digit: "US$5") and closes only after a non-space and not
    /// before a digit, so "$5 and $10" stays text. Returns the lengths of the markers and where the closing one starts.
    /// </summary>
    private static bool TryMath(string s, int i, int start, int end, out int open, out int close, out int closeLength)
    {
        open = close = closeLength = 0;
        if (i > start && (s[i - 1] == '$' || char.IsLetterOrDigit(s[i - 1]))) return false;
        if (i + 1 < end && s[i + 1] == '$')
        {
            int at = s.IndexOf("$$", i + 2, end - i - 2, StringComparison.Ordinal);
            if (at <= i + 2 || s.AsSpan(i + 2, at - i - 2).IsWhiteSpace()) return false;
            (open, close, closeLength) = (2, at, 2);
            return true;
        }
        if (i + 1 < end && s[i + 1] == '`')
        {
            int at = s.IndexOf("`$", i + 2, end - i - 2, StringComparison.Ordinal);
            if (at <= i + 2) return false;
            (open, close, closeLength) = (2, at, 2);
            return true;
        }
        if (i + 1 >= end || char.IsWhiteSpace(s[i + 1])) return false;
        for (int j = i + 1; j < end; j++)
        {
            if (s[j] == '\\') { j++; continue; }
            if (s[j] != '$') continue;
            if (char.IsWhiteSpace(s[j - 1]) || j + 1 < end && (char.IsAsciiDigit(s[j + 1]) || s[j + 1] == '$')) return false;
            (open, close, closeLength) = (1, j, 1);
            return true;
        }
        return false;
    }

    /// <summary><c>&lt;sub&gt;…&lt;/sub&gt;</c> and the like (no attributes, any case) starting at <paramref name="i"/>, closed on the same line.</summary>
    public static bool TryHtmlStyleTag(string s, int i, int end, out int openLength, out int closeStart, out int closeLength, out MdStyle style)
    {
        openLength = closeStart = closeLength = 0;
        style = MdStyle.None;
        foreach (var (name, st) in HtmlStyleTags)
        {
            string open = "<" + name + ">", close = "</" + name + ">";
            if (i + open.Length > end || string.Compare(s, i, open, 0, open.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
            int from = i + open.Length;
            int at = s.IndexOf(close, from, end - from, StringComparison.OrdinalIgnoreCase);
            if (at <= from) return false;
            openLength = open.Length;
            closeStart = at;
            closeLength = close.Length;
            style = st;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The closing marker of a subscript <c>~x~</c> or superscript <c>^x^</c> opened at <paramref name="i"/>, or -1:
    /// single markers (<c>~~</c> is strikethrough), a non-empty content without spaces.
    /// </summary>
    private static int TryScript(string s, int i, int start, int end, char c)
    {
        if ((i > start && s[i - 1] == c) || i + 1 >= end || s[i + 1] == c || char.IsWhiteSpace(s[i + 1])) return -1;
        for (int j = i + 1; j < end; j++)
        {
            char d = s[j];
            if (d == '\\') { j++; continue; }
            if (char.IsWhiteSpace(d)) return -1;
            if (d == c) return j + 1 < end && s[j + 1] == c ? -1 : j;
        }
        return -1;
    }

    /// <summary>
    /// Punctuation as CommonMark (0.31) counts it for emphasis: Unicode punctuation and symbols, so "&lt;", "=", "+",
    /// "|" count too (.NET's IsPunctuation leaves out symbols, and "**(a)**&lt;br&gt;" then did not close the bold).
    /// </summary>
    private static bool IsPunct(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    private static int CountRun(string s, int i, int end, char c)
    {
        int n = 0;
        while (i + n < end && s[i + n] == c) n++;
        return n;
    }

    private static int FindBacktickRun(string s, int from, int end, int length)
    {
        int i = from;
        while (i < end)
        {
            if (s[i] == '`')
            {
                int run = CountRun(s, i, end, '`');
                if (run == length) return i;
                i += run;
            }
            else i++;
        }
        return -1;
    }

    /// <summary><c>[^label]</c>: a label without spaces or brackets.</summary>
    private static bool TryParseFootnote(string s, int open, int end, out int close)
    {
        close = -1;
        for (int i = open + 2; i < end; i++)
        {
            char c = s[i];
            if (c == ']') { close = i; return i > open + 2; }
            if (char.IsWhiteSpace(c) || c is '[' or '^') return false;
        }
        return false;
    }

    private static bool TryParseLink(string s, int open, int end, out int textEnd, out int urlStart, out int urlEnd, out int linkEnd, bool image = false)
    {
        textEnd = urlStart = urlEnd = linkEnd = -1;
        if (!image && open > 0 && s[open - 1] == '!') return false; // handled as an image
        int depth = 0;
        for (int i = open; i < end; i++)
        {
            char c = s[i];
            if (c == '\\') { i++; continue; }
            if (c == '[') depth++;
            else if (c == ']' && --depth == 0) { textEnd = i; break; }
        }
        if (textEnd < 0 || (!image && textEnd == open + 1) || textEnd + 1 >= end || s[textEnd + 1] != '(') return false;
        int paren = 0;
        for (int i = textEnd + 1; i < end; i++)
        {
            char c = s[i];
            if (c == '\\') { i++; continue; }
            if (c == '(') paren++;
            else if (c == ')' && --paren == 0)
            {
                urlStart = textEnd + 2;
                urlEnd = i;
                linkEnd = i + 1;
                return true;
            }
            else if (c == ' ' && paren == 1 && i == textEnd + 2) return false;
        }
        return false;
    }
}
