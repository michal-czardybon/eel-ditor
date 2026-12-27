namespace EelDitor.Core.Outline;

/// <summary>The namespaces, types and methods of a C# or Java file. Fields, properties and what is inside methods are not listed.</summary>
public static class CSharpJavaOutline
{
    public static List<OutlineItem> CSharp(string text) => new Reader(text, CodeSyntax.CSharp).Read();
    public static List<OutlineItem> Java(string text) => new Reader(text, CodeSyntax.Java).Read();

    private static readonly HashSet<string> Modifiers =
    [
        "public", "private", "protected", "internal", "static", "abstract", "sealed", "partial", "readonly", "ref", "unsafe", "new", "virtual", "override", "async", "extern", "file", "required", "volatile",
        "const", "final", "synchronized", "native", "transient", "strictfp", "default", "implicit", "explicit", "event", "scoped", "global",
    ];

    /// <summary>Words of statements: C# has them outside methods too (top-level statements).</summary>
    private static readonly HashSet<string> Statements =
        ["if", "else", "for", "foreach", "while", "do", "switch", "case", "try", "catch", "finally", "using", "lock", "return", "await", "throw", "yield", "goto", "fixed", "checked", "unchecked", "when", "import", "package"];

    private enum Part { Word, Angles, Parens, Operator, Other }

    private sealed class Reader(string text, CodeSyntax syntax) : CodeReader(text, syntax)
    {
        private readonly bool _java = syntax == CodeSyntax.Java;

        public List<OutlineItem> Read()
        {
            Members(0, Code.Count, 1, null, 0);
            return Found;
        }

        /// <param name="type">The name of the type whose members these are; null outside types.</param>
        private void Members(int i, int to, int level, string? type, int depth)
        {
            while (i < to)
            {
                char sign = Code.Sign(i);
                if (sign == '[' && !_java || sign is ';' or ',' or '}') { i = Code.Next(i); continue; }
                if (sign == '@' && !Code.Is(i + 1, "interface")) // an annotation
                {
                    for (i += 2; Code.Sign(i) == '.'; i += 2) { }
                    if (Code.Sign(i) == '(') i = Code.Next(i);
                    continue;
                }
                if (Code.Is(i, "=") || Code.Is(i, "=>")) { i = End(i, to); continue; } // int X { get; } = 5;

                // The declaration up to its body, its value or its end.
                var parts = new List<(Part Part, int At, int End)>();
                bool value = false;
                for (; i < to; i = parts[^1].End)
                {
                    sign = Code.Sign(i);
                    if (sign is ';' or '{') break;
                    if (Code.Is(i, "=") || Code.Is(i, "=>")) { value = true; break; }
                    if (Code.Is(i, "operator") && !_java)
                    {
                        int end = i + 1;
                        while (end < to && Code.Sign(end) is not ('(' or ';' or '{')) end++;
                        parts.Add((Part.Operator, i, end));
                    }
                    else if (sign == '<' && Code.AfterAngles(i) is > 0 and var close) parts.Add((Part.Angles, i, close));
                    else if (sign == '@' && _java && !Code.Is(i + 1, "interface") && Code.IsWord(i + 1)) // public @Nullable String f()
                    {
                        int end = i + 2;
                        while (Code.Sign(end) == '.') end += 2;
                        parts.Add((Part.Other, i, Math.Max(Code.Sign(end) == '(' ? Code.Next(end) : end, i + 1)));
                    }
                    else parts.Add((Code.IsWord(i) ? Part.Word : sign == '(' ? Part.Parens : Part.Other, i, Code.Next(i)));
                    if (parts.Count > 2000) break;
                }
                bool body = i < to && Code.Sign(i) == '{';
                int open = i;
                bool arrow = value && Code.Is(i, "=>");
                i = value ? End(i, to) : i < to ? Code.Next(i) : to;

                int first = 0;
                while (first < parts.Count && (parts[first].Part == Part.Word && Modifiers.Contains(Word(parts[first])) && !IsName(parts, first)
                    || _java && (parts[first].Part == Part.Angles || parts[first].Part == Part.Other && !Code.Is(parts[first].At, "@")
                        || Word(parts[first]) == "non" && first + 1 < parts.Count && Code.Is(parts[first + 1].At, "-")
                        || Code.Is(parts[first].At, "@") && !Code.Is(parts[first].At + 1, "interface")))) first++;
                if (first >= parts.Count) continue;
                string word = Word(parts[first]);

                if (word == "namespace" && first + 1 < parts.Count)
                {
                    Add(parts[first].At, level, "namespace " + string.Concat(Enumerable.Range(first + 1, parts.Count - first - 1).Select(k => Word(parts[k]))));
                    if (!body) level++; // namespace A; the rest of the file is in it
                    else if (depth < MaxDepth) Members(open + 1, Code.Closing(open), level + 1, null, depth + 1);
                    continue;
                }
                if (TypeName(parts, first) is { } declared)
                {
                    Add(parts[first].At, level, declared.Kind + " " + declared.Name + declared.Generic);
                    if (body && depth < MaxDepth) Members(open + 1, Code.Closing(open), level + 1, declared.Name, depth + 1);
                    continue;
                }
                if (word == "extension" && body && type is not null && first + 1 < parts.Count && parts[^1].Part == Part.Parens && !_java)
                {
                    if (depth < MaxDepth) Members(open + 1, Code.Closing(open), level, type, depth + 1);
                    continue;
                }
                if (value && !arrow || !body && !arrow && type is null && word != "delegate") continue;
                if (Method(parts, first, type) is { } method) Add(method.At, level, word == "delegate" ? "delegate " + method.Name : method.Name + "()");
            }
        }

