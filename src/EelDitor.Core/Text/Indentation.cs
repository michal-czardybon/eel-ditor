namespace EelDitor.Core.Text;

/// <summary>How the lines of a text are indented with spaces, and its conversion to tabs and back.</summary>
public sealed class Indentation
{
    private const int WidestUnit = 8;

    /// <summary>The steps from a line to a deeper one: how many spaces, how many times. The most frequent first.</summary>
    public required IReadOnlyList<(int Width, int Count)> Steps { get; init; }

    /// <summary>The spaces of one level when the text leaves no doubt, else null.</summary>
    public int? Unit { get; init; }

    /// <summary>Lines indented with spaces only.</summary>
    public int SpaceLines { get; init; }

    /// <summary>
    /// The unit is the usual step to a deeper line. It has to be the step three times out of four, and nine lines out of ten have to
    /// be a whole number of units: a few lines aligned to something above them are no inconsistency.
    /// </summary>
    public static Indentation Analyze(string text)
    {
        var steps = new Dictionary<int, int>();
        var widths = new Dictionary<int, int>();
        int previous = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            int width = line.IndexOfAnyExcept(' ');
            if (width < 0 || line[width..].IsWhiteSpace()) continue;
            if (line[width] == '\t' || width % 2 == 1 && line[width] == '*') continue; // tabs; " * " inside a block comment
            if (width > 0) widths[width] = widths.GetValueOrDefault(width) + 1;
            if (width > previous) steps[width - previous] = steps.GetValueOrDefault(width - previous) + 1;
            previous = width;
        }
        var found = steps.Select(s => (Width: s.Key, Count: s.Value)).OrderByDescending(s => s.Count).ThenBy(s => s.Width).ToList();
        int lines = widths.Values.Sum();
        int? unit = null;
        if (found.Count > 0 && found[0].Width is >= 2 and <= WidestUnit)
        {
            int candidate = found[0].Width;
            int whole = widths.Where(w => w.Key % candidate == 0).Sum(w => w.Value);
            if (found[0].Count * 4 >= steps.Values.Sum() * 3 && whole * 10 >= lines * 9) unit = candidate;
        }
        return new Indentation { Steps = found, Unit = unit, SpaceLines = lines };
    }

    /// <summary>
    /// The indentation with a tab for every <paramref name="unit"/> spaces; those left over stay spaces. Tabs stay, and spaces
    /// before a tab go as far as they do on the screen, where a tab is <paramref name="tabWidth"/> wide.
    /// </summary>
    public static string ToTabs(ReadOnlySpan<char> indent, int unit, int tabWidth)
    {
        int tabs = 0, spaces = 0;
        foreach (char c in indent)
        {
            if (c != '\t') { spaces++; continue; }
            tabs += spaces / tabWidth + 1;
            spaces = 0;
        }
        return new string('\t', tabs + spaces / unit) + new string(' ', spaces % unit);
    }

    /// <summary>The indentation in spaces only, as wide as on the screen.</summary>
    public static string ToSpaces(ReadOnlySpan<char> indent, int tabWidth)
    {
        int column = 0;
        foreach (char c in indent) column = c == '\t' ? (column / tabWidth + 1) * tabWidth : column + 1;
        return new string(' ', column);
    }
}
