using System.Net;
using System.Text;
using EelDitor.Core.Html;

namespace EelDitor.Core.Outline;

/// <summary>An entry of a file's contents: the line it is on (from 0), its level (from 1) and its text.</summary>
public sealed record OutlineItem(int Line, int Level, string Text);

/// <summary>The elements of an HTML or XML file as its contents, down to <see cref="MaxLevel"/>.</summary>
public static class MarkupOutline
{
    /// <summary>Deeper elements are left out (user's decision): they are the content, not its structure.</summary>
    public const int MaxLevel = 4;

    private const int MaxText = 80;

    /// <summary>Parts of a sentence, not of the page.</summary>
    private static readonly HashSet<string> Inline = new(StringComparer.Ordinal)
    {
        "a", "abbr", "b", "bdi", "bdo", "big", "br", "cite", "code", "data", "del", "dfn", "em", "font", "i", "ins", "kbd", "label", "mark",
        "q", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "wbr",
    };

    public static List<OutlineItem> Html(string text)
    {
        var result = new List<OutlineItem>();
        var lines = new LineCounter(text);
        Walk(HtmlParser.Parse(text), 1);
        return result;

        void Walk(HtmlElement parent, int level)
        {
            foreach (var e in parent.Elements)
            {
                if (Inline.Contains(e.Name)) continue;
                result.Add(new OutlineItem(lines.LineOf(e.SourceOffset), level, HtmlLabel(e)));
                if (level < MaxLevel) Walk(e, level + 1);
            }
        }
    }

    private static string HtmlLabel(HtmlElement e)
    {
        string words = e.Name is "script" or "style" || e.Elements.Any(c => !Inline.Contains(c.Name)) ? "" : Shorten(e.InnerText);
        string mark = e.Attr("id") is { Length: > 0 } id ? " #" + Shorten(id)
            : e.Name switch { "meta" => e.Attr("name") ?? e.Attr("property"), "script" or "img" => e.Attr("src"), "link" => e.Attr("href"), _ => null }
                is { Length: > 0 } about ? " " + Shorten(about)
            : words.Length == 0 && e.Attr("class") is { } classes && !string.IsNullOrWhiteSpace(classes)
                ? " ." + Shorten(classes).Split(' ')[0]
            : "";
        return e.Name + mark + (words.Length > 0 ? ": " + words : "");
    }

    /// <summary>Attributes that tell elements of the same name apart, the best first.</summary>
    private static readonly string[] Naming = ["x:Name", "Name", "name", "x:Key", "id", "Id", "ID", "key", "Key", "Include", "x:Class", "Selector", "Property"];

