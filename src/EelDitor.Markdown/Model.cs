namespace EelDitor.Markdown;

[Flags]
public enum MdStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    Link = 16,
    Heading = 32,
    /// <summary><c>==text==</c> (Obsidian, Typora, markdown-it).</summary>
    Highlight = 64,
    /// <summary>Footnote reference <c>[^1]</c> or the label of a definition <c>[^1]:</c>.</summary>
    Footnote = 128,
    /// <summary>Alt text (or path) of an image <c>![alt](path)</c>.</summary>
    Image = 256,
    /// <summary>Text of a completed task <c>- [x] …</c>.</summary>
    TaskDone = 512,
    /// <summary><c>~x~</c> (Pandoc, markdown-it) or <c>&lt;sub&gt;x&lt;/sub&gt;</c>.</summary>
    Subscript = 1024,
    /// <summary><c>^x^</c> (Pandoc, markdown-it) or <c>&lt;sup&gt;x&lt;/sup&gt;</c>.</summary>
    Superscript = 2048,
    /// <summary><c>&lt;kbd&gt;Ctrl&lt;/kbd&gt;</c>: a key.</summary>
    Kbd = 4096,
    /// <summary>Math (GitHub): <c>$x^2$</c>, <c>$$…$$</c>, <c>$`x`$</c>; the TeX source is shown.</summary>
    Math = 8192,
    /// <summary>An HTML comment <c>&lt;!-- … --&gt;</c>: shown dimmed, left out of the preview and export.</summary>
    Comment = 16384,
    /// <summary>An HTML block tag shown as it is, dimmed (<c>&lt;details&gt;</c>).</summary>
    HtmlTag = 32768,
}

/// <summary>
/// An HTML character reference (<c>&amp;amp;</c>, <c>&amp;copy;</c>, <c>&amp;#169;</c>) and the text it stands for.
/// </summary>
public readonly record struct Entity(int Start, int Length, string Text)
{
    public int End => Start + Length;
}

/// <summary>
/// An image <c>![alt](path)</c> from <see cref="Start"/> (the <c>!</c>) to <see cref="End"/>.
/// <see cref="AnchorStart"/>/<see cref="AnchorLength"/> is its hidden tail (<c>](path)</c>), drawn as the preview.
/// </summary>
public readonly record struct ImageRef(int Start, int AnchorStart, int AnchorLength, string Path, string Alt)
{
    public int End => AnchorStart + AnchorLength;
}

public enum MdLineKind
{
    Normal,
    Heading,
    FenceDelimiter,
    Code,
    TableHeader,
    TableSeparator,
    TableBody,
    /// <summary>
    /// A horizontal rule: <c>---</c>, <c>***</c>, <c>___</c> (not front matter). The underline of a setext heading
    /// (<c>===</c> or <c>---</c> under a paragraph) is a rule too, with the heading's level in
    /// <see cref="LineRender.HeadingLevel"/>: drawn as a line under the heading.
    /// </summary>
    Rule,
    /// <summary>A line of a math block between <c>$$</c> lines (GitHub).</summary>
    Math,
    /// <summary>The <c>$$</c> line opening or closing a math block.</summary>
    MathDelimiter,
    /// <summary>A line of an HTML comment over several lines.</summary>
    Comment,
}

/// <summary>A run of source characters that is not displayed (markup).</summary>
public readonly record struct HiddenRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>A range of visible characters with a style.</summary>
public readonly record struct StyledRange(int Start, int End, MdStyle Style, string? Url = null);

/// <summary>Virtual characters displayed before source column <see cref="Offset"/>, not present in the document.</summary>
public readonly record struct Padding(int Offset, int Width, char Fill);

/// <summary>Everything needed to display one source line. All offsets are relative to the line start.</summary>
public sealed class LineRender
{
    public static readonly LineRender Plain = new() { Kind = MdLineKind.Normal };

    public MdLineKind Kind { get; init; }
    public int HeadingLevel { get; init; }
    public List<HiddenRange> Hidden { get; private init; } = [];
    public List<StyledRange> Styles { get; private init; } = [];

    /// <summary>In a CSV file worked out when first asked for: only the lines in view need them.</summary>
    public List<Padding> Paddings
    {
        get => _paddings ??= CsvPaddings is { } ask ? ask.Make(Hidden) : [];
        private init => _paddings = value;
    }

