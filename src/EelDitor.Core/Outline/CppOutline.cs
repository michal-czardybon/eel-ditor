using System.Text.RegularExpressions;

namespace EelDitor.Core.Outline;

/// <summary>
/// The namespaces, types and functions of a C or C++ file, nested as in the source. It is not a compiler: includes and macros
/// are not known, so it goes by the shape of each declaration, and leaves out what it cannot name. What is inside functions is
/// not listed. Of the branches of <c>#if</c>, each is read as if it were the only one, so their braces do not add up.
/// </summary>
public static partial class CppOutline
{
    /// <summary>Entries nested deeper are shown at this level.</summary>
    private const int MaxLevel = 12;

    /// <summary>A "declaration" longer than this is not one (data, or a file that is not C++).</summary>
    private const int MaxDeclaration = 3000;

    /// <summary>The same for the braces in one: it is read again at each of them.</summary>
    private const int MaxBlocks = 100;

    private enum Kind { Word, Literal, Sign, Block, Parens, Angles, Operator, Data, If, IfZero, Else, EndIf }

    /// <summary>
    /// Parens, Angles, Operator: a group, from its first to its last character. Data: what is read is no declaration, so all is
    /// passed over up to ";".
    /// </summary>
    private readonly record struct Token(Kind Kind, int Start, int End);

    private enum ScopeKind { Transparent, Namespace, Type, Body }

    /// <summary>What is open around the current place, the innermost first. Never changed, so an <c>#if</c> can keep it.</summary>
    /// <param name="After">A body: the declaration that goes on after it.</param>
    /// <param name="Unnamed">A type: its entry, when the name may come after the body (<c>typedef struct { } Name;</c>), or -1.</param>
    private sealed record Scope(Scope? Outer, ScopeKind Kind, int Level, string Name = "", List<Token>? After = null, int Unnamed = -1);

    private static readonly HashSet<string> TypeWords = ["class", "struct", "union", "enum", "__interface"];

    private static readonly HashSet<string> Specifiers =
        ["inline", "export", "static", "extern", "constexpr", "consteval", "constinit", "const", "volatile", "virtual", "__extension__", "__inline", "__forceinline", "thread_local", "mutable"];

    /// <summary>Words that stand between a function's parameters and its body.</summary>
    private static readonly HashSet<string> Trailers = ["const", "volatile", "noexcept", "override", "final", "try", "mutable", "throw", "requires"];

    /// <summary>Words before parentheses that are not a function's name.</summary>
    private static readonly HashSet<string> NotNames =
    [
        "if", "for", "while", "do", "else", "catch", "switch", "try", "return", "case", "default", "goto", "delete", "new", "throw", "sizeof", "static_assert", "_Static_assert", "asm", "__asm", "__asm__",
        "void", "bool", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "auto", "wchar_t", "char8_t", "char16_t", "char32_t", "decltype",
        "const", "volatile", "static", "inline", "extern", "typedef", "using", "namespace", "template", "typename", "class", "struct", "union", "enum", "co_return", "co_await",
    ];

    /// <summary>Words whose parentheses belong to them, wherever they stand in a declaration.</summary>
    private static readonly HashSet<string> WithParens =
        ["alignas", "_Alignas", "__declspec", "__attribute__", "decltype", "explicit", "noexcept", "throw", "typeof", "__typeof__", "_Pragma", "__pragma"];

    private static readonly HashSet<string> Access = ["public", "private", "protected", "signals", "slots", "Q_SIGNALS", "Q_SLOTS", "__published"];

    public static List<OutlineItem> Of(string text) => new Reader(text).Read();

    [GeneratedRegex(@"[*&^]\s*(\w+)\s*(\[[^\]]*\]\s*)?$")]
    private static partial Regex PointerName();

    private sealed class Reader(string text)
    {
        private readonly List<(int Offset, int Level, string Text)> _found = [];
        private Scope _scope = new(null, ScopeKind.Transparent, 0);
        private List<Token> _statement = [];