    /// <summary>Forgiving: a file being typed has tags not closed yet. An end tag closes the nearest open element of its name.</summary>
    public static List<OutlineItem> Xml(string text)
    {
        var result = new List<OutlineItem>();
        var lines = new LineCounter(text);
        var open = new List<string>();
        var openCount = new Dictionary<string, int>(StringComparer.Ordinal);
        bool wantsText = false; // right after the start tag of the last entry, which has no name of its own
        int i = 0;
        while (i < text.Length)
        {
            int lt = text.IndexOf('<', i);
            if (lt < 0) break;
            if (wantsText && lt > i && Shorten(WebUtility.HtmlDecode(text[i..Math.Min(lt, i + 4 * MaxText)])) is { Length: > 0 } words)
            {
                result[^1] = result[^1] with { Text = result[^1].Text + ": " + words };
                wantsText = false;
            }
            if (At(lt, "<!--")) { i = After("-->", lt + 4); continue; }
            wantsText = false;
            if (At(lt, "<![CDATA[")) { i = After("]]>", lt + 9); continue; }
            if (At(lt, "<?")) { i = After("?>", lt + 2); continue; }
            if (At(lt, "<!")) { i = AfterDeclaration(lt + 2); continue; }
            if (At(lt, "</"))
            {
                int end = NameEnd(lt + 2);
                string closed = text[(lt + 2)..end];
                if (openCount.GetValueOrDefault(closed) > 0)
                    for (string last = ""; last != closed; open.RemoveAt(open.Count - 1)) openCount[last = open[^1]]--;
                i = After(">", end);
                continue;
            }
            int p = NameEnd(lt + 1);
            if (p == lt + 1 || !(char.IsLetter(text[lt + 1]) || text[lt + 1] is '_' or ':')) { i = lt + 1; continue; }
            string name = text[(lt + 1)..p];
            string? naming = null;
            int rank = Naming.Length;
            bool empty = false;
            while (p < text.Length)
            {
                char c = text[p];
                if (c == '>') { p++; break; }
                if (c == '<') break; // the tag is still being typed
                if (c == '/' && p + 1 < text.Length && text[p + 1] == '>') { empty = true; p += 2; break; }
                if (c is '/' or '=' or '"' or '\'' || char.IsWhiteSpace(c)) { p++; continue; }
                int start = p;
                p = NameEnd(p);
                if (p == start) { p++; continue; }
                int attrEnd = p;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length || text[p] != '=') continue;
                p++;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length || text[p] is not ('"' or '\'')) continue;
                int close = text.IndexOf(text[p], p + 1);
                if (close < 0) { p = text.Length; break; }
                int at = Array.IndexOf(Naming, text[start..attrEnd]);
                if (at >= 0 && at < rank && close > p + 1) (rank, naming) = (at, Shorten(WebUtility.HtmlDecode(text[(p + 1)..Math.Min(close, p + 1 + 4 * MaxText)])));
                p = close + 1;
            }
            i = p;
            if (open.Count < MaxLevel)
            {
                result.Add(new OutlineItem(lines.LineOf(lt), open.Count + 1, naming is { Length: > 0 } ? $"{name} \"{naming}\"" : name));
                wantsText = !empty && naming is not { Length: > 0 };
            }
            if (empty) continue;
            open.Add(name);
            openCount[name] = openCount.GetValueOrDefault(name) + 1;
        }
        return result;

        bool At(int offset, string what) => string.CompareOrdinal(text, offset, what, 0, what.Length) == 0;

        int After(string what, int from)
        {
            int at = from >= text.Length ? -1 : text.IndexOf(what, from, StringComparison.Ordinal);
            return at < 0 ? text.Length : at + what.Length;
        }

        int NameEnd(int from)
        {
            while (from < text.Length && !char.IsWhiteSpace(text[from]) && text[from] is not ('>' or '/' or '=' or '<' or '"' or '\'')) from++;
            return from;
        }

        // <!DOCTYPE x [ <!ENTITY y "z>"> ]>
        int AfterDeclaration(int from)
        {
            bool subset = false;
            for (; from < text.Length; from++)
            {
                char c = text[from];
                if (c is '"' or '\'')
                {
                    int close = text.IndexOf(c, from + 1);
                    if (close < 0) return text.Length;
                    from = close;
                }
                else if (At(from, "<!--")) from = After("-->", from + 4) - 1;
                else if (c == '[') subset = true;
                else if (c == ']') subset = false;
                else if (c == '>' && !subset) return from + 1;
            }
            return text.Length;
        }
    }

    /// <summary>One line of at most <paramref name="max"/> characters.</summary>
    internal static string Shorten(string text, int max = MaxText)
    {
        var sb = new StringBuilder();
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else sb.Append(c);
            if (sb.Length <= max) continue;
            int end = char.IsHighSurrogate(sb[max - 1]) ? max - 1 : max;
            return sb.ToString(0, end).TrimEnd() + "…";
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>Lines of offsets asked for in ascending order; line ends as the editor counts them (\r\n, \n, \r).</summary>
internal sealed class LineCounter(string text)
{
    private int _at, _line;

    public int LineOf(int offset)
    {
        if (offset < _at) (_at, _line) = (0, 0);
        for (; _at < offset; _at++)
            if (text[_at] == '\n' || text[_at] == '\r' && !(_at + 1 < text.Length && text[_at + 1] == '\n')) _line++;
        return _line;
    }
}
