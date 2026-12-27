using System.Text.RegularExpressions;

namespace EelDitor.Core.Outline;

/// <summary>The classes and functions of a Python file, nested by their indentation. What is inside functions is not listed.</summary>
public static partial class PythonOutline
{
    [GeneratedRegex(@"\G(?:(?<kind>class)\s+(?<name>\w+)|(?:async\s+)?(?<kind>def)\s+(?<name>\w+)|(?<kind>type)\s+(?<name>\w+)\s*[=\[])")]
    private static partial Regex Declaration();

    public static List<OutlineItem> Of(string text)
    {
        var result = new List<OutlineItem>();
        var lines = new LineCounter(text);
        var open = new Stack<(int Indent, bool Function)>();
        int i = 0, n = text.Length;
        while (i < n)
        {
            // The beginning of a statement's first line.
            int indent = 0;
            for (; i < n && text[i] is ' ' or '\t' or '\f' or '\uFEFF'; i++) indent = text[i] switch { '\t' => indent / 8 * 8 + 8, ' ' => indent + 1, _ => 0 };
            if (i < n && text[i] is not ('\n' or '\r' or '#'))
            {
                while (open.Count > 0 && open.Peek().Indent >= indent) open.Pop();
                if ((open.Count == 0 || !open.Peek().Function) && Declaration().Match(text, i) is { Success: true } m)
                {
                    string kind = m.Groups["kind"].Value, name = m.Groups["name"].Value;
                    result.Add(new OutlineItem(lines.LineOf(i), Math.Min(open.Count + 1, 12), kind == "def" ? name + "()" : kind + " " + name));
                    if (kind != "type") open.Push((indent, kind == "def"));
                }
            }
            // Its end: a line's end that is not in brackets, in a string or after "\".
            int brackets = 0;
            for (; i < n; i++)
            {
                char c = text[i];
                if (c is '\n' or '\r')
                {
                    if (brackets > 0 && !DeclarationBegins(i)) continue;
                    i++;
                    break;
                }
                if (c is '(' or '[' or '{') brackets++;
                else if (c is ')' or ']' or '}') brackets = Math.Max(0, brackets - 1);
                else if (c == '\\') { if (i + 2 < n && text[i + 1] == '\r' && text[i + 2] == '\n') i++; i++; }
                else if (c == '#') { while (i + 1 < n && text[i + 1] is not ('\n' or '\r')) i++; }
                else if (c is '"' or '\'') i = StringEnd(i) - 1;
            }
        }
        return result;

        // A bracket not closed yet, in a file being typed, does not take the declarations after it.
        bool DeclarationBegins(int lineEnd)
        {
            int at = lineEnd + 1;
            while (at < n && text[at] is ' ' or '\t') at++;
            return at < n && text[at] is 'c' or 'd' or 'a' && Declaration().Match(text, at) is { Success: true, Length: var length } && at + length < n && text[at + length] is '(' or ':' or '[';
        }

        int StringEnd(int at)
        {
            char quote = text[at];
            bool triple = at + 2 < n && text[at + 1] == quote && text[at + 2] == quote;
            for (at += triple ? 3 : 1; at < n; at++)
            {
                if (text[at] == '\\') { if (at + 2 < n && text[at + 1] == '\r' && text[at + 2] == '\n') at++; at++; }
                else if (triple ? at + 2 < n && text[at] == quote && text[at + 1] == quote && text[at + 2] == quote : text[at] == quote) return at + (triple ? 3 : 1);
                else if (!triple && text[at] is '\n' or '\r') return at;
            }
            return n;
        }
    }
}
