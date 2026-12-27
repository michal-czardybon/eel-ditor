namespace EelDitor.Core.Outline;

/// <summary>
/// The classes, functions and (TypeScript) types of a JavaScript or TypeScript file, also JSX. A constant that holds a
/// function counts as one. Lines need not end with ";", so where one declaration ends is known by where the next one begins.
/// </summary>
public static class ScriptOutline
{
    public static List<OutlineItem> Of(string text) => new Reader(text).Read();

    private sealed class Reader(string text) : CodeReader(text, CodeSyntax.JavaScript)
    {
        public List<OutlineItem> Read()
        {
            Statements(0, Code.Count, 1, 0);
            return Found;
        }

        private void Statements(int i, int to, int level, int depth)
        {
            bool isDefault = false;
            while (i < to)
            {
                bool plain = Code.IsWord(i) && Code.Sign(i - 1) != '.';
                string word = plain ? Code.Text(i) : "";
                bool named = Code.IsWord(i + 1) && !Code[i + 1].FirstOnLine;
                bool wasDefault = isDefault;
                isDefault = word == "default";
                switch (word)
                {
                    case "function":
                        int name = Code.Sign(i + 1) == '*' ? i + 2 : i + 1;
                        if (Code.IsWord(name)) Add(i, level, Code.Text(name) + "()");
                        else if (wasDefault) Add(i, level, "default()");
                        i = name;
                        continue;
                    case "async" when wasDefault: isDefault = true; break;
                    case "class" when named || wasDefault || Code.Is(i + 1, "extends") || Code.Sign(i + 1) == '{':
                        i = Class(i, to, level, depth, named && !Code.Is(i + 1, "extends") ? Code.Text(i + 1) : wasDefault ? "default" : "");
                        continue;
                    case "interface" when named: i = Class(i, to, level, depth, Code.Text(i + 1)); continue;
                    case "enum" when named: Add(i, level, "enum " + Code.Text(i + 1)); i += 2; continue;
                    case "type" when named && (Code.Is(i + 2, "=") || Code.Sign(i + 2) == '<'):
                        Add(i, level, "type " + Code.Text(i + 1));
                        i += 3;
                        continue;
                    case "namespace" or "module" when (named || i + 1 < to && Code[i + 1].Kind == Code.Kind.Literal) && BlockAfterName(i + 1) is > 0 and var open:
                        Add(i, level, word + " " + Code.Source(i + 1, open));
                        if (depth < MaxDepth) Statements(open + 1, Code.Closing(open), level + 1, depth + 1);
                        i = Code.Next(open);
                        continue;
                    case "const" or "let" or "var" when Code.IsWord(i + 1) && Value(i + 2, to) is > 0 and var value:
                        if (Code.Is(value, "class")) { i = Class(value, to, level, depth, Code.Text(i + 1)); continue; }
                        if (IsFunction(value)) { Add(i + 1, level, Code.Text(i + 1) + "()"); i = AfterHead(value); continue; }
                        i = value;
                        continue;
                }
                // exports.name = function () { }; Thing.prototype.name = () => { };
                if (plain && Code.Sign(i + 1) == '.')
                {
                    int end = i + 1;
                    while (Code.Sign(end) == '.' && Code.IsWord(end + 1)) end += 2;
                    if (Code.Is(end, "=") && IsFunction(end + 1)) { Add(i, level, Code.Source(i, end) + "()"); i = AfterHead(end + 1); }
                    else i = end;
                    if (i <= to) continue;
                    return;
                }
                // (function () { the whole file })();
                if (Code.Sign(i) == '(' && IsFunction(i + 1) && depth < MaxDepth && (i == 0 || Code[i].FirstOnLine || Code.Sign(i - 1) is ';' or '!'))
                {
                    int close = Code.Closing(i), body = AfterHead(i + 1);
                    while (body < close && Code.Sign(body) != '{') body = Code.Next(body);
                    if (body < close) Statements(body + 1, Code.Closing(body), level, depth + 1);
                }
                i = Code.Next(i);
            }
        }

        /// <summary>The "{" after A.B or "a", or -1.</summary>
        private int BlockAfterName(int i)
        {
            i++;
            while (Code.Sign(i) == '.' && Code.IsWord(i + 1)) i += 2;
            return Code.Sign(i) == '{' ? i : -1;
        }

        /// <summary>The value after <c>= </c> or <c>: type = </c>, or -1.</summary>
        private int Value(int i, int to)
        {
            if (Code.Is(i, "=")) return i + 1;
            if (Code.Sign(i) != ':') return -1;
            for (int limit = i + 100; i < to && i < limit; i = Code.Next(i))
                if (Code.Is(i, "=")) return i + 1;
                else if (Code.Sign(i) is ';' or ',' || StartsAnew(i)) return -1;
            return -1;
        }