    private List<Padding>? _paddings;

    internal LazyPaddings? CsvPaddings { get; init; }

    /// <summary>The same line of a CSV file whose columns have other widths.</summary>
    internal LineRender PaddedAs(LazyPaddings paddings) => new()
    {
        Kind = Kind, TableIndex = TableIndex, Hidden = Hidden, Styles = Styles, CsvPaddings = paddings,
    };
    public List<ImageRef> Images { get; private init; } = [];

    /// <summary>HTML character references, shown as the characters they stand for (outside tables).</summary>
    public List<Entity> Entities { get; private init; } = [];

    /// <summary>An HTML comment opens on this line and is not closed on it: it goes on on the next lines.</summary>
    public bool CommentContinues { get; set; }

    /// <summary>HTML line breaks <c>&lt;br&gt;</c> (also <c>&lt;br/&gt;</c>, <c>&lt;br /&gt;</c>): a new line inside a table cell.</summary>
    public List<HiddenRange> Breaks { get; private init; } = [];

    /// <summary>The line break tag starting at <paramref name="column"/>, if any.</summary>
    public HiddenRange? BreakAt(int column)
    {
        if (Breaks.Count <= IndexFrom)
        {
            foreach (var b in Breaks)
                if (b.Start == column) return b;
            return null;
        }
        var index = _breakIndex;
        if (index is null || index.Item1 != Breaks.Count)
        {
            var byStart = new Dictionary<int, HiddenRange>();
            foreach (var b in Breaks) byStart.TryAdd(b.Start, b);
            _breakIndex = index = Tuple.Create(Breaks.Count, byStart);
        }
        return index.Item2.TryGetValue(column, out var hit) ? hit : null;
    }

    /// <summary>
    /// With more ranges than this, the questions by column (<see cref="IsHidden"/>, <see cref="BreakAt"/>) go through an
    /// index built once: the callers ask for every character of a line, and a scan of all the ranges each time took
    /// a cell of 20 000 "&lt;br&gt;" a minute. The ranges are only added to (and sorted) while the line is parsed: a
    /// changed count builds the index again. Each index is set whole, with the count it was made for (the preview may
    /// ask from another thread).
    /// </summary>
    private const int IndexFrom = 16;

    /// <summary>The styled ranges that cover <paramref name="column"/> (in the order of <see cref="Styles"/>).</summary>
    public IReadOnlyList<StyledRange> StylesAt(int column)
    {
        var index = _styleIndex;
        if (index is null || index.Item1 != Styles.Count) _styleIndex = index = Tuple.Create(Styles.Count, StyleSegments());
        var (starts, covering) = index.Item2;
        int k = Array.BinarySearch(starts, column);
        if (k < 0) k = ~k - 1;
        return k >= 0 ? covering[k] : [];
    }

    /// <summary>The line cut at every start and end of a style: where each piece starts, and the styles over it.</summary>
    private (int[] Starts, StyledRange[][] Covering) StyleSegments()
    {
        var bounds = Styles.SelectMany(s => new[] { s.Start, s.End }).Distinct().Order().ToArray();
        var covering = new StyledRange[bounds.Length][];
        var byStart = Styles.Select((s, order) => (s, order)).Where(x => x.s.End > x.s.Start).OrderBy(x => x.s.Start).ToList();
        var active = new List<(StyledRange Range, int Order)>();
        int next = 0;
        for (int b = 0; b < bounds.Length; b++)
        {
            active.RemoveAll(a => a.Range.End <= bounds[b]);
            for (; next < byStart.Count && byStart[next].s.Start <= bounds[b]; next++) active.Add(byStart[next]);
            covering[b] = active.OrderBy(a => a.Order).Select(a => a.Range).ToArray();
        }
        return (bounds, covering);
    }

    private Tuple<int, (int[], StyledRange[][])>? _styleIndex;

    /// <summary>The character reference starting at <paramref name="column"/>, if any.</summary>
    public Entity? EntityAt(int column)
    {
        var index = _entityIndex;
        if (index is null || index.Item1 != Entities.Count)
        {
            var byStart = new Dictionary<int, Entity>();
            foreach (var e in Entities) byStart.TryAdd(e.Start, e);
            _entityIndex = index = Tuple.Create(Entities.Count, byStart);
        }
        return index.Item2.TryGetValue(column, out var hit) ? hit : null;
    }