        public List<OutlineItem> Read()
        {
            var tokens = Tokens();
            var branches = new Stack<(Scope Scope, List<Token> Statement)>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                switch (token.Kind)
                {
                    case Kind.IfZero:
                        int depth = 1;
                        while (++i < tokens.Count)
                        {
                            var kind = tokens[i].Kind;
                            if (kind is Kind.If or Kind.IfZero) depth++;
                            else if (kind == Kind.EndIf && --depth == 0 || kind == Kind.Else && depth == 1) break;
                        }
                        if (i < tokens.Count && tokens[i].Kind == Kind.Else) branches.Push((_scope, [.. _statement]));
                        break;
                    case Kind.If: branches.Push((_scope, [.. _statement])); break;
                    case Kind.Else:
                        if (branches.TryPeek(out var before)) (_scope, _statement) = (before.Scope, [.. before.Statement]);
                        break;
                    case Kind.EndIf: branches.TryPop(out _); break;
                    default: Next(token); break;
                }
            }
            _found.Sort((a, b) => a.Offset.CompareTo(b.Offset)); // a type named after its body is found late
            var lines = new LineCounter(text);
            return _found.ConvertAll(f => new OutlineItem(lines.LineOf(f.Offset), Math.Min(f.Level, MaxLevel), f.Text));
        }

        private void Next(Token token)
        {
            char sign = token.Kind == Kind.Sign && token.End == token.Start + 1 ? text[token.Start] : '\0';
            if (_scope.Kind == ScopeKind.Body)
            {
                if (sign == '{') _scope = new Scope(_scope, ScopeKind.Body, _scope.Level);
                else if (sign == '}') Close(token);
                return;
            }
            switch (sign)
            {
                case '{': Open(token); return;
                case '}': Close(token); return;
                case ';':
                    Declaration();
                    _statement = [];
                    return;
                case ':' when _scope.Kind == ScopeKind.Type && _statement.Count > 0 && _statement[^1].Kind == Kind.Word && Access.Contains(Text(_statement[^1])):
                    _statement = [];
                    return;
            }
            if (IsData) return;
            if (_statement.Count >= MaxDeclaration) _statement = [new Token(Kind.Data, token.Start, token.End)];
            else _statement.Add(token);
        }

        private void Close(Token brace)
        {
            if (_scope.Outer is not { } outer) { _statement = []; return; } // one too many
            var closed = _scope;
            _scope = outer;
            if (outer.Kind == ScopeKind.Body) return;
            _statement = closed.After is { } after ? [.. after] : [];
            if (closed.Kind == ScopeKind.Type) _statement = [new Token(Kind.Block, brace.Start, brace.End)];
            _unnamed = closed.Unnamed;
        }

        /// <summary>The entry of the type whose body has just ended, when it takes the name that follows.</summary>
        private int _unnamed = -1;

        private void Body(bool goesOn, Token brace) => _scope = new Scope(_scope, ScopeKind.Body, _scope.Level,
            After: !goesOn ? null
                : IsData || _statement.Count(t => t.Kind == Kind.Block) >= MaxBlocks ? [new Token(Kind.Data, brace.Start, brace.End)]
                : [.. _statement, new Token(Kind.Block, brace.Start, brace.End)]);

        private bool IsData => _statement.Count > 0 && _statement[0].Kind == Kind.Data;

        private void Enter(ScopeKind kind, string name, int unnamed = -1, bool listed = true)
        {
            _scope = new Scope(_scope, kind, _scope.Level + (listed ? 1 : 0), name, Unnamed: unnamed);
            _statement = [];
        }

        private void Add(int offset, string what) => _found.Add((offset, _scope.Level + 1, what));