        /// <summary>function, x =>, (x) =>, (x): type =>, with async and type parameters.</summary>
        private bool IsFunction(int i)
        {
            if (Code.Is(i, "async") && !Code.Is(i + 1, "=>")) i++;
            if (Code.Is(i, "function")) return true;
            if (Code.IsWord(i)) return Code.Is(i + 1, "=>");
            if (Code.Sign(i) == '<' && (i = Code.AfterAngles(i)) < 0) return false;
            if (Code.Sign(i) != '(') return false;
            i = Code.Next(i);
            if (Code.Is(i, "=>")) return true;
            if (Code.Sign(i) != ':') return false;
            for (int limit = i + 100; i < Code.Count && i < limit; i = Code.Next(i))
                if (Code.Is(i, "=>")) return true;
                else if (Code.Sign(i) is ';' or ',' || StartsAnew(i)) return false;
            return false;
        }

        /// <summary>Past the "function" or the parameters, so that these are not read as a declaration.</summary>
        private int AfterHead(int i)
        {
            if (Code.Is(i, "async")) i++;
            if (Code.Is(i, "function")) return Code.IsWord(i + 1) ? i + 2 : i + 1;
            return i < Code.Count ? Code.Next(i) : i;
        }

        private int Class(int i, int to, int level, int depth, string name)
        {
            string word = Code.Text(i);
            Add(i, level, name.Length > 0 ? word + " " + name : word);
            // class A extends mix({ a: 1 }) implements B<{ x: string }> {
            int open = i + 1;
            while (open < to && Code.Sign(open) is not ('{' or ';'))
                open = Code.Sign(open) == '<' && Code.AfterAngles(open) is > 0 and var close ? close : Code.Next(open);
            if (open >= to) return to;
            if (Code.Sign(open) == '{' && depth < MaxDepth) Members(open + 1, Code.Closing(open), level + 1, depth + 1);
            return Code.Next(open);
        }

        private void Members(int i, int to, int level, int depth)
        {
            while (i < to)
            {
                if (Code.Sign(i) == '@') // a decorator
                {
                    for (i += 2; Code.Sign(i) == '.'; i += 2) { }
                    if (Code.Sign(i) == '(') i = Code.Next(i);
                    continue;
                }
                int name = i;
                string accessor = "";
                while (Code.IsWord(name) && (Code.IsWord(name + 1) || Code.Sign(name + 1) is '#' or '*' or '[' || name + 1 < to && Code[name + 1].Kind == Code.Kind.Literal)
                    && Code.Text(name) is "public" or "private" or "protected" or "static" or "readonly" or "abstract" or "override" or "async" or "declare" or "accessor" or "get" or "set" && !(Code[name + 1].FirstOnLine))
                {
                    if (Code.Text(name) is "get" or "set") accessor = Code.Text(name) + " ";
                    name++;
                }
                if (Code.Sign(name) == '*') name++;
                int after = Code.Sign(name) == '#' ? name + 2 : name < to ? Code.Next(name) : to;
                bool isName = name < to && (Code.IsWord(name) && !Code.Is(name, "new") || Code.Sign(name) == '#' && Code.IsWord(name + 1) || Code[name].Kind == Code.Kind.Literal || Code.Sign(name) == '[');
                if (!isName) { i = after; continue; }
                int next = after;
                if (Code.Sign(next) is '?' or '!') next++;
                if (Code.Sign(next) == '<' && Code.AfterAngles(next) is > 0 and var close) next = close;
                if (next < to && Code.Sign(next) == '(')
                {
                    Add(name, level, accessor.Length > 0 ? accessor + Code.Source(name, after) : Code.Source(name, after) + "()");
                    i = Code.Next(next);
                }
                else
                {
                    int value = Value(next, to);
                    if (value > 0 && IsFunction(value)) Add(name, level, Code.Source(name, after) + "()");
                    if (value > 0 && Code.Is(value, "class")) { i = Class(value, to, level, depth, Code.Source(name, after)); continue; }
                    i = next;
                }
                // Up to the next member: after ";", ",", a body, or on a new line that does not go on with this one.
                while (i < to)
                {
                    if (Code.Sign(i) is ';' or ',') { i++; break; }
                    if (i > name && StartsAnew(i)) break;
                    bool body = Code.Sign(i) == '{' && !(Code.Sign(i - 1) is ':' or '|' or '&' or '=' or '<' or '?') && !Code.Is(i - 1, "=>");
                    i = Code.Next(i);
                    if (body) break;
                }
            }
        }

        /// <summary>On a new line, and not going on with the one before.</summary>
        private bool StartsAnew(int i) => i > 0 && Code[i].FirstOnLine
            && (Code.IsWord(i) || Code[i].Kind == Code.Kind.Literal || Code.Sign(i) is '#' or '@' or '[' or '*')
            && (Code[i - 1].Kind != Code.Kind.Sign || Code.Sign(i - 1) is ')' or ']' or '}' or '>' or '!');
    }
}
