using System.Text;

namespace EelDitor.Core.Outline;

/// <summary>What an SQL script creates: tables, views, procedures, functions… of any of the usual dialects.</summary>
public static class SqlOutline
{
    private static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase)
        { "table", "view", "procedure", "proc", "function", "trigger", "index", "type", "schema", "sequence", "database", "package", "domain", "synonym", "event", "extension" };

    /// <summary>Words that are no name, where one would stand.</summary>
    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase) { "on", "to", "from", "as", "for", "is", "or", "and" };

    /// <param name="Quoted">A name in quotes or brackets, which is never a keyword.</param>
    private readonly record struct Token(int Start, string Text, bool Quoted);

    public static List<OutlineItem> Of(string text)
    {
        var tokens = Tokens(text);
        var result = new List<OutlineItem>();
        var lines = new LineCounter(text);
        bool package = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (Is(i, "create"))
            {
                // CREATE OR REPLACE TEMPORARY TABLE, CREATE DEFINER = `a`@`b` PROCEDURE, CREATE UNIQUE CLUSTERED INDEX…
                int kind = i + 1;
                while (kind < tokens.Count && kind < i + 14 && !(Kinds.Contains(tokens[kind].Text) && !tokens[kind].Quoted) && tokens[kind].Text != ";" && !Is(kind, "create")) kind++;
                if (kind >= tokens.Count || tokens[kind].Quoted || !Kinds.Contains(tokens[kind].Text)) continue;
                package = Is(kind, "package");
                int name = kind + 1;
                string what = tokens[kind].Text.ToLowerInvariant() is var k && k == "proc" ? "procedure" : k;
                if (what == "event" && Is(name, "trigger")) { what = "event trigger"; name++; }
                if (package && Is(name, "body")) { what = "package body"; name++; }
                if (Is(name, "concurrently")) name++;
                if (Is(name, "if") && Is(name + 1, "not") && Is(name + 2, "exists")) name += 3;
                if (Name(ref name) is { } created && created[0] != '#') result.Add(new OutlineItem(lines.LineOf(tokens[i].Start), 1, what + " " + created)); // #t is a temporary table
                i = Math.Max(i, name - 1);
            }
            else if (package && (Is(i, "procedure") || Is(i, "function")) && !Is(i - 1, "end") && i + 1 < tokens.Count)
            {
                int name = i + 1;
                if (Name(ref name) is { } member) result.Add(new OutlineItem(lines.LineOf(tokens[i].Start), 2, tokens[i].Text.ToLowerInvariant() + " " + member));
            }
        }
        return result;

        bool Is(int i, string word) => i >= 0 && i < tokens.Count && !tokens[i].Quoted && tokens[i].Text.Equals(word, StringComparison.OrdinalIgnoreCase);

        string? Name(ref int i)
        {
            if (i >= tokens.Count || !tokens[i].Quoted && (NotNames.Contains(tokens[i].Text) || !IsWord(tokens[i].Text[0]))) return null;
            var name = new StringBuilder(tokens[i++].Text);
            while (i + 1 < tokens.Count && !tokens[i].Quoted && tokens[i].Text == "." && (tokens[i + 1].Quoted || IsWord(tokens[i + 1].Text[0]) || tokens[i + 1].Text == "."))
            {
                name.Append('.');
                if (tokens[++i].Text != ".") name.Append(tokens[i++].Text); // db..table
            }
            return MarkupOutline.Shorten(name.ToString()) is { Length: > 0 } shown ? shown : null;
        }
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '#' or '@' or '$';

    private static List<Token> Tokens(string text)
    {
        var tokens = new List<Token>();
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i], next = i + 1 < n ? text[i + 1] : '\0';
            int start = i;
            if (char.IsWhiteSpace(c)) i++;
            else if (c == '-' && next == '-') { while (i < n && text[i] is not ('\n' or '\r')) i++; }
            else if (c == '/' && next == '*') i = After("*/", i + 2);
            else if (c == '\'')
            {
                for (i++; i < n; i++)
                {
                    if (text[i] != '\'') continue;
                    if (i + 1 < n && text[i + 1] == '\'') i++;
                    // MySQL's 'it\'s', but not 'C:\' of the others.
                    else if (!(text[i - 1] == '\\' && i + 1 < n && char.IsLetterOrDigit(text[i + 1]))) break;
                }
                i++;
            }
            else if (c is '"' or '`' or '[')
            {
                char close = c == '[' ? ']' : c;
                int end = i + 1;
                while (end < n && text[end] is not ('\n' or '\r') && (text[end] != close || end + 1 < n && text[end + 1] == close && ++end > 0)) end++;
                if (end < n && text[end] == close && end > i + 1) tokens.Add(new Token(start, text[(i + 1)..end], true));
                i = end < n && text[end] == close ? end + 1 : i + 1;
            }
            else if (c == '$' && DollarQuote(i) is { } quote) i = After(quote, i + quote.Length); // PostgreSQL: $$ the body $$
            else if (IsWord(c))
            {
                while (i < n && IsWord(text[i])) i++;
                tokens.Add(new Token(start, text[start..i], false));
            }
            else
            {
                i++;
                tokens.Add(new Token(start, c.ToString(), false));
            }
        }
        return tokens;

        int After(string what, int from)
        {
            int at = from >= n ? -1 : text.IndexOf(what, from, StringComparison.Ordinal);
            return at < 0 ? n : at + what.Length;
        }

        string? DollarQuote(int at)
        {
            int end = at + 1;
            while (end < n && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
            return end < n && text[end] == '$' && !(end > at + 1 && char.IsAsciiDigit(text[at + 1])) ? text[at..(end + 1)] : null;
        }
    }
}