        /// <summary>A "{" outside functions: what it begins is known by the words before it.</summary>
        private void Open(Token brace)
        {
            if (IsData) { Body(goesOn: true, brace); return; }
            var d = Parts(out bool unfinished);
            if (unfinished) { Body(goesOn: true, brace); return; } // f(X x = {}, …
            bool typedef = false;
            int first = SkipSpecifiers(d, ref typedef);
            if (first >= d.Count)
            {
                if (d.Exists(t => t.Kind == Kind.Literal)) Enter(ScopeKind.Transparent, "", listed: false); // extern "C"
                else Body(goesOn: false, brace);
                return;
            }
            string word = Text(d[first]);
            if (word == "namespace")
            {
                int end = first + 1;
                while (end < d.Count && (d[end].Kind == Kind.Word || Is(d[end], "::")) && (end == first + 1 || Is(d[end], "::") != Is(d[end - 1], "::") || Text(d[end - 1]) == "inline")) end++;
                string name = string.Concat(d[(first + 1)..end].Select(Text).Where(t => t != "inline"));
                Add(d[first].Start, name.Length > 0 ? "namespace " + name : "namespace");
                Enter(ScopeKind.Namespace, name);
                return;
            }
            int parens = d.FindIndex(first, t => t.Kind == Kind.Parens), equals = d.FindIndex(first, t => Is(t, "="));
            if (equals >= 0 && (parens < 0 || equals < parens)) { Body(goesOn: true, brace); return; } // x = { … }
            if (TypeWords.Contains(word) && TypeName(d, first) is { } type)
            {
                int keyword = first;
                string kind = word == "enum" && first + 1 < d.Count && Text(d[first + 1]) is "class" or "struct" ? "enum class" : word;
                Add(d[keyword].Start, type.Length > 0 ? kind + " " + type : kind);
                int unnamed = type.Length == 0 || typedef ? _found.Count - 1 : -1;
                Enter(ScopeKind.Type, LastName(type), unnamed);
                // The values of an enum are not listed: its braces are a body, after which the name may come.
                if (word == "enum") _scope = _scope with { Kind = ScopeKind.Body, After = [new Token(Kind.Block, brace.Start, brace.End)] };
                return;
            }
            if (FunctionName(d, first, out int nameAt, out int list) is not { } function)
            {
                Body(goesOn: !NotNames.Contains(word), brace); // int x { 5 }
                return;
            }
            // Foo() : a{1}, b(2) { }: the braces of the members come before the body.
            if (d.FindIndex(list, t => Is(t, ":")) >= 0 && d[^1].Kind is Kind.Word or Kind.Angles && !Trailers.Contains(Text(d[^1]))) { Body(goesOn: true, brace); return; }
            // TEST(Suite, Name) { }: a macro's arguments are the name.
            bool macro = nameAt == first && list == first + 1 && first == 0 && function != _scope.Name && function[0] != '~' && function != "main" && d[list].End - d[list].Start > 2;
            Add(d[nameAt].Start, macro ? function + MarkupOutline.Shorten(text[d[list].Start..d[list].End]) : function + "()");
            Body(goesOn: false, brace);
        }

        /// <summary>A declaration that ends with ";".</summary>
        private void Declaration()
        {
            if (_statement.Count == 0 || IsData) return;
            bool afterType = _statement[0].Kind == Kind.Block;
            var d = Parts(out _);
            if (afterType)
            {
                if (_unnamed >= 0 && d.Find(t => t.Kind == Kind.Word && !Specifiers.Contains(Text(t))) is { End: > 0 } name)
                    _found[_unnamed] = _found[_unnamed] with { Text = KindOf(_found[_unnamed].Text) + " " + Text(name) };
                _unnamed = -1;
                return;
            }
            bool typedef = false;
            int first = SkipSpecifiers(d, ref typedef);
            if (first >= d.Count) return;
            string word = Text(d[first]);
            int parens = d.FindIndex(first, t => t.Kind == Kind.Parens), equals = d.FindIndex(first, t => Is(t, "="));
            if (typedef)
            {
                // The new name: typedef int (*Name)(int); typedef int Name(int); typedef int Name[4];
                if (parens >= 0 && PointerName().Match(text[(d[parens].Start + 1)..Math.Max(d[parens].Start + 1, d[parens].End - 1)]) is { Success: true } m) Add(d[first].Start, "typedef " + m.Groups[1].Value);
                else if (d.FindLastIndex(parens >= 0 ? parens : d.Count - 1, t => t.Kind == Kind.Word) is var at && at > first) Add(d[at].Start, "typedef " + Text(d[at]));
                return;
            }
            if (word is "using" or "concept")
            {
                if (first + 2 < d.Count && d[first + 1].Kind == Kind.Word && Is(d[first + 2], "=")) Add(d[first + 1].Start, word + " " + Text(d[first + 1]));
                return;
            }
            if (word is "friend" or "namespace" || parens < 0 || equals >= 0 && equals < parens) return;
            if (FunctionName(d, first, out int nameAt, out int list) is not { } function) return;
            // Without a type before it, it is a constructor, or else a macro: DECLARE_THINGS(x);
            bool typed = nameAt > first, own = function[0] == '~' || function == _scope.Name && _scope.Kind == ScopeKind.Type || function.Contains("operator") || function.Contains("::");
            if (!typed && !own) return;
            // Foo x(1); Foo s("a"); are variables.
            int inner = d[list].Start + 1;
            while (inner < d[list].End && char.IsWhiteSpace(text[inner])) inner++;
            if (text[inner] is '"' or '\'' || char.IsAsciiDigit(text[inner])) return;
            Add(d[nameAt].Start, function + "()");
        }

