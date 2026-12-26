using System.Globalization;
using System.Text;

namespace EelDitor.Markdown;

/// <summary>A heading: the line it starts on (from 0), its level (1–6) and its text as shown.</summary>
public sealed record Heading(int Line, int Level, string Text);

/// <summary>
/// The headings of a document, and their anchors, as GitHub makes them, so a table of contents (<c>[Install](#install)</c>)
/// works in the editor, the preview and an exported page, and in the same file on GitHub.
/// </summary>
public static class HeadingAnchors
{
    /// <summary>
    /// GitHub's slug of a heading's text: lower case; letters (with their diacritics), digits, <c>-</c> and <c>_</c>
    /// kept, every space made <c>-</c>, the rest (punctuation, symbols, emoji) left out. "Zażółć gęślą!" → "zażółć-gęślą".
    /// </summary>
    public static string Slug(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.Trim().ToLowerInvariant().EnumerateRunes())
        {
            if (rune.Value == ' ') { sb.Append('-'); continue; }
            if (rune.Value == '-' || Keeps(Rune.GetUnicodeCategory(rune))) sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    private static bool Keeps(UnicodeCategory category) => category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
        or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        or UnicodeCategory.ConnectorPunctuation;

    /// <summary>
    /// The headings of a document, in order: the line each starts on and its anchor. A repeated slug gets "-1", "-2"…
    /// (as GitHub numbers them); a heading without letters or digits gets none.
    /// </summary>
    public static List<(int Line, string Id)> Of(ILineSource source, MarkdownDocument model)
    {
        var result = new List<(int, string)>();
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var heading in Headings(source, model))
        {
            string slug = Slug(heading.Text);
            if (slug.Length == 0) continue;
            string id = slug;
            while (used.ContainsKey(id)) id = slug + "-" + ++used[slug];
            used[id] = 0;
            result.Add((heading.Line, id));
        }
        return result;
    }

    /// <summary>The headings of a document, in order (# and underlined ones), without their markers.</summary>
    public static List<Heading> Headings(ILineSource source, MarkdownDocument model)
    {
        var result = new List<Heading>();
        int n = source.LineCount;
        for (int i = 0; i < n; i++)
        {
            var r = model.GetLine(i);
            if (r.Kind != MdLineKind.Heading) continue;
            int first = i;
            string text;
            string line = source.GetLine(i);
            if (line.TrimStart().StartsWith('#')) text = InlineStyleEdit.Visible(line, r).Text;
            else
            {
                // A setext heading: its lines, joined.
                var parts = new List<string>();
                while (i < n && model.GetLine(i) is { Kind: MdLineKind.Heading } h && !source.GetLine(i).TrimStart().StartsWith('#'))
                {
                    parts.Add(InlineStyleEdit.Visible(source.GetLine(i), h).Text.Trim());
                    i++;
                }
                i--;
                text = string.Join(" ", parts);
            }
            result.Add(new Heading(first, r.HeadingLevel, text.Trim()));
        }
        return result;
    }

    /// <summary>
    /// The line of the heading an anchor names (<c>#zażółć-gęślą</c>, percent-encoded or not), or null. An exact match
    /// first, then one ignoring case (links are often written as the heading is).
    /// </summary>
    public static int? LineOf(ILineSource source, MarkdownDocument model, string anchor)
    {
        string id = anchor.TrimStart('#');
        try { id = Uri.UnescapeDataString(id); }
        catch (UriFormatException) { }
        var anchors = Of(source, model);
        foreach (var a in anchors) if (a.Id == id) return a.Line;
        foreach (var a in anchors) if (string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) return a.Line;
        return null;
    }
}
