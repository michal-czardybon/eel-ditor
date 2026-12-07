using System.Net;
using System.Text;

namespace EelDitor.Markdown;

/// <summary>
/// Math written in TeX (GitHub's <c>$…$</c>, <c>$$…$$</c>, <c>```math</c>) as plain HTML, for the preview and export:
/// letters in italics, Greek letters and symbols as Unicode, <c>^</c> and <c>_</c> as superscripts and subscripts,
/// fractions as a superscript over a subscript, roots with √. No MathJax or KaTeX: nothing is loaded from the network
/// and no script runs (principles 6 and 7), so complex layouts (matrices, big operators with limits above and below)
/// are shown simplified, never as an error. An unknown command is shown as written.
/// </summary>
public static class TexHtml
{
    private static readonly Dictionary<string, string> Symbols = new()
    {
        // Greek
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ϵ", ["varepsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ",
        ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "ϕ",
        ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ", ["Pi"] = "Π",
        ["Sigma"] = "Σ", ["Upsilon"] = "Υ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        // Operators and relations
        ["cdot"] = "·", ["times"] = "×", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓", ["ast"] = "∗", ["star"] = "⋆",
        ["circ"] = "∘", ["bullet"] = "•", ["oplus"] = "⊕", ["otimes"] = "⊗", ["setminus"] = "∖",
        ["leq"] = "≤", ["le"] = "≤", ["geq"] = "≥", ["ge"] = "≥", ["neq"] = "≠", ["ne"] = "≠", ["ll"] = "≪", ["gg"] = "≫",
        ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅", ["propto"] = "∝",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋", ["subset"] = "⊂", ["subseteq"] = "⊆", ["supset"] = "⊃", ["supseteq"] = "⊇",
        ["cup"] = "∪", ["cap"] = "∩", ["emptyset"] = "∅", ["varnothing"] = "∅", ["forall"] = "∀", ["exists"] = "∃",
        ["neg"] = "¬", ["lnot"] = "¬", ["land"] = "∧", ["wedge"] = "∧", ["lor"] = "∨", ["vee"] = "∨",
        ["perp"] = "⊥", ["parallel"] = "∥", ["mid"] = "∣", ["angle"] = "∠", ["top"] = "⊤", ["bot"] = "⊥",
        // Big operators
        ["sum"] = "∑", ["prod"] = "∏", ["coprod"] = "∐", ["int"] = "∫", ["iint"] = "∬", ["iiint"] = "∭", ["oint"] = "∮",
        ["bigcup"] = "⋃", ["bigcap"] = "⋂",
        // Arrows
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←", ["leftrightarrow"] = "↔",
        ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["implies"] = "⟹", ["iff"] = "⟺",
        ["mapsto"] = "↦", ["uparrow"] = "↑", ["downarrow"] = "↓", ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵",
        // Other symbols
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["hbar"] = "ℏ", ["ell"] = "ℓ", ["Re"] = "ℜ", ["Im"] = "ℑ",
        ["aleph"] = "ℵ", ["prime"] = "′", ["degree"] = "°", ["dots"] = "…", ["ldots"] = "…", ["cdots"] = "⋯",
        ["vdots"] = "⋮", ["ddots"] = "⋱", ["langle"] = "⟨", ["rangle"] = "⟩", ["lfloor"] = "⌊", ["rfloor"] = "⌋",
        ["lceil"] = "⌈", ["rceil"] = "⌉", ["lbrace"] = "{", ["rbrace"] = "}", ["vert"] = "|", ["Vert"] = "‖",
        ["checkmark"] = "✓", ["dagger"] = "†",
        // Spaces
        ["quad"] = " ", ["qquad"] = "  ", [","] = " ", [";"] = " ", [":"] = " ", ["!"] = "", [" "] = " ",
    };

