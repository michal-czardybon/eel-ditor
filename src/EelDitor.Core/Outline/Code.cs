namespace EelDitor.Core.Outline;

internal enum CodeSyntax { CSharp, Java, JavaScript, Rust }

/// <summary>
/// The words, literals and signs of a source file in a language with braces, without comments, and which bracket closes
/// which. Forgiving: in a file being typed a closing brace also closes the parentheses left open inside it.
/// </summary>
internal sealed class Code
{
    public enum Kind : byte { Word, Literal, Sign }

    /// <param name="FirstOnLine">Nothing but space and comments stands before it on its line.</param>
    public readonly record struct Token(Kind Kind, int Start, int End, bool FirstOnLine);

    /// <summary>The panel cuts what does not fit; this is for what is not a name.</summary>
    private const int MaxName = 200;

    private readonly string _text;
    private readonly CodeSyntax _syntax;
    private readonly List<Token> _tokens = [];
    private readonly int[] _match;

    public Code(string text, CodeSyntax syntax)
    {
        (_text, _syntax) = (text, syntax);
        Read();
        _match = new int[_tokens.Count];
        var open = new Stack<int>();
        int braces = 0;
        for (int i = 0; i < _tokens.Count; i++)
        {
            _match[i] = i;
            switch (Sign(i))
            {
                case '(' or '[': open.Push(i); break;
                case '{': open.Push(i); braces++; break;
                case ')' or ']':
                    char opening = Sign(i) == ')' ? '(' : '[';
                    if (open.Count > 0 && Sign(open.Peek()) == opening) _match[open.Pop()] = i;
                    break;
                case '}':
                    if (braces == 0) break;
                    braces--;
                    while (Sign(open.Peek()) != '{') _match[open.Pop()] = i - 1;
                    _match[open.Pop()] = i;
                    break;
            }
        }
        while (open.Count > 0) _match[open.Pop()] = _tokens.Count - 1;
    }

    public int Count => _tokens.Count;
    public Token this[int i] => _tokens[i];

    public string Text(int i) => i >= 0 && i < Count ? _text[_tokens[i].Start.._tokens[i].End] : "";

    /// <summary>The source from one token up to another, on one line.</summary>
    public string Source(int from, int to) => to <= from ? "" : MarkupOutline.Shorten(_text[_tokens[from].Start.._tokens[to - 1].End], MaxName);

    public bool IsWord(int i) => i >= 0 && i < Count && _tokens[i].Kind == Kind.Word;

    /// <summary>The sign when it is a single character.</summary>
    public char Sign(int i) => i >= 0 && i < Count && _tokens[i] is { Kind: Kind.Sign } t && t.End == t.Start + 1 ? _text[t.Start] : '\0';

    public bool Is(int i, string text) => i >= 0 && i < Count && _tokens[i].End - _tokens[i].Start == text.Length
        && string.CompareOrdinal(_text, _tokens[i].Start, text, 0, text.Length) == 0 && _tokens[i].Kind != Kind.Literal;

    /// <summary>The bracket that closes the one at <paramref name="i"/>.</summary>
    public int Closing(int i) => _match[i];

    /// <summary>After the token, or after the whole pair of brackets that it opens.</summary>
    public int Next(int i) => _match[i] + 1;

    /// <summary>After the angle brackets that open at <paramref name="i"/>, or -1 when these are not a pair.</summary>
    public int AfterAngles(int i)
    {
        int depth = 0;
        for (int limit = i + 200; i < Count && i < limit; i = Next(i))
        {
            char sign = Sign(i);
            if (sign == '<') depth++;
            else if (sign == '>') { if (--depth == 0) return i + 1; }
            else if (sign is ';' or ')' or ']' or '}') return -1;
        }
        return -1;
    }

    // ---------------------------------------------------------------- reading