        private static string KindOf(string entry) => entry.StartsWith("enum class", StringComparison.Ordinal) ? "enum class" : entry.Split(' ')[0];

        private int SkipSpecifiers(List<Token> d, ref bool typedef)
        {
            int i = 0;
            for (; i < d.Count; i++)
            {
                string word = Text(d[i]);
                if (word == "typedef") typedef = true;
                else if (!Specifiers.Contains(word) && !(d[i].Kind == Kind.Literal && i > 0 && Text(d[i - 1]) == "extern")) break;
            }
            return i;
        }

        /// <summary>The name of the type declared ("" for none), or null when it is a function that returns the type.</summary>
        private string? TypeName(List<Token> d, int keyword)
        {
            int end = d.FindIndex(keyword, t => Is(t, ":"));
            if (end < 0) end = d.Count;
            while (end > keyword + 1 && Text(d[end - 1]) is "final" or "sealed" or "abstract") end--;
            int parens = d.FindIndex(keyword, end - keyword, t => t.Kind == Kind.Parens);
            // class EXPORT(x) Name { }, but not struct Point origin() const { }
            if (parens >= 0 && !(parens == keyword + 2 && end == parens + 2 && d[end - 1].Kind == Kind.Word && !Trailers.Contains(Text(d[end - 1])))) return null;
            int at = NameStart(d, end - 1, keyword);
            string name = at < 0 ? "" : Join(d, at, end);
            return TypeWords.Contains(name) ? "" : name;
        }

        /// <summary>The first token of the name (A&lt;T&gt;::B) that ends at <paramref name="last"/>, or -1.</summary>
        private int NameStart(List<Token> d, int last, int after)
        {
            int at = last;
            if (at > after && d[at].Kind == Kind.Angles) at--;
            if (at <= after || d[at].Kind != Kind.Word) return -1;
            while (at - 2 > after && Is(d[at - 1], "::"))
            {
                int outer = d[at - 2].Kind == Kind.Angles ? at - 3 : at - 2;
                if (outer <= after || d[outer].Kind != Kind.Word) break;
                at = outer;
            }
            return at;
        }

        /// <summary>The name before the first parentheses, when these can be a function's parameters.</summary>
        private string? FunctionName(List<Token> d, int first, out int nameAt, out int list)
        {
            nameAt = -1;
            list = d.FindIndex(first, t => t.Kind == Kind.Parens);
            if (list <= first) return null;
            int last = list - 1, start;
            if (d[last].Kind == Kind.Operator) start = last;
            else
            {
                start = NameStart(d, last, first - 1);
                if (start < 0) return null;
                int word = d[last].Kind == Kind.Angles ? last - 1 : last;
                if (NotNames.Contains(Text(d[word]))) return null;
            }
            if (start == last && start > first && Is(d[start - 1], "~")) start--;
            if (start > first + 1 && Is(d[start - 1], "::") && NameStart(d, start - 2, first - 1) is >= 0 and var outer) start = outer;
            // int (*pointer)(int);
            int inner = d[list].Start + 1;
            while (inner < d[list].End - 1 && char.IsWhiteSpace(text[inner])) inner++;
            if (text[inner] is '*' or '&' or '^') return null;
            nameAt = start;
            return Join(d, start, list);
        }

        private string Join(List<Token> d, int from, int to) => MarkupOutline.Shorten(string.Concat(d[from..to].Select(Text)), 200);

        private static string LastName(string name)
        {
            int angle = name.IndexOf('<');
            if (angle > 0 && name.EndsWith('>')) name = name[..angle];
            return name[(name.LastIndexOf(':') + 1)..];
        }

        private string Text(Token t) => text[t.Start..t.End];

        private bool Is(Token t, string sign) => t.Kind == Kind.Sign && t.End - t.Start == sign.Length && string.CompareOrdinal(text, t.Start, sign, 0, sign.Length) == 0;

        // ---------------------------------------------------------------- the parts of a declaration