    private Tuple<int, Dictionary<int, Entity>>? _entityIndex;
    private Tuple<int, Dictionary<int, HiddenRange>>? _breakIndex;
    private Tuple<int, System.Collections.BitArray>? _hiddenIndex;

    /// <summary>Column of a task box <c>[ ]</c>/<c>[x]</c> (three characters), or -1.</summary>
    public int TaskColumn { get; init; } = -1;

    /// <summary>Where the drawn task box starts: the bullet (<c>-</c>, <c>*</c>, <c>+</c>), which it replaces, or the box itself after a number.</summary>
    public int TaskStart { get; init; } = -1;

    public bool TaskChecked { get; init; }

    /// <summary>Label of a footnote definition on this line (<c>[^label]: …</c>), or null.</summary>
    public string? FootnoteDefinition { get; init; }

    /// <summary>Index into <see cref="MarkdownDocument.Tables"/> when the line is a table row, otherwise -1.</summary>
    public int TableIndex { get; init; } = -1;

    public bool IsTableRow => Kind is MdLineKind.TableHeader or MdLineKind.TableSeparator or MdLineKind.TableBody;

    /// <summary>The same line when its table has another place in the list of tables.</summary>
    internal LineRender InTable(int index) => new()
    {
        Kind = Kind, HeadingLevel = HeadingLevel, TaskColumn = TaskColumn, TaskStart = TaskStart, TaskChecked = TaskChecked,
        FootnoteDefinition = FootnoteDefinition, CommentContinues = CommentContinues, TableIndex = index,
        Hidden = Hidden, Styles = Styles, Paddings = Paddings, Images = Images, Entities = Entities, Breaks = Breaks,
    };

    /// <summary>Two lines of the same text are shown the same.</summary>
    internal static bool LooksSame(LineRender a, LineRender b) =>
        ReferenceEquals(a, b)
        || a.Kind == b.Kind && a.HeadingLevel == b.HeadingLevel && a.TaskColumn == b.TaskColumn && a.TaskStart == b.TaskStart
            && a.TaskChecked == b.TaskChecked && a.TableIndex == b.TableIndex && a.CommentContinues == b.CommentContinues
            && a.FootnoteDefinition == b.FootnoteDefinition
            && a.Hidden.SequenceEqual(b.Hidden) && a.Styles.SequenceEqual(b.Styles) && a.Paddings.SequenceEqual(b.Paddings)
            && a.Images.SequenceEqual(b.Images) && a.Entities.SequenceEqual(b.Entities) && a.Breaks.SequenceEqual(b.Breaks);

    /// <summary>The string the user sees: hidden ranges removed and paddings inserted. Used by tests.</summary>
    public string Display(string line)
    {
        var sb = new System.Text.StringBuilder(line.Length + 16);
        int pi = 0;
        var paddings = Paddings.OrderBy(p => p.Offset).ToList();
        for (int i = 0; i <= line.Length; i++)
        {
            while (pi < paddings.Count && paddings[pi].Offset == i)
            {
                sb.Append(paddings[pi].Fill, paddings[pi].Width);
                pi++;
            }
            if (i == line.Length) break;
            if (!IsHidden(i)) sb.Append(line[i]);
        }
        return sb.ToString();
    }

    public bool IsHidden(int column)
    {
        if (Hidden.Count <= IndexFrom)
        {
            foreach (var h in Hidden)
                if (column >= h.Start && column < h.End) return true;
            return false;
        }
        var index = _hiddenIndex;
        if (index is null || index.Item1 != Hidden.Count)
        {
            int length = 0;
            foreach (var h in Hidden) length = Math.Max(length, h.End);
            var bits = new System.Collections.BitArray(length);
            foreach (var h in Hidden)
                for (int i = Math.Max(0, h.Start); i < h.End; i++) bits[i] = true;
            _hiddenIndex = index = Tuple.Create(Hidden.Count, bits);
        }
        var hidden = index.Item2;
        return column >= 0 && column < hidden.Length && hidden[column];
    }

    public int HiddenCount(int start, int end)
    {
        int n = 0;
        foreach (var h in Hidden)
        {
            int s = Math.Max(start, h.Start), e = Math.Min(end, h.End);
            if (e > s) n += e - s;
        }
        return n;
    }
}