    private static bool IsLetter(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' || char.IsSurrogate(c);

    private char At(int i) => i >= 0 && i < _text.Length ? _text[i] : '\0';

    private void Read()
    {
        int i = 0, n = _text.Length;
        bool first = true;
        var branches = new Stack<(int From, bool First)>(); // C#: the tokens of the current branch of #if
        while (i < n)
        {
            char c = _text[i], next = At(i + 1);
            if (c is '\n' or '\r') { first = true; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && next == '/') { i = LineEnd(i); continue; }
            if (c == '/' && next == '*') { i = CommentEnd(i); continue; }
            if (c == '#' && (first && _syntax == CodeSyntax.CSharp || i == 0 && next == '!'))
            {
                int end = LineEnd(i);
                Directive(_text[(i + 1)..end].TrimStart(), branches);
                i = end;
                continue;
            }
            int start = i;
            i = LiteralEnd(i);
            var kind = Kind.Literal;
            if (i == start)
            {
                if (IsLetter(c))
                {
                    while (i < n && IsLetter(_text[i])) i++;
                    if (char.IsAsciiDigit(c))
                        while (i < n && (IsLetter(_text[i]) || _text[i] == '.' && char.IsAsciiDigit(At(i + 1)))) i++;
                    else kind = Kind.Word;
                }
                else
                {
                    kind = Kind.Sign;
                    i += c == '=' && next == '>' || c == '-' && next == '>' || c == ':' && next == ':' ? 2 : 1;
                }
            }
            _tokens.Add(new Token(kind, start, i, first));
            first = false;
        }
        while (branches.Count > 0) EndBranch(branches.Pop());
    }

    private void Directive(string line, Stack<(int From, bool First)> branches)
    {
        if (line.StartsWith("if", StringComparison.Ordinal)) branches.Push((_tokens.Count, true));
        else if (line.StartsWith("el", StringComparison.Ordinal) && branches.Count > 0) // else, elif
        {
            EndBranch(branches.Pop());
            branches.Push((_tokens.Count, false));
        }
        else if (line.StartsWith("endif", StringComparison.Ordinal) && branches.Count > 0) EndBranch(branches.Pop());
    }

    /// <summary>Another branch than the first is left out when it opens or closes braces the first one did already.</summary>
    private void EndBranch((int From, bool First) branch)
    {
        if (branch.First) return;
        int depth = 0;
        for (int i = branch.From; i < _tokens.Count && depth >= 0; i++) depth += Sign(i) switch { '{' => 1, '}' => -1, _ => 0 };
        if (depth != 0) _tokens.RemoveRange(branch.From, _tokens.Count - branch.From);
    }

    private int LineEnd(int i)
    {
        while (i < _text.Length && _text[i] is not ('\n' or '\r')) i++;
        return i;
    }

    private int CommentEnd(int i)
    {
        int depth = 1;
        for (i += 2; i < _text.Length; i++)
        {
            if (_text[i] == '*' && At(i + 1) == '/') { i++; if (--depth == 0) return i + 1; }
            else if (_syntax == CodeSyntax.Rust && _text[i] == '/' && At(i + 1) == '*') { i++; depth++; } // these nest
        }
        return _text.Length;
    }

    /// <summary>After the string, character or regular expression that begins here, or the same place when none does.</summary>
    private int LiteralEnd(int i)
    {
        char c = _text[i];
        switch (_syntax)
        {
            case CodeSyntax.CSharp:
                int p = i;
                while (At(p) is '$' or '@') p++;
                if (At(p) == '"') return CSharpStringEnd(i, 0);
                return c == '\'' ? QuotedEnd(i) : i;
            case CodeSyntax.Java:
                if (c == '"' && At(i + 1) == '"' && At(i + 2) == '"')
                {
                    for (i += 3; i < _text.Length; i++)
                        if (_text[i] == '\\') i++;
                        else if (_text[i] == '"' && At(i + 1) == '"' && At(i + 2) == '"') return i + 3;
                    return _text.Length;
                }
                return c is '"' or '\'' ? QuotedEnd(i) : i;
            case CodeSyntax.Rust:
                int q = i;
                if (At(q) is 'b' or 'c') q++;
                if (At(q) == 'r')
                {
                    int hashes = q + 1;
                    while (At(hashes) == '#') hashes++;
                    if (At(hashes) == '"') return After("\"" + new string('#', hashes - q - 1), hashes + 1);
                    return i;
                }
                if (At(q) == '"')
                {
                    for (q++; q < _text.Length; q++) // may go over lines
                        if (_text[q] == '\\') q++;
                        else if (_text[q] == '"') return q + 1;
                    return _text.Length;
                }
                if (At(q) != '\'') return i;
                // 'a' and '\n' are characters, 'a a lifetime.
                if (At(q + 1) == '\\') return QuotedEnd(q);
                return At(q + 2) == '\'' ? q + 3 : char.IsSurrogate(At(q + 1)) && At(q + 3) == '\'' ? q + 4 : i;
            default:
                if (c == '`') return TemplateEnd(i, 0);
                // An apostrophe after a letter is in the text of JSX: <p>Don't</p>.
                if (c == '"' || c == '\'' && !(char.IsLetter(At(i - 1)) && !(_tokens.Count > 0 && BeforeExpression.Contains(Text(_tokens.Count - 1))))) return QuotedEnd(i);
                return c == '/' && RegexCanStart() ? RegexEnd(i) : i;
        }
    }

    private int After(string what, int from)
    {
        int at = from > _text.Length ? -1 : _text.IndexOf(what, from, StringComparison.Ordinal);
        return at < 0 ? _text.Length : at + what.Length;
    }

    /// <summary>One without its end reaches to the end of the line.</summary>
    private int QuotedEnd(int i)
    {
        char quote = _text[i++];
        for (; i < _text.Length; i++)
        {
            if (_text[i] == '\\') { if (At(i + 1) == '\r' && At(i + 2) == '\n') i++; i++; }
            else if (_text[i] == quote) return i + 1;
            else if (_text[i] is '\n' or '\r') return i;
        }
        return _text.Length;
    }

    private const int MaxNesting = 50;

    private int CSharpStringEnd(int i, int depth)
    {
        bool holes = false, verbatim = false;
        for (; At(i) is '$' or '@'; i++) { holes |= _text[i] == '$'; verbatim |= _text[i] == '@'; }
        int quotes = 0;
        while (At(i + quotes) == '"') quotes++;
        if (quotes >= 3 && !verbatim)
        {
            i = After(new string('"', quotes), i + quotes);
            while (At(i) == '"') i++;
            return i;
        }
        for (i++; i < _text.Length; i++)
        {
            char c = _text[i];
            if (c == '\\' && !verbatim) i++;
            else if (c == '"')
            {
                if (!verbatim || At(i + 1) != '"') return i + 1;
                i++;
            }
            else if (c is '\n' or '\r' && !verbatim) return i;
            else if (holes && c == '{')
            {
                if (At(i + 1) == '{') i++;
                else i = HoleEnd(i, depth + 1) - 1;
            }
        }
        return _text.Length;
    }

    private int TemplateEnd(int i, int depth)
    {
        for (i++; i < _text.Length; i++)
        {
            if (_text[i] == '\\') i++;
            else if (_text[i] == '`') return i + 1;
            else if (_text[i] == '$' && At(i + 1) == '{') i = HoleEnd(i + 1, depth + 1) - 1;
        }
        return _text.Length;
    }

    /// <summary>After the "}" of an expression inside a string, which can have strings of its own.</summary>
    private int HoleEnd(int i, int depth)
    {
        int braces = 0;
        for (; i < _text.Length; i++)
        {
            char c = _text[i];
            if (c == '{') braces++;
            else if (c == '}') { if (--braces == 0) return i + 1; }
            else if (depth > MaxNesting) continue;
            else if (c == '`' && _syntax == CodeSyntax.JavaScript) i = TemplateEnd(i, depth) - 1;
            else if (c == '"' && _syntax == CodeSyntax.CSharp)
            {
                while (At(i - 1) is '$' or '@') i--;
                i = CSharpStringEnd(i, depth) - 1;
            }
            else if (c is '"' or '\'') i = QuotedEnd(i) - 1;
        }
        return _text.Length;
    }

    private static readonly HashSet<string> BeforeExpression =
        ["return", "case", "typeof", "delete", "void", "in", "of", "new", "throw", "else", "do", "await", "yield", "instanceof", "from", "import", "default", "extends"];

    private bool RegexCanStart()
    {
        if (_tokens.Count == 0) return true;
        int last = _tokens.Count - 1;
        return _tokens[last].Kind switch
        {
            Kind.Literal => false,
            Kind.Word => BeforeExpression.Contains(Text(last)),
            _ => Sign(last) is not (')' or ']' or '}' or '<'), // "</div>" is JSX
        };
    }

    private int RegexEnd(int start)
    {
        bool set = false;
        for (int i = start + 1; i < _text.Length && _text[i] is not ('\n' or '\r'); i++)
        {
            char c = _text[i];
            if (c == '\\') i++;
            else if (c == '[') set = true;
            else if (c == ']') set = false;
            else if (c == '/' && !set)
            {
                for (i++; char.IsAsciiLetter(At(i));) i++;
                return i;
            }
        }
        return start; // not one: a sign
    }
}

/// <summary>What the readers of the languages share: the entries found so far.</summary>
internal abstract class CodeReader(string text, CodeSyntax syntax)
{
    /// <summary>What is nested deeper than this is not read: it is no program.</summary>
    protected const int MaxDepth = 60;

    private const int MaxLevel = 12;

    private readonly LineCounter _lines = new(text);
    protected List<OutlineItem> Found { get; } = [];
    protected Code Code { get; } = new(text, syntax);

    protected void Add(int token, int level, string what) =>
        Found.Add(new OutlineItem(_lines.LineOf(Code[Math.Clamp(token, 0, Code.Count - 1)].Start), Math.Min(level, MaxLevel), what));

    /// <summary>The first ";" or "{" from a place on (outside brackets), or <paramref name="to"/>.</summary>
    protected int BodyOrEnd(int i, int to)
    {
        while (i < to && Code.Sign(i) is not (';' or '{')) i = Code.Next(i);
        return Math.Min(i, to);
    }
}