        /// <summary>
        /// The declaration without attributes, template parameters and constraints, with each pair of parentheses or angle
        /// brackets as one token. <paramref name="unfinished"/>: a pair is still open.
        /// </summary>
        private List<Token> Parts(out bool unfinished)
        {
            var s = _statement;
            var d = new List<Token>();
            unfinished = false;
            for (int i = s.Count > 0 && s[0].Kind == Kind.Block ? 1 : 0; i < s.Count; i++)
            {
                var t = s[i];
                if (t.Kind == Kind.Word)
                {
                    string word = Text(t);
                    if (word == "template" && Sign(i + 1, "<"))
                    {
                        int end = AfterAngles(i + 1);
                        if (end < 0) { unfinished = true; return d; }
                        i = end - 1;
                        continue;
                    }
                    if (word == "requires") { i = AfterConstraint(i + 1) - 1; continue; }
                    if (WithParens.Contains(word) && Sign(i + 1, "("))
                    {
                        int end = AfterParens(i + 1);
                        if (end < 0) { unfinished = true; return d; }
                        if (word == "decltype") d.Add(t);
                        i = end - 1;
                        continue;
                    }
                    if (word == "operator")
                    {
                        int end = i + 1;
                        if (Sign(end, "(") && Sign(end + 1, ")")) end += 2;
                        while (end < s.Count && !Sign(end, "(")) end++;
                        d.Add(new Token(Kind.Operator, t.Start, s[end - 1].End));
                        i = end - 1;
                        continue;
                    }
                }
                else if (Sign(i, "("))
                {
                    int end = AfterParens(i);
                    if (end < 0) { unfinished = true; return d; }
                    d.Add(new Token(Kind.Parens, t.Start, s[end - 1].End));
                    i = end - 1;
                    continue;
                }
                else if (Sign(i, "<") && d.Count > 0 && d[^1].Kind == Kind.Word && AfterAngles(i) is > 0 and var close)
                {
                    d.Add(new Token(Kind.Angles, t.Start, s[close - 1].End));
                    i = close - 1;
                    continue;
                }
                else if (Sign(i, "[")) // an attribute, or the size of an array
                {
                    int depth = 0, end = i;
                    for (; end < s.Count; end++)
                        if (Sign(end, "[")) depth++;
                        else if (Sign(end, "]") && --depth == 0) break;
                    i = end;
                    continue;
                }
                d.Add(t);
            }
            // Q_PROPERTY(int x) void f(): a macro without ";" before the declaration.
            while (d.Count > 2 && d[0].Kind == Kind.Word && d[1].Kind == Kind.Parens && d[2].Kind is Kind.Word or Kind.Operator
                && Text(d[0]) != _scope.Name && !Trailers.Contains(Text(d[2])) && !NotNames.Contains(Text(d[0]))
                && d.Skip(2).Any(t => t.Kind == Kind.Parens || t.Kind == Kind.Word && (TypeWords.Contains(Text(t)) || Text(t) is "namespace" or "using" or "typedef")))
                d.RemoveRange(0, 2);
            return d;
        }

        private bool Sign(int i, string sign) => i < _statement.Count && Is(_statement[i], sign);

        private int AfterParens(int i)
        {
            int depth = 0;
            for (; i < _statement.Count; i++)
                if (Sign(i, "(")) depth++;
                else if (Sign(i, ")") && --depth == 0) return i + 1;
            return -1;
        }

        private int AfterAngles(int i)
        {
            int depth = 0;
            for (; i < _statement.Count; i++)
                if (Sign(i, "<")) depth++;
                else if (Sign(i, ">")) { if (--depth == 0) return i + 1; }
                else if (Sign(i, "(")) { i = AfterParens(i) - 1; if (i < 0) return -1; }
            return -1;
        }

        /// <summary>After <c>requires (A&lt;T&gt;) &amp;&amp; B&lt;T&gt;</c>.</summary>
        private int AfterConstraint(int i)
        {
            while (i < _statement.Count)
            {
                while (Sign(i, "!")) i++;
                if (Sign(i, "(")) i = AfterParens(i) is > 0 and var end ? end : _statement.Count;
                else
                {
                    while (i < _statement.Count && _statement[i].Kind == Kind.Word)
                    {
                        i++;
                        if (Sign(i, "<") && AfterAngles(i) is > 0 and var close) i = close;
                        if (!Sign(i, "::")) break;
                        i++;
                    }
                }
                if (Sign(i, "&") && Sign(i + 1, "&") || Sign(i, "|") && Sign(i + 1, "|")) i += 2;
                else break;
            }
            return i;
        }