    /// <summary>Relations, arrows and binary operators: written with a space on each side (a ≤ b, x → ∞).</summary>
    private static readonly HashSet<string> Spaced =
    [
        "times", "div", "pm", "mp", "oplus", "otimes", "setminus", "leq", "le", "geq", "ge", "neq", "ne", "ll", "gg",
        "approx", "equiv", "sim", "simeq", "cong", "propto", "in", "notin", "ni", "subset", "subseteq", "supset",
        "supseteq", "cup", "cap", "land", "wedge", "lor", "vee", "to", "rightarrow", "leftarrow", "gets",
        "leftrightarrow", "Rightarrow", "Leftarrow", "Leftrightarrow", "implies", "iff", "mapsto", "longrightarrow",
        "longleftarrow", "mid", "perp", "parallel",
    ];

    /// <summary>Function names written upright (<c>\sin x</c>).</summary>
    private static readonly HashSet<string> Functions =
    [
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "log", "ln", "lg",
        "exp", "lim", "liminf", "limsup", "max", "min", "sup", "inf", "det", "dim", "ker", "deg", "gcd", "arg", "mod", "Pr",
    ];

    /// <summary>Double-struck capitals (<c>\mathbb{R}</c>).</summary>
    private static readonly Dictionary<char, string> DoubleStruck = new()
    {
        ['C'] = "ℂ", ['H'] = "ℍ", ['N'] = "ℕ", ['P'] = "ℙ", ['Q'] = "ℚ", ['R'] = "ℝ", ['Z'] = "ℤ",
    };

    /// <summary>Commands that only size delimiters or set spacing: left out, the delimiter after them stays.</summary>
    private static readonly HashSet<string> Ignored =
    [
        "left", "right", "big", "Big", "bigg", "Bigg", "bigl", "bigr", "Bigl", "Bigr", "displaystyle", "textstyle",
        "limits", "nolimits", "middle",
    ];

    /// <summary>
    /// The HTML of the TeX <paramref name="tex"/>: a span; <paramref name="display"/>: a centred block (a div, or in a
    /// paragraph, where a div may not stand, a span shown as a block).
    /// </summary>
    public static string ToHtml(string tex, bool display, bool inParagraph = false)
    {
        var parser = new Parser(tex);
        string body = parser.Sequence(stopAtBrace: false).Trim();
        return !display ? $"<span class=\"math\">{body}</span>"
            : inParagraph ? $"<span class=\"math display\">{body}</span>"
            : $"<div class=\"math\">{body}</div>";
    }

    private sealed class Parser(string s)
    {
        private int _i;

        /// <summary>Atoms up to the end or, inside a group, up to its closing brace.</summary>
        public string Sequence(bool stopAtBrace)
        {
            var sb = new StringBuilder();
            while (_i < s.Length)
            {
                char c = s[_i];
                if (c == '}' && stopAtBrace) break;
                if (c == '}') { _i++; continue; }
                if (c is '^' or '_')
                {
                    _i++;
                    string tag = c == '^' ? "sup" : "sub";
                    sb.Append('<').Append(tag).Append('>').Append(Atom()).Append("</").Append(tag).Append('>');
                    continue;
                }
                sb.Append(Atom());
            }
            return sb.ToString();
        }