        /// <summary>After the ";" that ends a value.</summary>
        private int End(int i, int to)
        {
            while (i < to && Code.Sign(i) != ';') i = Code.Next(i);
            return Math.Min(i + 1, to);
        }

        private string Word((Part Part, int At, int End) part) => Code.Text(part.At);

        /// <summary>A modifier's word used as a name: <c>void file()</c>.</summary>
        private static bool IsName(List<(Part Part, int At, int End)> parts, int i) => i > 0 && i + 1 < parts.Count && parts[i + 1].Part == Part.Parens && i + 2 == parts.Count;

        private (string Kind, string Name, string Generic)? TypeName(List<(Part Part, int At, int End)> parts, int first)
        {
            string kind = Word(parts[first]);
            int name = first + 1;
            if (kind == "@") { kind = "@interface"; name++; }
            else if (kind == "record" && name < parts.Count && Word(parts[name]) is "struct" or "class") kind += " " + Word(parts[name++]);
            else if (kind is not ("class" or "struct" or "interface" or "enum" or "record")) return null;
            if (name >= parts.Count || parts[name].Part != Part.Word) return null;
            return (kind, Word(parts[name]), name + 1 < parts.Count && parts[name + 1].Part == Part.Angles ? Code.Source(parts[name + 1].At, parts[name + 1].End) : "");
        }

        private (int At, string Name)? Method(List<(Part Part, int At, int End)> parts, int first, string? type)
        {
            for (int k = first; k < parts.Count; k++)
            {
                if (parts[k].Part == Part.Operator) return (parts[k].At, Code.Source(parts[k].At, parts[k].End));
                if (parts[k].Part == Part.Word && Statements.Contains(Word(parts[k]))) return null;
                if (parts[k].Part != Part.Parens || k == first) continue;
                int name = parts[k - 1].Part == Part.Angles ? k - 2 : k - 1;
                if (name < first || parts[name].Part != Part.Word) continue; // (int A, int B) Pair()
                int start = name;
                // void IList<T>.Add()
                while (start - 2 >= first && Word(parts[start - 1]) == "." && (parts[start - 2].Part == Part.Angles ? start - 3 : start - 2) is var outer && outer >= first && parts[outer].Part == Part.Word) start = outer;
                string text = string.Concat(Enumerable.Range(start, name - start + 1).Select(n => Code.Source(parts[n].At, parts[n].End)));
                if (start > first && Word(parts[start - 1]) == "~") return (parts[name].At, "~" + text);
                // Without a type before it, only a constructor.
                return start > first || text == type ? (parts[name].At, text) : null;
            }
            return null;
        }
    }
}