public enum ColumnAlignment { None, Left, Center, Right }

/// <summary>How a table is written: a Markdown table (pipes, a separator row) or a CSV file (one record per line).</summary>
public enum TableSyntax { Markdown, Csv }

/// <summary>
/// One cell of a table row. Offsets are relative to the line start. <see cref="ClosingPipe"/> is the pipe (or, in a
/// CSV file, the delimiter) after the cell.
/// </summary>
public sealed record TableCell(int Start, int End, int ClosingPipe)
{
    /// <summary>Position of the pipe closing this cell, or -1 when the row has no trailing pipe.</summary>
    public bool HasClosingPipe => ClosingPipe >= 0;

    /// <summary>
    /// The spaces at the edges are text (a CSV field), not padding around it (a Markdown cell): the content is the
    /// whole field, its quotes included (they are hidden markup).
    /// </summary>
    public bool Literal { get; init; }

    public int ContentStart(string line)
    {
        if (Literal) return Start;
        int i = Start;
        while (i < End && line[i] is ' ' or '\t') i++;
        return i;
    }

    public int ContentEnd(string line)
    {
        if (Literal) return End;
        int i = End;
        while (i > Start && line[i - 1] is ' ' or '\t') i--;
        return i;
    }
}

public sealed class TableRow
{
    public required int LineIndex { get; init; }
    public required MdLineKind Kind { get; init; }
    public required bool HasLeadingPipe { get; init; }

    /// <summary>Offset of the leading pipe (or -1).</summary>
    public int LeadingPipe { get; init; } = -1;

    public List<TableCell> Cells { get; private init; } = [];

    internal TableRow MovedBy(int lines) => new()
    {
        LineIndex = LineIndex + lines, Kind = Kind, HasLeadingPipe = HasLeadingPipe, LeadingPipe = LeadingPipe, Cells = Cells,
    };
}

public sealed class MarkdownTable
{
    public required int FirstLine { get; init; }
    public List<TableRow> Rows { get; internal init; } = [];
    public List<ColumnAlignment> Alignments { get; internal init; } = [];

    /// <summary>
    /// The same object for a table that only moved, as lines were added or removed above it: what was worked out from its cells
    /// (the widths of its columns) still holds.
    /// </summary>
    public object Content { get; private init; } = new();

    internal MarkdownTable MovedBy(int lines) => lines == 0 ? this : new()
    {
        FirstLine = FirstLine + lines, Rows = Rows.ConvertAll(r => r.MovedBy(lines)), Alignments = Alignments, Content = Content,
        Syntax = Syntax, Delimiter = Delimiter,
    };

    public int LastLine => FirstLine + Rows.Count - 1;
    public int ColumnCount => Alignments.Count;
    public TableRow Header => Rows[0];

    /// <summary>The separator row of a Markdown table; a CSV file has none.</summary>
    public TableRow? Separator => Syntax == TableSyntax.Markdown ? Rows[1] : null;

    public TableSyntax Syntax { get; init; } = TableSyntax.Markdown;

    /// <summary>The field delimiter of a CSV file (',' ';' tab '|'); '|' for Markdown.</summary>
    public char Delimiter { get; init; } = '|';

    /// <summary>The first row is a header (always in Markdown; in CSV when it looks like one or the user says so).</summary>
    public bool HasHeader => Rows.Count > 0 && Rows[0].Kind == MdLineKind.TableHeader;

    public TableRow? RowAtLine(int line) =>
        line >= FirstLine && line <= LastLine ? Rows[line - FirstLine] : null;
}

/// <summary>Source of document lines (text without terminators).</summary>
public interface ILineSource
{
    int LineCount { get; }
    string GetLine(int index);
}

public sealed class StringLineSource : ILineSource
{
    private readonly string[] _lines;

    public StringLineSource(string text) =>
        _lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    public int LineCount => _lines.Length;
    public string GetLine(int index) => _lines[index];
}

/// <summary>Lines read once into an array (a model built in several passes reads each line once, not once a pass).</summary>
public sealed class ArrayLineSource(string[] lines) : ILineSource
{
    public int LineCount => lines.Length;
    public string GetLine(int index) => lines[index];
}