        /// <summary>One atom: a group, a command with its arguments, a run of letters, or one character.</summary>
        private string Atom()
        {
            while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++;    // spaces do not count in math
            if (_i >= s.Length) return "";
            char c = s[_i];
            if (c == '{')
            {
                _i++;
                string inner = Sequence(stopAtBrace: true);
                if (_i < s.Length && s[_i] == '}') _i++;
                return inner;
            }
            if (c == '\\') return Command();
            if (char.IsLetter(c))
            {
                // Variables in italics; one letter per atom, so x^2y puts only 2 in the superscript.
                _i++;
                return "<i>" + Encode(c.ToString()) + "</i>";
            }
            if (char.IsDigit(c))
            {
                int start = _i;
                while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] == '.' && _i + 1 < s.Length && char.IsDigit(s[_i + 1]))) _i++;
                return Encode(s[start.._i]);
            }
            _i++;
            return c switch
            {
                '-' => " − ",
                '+' or '=' or '<' or '>' => " " + Encode(c.ToString()) + " ",
                '*' => "∗",
                '\'' => "′",
                '~' => " ",
                '&' => " ",                        // a column of an alignment
                ',' => ", ",
                _ => Encode(c.ToString()),
            };
        }

        private string Command()
        {
            _i++;                                       // the backslash
            if (_i >= s.Length) return "\\";
            if (!char.IsLetter(s[_i]))
            {
                char sym = s[_i++];
                if (sym == '\\') return "<br>";        // a new line of an alignment or matrix
                return Symbols.TryGetValue(sym.ToString(), out var space) ? space : Encode(sym.ToString());
            }
            int start = _i;
            while (_i < s.Length && char.IsLetter(s[_i])) _i++;
            string name = s[start.._i];
            if (Ignored.Contains(name))
            {
                while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++;
                if (_i < s.Length && s[_i] == '.') _i++;  // \left. shows nothing
                return "";
            }
            if (Symbols.TryGetValue(name, out var symbol)) return Spaced.Contains(name) ? " " + Encode(symbol) + " " : Encode(symbol);
            if (Functions.Contains(name)) return name + " ";
            switch (name)
            {
                case "frac" or "dfrac" or "tfrac" or "cfrac":
                {
                    string num = Atom(), den = Atom();
                    return $"<sup>{num}</sup>⁄<sub>{den}</sub>";
                }
                case "sqrt":
                {
                    string? index = null;
                    if (_i < s.Length && s[_i] == '[')
                    {
                        int close = s.IndexOf(']', _i);
                        if (close > _i) { index = Encode(s[(_i + 1)..close]); _i = close + 1; }
                    }
                    string radicand = Atom();
                    return (index is null ? "" : $"<sup>{index}</sup>") + "√(" + radicand + ")";
                }
                case "text" or "textrm" or "mathrm" or "operatorname" or "textnormal" or "mbox":
                    return Encode(Raw());
                case "textbf" or "mathbf" or "boldsymbol" or "bm":
                    return "<b>" + Atom() + "</b>";
                case "textit" or "mathit" or "emph":
                    return "<i>" + Atom() + "</i>";
                case "mathbb":
                {
                    string raw = Raw();
                    return string.Concat(raw.Select(ch => DoubleStruck.TryGetValue(ch, out var d) ? d : Encode(ch.ToString())));
                }
                case "mathcal" or "mathscr" or "mathfrak" or "mathsf" or "mathtt":
                    return Atom();
                case "bar" or "overline":
                    return Accent("̄");
                case "hat" or "widehat":
                    return Accent("̂");
                case "tilde" or "widetilde":
                    return Accent("̃");
                case "vec" or "overrightarrow":
                    return Accent("⃗");
                case "dot":
                    return Accent("̇");
                case "ddot":
                    return Accent("̈");
                case "begin" or "end":
                    Raw();                              // the environment's name: its rows are shown line by line
                    return "";
                default:
                    return Encode("\\" + name);
            }
        }

        /// <summary>A diacritic over the argument: combined with a single letter (x̄), after a longer one.</summary>
        private string Accent(string mark)
        {
            string arg = Atom();
            return arg + mark;
        }

        /// <summary>The text of a <c>{…}</c> argument as written (for \text and \mathbb).</summary>
        private string Raw()
        {
            while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++;
            if (_i >= s.Length) return "";
            if (s[_i] != '{') return s[_i++].ToString();
            int depth = 0, start = _i + 1;
            for (; _i < s.Length; _i++)
            {
                if (s[_i] == '{') depth++;
                else if (s[_i] == '}' && --depth == 0) break;
            }
            string raw = s[start..Math.Min(_i, s.Length)];
            if (_i < s.Length) _i++;
            return raw;
        }
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