        // ---------------------------------------------------------------- tokens

        private List<Token> Tokens()
        {
            var tokens = new List<Token>();
            int i = 0, n = text.Length;
            bool lineStart = true;
            while (i < n)
            {
                char c = text[i], next = i + 1 < n ? text[i + 1] : '\0';
                if (c is '\n' or '\r') { lineStart = true; i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && next == '/') { i = LineEnd(i); continue; }
                if (c == '/' && next == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? n : end + 2;
                    continue;
                }
                if (c == '#' && lineStart)
                {
                    int word = i + 1;
                    while (word < n && text[word] is ' ' or '\t') word++;
                    int end = word;
                    while (end < n && char.IsAsciiLetter(text[end])) end++;
                    int after = DirectiveEnd(end);
                    Kind? kind = text.AsSpan(word, end - word) switch
                    {
                        "if" => text.AsSpan(end, after - end).Trim() is "0" ? Kind.IfZero : Kind.If,
                        "ifdef" or "ifndef" => Kind.If,
                        "else" or "elif" or "elifdef" or "elifndef" => Kind.Else,
                        "endif" => Kind.EndIf,
                        _ => null,
                    };
                    if (kind is { } k) tokens.Add(new Token(k, i, end));
                    i = after;
                    continue;
                }
                lineStart = false;
                int start = i;
                if (IsWord(c))
                {
                    if (char.IsAsciiDigit(c)) // 1'000'000, 0x1F, 1.5e-3
                    {
                        while (i < n && (IsWord(text[i]) || text[i] == '.' || text[i] == '\'' && i + 1 < n && IsWord(text[i + 1]))) i++;
                        tokens.Add(new Token(Kind.Literal, start, i));
                        continue;
                    }
                    while (i < n && IsWord(text[i])) i++;
                    if (i < n && text[i] == '"' && text.AsSpan(start, i - start) is "R" or "LR" or "uR" or "UR" or "u8R") i = RawStringEnd(i);
                    else if (i < n && text[i] is '"' or '\'' && text.AsSpan(start, i - start) is "L" or "u" or "U" or "u8") i = StringEnd(i);
                    else { tokens.Add(new Token(Kind.Word, start, i)); continue; }
                    tokens.Add(new Token(Kind.Literal, start, i));
                    continue;
                }
                if (c is '"' or '\'')
                {
                    i = StringEnd(i);
                    tokens.Add(new Token(Kind.Literal, start, i));
                    continue;
                }
                i += c == ':' && next == ':' || c == '-' && next == '>' ? 2 : 1;
                tokens.Add(new Token(Kind.Sign, start, i));
            }
            return tokens;
        }

        private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

        private int LineEnd(int i)
        {
            while (i < text.Length && text[i] is not ('\n' or '\r')) i++;
            return i;
        }

        /// <summary>The end of a directive's line, with the lines it goes on in: after "\" and in a comment.</summary>
        private int DirectiveEnd(int i)
        {
            for (; i < text.Length; i++)
            {
                char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (c == '\\' && next is '\n' or '\r') i += next == '\r' && i + 2 < text.Length && text[i + 2] == '\n' ? 2 : 1;
                else if (c == '/' && next == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) return text.Length;
                    i = end + 1;
                }
                else if (c is '"') i = StringEnd(i) - 1;
                else if (c is '\n' or '\r') break;
            }
            return i;
        }

        /// <summary>After a string or a character; one without its end reaches to the end of the line.</summary>
        private int StringEnd(int i)
        {
            char quote = text[i++];
            for (; i < text.Length; i++)
            {
                if (text[i] == '\\') { if (i + 2 < text.Length && text[i + 1] == '\r' && text[i + 2] == '\n') i++; i++; }
                else if (text[i] == quote) return i + 1;
                else if (text[i] is '\n' or '\r') return i;
            }
            return text.Length;
        }

        private int RawStringEnd(int quote)
        {
            int paren = quote + 1;
            while (paren < text.Length && paren - quote <= 17 && text[paren] is not ('(' or '\n' or '\r')) paren++;
            if (paren >= text.Length || text[paren] != '(') return StringEnd(quote);
            string end = ")" + text[(quote + 1)..paren] + "\"";
            int at = text.IndexOf(end, paren, StringComparison.Ordinal);
            return at < 0 ? text.Length : at + end.Length;
        }
    }
}
