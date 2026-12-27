namespace EelDitor.Core.Outline;

/// <summary>The modules, types, traits, implementations, functions and macros of a Rust file. What is inside functions is not listed.</summary>
public static class RustOutline
{
    public static List<OutlineItem> Of(string text) => new Reader(text).Read();

    private sealed class Reader(string text) : CodeReader(text, CodeSyntax.Rust)
    {
        public List<OutlineItem> Read()
        {
            Items(0, Code.Count, 1, 0);
            return Found;
        }

        private void Items(int i, int to, int level, int depth)
        {
            while (i < to)
            {
                string word = Code.IsWord(i) ? Code.Text(i) : "";
                bool named = Code.IsWord(i + 1);
                int end;
                switch (word)
                {
                    case "fn" when named:
                        Add(i, level, Code.Text(i + 1) + "()");
                        i = After(i, to);
                        break;
                    case "struct" or "enum" or "union" when named:
                        Add(i, level, word + " " + Code.Text(i + 1));
                        i = After(i, to);
                        break;
                    case "type" when named:
                        Add(i, level, "type " + Code.Text(i + 1));
                        i = Semicolon(i, to);
                        break;
                    case "use" or "const" or "static" when !Code.Is(i + 1, "fn") && !Code.Is(i + 1, "unsafe") && !Code.Is(i + 1, "extern") && !Code.Is(i + 1, "async"):
                        i = Semicolon(i, to);
                        break;
                    case "mod" or "trait" when named:
                        end = BodyOrEnd(i, to);
                        if (word == "trait" || end < to && Code.Sign(end) == '{') Add(i, level, word + " " + Code.Text(i + 1)); // mod a; is another file
                        i = Inside(end, to, level + 1, depth);
                        break;
                    case "impl":
                        end = BodyOrEnd(i, to);
                        int from = i + 1;
                        if (Code.Sign(from) == '<' && Code.AfterAngles(from) is > 0 and var close) from = close;
                        int until = from;
                        while (until < end && !Code.Is(until, "where")) until++;
                        Add(i, level, "impl " + Code.Source(from, until));
                        i = Inside(end, to, level + 1, depth);
                        break;
                    case "extern" when Code.Sign(i + 2) == '{' || Code.Sign(i + 1) == '{': // extern "C" { fn f(); }
                        i = Inside(BodyOrEnd(i, to), to, level, depth);
                        break;
                    case "macro_rules" when Code.Sign(i + 1) == '!' && Code.IsWord(i + 2):
                        Add(i, level, "macro " + Code.Text(i + 2) + "!");
                        i += 3;
                        break;
                    default: i = Code.Next(i); break;
                }
            }
        }

        private int Inside(int open, int to, int level, int depth)
        {
            if (open >= to) return to;
            if (Code.Sign(open) == '{' && depth < MaxDepth) Items(open + 1, Code.Closing(open), level, depth + 1);
            return Code.Next(open);
        }

        private int After(int i, int to) => BodyOrEnd(i, to) is var end && end < to ? Code.Next(end) : to;

        private int Semicolon(int i, int to)
        {
            while (i < to && Code.Sign(i) != ';') i = Code.Next(i);
            return i;
        }
    }
}
