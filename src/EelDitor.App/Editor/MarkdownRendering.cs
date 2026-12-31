using EelDitor.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>
/// The width AvaloniaEdit wraps lines at. <c>TextView.Bounds</c> is updated only after layout, so while a resized view
/// builds its lines it still holds the old width; grids built from it were one resize behind, and rows built at
/// different times (in view, by the height primer, after scrolling) got different column widths. The measured width
/// is in the private <c>_lastAvailableSize</c>, set before any line is built (read by reflection; Bounds if missing).
/// </summary>
internal static class WrapWidth
{
    private static readonly System.Reflection.FieldInfo? LastAvailableSize =
        typeof(TextView).GetField("_lastAvailableSize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    public static double Of(TextView tv) =>
        LastAvailableSize?.GetValue(tv) is Size size && size.Width > 0 && !double.IsInfinity(size.Width) ? size.Width : tv.Bounds.Width;
}

/// <summary>Adapts an AvaloniaEdit document to the Markdown parser's line source.</summary>
public sealed class DocumentLineSource(TextDocument document) : ILineSource
{
    public int LineCount => document.LineCount;

    public string GetLine(int index)
    {
        var line = document.GetLineByNumber(index + 1);
        return document.GetText(line.Offset, line.Length);
    }
}

/// <summary>
/// Keeps the Markdown display model in sync with a document and installs the rendering pieces
/// (virtual padding, hidden markup, styles) into a <see cref="TextEditor"/>.
/// The document text is never changed by rendering.
/// </summary>
/// <summary>How a CSV file is read: its delimiter, and whether its first row is a header (null: guessed).</summary>
public sealed record CsvOptions(char Delimiter, bool? Header);

public sealed class MarkdownView : IDisposable
{
    private readonly TextEditor _editor;
    private readonly TextDocument _document;
    private readonly PaddingGenerator _padding;
    private readonly HiddenMarkupGenerator _hidden;
    private readonly MarkdownColorizer _colorizer;
    private readonly WidgetGenerator _widgets;
    private readonly TableGridGenerator _grid;
    private readonly RuleGenerator _rules;
    private readonly RuleRenderer _ruleRenderer;
    private readonly CurrentCellRenderer _cellRenderer;
    private readonly StickyHeader _stickyHeader;

    internal double StickyHeaderHeight => _stickyHeader.Height;
    private readonly LineHeightPrimer _primer;
    private readonly LongLineGenerators _longLines;
    private readonly GridTextSelection _gridSelection;
    private readonly IBrush? _caretBrush;
    private readonly bool _cellContent;
    private bool _disposed;

    public MarkdownView(TextEditor editor, TextDocument document, EditorPalette palette, string? baseDirectory = null,
        bool cellContent = false, CsvOptions? csv = null, bool plain = false)
    {
        _editor = editor;
        _document = document;
        _cellContent = cellContent;
        _csv = csv;
        _plain = plain;
        BaseDirectory = baseDirectory;
        Source = new DocumentLineSource(document);
        Model = _plain || _cellContent || ModelMemory.Of(document, csv) is not { } known ? ParseModel() : Take(known);
        _padding = new PaddingGenerator(this);
        _hidden = new HiddenMarkupGenerator(this);
        _colorizer = new MarkdownColorizer(this, palette);
        _widgets = new WidgetGenerator(this);
        _grid = new TableGridGenerator(this);

        // Padding must come before hidden markup: both can be interested in the same offset and
        // the padding element is zero-length (see VisualLine construction rules). Widgets (task boxes,
        // image previews) replace characters that the hidden-markup generator would otherwise hide.
        var tv = editor.TextArea.TextView;
        // With word wrap on, a table row is drawn as one grid row whose cells wrap (it replaces the whole line).
        tv.ElementGenerators.Insert(0, _grid);
        tv.ElementGenerators.Insert(1, _widgets);
        tv.ElementGenerators.Insert(2, _padding);
        tv.ElementGenerators.Insert(3, _hidden);
        // Horizontal rules: drawn across the view.
        _rules = new RuleGenerator(this);
        tv.ElementGenerators.Insert(4, _rules);
        _ruleRenderer = new RuleRenderer(this);
        tv.BackgroundRenderers.Add(_ruleRenderer);
        _cellRenderer = new CurrentCellRenderer(this, tv).Attach();
        // A CSV file's header stays at the top of the view.
        _stickyHeader = new StickyHeader(this, _grid);
        tv.BackgroundRenderers.Add(_stickyHeader);

        // Lines over 3000 characters (long table rows) get the generated elements too; this must run first.
        _longLines = new LongLineGenerators(tv);
        tv.LineTransformers.Insert(0, _longLines);
        tv.LineTransformers.Add(_colorizer);
        // On a table row drawn as a grid the caret would be as tall as the row: it is hidden and the row is
        // outlined instead.
        _caretBrush = editor.TextArea.Caret.CaretBrush;
        _document.Changed += OnDocumentChanged;
        _document.UpdateFinished += OnUpdateFinished;
        editor.TextArea.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        editor.TextArea.TextEntering += OnTextEntering;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        tv.PointerHover += OnPointerHover;
        tv.PointerHoverStopped += OnPointerHoverStopped;
        tv.Redraw();

        // The real heights of tall lines (tables as grids, images…), so the scrollbar is right from the start.
        _primer = new LineHeightPrimer(editor, this);
        // After OnPointerPressed (registered above): a double click on a cell opens the cell editor first.
        _gridSelection = new GridTextSelection(this);
        tv.PropertyChanged += OnTextViewPropertyChanged;
        editor.PropertyChanged += OnEditorPropertyChanged;
        _primer.All();
        // The caret may already be on a grid row (at the start of a CSV file): it has no position change to tell, and
        // Enter did not edit the current cell until the caret moved.
        UpdateGridCaret();
    }

    internal TextDocument Document => _document;

    private Func<string, string>? _wordTransform;

    /// <summary>Converts the words of table cells drawn as grids (the Cyrillic view); null: shown as written.</summary>
    public Func<string, string>? WordTransform
    {
        get => _wordTransform;
        set
        {
            _wordTransform = value;
            if (!_disposed) _editor.TextArea.TextView.Redraw();
        }
    }

    private double _primedWidth;

    /// <summary>Every line's height has been measured.</summary>
    internal bool HeightsMeasured => _primer.Done;

    /// <summary>The heights came back with the document (<see cref="LineHeightMemory"/>): they are not measured again at this width.</summary>
    internal void SkipMeasuring()
    {
        _primedWidth = _editor.TextArea.TextView.Bounds.Width;
        _primer.Skip();
    }

    private void OnTextViewPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.BoundsProperty) return;
        double width = _editor.TextArea.TextView.Bounds.Width;
        // The width matters only when lines wrap (tables are drawn as grids then).
        if (Math.Abs(width - _primedWidth) < 1 || !TablesAsGrid) return;
        _primedWidth = width;
        // A grid fitted to the window without wrapped lines (a CSV file): AvaloniaEdit keeps the rows it has built
        // when the width changes (it rebuilds them only for word wrap), so the rows in view kept the old column widths
        // and the rows scrolled in later got the new ones.
        if (!_editor.WordWrap && FitTablesToWindow) _editor.TextArea.TextView.Redraw();
        _primer.All();
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextEditor.WordWrapProperty || e.Property == TextEditor.FontSizeProperty || e.Property == TextEditor.FontFamilyProperty)
            _primer.All();
        if (e.Property == TextEditor.WordWrapProperty) UpdateGridCaret();
    }

    /// <summary>The column or row selected in a table shown as text (Select column / row), as source ranges.</summary>
    internal Func<IReadOnlyList<CellRange>>? TextModeCellRanges { get; set; }

    /// <summary>
    /// Selected table cells as source ranges (line number, start, end), when cells rather than text are selected: the
    /// grid's selection, or Select column / row in a table shown as text. Null when there is none.
    /// </summary>
    internal List<(int Line, int Start, int End)>? CellSelectionPieces()
    {
        if (TablesAsGrid) return _gridSelection.SourcePieces();
        if (TextModeCellRanges?.Invoke() is not { Count: > 0 } ranges) return null;
        var pieces = new List<(int, int, int)>();
        foreach (var r in ranges)
        {
            if (Model.GetLine(r.Line).Kind == MdLineKind.TableSeparator || r.Line + 1 > _document.LineCount) continue;
            string text = _document.GetText(_document.GetLineByNumber(r.Line + 1));
            int s = r.Start, e = Math.Min(r.End, text.Length);
            while (s < e && text[s] is ' ' or '\t') s++;
            while (e > s && text[e - 1] is ' ' or '\t') e--;
            if (e > s) pieces.Add((r.Line + 1, s, e));
        }
        return pieces;
    }

    /// <summary>The selection of shown text in tables drawn as grids.</summary>
    internal GridTextSelection GridSelection => _gridSelection;

    /// <summary>The line is a table row drawn as one grid row (one element for the whole line).</summary>
    internal bool IsGridRow(DocumentLine line) =>
        TablesAsGrid && line.Length > 0 && Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is not null;

    /// <summary>The caret's line when it is a grid row (then the caret itself is hidden), else null.</summary>
    internal DocumentLine? CaretGridRow
    {
        get
        {
            if (_disposed || !ReferenceEquals(_editor.Document, _document)) return null;
            var line = _document.GetLineByOffset(Math.Min(_editor.CaretOffset, _document.TextLength));
            return IsGridRow(line) ? line : null;
        }
    }

    private bool _caretHidden;

    private void UpdateGridCaret()
    {
        bool hide = CaretGridRow is not null;
        if (hide != _caretHidden)
        {
            _caretHidden = hide;
            _editor.TextArea.Caret.CaretBrush = hide ? Brushes.Transparent : _caretBrush;
            // The current-line band would cover the whole grid row with its bottom border (and so look shifted down);
            // the current cell is highlighted instead.
            if (hide) { _highlightLine = _editor.Options.HighlightCurrentLine; _editor.Options.HighlightCurrentLine = false; }
            else if (_highlightLine is { } restore) { _editor.Options.HighlightCurrentLine = restore; _highlightLine = null; }
        }
        // The current cell is drawn by its row (exactly where the grid is): rebuild the rows that change.
        var current = CaretGridRow is { } row ? (row.LineNumber, CellAtCaret(row)) : ((int, int)?)null;
        if (current != _currentCell)
        {
            var tv = _editor.TextArea.TextView;
            foreach (var n in new[] { _currentCell?.Line, current?.Item1 })
                if (n is int number && number <= _document.LineCount) tv.Redraw(_document.GetLineByNumber(number));
            _currentCell = current;
        }
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        _cellRenderer?.InvalidateVisual();
    }

    private (int Line, int Cell)? _currentCell;

    /// <summary>Redraws the frames of the current and the selected cells.</summary>
    internal void InvalidateCellFrames() => _cellRenderer?.InvalidateVisual();

    /// <summary>The user's current-line highlight, turned off while the caret is on a grid row; null when not changed.</summary>
    private bool? _highlightLine;

    /// <summary>The user's choice of the current-line band (applied now, or when the caret leaves a grid row).</summary>
    internal void SetCurrentLineHighlight(bool on)
    {
        if (_highlightLine is not null) _highlightLine = on;
        else _editor.Options.HighlightCurrentLine = on;
    }

    /// <summary>The cell of a grid row the caret is in (by its column in the source), for drawing; null on other rows.</summary>
    internal int? CurrentCellOf(DocumentLine line) => _currentCell is { } c && c.Line == line.LineNumber ? c.Cell : null;

    /// <summary>The current cell (line number, cell index), or null when the caret is not on a grid row.</summary>
    internal (int Line, int Cell)? CurrentCell => _currentCell;

    private int CellAtCaret(DocumentLine line)
    {
        if (Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is not { Cells.Count: > 0 } row) return 0;
        int column = Math.Clamp(_editor.CaretOffset - line.Offset, 0, line.Length);
        for (int c = 0; c < row.Cells.Count; c++)
            if (column <= row.Cells[c].End) return c;
        return row.Cells.Count - 1;
    }

    /// <summary>
    /// Typing over a selection keeps the style markers whole; typing right after a styled word extends the style;
    /// afterwards neighbouring spans of the same style are joined.
    /// </summary>
    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || _editor.IsReadOnly) return;
        // A grid row is not typed into, also not over a selection inside it (a double click that AvaloniaEdit took for
        // a word selected the row's source, and typing replaced the whole row). A selection over several lines
        // (Select all) is typed over as usual.
        if (CaretGridRow is { } gridRow && (_editor.SelectionLength == 0
            || _editor.SelectionStart >= gridRow.Offset && _editor.SelectionStart + _editor.SelectionLength <= gridRow.EndOffset))
        {
            e.Handled = true;
            if (e.Text is { Length: > 0 } typed) GridTextTyped?.Invoke(typed);
            return;
        }
        // CSV is not Markdown: no typing rules (its rows are a grid, edited through the cell editor).
        if (IsCsv) return;
        EndLineBreakUndoGroup();
        // Everything done here and the insertion itself are one undo step (ended in OnTextEntered).
        _document.UndoStack.StartUndoGroup();
        _lineBreakUndoGroup = true;
        // An empty selection left over by an edit: typing must move the caret as usual.
        if (_editor.SelectionLength == 0 && !_editor.TextArea.Selection.IsEmpty) _editor.TextArea.ClearSelection();
        if (MarkdownCommands.SelectionShowsNothing(_editor, this))
        {
            // Only hidden markers selected (nothing shows as selected): typing as without a selection.
            int at = _editor.SelectionStart;
            _editor.TextArea.ClearSelection();
            _editor.CaretOffset = at;
        }
        if (_editor.SelectionLength > 0 && _editor.TextArea.Selection is not AvaloniaEdit.Editing.RectangleSelection && !e.Text.Contains('\n'))
        {
            // Like a word processor: the typed text takes the place, and the style, of the selection's first
            // character. It is inserted before the selection is deleted, so no marker is ever left next to a space
            // ("*iele s*" with "s" typed over stays italic, instead of passing through "*iele *").
            MarkdownCommands.ReplaceSelectionWithTyped(_editor, this, e.Text);
            e.Handled = true;
            EndLineBreakUndoGroup();
            return;
        }
        if (_editor.SelectionLength > 0 && _editor.TextArea.Selection is not AvaloniaEdit.Editing.RectangleSelection
            && !MarkdownCommands.DeleteSelectionKeepingMarkers(_editor, this))
        {
            // Deleted here rather than replaced by the editor, so the rules below see the caret where the text goes.
            int start = _editor.SelectionStart;
            _document.Remove(start, _editor.SelectionLength);
            _editor.Select(start, 0);
        }
        // A space does not end a style switched on: it goes on with the next word.
        _pendingAfterSpace = _pendingOffset == _editor.CaretOffset && IsSpace(e.Text) ? [.. _pendingMarkers] : null;
        var typedStyle = TypedStyleEnd(_typedStyle) is null ? null : _typedStyle;
        _typedStyleAfter = null;
        if (ApplyPendingStyle(e.Text) || ContinueTypedStyle(e.Text)) { e.Handled = true; EndLineBreakUndoGroup(); return; }
        // Enter inside a table row shown as text: a line break in the cell (<br>, as in the cell editor). A real one
        // split the row, and the table with it.
        if (e.Text is "\n" or "\r\n" or "\r" && LineBreakInRow() is { } br)
        {
            e.Handled = true;
            if (br)
            {
                int at = _editor.CaretOffset;
                _document.Insert(at, "<br>");
                _editor.CaretOffset = at + 4;
            }
            EndLineBreakUndoGroup();
            return;
        }
        // Enter inside bold, italic…: the markers are closed and reopened around the break.
        if (e.Text.Contains('\n') && MarkdownCommands.PrepareLineBreakInStyle(_editor, this)) return;
        // Right after a marker typed by hand the text goes after it: "2*3*" + "4" is "2*3*4", not "2*34*" (typing
        // right after a styled word extends its style only when the marker was there before).
        bool afterTypedMarker = _typedMarkerEnd == _editor.CaretOffset && ReferenceEquals(_typedMarkerVersion, _document.Version);
        if (!afterTypedMarker) MarkdownCommands.AdjustCaretForTyping(_editor, this, e.Text);
        MarkdownCommands.EnsureTypingShowsAsTyped(_editor, this, e.Text);
        _typedCheck = MarkdownCommands.TypingCheck(_editor, this, e.Text);
        _typedStyleAfter = typedStyle; // the caret was moved for the text, not by the user
    }

    /// <summary>
    /// Enter on a table row: true inside a cell (a &lt;br&gt; goes in), false on the separator row (nothing happens),
    /// null at the very start or end of the row or off a table (an ordinary line break).
    /// </summary>
    private bool? LineBreakInRow()
    {
        var line = _document.GetLineByOffset(_editor.CaretOffset);
        if (Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is not { } row) return null;
        int col = _editor.CaretOffset - line.Offset;
        string text = _document.GetText(line);
        if (col == 0 || col >= text.TrimEnd().Length || col <= text.Length - text.TrimStart().Length) return null;
        if (row.Kind == MdLineKind.TableSeparator) return false;
        return row.Cells.Any(c => col >= c.Start && col <= c.End) ? true : null;
    }

    /// <summary>Where the last typed marker character ends, and the document version right after it was typed.</summary>
    private int _typedMarkerEnd = -1;
    private AvaloniaEdit.Document.ITextSourceVersion? _typedMarkerVersion;

    /// <summary>What the line must show once the typed text is in (see <see cref="MarkdownCommands.TypingCheck"/>).</summary>
    private MarkdownCommands.TypedText? _typedCheck;

    private bool _lineBreakUndoGroup;

    // ---------------------------------------------------------------- a style for the next typed text

    private readonly List<string> _pendingMarkers = [];
    private int _pendingOffset = -1;

    /// <summary>
    /// Ctrl+B (I, …) with nothing to style: like a word processor, the style is applied to what is typed next at
    /// this place; nothing is inserted until then (an empty "****" would show as stars). Again: off.
    /// </summary>
    internal void TogglePendingStyle(string marker)
    {
        if (_pendingOffset != _editor.CaretOffset) ClearPendingStyle();
        _pendingOffset = _editor.CaretOffset;
        if (!_pendingMarkers.Remove(marker)) _pendingMarkers.Add(marker);
        if (_pendingMarkers.Count == 0) _pendingOffset = -1;
    }

    internal bool HasPendingStyle => _pendingOffset >= 0;

    private void ClearPendingStyle()
    {
        _pendingMarkers.Clear();
        _pendingOffset = -1;
    }

    // ---------------------------------------------------------------- a style being typed

    /// <summary>
    /// A style switched on for the text typed now. <b>Why:</b> its span ended silently at the first space, and Ctrl+B at the end of the
    /// words typed took the bold off them instead of ending it: Ctrl+B, words, Ctrl+B is how it is typed in a word processor.
    /// It lasts until the caret leaves its end, a new line, or the style is switched off; Backspace keeps it.
    /// </summary>
    private sealed class TypedStyle(TextAnchor start, List<string> markers)
    {
        /// <summary>Where its opening markers begin.</summary>
        public TextAnchor Start { get; } = start;
        public List<string> Markers { get; } = markers;
        /// <summary>The text as it was when the caret moved last.</summary>
        public AvaloniaEdit.Document.ITextSourceVersion? Version { get; set; }
        public string Open => string.Concat(Markers);
        public string Close => string.Concat(Enumerable.Reverse(Markers));
    }

    private TypedStyle? _typedStyle, _typedStyleAfter;

    /// <summary>The style just switched off, while nothing else was done: the same key again goes on with it.</summary>
    private (TypedStyle Style, int Caret, AvaloniaEdit.Document.ITextSourceVersion? Version)? _leftStyle;

    /// <summary>The markers waiting for text when a space was typed first.</summary>
    private List<string>? _pendingAfterSpace;

    private static bool IsSpace(string typed) => typed.Length > 0 && typed.All(c => c is ' ' or '\u00A0');

    /// <summary>The caret is at the end of the style being typed, or only spaces after it: where its closing markers begin.</summary>
    private int? TypedStyleEnd(TypedStyle? style)
    {
        if (style is null || style.Start.IsDeleted || _editor.SelectionLength > 0) return null;
        int caret = _editor.CaretOffset, start = style.Start.Offset;
        var line = _document.GetLineByOffset(caret);
        if (start < line.Offset || start >= caret) return null;
        int first = start + style.Open.Length;
        string text = _document.GetText(start, line.EndOffset - start);
        if (!text.StartsWith(style.Open, StringComparison.Ordinal)) return null;
        if (caret > first && string.CompareOrdinal(text, caret - start, style.Close, 0, style.Close.Length) == 0) return caret;
        string before = text[..(caret - start)].TrimEnd(' ', '\u00A0');
        int end = start + before.Length - style.Close.Length;
        return end > first && before.EndsWith(style.Close, StringComparison.Ordinal) ? end : null;
    }

    /// <summary>
    /// The key of a style while one is being typed: off (what follows is plain), or another one on or off for what follows.
    /// False: no style is being typed, the key acts on the word at the caret.
    /// </summary>
    internal bool SwitchTypedStyle(string marker)
    {
        if (_leftStyle is { } left && left.Caret == _editor.CaretOffset && ReferenceEquals(left.Version, _document.Version)
            && _pendingOffset < 0 && left.Style.Markers is [var only] && only == marker)
        {
            _leftStyle = null;
            _typedMarkerEnd = -1;
            _typedStyle = left.Style;
            return true;
        }
        var style = _typedStyle;
        if (TypedStyleEnd(style) is not { } end) return false;
        // Out of the markers; the caret may already be after a space.
        _editor.CaretOffset = Math.Max(_editor.CaretOffset, end + style!.Close.Length);
        _typedStyle = null;
        _typedMarkerEnd = _editor.CaretOffset; // the next text goes after the markers (see OnTextEntering)
        _typedMarkerVersion = _document.Version;
        _leftStyle = (style, _editor.CaretOffset, _document.Version);
        var next = style.Markers.ToList();
        if (!next.Remove(marker)) next.Add(marker);
        _pendingMarkers.Clear();
        _pendingMarkers.AddRange(next);
        _pendingOffset = next.Count > 0 ? _editor.CaretOffset : -1;
        return true;
    }

    /// <summary>A word typed after a space goes into the style being typed: "**one** " + "t" is "**one t**".</summary>
    private bool ContinueTypedStyle(string typed)
    {
        var style = _typedStyle;
        if (string.IsNullOrWhiteSpace(typed) || typed.Contains('\n') || TypedStyleEnd(style) is not { } end) return false;
        int caret = _editor.CaretOffset, after = end + style!.Close.Length;
        if (caret <= after) return false; // right at the end: the usual rules extend the style
        var line = _document.GetLineByOffset(caret);
        string text = _document.GetText(line);
        string inside = _document.GetText(after, caret - after) + typed;
        int from = end - line.Offset;
        string candidate = text[..from] + inside + style.Close + text[(caret - line.Offset)..];
        if (InlineStyleEdit.LineParser(candidate) is not { } r
            || !r.Styles.Any(s => s.Start <= style.Start.Offset - line.Offset + style.Open.Length && s.End >= from + inside.Length))
            return false;
        _document.Replace(end, caret - end, inside + style.Close);
        _editor.CaretOffset = end + inside.Length;
        _typedStyle = style;
        style.Version = _document.Version;
        return true;
    }

    private bool ApplyPendingStyle(string typed)
    {
        if (_pendingOffset < 0) return false;
        var markers = _pendingMarkers.ToList();
        bool here = _pendingOffset == _editor.CaretOffset && _editor.SelectionLength == 0;
        ClearPendingStyle();
        if (!here || string.IsNullOrWhiteSpace(typed) || typed.Contains('\n')) return false;
        string open = string.Concat(markers), close = string.Concat(Enumerable.Reverse(markers));
        int at = _editor.CaretOffset;
        var line = _document.GetLineByOffset(at);
        string text = _document.GetText(line);
        int col = at - line.Offset;
        string candidate = text[..col] + open + typed + close + text[col..];
        // Only when the typed text really gets the style there (not e.g. inside a word with "_").
        if (InlineStyleEdit.LineParser(candidate) is not { } r
            || !r.Styles.Any(s => s.Start <= col + open.Length && s.End >= col + open.Length + typed.Length))
            return false;
        _document.Insert(at, open + typed + close);
        _editor.CaretOffset = at + open.Length + typed.Length;
        var start = _document.CreateAnchor(at);
        start.MovementType = AnchorMovementType.BeforeInsertion;
        _typedStyle = new TypedStyle(start, markers) { Version = _document.Version };
        return true;
    }

    // ---------------------------------------------------------------- the caret never inside a marker

    private bool _snapPosted;

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        if (_pendingOffset >= 0 && _editor.CaretOffset != _pendingOffset) ClearPendingStyle();
        if (_typedStyle is { } style)
        {
            // Moved, not carried along by a change of the text, and away from the end of what is being typed.
            if (!ReferenceEquals(style.Version, _document.Version)) style.Version = _document.Version;
            else if (TypedStyleEnd(style) is null) _typedStyle = null;
        }
        UpdateGridCaret();
        if (_snapPosted) return;
        _snapPosted = true;
        Dispatcher.UIThread.Post(SnapCaret, DispatcherPriority.Send);
    }

    /// <summary>
    /// A caret inside hidden markup (between the two "*" of "**", inside a link's address) would make the next
    /// edit split a marker; it goes to the end of the markup (the same place on screen).
    /// </summary>
    private void SnapCaret()
    {
        _snapPosted = false;
        if (_disposed || _editor.SelectionLength > 0 || !ReferenceEquals(_editor.Document, _document)) return;
        int offset = _editor.CaretOffset;
        var line = _document.GetLineByOffset(offset);
        int col = offset - line.Offset;
        foreach (var h in RenderFor(line).Hidden)
            if (col > h.Start && col < h.End)
            {
                _editor.CaretOffset = line.Offset + h.End;
                return;
            }
    }

    private void EndLineBreakUndoGroup()
    {
        if (!_lineBreakUndoGroup) return;
        _lineBreakUndoGroup = false;
        _document.UndoStack.EndUndoGroup();
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (IsCsv) return;
        var check = _typedCheck;
        _typedCheck = null;
        // A letter or space that made stars shown as text work as markers ("a ** b" + "x" in between): escaped.
        if (check is not null && !_editor.IsReadOnly) MarkdownCommands.KeepTypedTextShown(_editor, this, check);
        EndLineBreakUndoGroup();
        if (string.IsNullOrEmpty(e.Text) || _editor.IsReadOnly) return;
        // The caret follows the removed markers by itself (the document moves it).
        MarkdownCommands.MergeAdjacentSpans(_document, this, _document.GetLineByOffset(_editor.CaretOffset).LineNumber);
        bool marker = MarkdownCommands.IsMarkerText(e.Text);
        _typedMarkerEnd = marker ? _editor.CaretOffset : -1;
        _typedMarkerVersion = marker ? _document.Version : null;
        if (_typedStyleAfter is { } style)
        {
            _typedStyleAfter = null;
            _typedStyle = style;
            style.Version = _document.Version;
        }
        if (_pendingAfterSpace is { } waiting)
        {
            _pendingAfterSpace = null;
            _pendingMarkers.AddRange(waiting);
            _pendingOffset = _editor.CaretOffset;
        }
    }

    /// <summary>Directory that relative image paths and links are resolved against (the file's folder).</summary>
    public string? BaseDirectory { get; }

    internal TextEditor Editor => _editor;

    /// <summary>Ctrl+click on a link (the URL or path as written).</summary>
    public event Action<string>? LinkActivated;

    /// <summary>Double click on a table cell drawn as a grid (word wrap on): line number (1-based) and cell index.</summary>
    public event Action<int, int, int?>? CellEditRequested;

    /// <summary>Text typed while the caret is on a grid row, which takes no text itself.</summary>
    public event Action<string>? GridTextTyped;

    /// <summary>Tables are drawn as grids with wrapping cells (the editor wraps lines).</summary>
    public bool TablesAsGrid => _editor.WordWrap || _csv is not null;

    /// <summary>
    /// The columns of a grid share the window's width (cells wrap); off, they have their full width and the view
    /// scrolls sideways. A CSV file is always a grid without wrapped lines (a record is a line), so a table wider
    /// than the window scrolls instead of being cut off; Word wrap chooses this for it.
    /// </summary>
    public bool FitTablesToWindow
    {
        get => _fitTables;
        set
        {
            if (_fitTables == value) return;
            _fitTables = value;
            foreach (var table in Model.Tables) _grid.ForgetLayout(table);
            _primer.All();
            _editor.TextArea.TextView.Redraw();
        }
    }

    private bool _fitTables = true;

    /// <summary>Image previews at all (off in the cell editor: a table shows its images the same way everywhere).</summary>
    internal bool ShowImages { get; init; } = true;

    /// <summary>
    /// Whether images on the line are drawn as previews. Not in tables: a grid cannot show them, so a table shows an
    /// image as its text (italic) in every view — as text, as a grid and in the cell editor alike.
    /// </summary>
    internal bool PreviewsImagesOn(DocumentLine line) => ShowImages && Model.TableAtLine(line.LineNumber - 1) is null;

    /// <summary>
    /// The images on the line drawn as their preview (a local file that loads). All of their text is hidden, so the
    /// editing keys treat each as one unit.
    /// </summary>
    internal IReadOnlyList<ImageRef> PreviewImages(DocumentLine line) => RenderFor(line).Images.Count == 0 ? [] : PreviewImages(line, Model.GetLine(line.LineNumber - 1));

    private List<ImageRef> PreviewImages(DocumentLine line, LineRender render) =>
        render.Images.Count != 0 && PreviewsImagesOn(line)
            ? render.Images.Where(im => im.End <= line.Length && ImageCache.Load(BaseDirectory, im.Path) is not null).ToList()
            : [];

    /// <summary>
    /// The character references on the line shown as their characters (<c>&amp;amp;</c> as "&amp;"): outside tables
    /// (whose grid and cell editor show the text as written) and not in the cell editor.
    /// </summary>
    internal IReadOnlyList<Entity> ShownEntities(DocumentLine line) => RenderFor(line).Entities.Count == 0 ? [] : ShownEntities(line, Model.GetLine(line.LineNumber - 1));

    private List<Entity> ShownEntities(DocumentLine line, LineRender render) =>
        render.Entities.Count != 0 && PreviewsImagesOn(line) ? render.Entities.Where(e => e.End <= line.Length).ToList() : [];

    /// <summary>
    /// What the editing keys treat as one character on the line: images shown as previews and references shown as
    /// their characters, from their start to their end.
    /// </summary>
    internal IReadOnlyList<(int Start, int End)> Units(DocumentLine line) =>
        [.. PreviewImages(line).Select(im => (im.Start, im.End)), .. ShownEntities(line).Select(e => (e.Start, e.End))];

    /// <summary>Grid layout of a table, recomputed when the model or the available width changes.</summary>
    internal TableGridLayout? GridLayout(MarkdownTable table) => _grid.Layout(table);

    internal (int Line, int Cell, int Width)? DraftCellWidth { get; private set; }

    /// <summary>
    /// The column of the cell being edited in a grid and the widest it has been during the edit: it does not get
    /// narrower while text is typed (see <see cref="TableWrap"/>.ColumnWidths).
    /// </summary>
    internal (int Line, int Cell, int Width)? KeptCellWidth { get; set; }

    internal void SetDraftCellWidth(int line, int cell, int width)
    {
        var draft = width > 0 ? (line, cell, width) : ((int, int, int)?)null;
        if (DraftCellWidth == draft) return;
        DraftCellWidth = draft;
        if (Model.TableAtLine(line - 1) is not { } table) return;
        _grid.ForgetLayout(table);
        var first = _document.GetLineByNumber(table.FirstLine + 1);
        var last = _document.GetLineByNumber(table.LastLine + 1);
        _editor.TextArea.TextView.Redraw(first.Offset, last.EndOffset - first.Offset);
    }

    internal (int Line, int Lines)? CellEditorRowHeight { get; private set; }

    internal void SetCellEditorRowHeight(int lineNumber, int lines)
    {
        var height = lines > 0 ? (lineNumber, lines) : ((int, int)?)null;
        if (CellEditorRowHeight == height) return;
        CellEditorRowHeight = height;
        if (lineNumber <= _document.LineCount)
            _editor.TextArea.TextView.Redraw(_document.GetLineByNumber(lineNumber));
    }

    /// <summary>The rectangle of a cell in text-view coordinates, or null when the row is not visible.</summary>
    public Rect? CellRect(int lineNumber, int cellIndex)
    {
        var tv = _editor.TextArea.TextView;
        tv.EnsureVisualLines();
        var line = _document.GetLineByNumber(lineNumber);
        var visual = tv.GetVisualLine(lineNumber);
        if (visual is null || Model.TableAtLine(lineNumber - 1) is not { } table) return null;
        var row = table.RowAtLine(lineNumber - 1);
        if (row is null || cellIndex >= row.Cells.Count) return null;
        double top = visual.VisualTop - tv.ScrollOffset.Y;
        if (TablesAsGrid && GridLayout(table) is { } layout)
        {
            double cw = tv.WideSpaceWidth;
            double x0 = visual.GetVisualPosition(0, VisualYPosition.LineTop).X - tv.ScrollOffset.X;
            double left = x0 + layout.Borders[Math.Min(cellIndex, layout.Widths.Length)] * cw;
            double width = (layout.Widths[Math.Min(cellIndex, layout.Widths.Length - 1)] + 3) * cw;
            double lh = tv.DefaultLineHeight;
            bool header = row.LineIndex == table.FirstLine;
            return new Rect(left, top + (header ? lh : 0), width, lh);
        }
        string text = _document.GetText(line);
        var cell = row.Cells[cellIndex];
        double a = visual.GetVisualPosition(visual.GetVisualColumn(cell.Start), VisualYPosition.LineTop).X - tv.ScrollOffset.X;
        double b = visual.GetVisualPosition(visual.GetVisualColumn(Math.Min(cell.End, text.Length)), VisualYPosition.LineTop).X - tv.ScrollOffset.X;
        return new Rect(a, top, Math.Max(40, b - a), tv.DefaultLineHeight);
    }

    internal int SingleLineCellIndent(int line, int cell)
    {
        var visual = _editor.TextArea.TextView.GetVisualLine(line);
        int? draftWidth = DraftCellWidth is { } draft && draft.Line == line && draft.Cell == cell ? draft.Width : null;
        return visual is { Elements.Count: > 0 } && visual.Elements[0] is TableRowElement row
            ? row.SingleLineIndent(cell, draftWidth) : 0;
    }

    /// <summary>The cell under the pointer of a table row drawn as a grid, or null.</summary>
    /// <summary>
    /// The CSV cell under the pointer in the text view (no word wrap): a CSV file is a sheet, so a double click edits
    /// the cell there too (in a Markdown table shown as text it selects a word, as in any text). The offset is where
    /// in the cell's shown text the click was.
    /// </summary>
    private (int Line, int Cell, int? Offset)? CsvTextCellAt(PointerEventArgs e)
    {
        if (!IsCsv || _csv is null || TablesAsGrid) return null;
        var tv = _editor.TextArea.TextView;
        if (tv.GetPosition(e.GetPosition(tv) + tv.ScrollOffset) is not { } pos) return null;
        var line = _document.GetLineByNumber(pos.Line);
        if (Model.TableAtLine(pos.Line - 1)?.RowAtLine(pos.Line - 1) is not { Cells.Count: > 0 } row) return null;
        int col = Math.Min(_document.GetOffset(pos.Location) - line.Offset, line.Length);
        int cell = TableEditor.CellIndexAt(row, col);
        var c = row.Cells[cell];
        var render = RenderFor(line);
        int shown = 0;
        for (int i = c.Start; i < Math.Clamp(col, c.Start, c.End); i++) if (!render.IsHidden(i)) shown++;
        return (pos.Line, cell, shown);
    }

    private (int Line, int Cell, int? Offset)? GridCellAt(PointerEventArgs e)
    {
        if (!TablesAsGrid) return null;
        var tv = _editor.TextArea.TextView;
        var p = e.GetPosition(tv) + tv.ScrollOffset;
        var visual = tv.GetVisualLineFromVisualTop(p.Y);
        if (visual is null || visual.Elements.Count == 0 || visual.Elements[0] is not TableRowElement el) return null;
        double x0 = visual.GetVisualPosition(0, VisualYPosition.LineTop).X;
        int ch = (int)Math.Floor((p.X - x0) / tv.WideSpaceWidth);
        int cell = TableWrap.ColumnAt(el.Layout.Borders, ch);
        // Where in the cell's shown text: the cell editor puts its caret there.
        int drawn = (int)Math.Floor((p.Y - visual.VisualTop) / Math.Max(1, tv.DefaultLineHeight));
        int? offset = el.Hit((p.X - x0) / Math.Max(1, tv.WideSpaceWidth), drawn) is { } hit && hit.Cell == cell ? hit.Offset : null;
        return (visual.FirstDocumentLine.LineNumber, cell, offset);
    }

    /// <summary>Checks or unchecks the task box on the given line (1-based); false when the line has none.</summary>
    public bool ToggleTask(int lineNumber)
    {
        if (_editor.IsReadOnly || lineNumber < 1 || lineNumber > _document.LineCount) return false;
        var line = _document.GetLineByNumber(lineNumber);
        var render = RenderFor(line);
        if (render.TaskColumn < 0) return false;
        _document.Replace(line.Offset + render.TaskColumn + 1, 1, render.TaskChecked ? " " : "x");
        return true;
    }

    /// <summary>The styled range under the pointer (links, footnotes, images), with its line.</summary>
    private (DocumentLine Line, StyledRange Range)? RangeAt(PointerEventArgs e)
    {
        if (GridRowAt(e) is { } grid) return GridRangeAt(e, grid.Visual, grid.Element);
        if (_editor.GetPositionFromPoint(e.GetPosition(_editor)) is not { } pos) return null;
        var line = _document.GetLineByNumber(pos.Line);
        int col = _document.GetOffset(pos.Location) - line.Offset;
        foreach (var s in RenderFor(line).Styles)
            if (s.Url is not null && col >= s.Start && col <= s.End && (s.Style & (MdStyle.Link | MdStyle.Footnote | MdStyle.Image)) != 0)
                return (line, s);
        return null;
    }

    /// <summary>Whether a link (footnote, image) is under the pointer.</summary>
    internal bool HasLinkAt(PointerEventArgs e) => RangeAt(e) is not null;

    /// <summary>The grid row under the pointer (tables drawn as grids), or null.</summary>
    private (VisualLine Visual, TableRowElement Element)? GridRowAt(PointerEventArgs e)
    {
        if (!TablesAsGrid) return null;
        var tv = _editor.TextArea.TextView;
        if (!tv.VisualLinesValid) return null;
        var p = e.GetPosition(tv) + tv.ScrollOffset;
        var visual = tv.GetVisualLineFromVisualTop(p.Y);
        return visual is { Elements.Count: > 0 } && visual.Elements[0] is TableRowElement el ? (visual, el) : null;
    }

    /// <summary>
    /// The link (footnote, image) under the pointer in a grid row: the character under it, mapped back to the source
    /// through the hidden markup. A grid row is one element, so the editor's own hit-testing gives only its start.
    /// </summary>
    private (DocumentLine Line, StyledRange Range)? GridRangeAt(PointerEventArgs e, VisualLine visual, TableRowElement el)
    {
        var tv = _editor.TextArea.TextView;
        var p = e.GetPosition(tv) + tv.ScrollOffset;
        double x0 = visual.GetVisualPosition(0, VisualYPosition.LineTop).X;
        int drawn = (int)Math.Floor((p.Y - visual.VisualTop) / Math.Max(1, tv.DefaultLineHeight));
        if (el.CharAt((p.X - x0) / Math.Max(1, tv.WideSpaceWidth), drawn) is not { } hit) return null;
        var line = visual.FirstDocumentLine;
        if (Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is not { } row || hit.Cell >= row.Cells.Count) return null;
        var render = RenderFor(line);
        var map = TableWrap.ShownToSource(_document.GetText(line), row.Cells[hit.Cell], render);
        if (hit.Index >= map.Count) return null;
        int col = map[hit.Index];
        foreach (var s in render.Styles)
            if (s.Url is not null && col >= s.Start && col < s.End && (s.Style & (MdStyle.Link | MdStyle.Footnote | MdStyle.Image)) != 0)
                return (line, s);
        return null;
    }

    /// <summary>Line number of the task box under the pointer, or 0.</summary>
    private int TaskBoxAt(PointerEventArgs e)
    {
        var tv = _editor.TextArea.TextView;
        var p = e.GetPosition(tv) + tv.ScrollOffset;
        var visualLine = tv.GetVisualLineFromVisualTop(p.Y);
        if (visualLine is null) return 0;
        var line = visualLine.FirstDocumentLine;
        var render = RenderFor(line);
        if (render.TaskColumn < 0) return 0;
        double left = visualLine.GetVisualPosition(visualLine.GetVisualColumn(render.TaskStart), VisualYPosition.TextTop).X;
        double right = visualLine.GetVisualPosition(visualLine.GetVisualColumn(render.TaskColumn + 3), VisualYPosition.TextTop).X;
        return p.X >= left && p.X <= right ? line.LineNumber : 0;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // The header kept at the top covers the lines under it: a click there does not reach them.
        if (_stickyHeader.Height > 0 && e.GetPosition(_editor.TextArea.TextView).Y < _stickyHeader.Height)
        {
            e.Handled = true;
            return;
        }
        if (!e.GetCurrentPoint(_editor.TextArea).Properties.IsLeftButtonPressed) return;
        if (!_editor.IsReadOnly && e.KeyModifiers == KeyModifiers.None && e.ClickCount == 2 && (GridCellAt(e) ?? CsvTextCellAt(e)) is { } cell
            && Model.TableAtLine(cell.Line - 1)?.RowAtLine(cell.Line - 1)?.Kind != MdLineKind.TableSeparator)
        {
            e.Handled = true;
            // Finish routing the pointer event before changing focus or the popup tree.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed) CellEditRequested?.Invoke(cell.Line, cell.Cell, cell.Offset);
            }, DispatcherPriority.Input);
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None)
        {
            if (TaskBoxAt(e) is > 0 and int taskLine && ToggleTask(taskLine)) e.Handled = true;
            return;
        }
        if (!Shortcuts.HasCommand(e.KeyModifiers)) return; // Ctrl+click (Cmd+click on macOS) follows a link
        if (RangeAt(e) is not { } hit) return;
        if (hit.Range.Style.HasFlag(MdStyle.Footnote))
        {
            int target = Model.FootnoteDefinitionLine(hit.Range.Url!);
            if (target < 0) return;
            var line = _document.GetLineByNumber(target + 1);
            _editor.TextArea.Caret.Offset = line.Offset;
            _editor.TextArea.Caret.BringCaretToView();
        }
        else LinkActivated?.Invoke(hit.Range.Url!);
        e.Handled = true;
    }

    private void OnPointerHover(object? sender, PointerEventArgs e)
    {
        if (RangeAt(e) is not { } hit) return;
        string? tip = hit.Range.Style.HasFlag(MdStyle.Footnote) ? FootnoteText(hit.Range.Url!) : hit.Range.Url;
        if (string.IsNullOrEmpty(tip)) return;
        if (!hit.Range.Style.HasFlag(MdStyle.Image)) tip += Environment.NewLine + "Ctrl+klik / Ctrl+click";
        var tv = _editor.TextArea.TextView;
        ToolTip.SetTip(tv, tip);
        ToolTip.SetIsOpen(tv, true);
    }

    private void OnPointerHoverStopped(object? sender, PointerEventArgs e)
    {
        var tv = _editor.TextArea.TextView;
        ToolTip.SetIsOpen(tv, false);
        ToolTip.SetTip(tv, null);
    }

    private string? FootnoteText(string label)
    {
        int i = Model.FootnoteDefinitionLine(label);
        if (i < 0) return null;
        string text = Source.GetLine(i);
        int colon = text.IndexOf("]:", StringComparison.Ordinal);
        return colon < 0 ? text : text[(colon + 2)..].Trim();
    }

    public DocumentLineSource Source { get; }

    private MarkdownDocument _model = null!;
    private bool _modelStale;

    /// <summary>
    /// The display model, reparsed lazily after changes: a command that changes 800 table rows in one update parses
    /// the document once, not 800 times (which froze the editor for seconds, and as long again on undo).
    /// </summary>
    public MarkdownDocument Model
    {
        get
        {
            if (_modelStale)
            {
                _modelStale = false;
                // Only the part of the document around the change is read again.
                bool part = !_plain && !_cellContent && _keptBefore >= 0;
                _model = !part ? ParseModel()
                    : _csv is null ? MarkdownDocument.Reparse(Source, _model, _keptBefore, _keptAfter)
                    : CsvDocument.Reparse(Source, _model, _keptBefore, _keptAfter) ?? ParseModel();
                _keptBefore = _keptAfter = -1;
                // Read twice for one update of the display: which lines changed is not known.
                _redrawAll |= _readAgain;
                _readAgain = true;
            }
            return _model;
        }
        private set { _model = value; _modelStale = false; }
    }

    /// <summary>The lines at the start and at the end of the document that did not change since the model was read; -1: all.</summary>
    private int _keptBefore = -1, _keptAfter = -1;

    /// <summary>The model was read again since the display was last brought up to date; and more than once.</summary>
    private bool _readAgain, _redrawAll;

    private MarkdownDocument ParseModel()
    {
        if (_plain)
        {
            var plainLines = new LineRender[Source.LineCount];
            for (int i = 0; i < plainLines.Length; i++) plainLines[i] = new LineRender { Kind = MdLineKind.Normal };
            return MarkdownDocument.Plain(plainLines);
        }
        return _cellContent ? MarkdownDocument.ParseCell(Source) : Take(ReadModel.Of(Source, _csv));
    }

    private MarkdownDocument Take(ReadModel read)
    {
        (CsvMultiLine, CsvTooWide) = (read.MultiLine, read.TooWide);
        return read.Model;
    }

    /// <summary>
    /// The text is not Markdown: a CSV file shown as a table (see <see cref="CsvDocument"/>), or the plain text of a
    /// CSV cell being edited. No Markdown typing or deleting rules apply.
    /// </summary>
    public bool IsCsv => _csv is not null || _plain;

    private readonly bool _plain;

    /// <summary>The delimiter and the header choice of a CSV file (null header: guessed).</summary>
    public CsvOptions? Csv => _csv;

    /// <summary>The CSV file has a field over several lines: it is shown as plain text.</summary>
    public bool CsvMultiLine { get; private set; }

    /// <summary>A row of the CSV file has more than <see cref="CsvDocument.MaxColumns"/> fields (its line and count): it is shown as plain text.</summary>
    public (int Line, int Fields)? CsvTooWide { get; private set; }

    /// <summary>
    /// The rows of the CSV table without the usual number of fields (checked once per model), or null when this is
    /// no CSV table.
    /// </summary>
    public CsvIssues? CsvIssues
    {
        get
        {
            if (_csv is null) return null;
            var model = Model;
            if (!ReferenceEquals(model, _issuesModel))
            {
                _issuesModel = model;
                _issues = model.Tables is [{ Syntax: TableSyntax.Csv } table] ? CsvDocument.Check(table, Source) : null;
            }
            return _issues;
        }
    }

    private MarkdownDocument? _issuesModel;
    private CsvIssues? _issues;

    private readonly CsvOptions? _csv;

    public event EventHandler? ModelChanged;

    public EditorPalette Palette
    {
        get => _colorizer.Palette;
        set { _colorizer.Palette = value; _editor.TextArea.TextView.Redraw(); }
    }

    // Lines (1-based) changed since the display was last brought up to date; -1 when none.
    private int _changedFrom = -1, _changedTo = -1;
    private bool _changesAreLocalText;

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        int first = _document.GetLineByOffset(Math.Min(e.Offset, _document.TextLength)).LineNumber;
        int last = _document.GetLineByOffset(Math.Min(e.Offset + e.InsertionLength, _document.TextLength)).LineNumber;
        bool local = !_modelStale && _model.LineCount == _document.LineCount && first == last
            && e.InsertedText.Text.AsSpan().IndexOfAny('\r', '\n') < 0
            && KeepsLineModel(first, e);
        _changesAreLocalText = local && (_changedFrom < 0 || _changesAreLocalText);
        // Counted from both ends, so that a later change does not move them.
        int after = _document.LineCount - last;
        (_keptBefore, _keptAfter) = !local && !_modelStale || _keptBefore < 0 ? (first - 1, after)
            : (Math.Min(_keptBefore, first - 1), Math.Min(_keptAfter, after));
        if (!local) _modelStale = true;
        _changedFrom = _changedFrom < 0 ? first : Math.Min(_changedFrom, first);
        _changedTo = Math.Max(_changedTo, last);
        // Inside an update (a command, undo, redo) the rest waits until it ends: once for all its changes.
        if (!_document.IsInUpdate) AfterChanges();
    }

    private bool KeepsLineModel(int lineNumber, DocumentChangeEventArgs change)
    {
        var render = _model.GetLine(lineNumber - 1);
        if (render.Kind is not (MdLineKind.Code or MdLineKind.Normal)) return false;
        string text = Source.GetLine(lineNumber - 1);
        if (render.Kind == MdLineKind.Code)
        {
            var trimmed = text.AsSpan().TrimStart();
            return !trimmed.StartsWith("```") && !trimmed.StartsWith("~~~");
        }
        if (render.Hidden.Count != 0 || render.Styles.Count != 0 || render.Paddings.Count != 0
            || render.Breaks.Count != 0 || render.Images.Count != 0 || render.FootnoteDefinition is not null) return false;
        static bool Plain(string value) => value.Length > 0 && char.IsLetter(value[0])
            && value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or ',' or '!' or '?' or '…'
                || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark);
        if (!Plain(text)) return false;
        int column = change.Offset - _document.GetLineByNumber(lineNumber).Offset;
        return Plain(text[..column] + change.RemovedText.Text + text[(column + change.InsertionLength)..]);
    }

    private void OnUpdateFinished(object? sender, EventArgs e)
    {
        if (_changedFrom >= 0) AfterChanges();
    }

    /// <summary>Brings the display up to date with the changed text (once per edit or per update).</summary>
    private void AfterChanges()
    {
        if (_disposed) return;
        int from = Math.Min(_changedFrom, _document.LineCount), to = Math.Min(Math.Max(_changedTo, from), _document.LineCount);
        _changedFrom = _changedTo = -1;
        ClearPendingStyle();
        UpdateGridCaret();
        if (_changesAreLocalText)
        {
            var view = _editor.TextArea.TextView;
            for (int n = from; n <= to; n++) view.Redraw(_document.GetLineByNumber(n));
            _readAgain = _redrawAll = false;
            return;
        }
        ModelChanged?.Invoke(this, EventArgs.Empty);
        RedrawChanged(from, to);
        // An edited table can change the column widths, and so the height of rows out of view.
        if (!TablesAsGrid || from < 1) return;
        var measured = new HashSet<int>();
        for (int n = from; n <= to; n++)
            if (Model.TableAtLine(n - 1) is { } table && measured.Add(table.FirstLine))
            {
                _primer.Lines(table.FirstLine + 1, table.LastLine + 1);
                n = table.LastLine + 1;
            }
    }

    /// <summary>
    /// Draws again the changed lines (<paramref name="from"/> to <paramref name="to"/>) and those the change made look different.
    /// All the lines in view were laid out again at each key: most of the work of typing.
    /// </summary>
    private void RedrawChanged(int from, int to)
    {
        var view = _editor.TextArea.TextView;
        var model = Model;
        var (first, end) = model.ReadLines;
        bool all = _redrawAll || !_readAgain || _plain || IsCsv && TablesAsGrid || _cellContent || end - first > 2000;
        _readAgain = _redrawAll = false;
        if (all) { view.Redraw(); return; }
        for (int n = from; n <= to; n++) RedrawLine(n);
        for (int n = first + 1; n <= end; n++)
            if ((n < from || n > to) && !model.ShownAsBefore(n - 1)) RedrawLine(n);

        void RedrawLine(int number)
        {
            var line = _document.GetLineByNumber(number);
            // From its second character: at its start the text view takes the line above for changed too.
            if (line.Length > 0) view.Redraw(line.Offset + 1, line.Length - 1);
            else view.Redraw(line);
        }
    }

    /// <summary>
    /// How the line is shown. An image drawn as its preview shows nothing of its text: all of it is hidden but its
    /// last character, ")", which the preview is drawn in place of. A character reference (<c>&amp;copy;</c>) is
    /// hidden the same way but its ";", drawn as the character it stands for. So the caret, the arrows and the editing
    /// commands, which go by the hidden ranges, treat each as one character, as it looks.
    /// </summary>
    public LineRender RenderFor(DocumentLine line)
    {
        var render = Model.GetLine(line.LineNumber - 1);
        if (render.Hidden.Count + render.Styles.Count + render.Entities.Count + render.Images.Count + render.Breaks.Count > MaxPiecesShown
            && !render.IsTableRow) return AsWritten(render);
        if (render.Images.Count == 0 && render.Entities.Count == 0) return render;
        var images = PreviewImages(line, render);
        var entities = ShownEntities(line, render);
        if (images.Count == 0 && entities.Count == 0) return render;
        string key = string.Join(",", images.Select(im => im.Start)) + "|" + entities.Count;
        if (_shownImages.TryGetValue(render, out var hit) && hit.Item1 == key) return hit.Item2;
        var shown = new LineRender
        {
            Kind = render.Kind, HeadingLevel = render.HeadingLevel, TaskColumn = render.TaskColumn, TaskStart = render.TaskStart,
            TaskChecked = render.TaskChecked, FootnoteDefinition = render.FootnoteDefinition, TableIndex = render.TableIndex,
            CommentContinues = render.CommentContinues,
        };
        shown.Hidden.AddRange(render.Hidden.Where(h => !images.Any(im => h.Start >= im.Start && h.Start < im.End))
            .Concat(images.Select(im => new HiddenRange(im.Start, im.End - 1 - im.Start)))
            .Concat(entities.Select(e => new HiddenRange(e.Start, e.Length - 1)))
            .OrderBy(h => h.Start));
        shown.Styles.AddRange(render.Styles.Where(s => !images.Any(im => s.Start >= im.Start && s.Start < im.End)));
        shown.Paddings.AddRange(render.Paddings);
        shown.Images.AddRange(render.Images);
        shown.Breaks.AddRange(render.Breaks);
        shown.Entities.AddRange(render.Entities);
        _shownImages.AddOrUpdate(render, Tuple.Create(key, shown));
        return shown;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<LineRender, Tuple<string, LineRender>> _shownImages = new();

    /// <summary>
    /// A line of more markup than this (no one writes it; a generated or hostile file) is shown as written, as
    /// AvaloniaEdit shows a line over 3 000 characters without its generators. AvaloniaEdit finds the piece of a line at
    /// a position by walking them, and draws each background by walking the line's rows: a line of 15 000 styles took
    /// minutes. A table row stays a row of the grid.
    /// </summary>
    public const int MaxPiecesShown = 1000;

    private static LineRender AsWritten(LineRender render) => AsWrittenLines.GetValue(render, r => new LineRender
    {
        Kind = r.Kind, HeadingLevel = r.HeadingLevel, TableIndex = r.TableIndex, FootnoteDefinition = r.FootnoteDefinition,
    });

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LineRender, LineRender> AsWrittenLines = new();

    /// <summary>
    /// AvaloniaEdit's VisualLine.LENGTH_LIMIT: longer lines get no element generators from AvaloniaEdit (no zero-width
    /// elements, no padding); <see cref="LongLineGenerators"/> runs them for those lines.
    /// </summary>
    public const int GeneratorLineLimit = 3000;

    public void Dispose()
    {
        if (!_disposed && !_modelStale && !_plain && !_cellContent)
            ModelMemory.Keep(_document, new(_model, _csv, CsvMultiLine, CsvTooWide));
        _disposed = true;
        _document.Changed -= OnDocumentChanged;
        _document.UpdateFinished -= OnUpdateFinished;
        _editor.TextArea.Caret.PositionChanged -= OnCaretPositionChanged;
        var tv = _editor.TextArea.TextView;
        _primer.Dispose();
        _gridSelection.Dispose();
        tv.PropertyChanged -= OnTextViewPropertyChanged;
        _editor.PropertyChanged -= OnEditorPropertyChanged;
        tv.ElementGenerators.Remove(_grid);
        if (_caretHidden) _editor.TextArea.Caret.CaretBrush = _caretBrush;
        if (_highlightLine is { } highlight) _editor.Options.HighlightCurrentLine = highlight;

        tv.ElementGenerators.Remove(_widgets);
        tv.ElementGenerators.Remove(_padding);
        tv.ElementGenerators.Remove(_hidden);
        tv.ElementGenerators.Remove(_rules);
        tv.BackgroundRenderers.Remove(_ruleRenderer);
        tv.BackgroundRenderers.Remove(_stickyHeader);
        _cellRenderer.Detach();
        _editor.TextArea.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
        _editor.TextArea.TextEntering -= OnTextEntering;
        _editor.TextArea.TextEntered -= OnTextEntered;
        tv.PointerHover -= OnPointerHover;
        tv.PointerHoverStopped -= OnPointerHoverStopped;
        tv.LineTransformers.Remove(_colorizer);
        tv.LineTransformers.Remove(_longLines);
        tv.Redraw();
    }
}

/// <summary>
/// Inserts virtual spaces/dashes so table columns line up. When possible the padding is merged with a
/// neighbouring real character (space or pipe) into one element, so the caret never stops inside padding.
/// </summary>
internal sealed class PaddingGenerator(MarkdownView view) : VisualLineElementGenerator
{
    private readonly record struct Spec(int Offset, int DocLength, string Text);

    private readonly List<Spec> _specs = [];

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        _specs.Clear();
        var line = context.VisualLine.FirstDocumentLine;
        var render = view.RenderFor(line);
        if (render.Paddings.Count == 0) return;

        string text = context.Document.GetText(line.Offset, line.Length);
        var claimed = new HashSet<int>();
        foreach (var group in render.Paddings.GroupBy(p => p.Offset).OrderBy(g => g.Key))
        {
            int at = group.Key;
            if (at > text.Length) continue;
            string fill = string.Concat(group.Select(p => new string(p.Fill, p.Width)));
            if (at < text.Length && IsAbsorbable(text[at], render, at) && claimed.Add(at))
                _specs.Add(new Spec(line.Offset + at, 1, fill + text[at]));
            else if (at > 0 && IsAbsorbable(text[at - 1], render, at - 1) && claimed.Add(at - 1))
                _specs.Add(new Spec(line.Offset + at - 1, 1, text[at - 1] + fill));
            else
                _specs.Add(new Spec(line.Offset + at, 0, fill));
        }
        _specs.Sort((a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : a.DocLength.CompareTo(b.DocLength));
    }

    private static bool IsAbsorbable(char c, LineRender render, int column) =>
        c is ' ' or '|' && !render.IsHidden(column);

    public override int GetFirstInterestedOffset(int startOffset)
    {
        foreach (var s in _specs)
            if (s.Offset >= startOffset) return s.Offset;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        foreach (var s in _specs)
            if (s.Offset == offset) return new FormattedTextElement(s.Text, s.DocLength);
        return null;
    }
}

/// <summary>
/// Replaces markup characters (**, _, `, #, link targets) with zero-width elements.
/// AvaloniaEdit does not run element generators for lines longer than <see cref="MarkdownView.GeneratorLineLimit"/>;
/// <see cref="LongLineGenerators"/> runs them (or, if it cannot, <see cref="MarkdownColorizer"/> collapses the markup).
/// </summary>
internal sealed class HiddenMarkupGenerator(MarkdownView view) : VisualLineElementGenerator
{
    private readonly List<HiddenRange> _ranges = [];
    private int _lineOffset;

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        _ranges.Clear();
        var line = context.VisualLine.FirstDocumentLine;
        _lineOffset = line.Offset;
        var render = view.RenderFor(line);
        // Merge adjacent ranges (e.g. "***" parsed as "*" + "**") into a single element. (An image shown as its
        // preview is hidden but its last character, which the widget generator draws as the preview.)
        foreach (var h in render.Hidden)
        {
            if (h.End > line.Length) continue;
            if (_ranges.Count > 0 && _ranges[^1].End >= h.Start)
            {
                var last = _ranges[^1];
                _ranges[^1] = new HiddenRange(last.Start, Math.Max(last.End, h.End) - last.Start);
            }
            else _ranges.Add(h);
        }
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        foreach (var r in _ranges)
            if (_lineOffset + r.Start >= startOffset) return _lineOffset + r.Start;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        foreach (var r in _ranges)
            if (_lineOffset + r.Start == offset) return new HiddenElement(r.Length);
        return null;
    }
}

/// <summary>
/// An element drawn in place of several document characters. It has one visual column per character, so the text
/// line's character indices stay in step with the document: with a single column for many characters, AvaloniaEdit
/// maps clicks after the element too far to the right (by the number of extra characters). The caret skips the
/// inside, so it still behaves as one unit.
/// </summary>
public abstract class WholeElement(int documentLength) : VisualLineElement(Math.Max(1, documentLength), documentLength)
{
    /// <summary>Text-source length of the run that starts at <paramref name="startVisualColumn"/>.</summary>
    protected int RunLength(int startVisualColumn) => Math.Max(1, VisualLength - (startVisualColumn - VisualColumn));

    public override int GetNextCaretPosition(int visualColumn, AvaloniaEdit.Document.LogicalDirection direction, AvaloniaEdit.Document.CaretPositioningMode mode)
    {
        int start = VisualColumn, end = VisualColumn + VisualLength;
        if (direction == AvaloniaEdit.Document.LogicalDirection.Forward)
            return visualColumn < start ? start : visualColumn < end ? end : -1;
        return visualColumn > end ? end : visualColumn > start ? start : -1;
    }
}

/// <summary>Hidden markup: zero width, the caret jumps over it.</summary>
internal sealed class HiddenElement(int documentLength) : WholeElement(documentLength)
{
    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
        new ZeroWidthRun(TextRunProperties, 0, RunLength(startVisualColumn));
}

/// <summary>Uses the table's wrap positions and gives spaces their own full-width caret stops.</summary>
internal sealed class CellLayoutGenerator(MarkdownView view) : VisualLineElementGenerator
{
    public int Columns { get; set; }
    private int _lineOffset;
    private string _text = "";
    private readonly Dictionary<int, int> _breaks = [];

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        var line = context.VisualLine.FirstDocumentLine;
        _lineOffset = line.Offset;
        _text = context.Document.GetText(line);
        _breaks.Clear();
        if (Columns <= 0 || _text.Length == 0) return;
        var render = view.RenderFor(line);
        var offsets = Enumerable.Range(0, _text.Length).Where(i => !render.IsHidden(i)).ToArray();
        string shown = new(offsets.Select(i => _text[i]).ToArray());
        var lines = TableWrap.WrapRanges(shown, Columns);
        for (int i = 1; i < lines.Count; i++)
        {
            int end = lines[i - 1].Start + lines[i - 1].Length;
            int next = lines[i].Start;
            // Replace the dropped word separator, even if a hidden opening marker precedes the next word.
            if (next > end) _breaks[offsets[end]] = 1;
            else _breaks[offsets[next]] = 0;
        }
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        for (int i = startOffset - _lineOffset; i < _text.Length; i++)
            if (_breaks.ContainsKey(i) || _text[i] == '\t' || _text[i] == ' ' && (i == 0 || _text[i - 1] == ' ' || i == _text.Length - 1 || _text[i + 1] == ' '))
                return _lineOffset + i;
        return -1;
    }

    public override VisualLineElement ConstructElement(int offset) =>
        _breaks.TryGetValue(offset - _lineOffset, out int length)
            ? length == 1 ? new CellWordBreak(CurrentContext.VisualLine) : new CellSoftBreak()
            : new CellSpaceElement(CurrentContext.VisualLine);

    private sealed class CellSoftBreak() : WholeElement(0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new TextEndOfLine(1);
    }

    private sealed class CellWordBreak(VisualLine line) : VisualLineText(line, 1)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new TextEndOfLine(1);
    }

    private sealed class CellSpaceElement(VisualLine line) : VisualLineText(line, 1)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            var view = context.TextView;
            return new CellSpaceRun(TextRunProperties, view.WideSpaceWidth, view.DefaultLineHeight, view.DefaultBaseline);
        }
    }

    private sealed class CellSpaceRun(TextRunProperties properties, double width, double height, double baseline) : DrawableTextRun
    {
        public override int Length => 1;
        public override TextRunProperties Properties => properties;
        public override Size Size => new(width, height);
        public override double Baseline => baseline;
        public override void Draw(DrawingContext drawingContext, Point origin) { }
    }
}

internal sealed class ZeroWidthRun(TextRunProperties properties, double height, int length = 1) : DrawableTextRun
{
    public override int Length { get; } = Math.Max(1, length);
    public override TextRunProperties Properties { get; } = properties;
    public override Size Size => new(0, height);
    public override double Baseline => height * 0.8;
    public override void Draw(DrawingContext drawingContext, Point origin) { }
}

/// <summary>Applies Markdown styles. Bold keeps the monospace font, so alignment is unaffected.</summary>
internal sealed class MarkdownColorizer(MarkdownView view, EditorPalette palette) : BatchedColorizer
{
    public EditorPalette Palette { get; set; } = palette;

    protected override void ColorizeLine(DocumentLine line)
    {
        var render = view.RenderFor(line);
        int o = line.Offset;
        switch (render.Kind)
        {
            case MdLineKind.FenceDelimiter:
                Change(o, o + line.Length, el => el.TextRunProperties.SetForegroundBrush(Palette.Dim));
                return;
            case MdLineKind.Code:
                Change(o, o + line.Length, el => el.TextRunProperties.SetForegroundBrush(Palette.CodeForeground));
                return;
            case MdLineKind.TableSeparator or MdLineKind.MathDelimiter:
                Change(o, o + line.Length, el => el.TextRunProperties.SetForegroundBrush(Palette.Dim));
                return;
            case MdLineKind.Math or MdLineKind.Comment:
                // A math block shows its TeX in the math style; a comment over several lines is dimmed.
                bool math = render.Kind == MdLineKind.Math;
                Change(o, o + line.Length, el =>
                {
                    var p = el.TextRunProperties;
                    p.SetForegroundBrush(math ? Palette.CodeForeground : Palette.Dim);
                    var tf = p.Typeface;
                    p.SetTypeface(new Typeface(tf.FontFamily, FontStyle.Italic, tf.Weight, tf.Stretch));
                });
                return;
        }

        // <br>: a line break in a table cell (drawn as one in the grid); in the text it stays, dimmed.
        foreach (var b in render.Breaks)
            if (b.End <= line.Length) Change(o + b.Start, o + b.End, el => el.TextRunProperties.SetForegroundBrush(Palette.Dim));

        foreach (var s in render.Styles)
        {
            var style = s.Style;
            Change(o + s.Start, o + s.End, el =>
            {
                var p = el.TextRunProperties;
                var tf = p.Typeface;
                var weight = style.HasFlag(MdStyle.Bold) ? FontWeight.Bold : tf.Weight;
                var fontStyle = style.HasFlag(MdStyle.Italic) ? FontStyle.Italic : tf.Style;
                if (weight != tf.Weight || fontStyle != tf.Style)
                    p.SetTypeface(new Typeface(tf.FontFamily, fontStyle, weight, tf.Stretch));
                if (style.HasFlag(MdStyle.Strike)) p.SetTextDecorations(TextDecorations.Strikethrough);
                if (style.HasFlag(MdStyle.Code) || style.HasFlag(MdStyle.Kbd))
                {
                    p.SetForegroundBrush(Palette.CodeForeground);
                    el.BackgroundBrush = Palette.CodeBackground;
                }
                // Math: its TeX source, italic in the code colour; comments and block tags dimmed.
                if (style.HasFlag(MdStyle.Math) || style.HasFlag(MdStyle.Comment))
                {
                    p.SetForegroundBrush(style.HasFlag(MdStyle.Math) ? Palette.CodeForeground : Palette.Dim);
                    var t = p.Typeface;
                    p.SetTypeface(new Typeface(t.FontFamily, FontStyle.Italic, t.Weight, t.Stretch));
                }
                if (style.HasFlag(MdStyle.HtmlTag)) p.SetForegroundBrush(Palette.Dim);
                if (style.HasFlag(MdStyle.Link))
                {
                    p.SetForegroundBrush(Palette.Accent);
                    p.SetTextDecorations(TextDecorations.Underline);
                }
                if (style.HasFlag(MdStyle.Heading)) p.SetForegroundBrush(Palette.Accent);
                if (style.HasFlag(MdStyle.Highlight)) el.BackgroundBrush = Palette.Highlight;
                if (style.HasFlag(MdStyle.Footnote))
                {
                    p.SetForegroundBrush(Palette.Accent);
                    if (s.Url is not null) // a reference: superscript
                    {
                        p.SetFontRenderingEmSize(p.FontRenderingEmSize * 0.75);
                        p.SetBaselineAlignment(BaselineAlignment.Superscript);
                    }
                }
                if (style.HasFlag(MdStyle.Image))
                {
                    p.SetForegroundBrush(Palette.Dim);
                    p.SetTypeface(new Typeface(p.Typeface.FontFamily, FontStyle.Italic, p.Typeface.Weight, p.Typeface.Stretch));
                }
                if (style.HasFlag(MdStyle.TaskDone)) p.SetForegroundBrush(Palette.Dim);
                if (style.HasFlag(MdStyle.Subscript) || style.HasFlag(MdStyle.Superscript))
                {
                    p.SetFontRenderingEmSize(p.FontRenderingEmSize * 0.75);
                    p.SetBaselineAlignment(style.HasFlag(MdStyle.Subscript) ? BaselineAlignment.Subscript : BaselineAlignment.Superscript);
                }
            });
        }

        // Symbols and emoji in bold text stay at normal weight (see SymbolText: bold made them white, for good).
        var bold = new List<(int Start, int End)>();
        foreach (var s in render.Styles.Where(s => s.Style.HasFlag(MdStyle.Bold)).OrderBy(s => s.Start))
            if (bold.Count > 0 && s.Start <= bold[^1].End) bold[^1] = (bold[^1].Start, Math.Max(bold[^1].End, s.End));
            else bold.Add((s.Start, s.End));
        foreach (var (start, end) in SymbolWeight.BoldSymbols(CurrentContext.Document.GetText(line), bold))
            Change(o + start, o + end, SymbolWeight.Unbold);

        // Headings: the level shows in the size (the font stays monospace; headings are not aligned with anything).
        if (render.Kind == MdLineKind.Heading && HeadingScale(render.HeadingLevel) is var scale and > 1)
            Change(o, o + line.Length, el => el.TextRunProperties.SetFontRenderingEmSize(el.TextRunProperties.FontRenderingEmSize * scale));

        if (line.Length > MarkdownView.GeneratorLineLimit && !LongLineGenerators.Supported)
        {
            // Long line: the hidden-markup generator is not run, so draw the markers transparent and
            // practically zero-width. The characters stay in the text (the caret logic skips them as usual).
            foreach (var h in render.Hidden)
                Change(o + h.Start, o + Math.Min(h.End, line.Length), el =>
                {
                    el.TextRunProperties.SetFontRenderingEmSize(0.01);
                    el.TextRunProperties.SetBaselineAlignment(BaselineAlignment.Baseline);
                    el.TextRunProperties.SetForegroundBrush(Brushes.Transparent);
                    el.BackgroundBrush = null;
                });
        }

        if (render.IsTableRow)
        {
            // Dim the pipes so the table reads as a grid rather than punctuation.
            string text = CurrentContext.Document.GetText(line.Offset, line.Length);
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '|' && !render.IsHidden(i))
                    Change(o + i, o + i + 1, el => el.TextRunProperties.SetForegroundBrush(Palette.Dim));
        }
    }

    /// <summary>Font size of a heading relative to the text: # 1.5×, ## 1.3×, ### 1.15×, deeper levels as the text.</summary>
    public static double HeadingScale(int level) => level switch { 1 => 1.5, 2 => 1.3, 3 => 1.15, _ => 1.0 };
}


/// <summary>
/// Task boxes (<c>[ ]</c>/<c>[x]</c> drawn as ☐/☑, clicking toggles them) and image previews (drawn in place
/// of the hidden <c>](path)</c>). Images are loaded from local files only, never from the network.
/// </summary>
/// <summary>How large images are drawn: 100%, 75%, 50%, or a thumbnail within 64×64.</summary>
public enum ImageScale { Large, Medium, Small, Thumbnail }

internal sealed class WidgetGenerator(MarkdownView view) : VisualLineElementGenerator
{
    private readonly record struct Spec(int Offset, int Length, int LineNumber, bool Task, bool Checked, string? Path, string Alt = "", string? Text = null);

    private readonly List<Spec> _specs = [];

    /// <summary>How large images are drawn, for every Markdown view (View → Images; kept in the settings).</summary>
    public static ImageScale Scale { get; set; } = ImageScale.Large;

    /// <summary>The largest side of a thumbnail, in device-independent pixels.</summary>
    public const double ThumbnailSize = 64;

    /// <summary>
    /// The size an image is drawn at: its own pixels on the screen (100%, as an image viewer shows it), 75% or 50% of
    /// that, or a thumbnail within 64×64 (never enlarged); always the same proportions, and made smaller to fit the
    /// width of the view.
    /// </summary>
    internal static Size ImageSize(PixelSize pixels, double scaling, double viewWidth, ImageScale scale = ImageScale.Large)
    {
        double w = pixels.Width / scaling, h = pixels.Height / scaling;
        double factor = scale switch
        {
            ImageScale.Medium => 0.75,
            ImageScale.Small => 0.5,
            ImageScale.Thumbnail => Math.Min(1, Math.Min(ThumbnailSize / w, ThumbnailSize / h)),
            _ => 1,
        };
        (w, h) = (w * factor, h * factor);
        if (viewWidth > 0 && w > viewWidth) (w, h) = (viewWidth, h * viewWidth / w);
        return new Size(w, h);
    }

    /// <summary>The preview's tooltip: the alt text, then the path and the size in pixels.</summary>
    internal static string ImageTip(string alt, string path, PixelSize pixels)
    {
        string where = $"{path} ({pixels.Width}×{pixels.Height})";
        return string.IsNullOrWhiteSpace(alt) ? where : alt + Environment.NewLine + where;
    }

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        _specs.Clear();
        var line = context.VisualLine.FirstDocumentLine;
        var render = view.RenderFor(line);
        if (render.TaskColumn >= 0 && render.TaskColumn + 3 <= line.Length)
            _specs.Add(new Spec(line.Offset + render.TaskStart, render.TaskColumn + 3 - render.TaskStart, line.LineNumber, true, render.TaskChecked, null));
        // An image preview (one visual column) takes only the last character of the image, ")"; the characters
        // before it are hidden. Elements of one column must cover one character (see WholeElement).
        foreach (var image in view.PreviewImages(line))
            _specs.Add(new Spec(line.Offset + image.End - 1, 1, line.LineNumber, false, false, image.Path, image.Alt));
        // A character reference: its ";" is drawn as the character (the rest is hidden markup).
        foreach (var entity in view.ShownEntities(line))
            _specs.Add(new Spec(line.Offset + entity.End - 1, 1, line.LineNumber, false, false, null, Text: entity.Text));
        _specs.Sort((a, b) => a.Offset.CompareTo(b.Offset));
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        foreach (var s in _specs)
            if (s.Offset >= startOffset) return s.Offset;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        foreach (var s in _specs)
        {
            if (s.Offset != offset) continue;
            if (s.Task) return new TaskBoxElement(s.Length, s.Checked, view.Palette);
            if (s.Text is not null) return new FormattedTextElement(s.Text, 1);
            if (ImageCache.Load(view.BaseDirectory, s.Path!) is not { } bitmap) return null; // the hidden generator hides the tail
            var tv = CurrentContext.TextView;
            const double margin = 2;
            double scaling = TopLevel.GetTopLevel(tv)?.RenderScaling ?? 1;
            var size = ImageSize(bitmap.PixelSize, scaling, tv.Bounds.Width - 2 * margin - tv.WideSpaceWidth, Scale);
            var image = new Image
            {
                Source = bitmap,
                Width = size.Width,
                Height = size.Height,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, margin),
            };
            ToolTip.SetTip(image, ImageTip(s.Alt, s.Path!, bitmap.PixelSize));
            return new InlineObjectElement(s.Length, image);
        }
        return null;
    }

}

/// <summary>
/// A task box (replacing <c>- [ ]</c>): one caret stop, as wide as the characters it replaces and as high as
/// a line, so the line keeps its height and the text stays aligned. Clicks are handled by <see cref="MarkdownView"/>.
/// </summary>
public sealed class TaskBoxElement(int documentLength, bool isChecked, EditorPalette palette) : WholeElement(documentLength)
{
    public bool IsChecked { get; } = isChecked;

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
    {
        var tv = context.TextView;
        return new TaskBoxRun(TextRunProperties, tv.WideSpaceWidth * DocumentLength, tv.DefaultLineHeight,
            TextRunProperties.FontRenderingEmSize, IsChecked, palette, RunLength(startVisualColumn));
    }
}

internal sealed class TaskBoxRun(TextRunProperties properties, double width, double height, double fontSize, bool isChecked, EditorPalette palette, int length) : DrawableTextRun
{
    public override int Length { get; } = length;
    public override TextRunProperties Properties { get; } = properties;
    public override Size Size => new(width, height);
    public override double Baseline => height * 0.8;

    public override void Draw(DrawingContext context, Point origin)
    {
        double side = Math.Round(fontSize * 0.8);
        double x = Math.Round(origin.X + (width - side) / 2), y = Math.Round(origin.Y + (height - side) / 2);
        var rect = new Rect(x + 0.5, y + 0.5, side - 1, side - 1);
        context.DrawRectangle(isChecked ? palette.Accent : null, new Pen(isChecked ? palette.Accent : palette.Dim, 1.2), rect, 2, 2);
        if (!isChecked) return;
        var tick = new StreamGeometry();
        using (var g = tick.Open())
        {
            g.BeginFigure(new Point(rect.X + side * 0.22, rect.Y + side * 0.52), false);
            g.LineTo(new Point(rect.X + side * 0.42, rect.Y + side * 0.72));
            g.LineTo(new Point(rect.X + side * 0.78, rect.Y + side * 0.3));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(palette.Background, Math.Max(1.5, side * 0.14), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), tick);
    }
}

/// <summary>Decoded image previews, keyed by full path and refreshed when the file changes.</summary>
internal static class ImageCache
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Stamp, Bitmap? Bitmap)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico"];

    public const long MaxFileSize = 32 * 1024 * 1024;

    public static string? Resolve(string? baseDirectory, string path)
    {
        if (path.Length == 0 || path.Contains("://", StringComparison.Ordinal) && !path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return null; // remote images are never fetched
        try
        {
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) path = new Uri(path).LocalPath;
            else path = Uri.UnescapeDataString(path);
            if (!Path.IsPathRooted(path))
            {
                if (baseDirectory is null) return null;
                path = Path.Combine(baseDirectory, path.Replace('/', Path.DirectorySeparatorChar));
            }
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// A path on another computer (\\server\share\…, file://server/…): Windows connects to it and offers the user's
    /// credentials (NTLM). Images are loaded as soon as a file is shown, without a click, so a file from anywhere could
    /// make the editor send them anywhere; only images on the share the file itself is on are shown.
    /// </summary>
    internal static bool ElsewhereOnTheNetwork(string fullPath, string? baseDirectory) =>
        EelDitor.Core.Files.FolderFiles.OnAnotherComputer(fullPath, baseDirectory);

    /// <summary>
    /// More pixels than this (a photo has 50 million) are not decoded: the size is read from the header first. A file
    /// of some kilobytes can say it is 100 000 × 100 000 pixels, 40 GB decoded, and the out-of-memory error ended the
    /// editor (it is not caught: after one, nothing can be trusted).
    /// </summary>
    public const long MaxPixels = 64L * 1024 * 1024;

    /// <summary>The picture of an image file's bytes, or null (not an image, or too large).</summary>
    public static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using (var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(bytes)))
                if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxPixels) return null;
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; } // not an image we can decode
    }

    public static Bitmap? Load(string? baseDirectory, string path)
    {
        if (Resolve(baseDirectory, path) is not { } full || !Extensions.Contains(Path.GetExtension(full).ToLowerInvariant())
            || ElsewhereOnTheNetwork(full, baseDirectory)) return null;
        try
        {
            var info = new FileInfo(full);
            if (!info.Exists || info.Length > MaxFileSize) return null;
            if (Cache.TryGetValue(full, out var hit) && hit.Stamp == info.LastWriteTimeUtc) return hit.Bitmap;
            var bitmap = Decode(File.ReadAllBytes(full));
            Cache[full] = (info.LastWriteTimeUtc, bitmap);
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}


/// <summary>Column widths of a table drawn as a grid, for a given available width.</summary>
internal sealed record TableGridLayout(int[] Widths, int Available)
{
    /// <summary>The border positions (<see cref="TableWrap.Borders"/>), summed once.</summary>
    public int[] Borders { get; } = TableWrap.Borders(Widths);
}

/// <summary>
/// Word wrap on: every table row is replaced by one element that draws the row as a grid with wrapped cells,
/// so the table stays a regular table at any window width. The source is not changed; cells are edited in a
/// small editor (double click or F2).
/// </summary>
internal sealed class TableGridGenerator(MarkdownView view) : VisualLineElementGenerator
{
    // By the table's content: a table that did not change keeps its columns while the text around it is edited.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, TableGridLayout> _layouts = [];
    private readonly HashSet<object> _whileEditing = [];
    private MarkdownDocument? _model;
    private int _available;
    private int _lineOffset = -1, _lineLength;
    private MarkdownTable? _table;
    private TableRow? _row;
    private DocumentLine? _line;

    public void ForgetLayout(MarkdownTable table) => _layouts.Remove(table.Content);

    public TableGridLayout Layout(MarkdownTable table)
    {
        var tv = view.Editor.TextArea.TextView;
        int available = view.FitTablesToWindow ? Math.Max(20, (int)((WrapWidth.Of(tv) - 12) / Math.Max(1, tv.WideSpaceWidth))) : 100_000;
        if (!ReferenceEquals(_model, view.Model))
        {
            // Widths held for a cell being edited are worked out again at each change.
            foreach (var content in _whileEditing) _layouts.Remove(content);
            _whileEditing.Clear();
            _model = view.Model;
        }
        if (available != _available)
        {
            _layouts.Clear();
            _available = available;
        }
        if (!_layouts.TryGetValue(table.Content, out var layout))
        {
            // The text of the columns depends on the model only: kept while the width changes (the window opening
            // or being resized, a scrollbar appearing), as reading every cell of a large file took about a second.
            var texts = TableTexts.Of(table, view.Source, view.Model);
            var columns = (TableWrap.ColumnText[])texts.Clone();
            if (view.DraftCellWidth is { } draft && table.RowAtLine(draft.Line - 1) is not null && draft.Cell < columns.Length)
                columns[draft.Cell] = columns[draft.Cell].WithNatural(Math.Max(columns[draft.Cell].Natural, draft.Width));
            (int, int)? keep = view.KeptCellWidth is { } kept && table.RowAtLine(kept.Line - 1) is not null ? (kept.Cell, kept.Width) : null;
            layout = new TableGridLayout(TableWrap.ColumnWidths(columns, available, keep, mayOverflow: view.Csv is not null), available);
            _layouts.AddOrUpdate(table.Content, layout);
            if (view.DraftCellWidth is not null || keep is not null) _whileEditing.Add(table.Content);
        }
        return layout;
    }

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        _lineOffset = -1;
        if (!view.TablesAsGrid) return;
        var line = context.VisualLine.FirstDocumentLine;
        if (line.Length == 0) return;
        if (view.Model.TableAtLine(line.LineNumber - 1) is not { } table || table.RowAtLine(line.LineNumber - 1) is not { } row) return;
        _lineOffset = line.Offset;
        _lineLength = line.Length;
        _table = table;
        _row = row;
        _line = line;
    }

    public override int GetFirstInterestedOffset(int startOffset) => _lineOffset >= startOffset ? _lineOffset : -1;

    public override VisualLineElement? ConstructElement(int offset)
    {
        if (offset != _lineOffset || _table is null || _row is null || _line is null) return null;
        return Row(_table, _row, _line, view.CurrentCellOf(_line));
    }

    /// <summary>The grid element of a table row (also drawn on its own: the header kept at the top of a CSV file).</summary>
    internal TableRowElement Row(MarkdownTable table, TableRow row, DocumentLine line, int? currentCell)
    {
        var layout = Layout(table);
        string text = view.Document.GetText(line.Offset, line.Length);
        var render = view.RenderFor(line);
        var cells = new List<GridCell>();
        var aligns = new List<ColumnAlignment>();
        for (int c = 0; c < layout.Widths.Length; c++)
        {
            var (cellText, styles) = c < row.Cells.Count && row.Kind != MdLineKind.TableSeparator
                ? TableWrap.StyledCellText(text, row.Cells[c], render) : ("", []);
            if (view.WordTransform is { } transform) (cellText, styles) = CyrillicViewGenerator.ConvertStyled(cellText, styles, transform);
            cells.Add(new GridCell(cellText, styles, TableWrap.WrapRanges(cellText, layout.Widths[c])));
            aligns.Add(c < table.Alignments.Count ? table.Alignments[c] : ColumnAlignment.None);
        }
        bool first = row.LineIndex == table.FirstLine, last = row.LineIndex == table.LastLine;
        int minimumLines = view.CellEditorRowHeight is { } edit && edit.Line == line.LineNumber ? edit.Lines : 0;
        return new TableRowElement(line.Length, layout, cells, aligns, row.Kind, first, last, view.Palette,
            currentCell, minimumLines, headerRule: table.Syntax == TableSyntax.Csv,
            flagged: table.Syntax == TableSyntax.Csv ? view.CsvIssues?.Flagged(row) : null);
    }
}


/// <summary>One wrapped line of a cell: its text and the Markdown style of every character.</summary>
internal sealed record StyledLine(string Text, MdStyle[] Styles);

/// <summary>A cell of a grid row: its shown text, the style of every character, and its wrapped lines (ranges of the text).</summary>
internal sealed record GridCell(string Text, MdStyle[] Styles, List<(int Start, int Length)> Ranges)
{
    public List<StyledLine> Lines => Ranges.Select(r => new StyledLine(Text.Substring(r.Start, r.Length), Styles[r.Start..(r.Start + r.Length)])).ToList();
}

internal sealed class TableRowElement(int documentLength, TableGridLayout layout, List<GridCell> cells,
    List<ColumnAlignment> aligns, MdLineKind kind, bool first, bool last, EditorPalette palette, int? currentCell = null,
    int minimumLines = 0, bool headerRule = false, (int From, int To)? flagged = null) : VisualLineElement(1, documentLength)
{
    /// <summary>The cell the caret is in (highlighted), or null.</summary>
    public int? CurrentCell { get; } = currentCell;

    /// <summary>The cells marked as missing or extra fields of an irregular CSV row, [From, To), or null.</summary>
    public (int From, int To)? Flagged { get; } = flagged;

    private List<BoxLines.Line>? _lines;

    public TableGridLayout Layout { get; } = layout;

    public IReadOnlyList<GridCell> Cells => cells;

    public MdLineKind Kind => kind;

    /// <summary>The drawn lines (borders and text lines).</summary>
    public List<BoxLines.Line> Lines => _lines ??= BoxLines.For(Layout.Widths, cells.Select(c => c.Lines).ToList(),
        aligns, kind, first, last, minimumLines, headerRule);

    /// <summary>Drawn lines above the first text line (the table's top border).</summary>
    private int TopLines => kind != MdLineKind.TableSeparator && first ? 1 : 0;

    /// <summary>Character column where text line <paramref name="line"/> of <paramref name="cell"/> is drawn.</summary>
    private int ColumnOf(int cell, int line) =>
        Lines[TopLines + line].Cells is { } parts && cell < parts.Count ? parts[cell].Column : Layout.Borders[cell] + 2;

    internal int SingleLineIndent(int cell, int? draftWidth)
    {
        if (cell >= cells.Count || cells[cell].Ranges.Count != 1) return 0;
        if (draftWidth is not int width) return ColumnOf(cell, 0) - Layout.Borders[cell] - 2;
        int free = Math.Max(0, Layout.Widths[cell] - width);
        return aligns[cell] switch { ColumnAlignment.Right => free, ColumnAlignment.Center => free / 2, _ => 0 };
    }

    /// <summary>
    /// The cell and the position in its text at a point given in character columns and drawn line index from the
    /// element's top left; null on the separator row.
    /// </summary>
    /// <summary>
    /// The frame of a cell on the grid's own lines: the middle of its │ borders and of the +---+ lines above and below
    /// its text (the line above belongs to the row before), relative to the element's top left.
    /// </summary>
    public Rect? CellFrame(int cell, double charWidth, double lineHeight)
    {
        if (cell < 0 || cell >= Layout.Widths.Length) return null;
        int firstText = Lines.FindIndex(l => l.Cells is not null), lastText = Lines.FindLastIndex(l => l.Cells is not null);
        if (firstText < 0) return null;
        double left = (Layout.Borders[cell] + 0.5) * charWidth;
        double right = (Layout.Borders[cell + 1] + 0.5) * charWidth;
        double top = (firstText - 0.5) * lineHeight, bottom = (lastText + 1.5) * lineHeight;
        return new Rect(left, top, right - left, bottom - top);
    }

    public (int Cell, int Offset)? Hit(double column, int drawnLine)
    {
        if (kind == MdLineKind.TableSeparator || cells.Count == 0) return null;
        int cell = TableWrap.ColumnAt(Layout.Borders, column);
        var g = cells[cell];
        int line = drawnLine - TopLines;
        if (line < 0) return (cell, 0);
        if (line >= g.Ranges.Count) return (cell, g.Text.Length);
        var (start, length) = g.Ranges[line];
        double x = ColumnOf(cell, line);
        int k = 0;
        while (k < length)
        {
            int w = TextWidth.Of(g.Text.AsSpan(start + k, 1));
            if (column < x + w / 2.0) break;
            x += w;
            k++;
        }
        return (cell, start + k);
    }

    /// <summary>
    /// The character drawn at a point (character columns and drawn line from the element's top left): its cell and
    /// index in the cell's shown text; null between characters, on borders and on the separator row.
    /// </summary>
    public (int Cell, int Index)? CharAt(double column, int drawnLine)
    {
        if (kind == MdLineKind.TableSeparator || cells.Count == 0) return null;
        int cell = TableWrap.ColumnAt(Layout.Borders, column);
        if (cell >= cells.Count) return null;
        var g = cells[cell];
        int line = drawnLine - TopLines;
        if (line < 0 || line >= g.Ranges.Count) return null;
        var (start, length) = g.Ranges[line];
        double x = ColumnOf(cell, line);
        for (int k = 0; k < length; k++)
        {
            int w = TextWidth.Of(g.Text.AsSpan(start + k, 1));
            if (column >= x && column < x + w) return (cell, start + k);
            x += w;
        }
        return null;
    }

    /// <summary>Rectangles (in character columns and drawn lines) covering characters [from, to) of a cell's text.</summary>
    public IEnumerable<(int Column, int Line, int Width)> Spans(int cell, int from, int to)
    {
        if (cell >= cells.Count) yield break;
        var g = cells[cell];
        for (int l = 0; l < g.Ranges.Count; l++)
        {
            var (start, length) = g.Ranges[l];
            int a = Math.Max(from, start), b = Math.Min(to, start + length);
            if (b <= a) continue;
            int col = ColumnOf(cell, l) + TextWidth.Of(g.Text.AsSpan(start, a - start));
            yield return (col, TopLines + l, TextWidth.Of(g.Text.AsSpan(a, b - a)));
        }
    }

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
        new TableRowRun(TextRunProperties, context.TextView.WideSpaceWidth, context.TextView.DefaultLineHeight, Lines, kind, palette, Layout.Widths,
            Flagged);
}

/// <summary>
/// The text lines of one table row drawn as ASCII art, like a console (grid) table:
/// <code>
/// +------+------+   top border (first row)
/// | head | head |
/// +======+======+   separator row
/// | a    | text |
/// |      | wrap |
/// +------+------+   after every row
/// </code>
/// Everything is text in the editor's monospace font on the editor's line grid, so it lines up exactly.
/// </summary>
internal static class BoxLines
{
    /// <summary>One drawn line: the text, and whether it is a border (drawn dim) or a text line (cells).</summary>
    public readonly record struct Line(string Text, bool Border, List<(int Column, StyledLine Text)>? Cells);

    /// <param name="headerRule">The header row draws the +===+ line under itself (a CSV file has no separator row to draw it).</param>
    public static List<Line> For(int[] widths, List<List<StyledLine>> cells, List<ColumnAlignment> aligns, MdLineKind kind,
        bool first, bool last, int minimumLines, bool headerRule = false)
    {
        string Rule(char left, char fill, char cross, char right) =>
            left + string.Join(cross, widths.Select(w => new string(fill, w + 2))) + right;
        var lines = new List<Line>();
        if (kind == MdLineKind.TableSeparator)
        {
            lines.Add(new Line(last ? Rule('+', '-', '+', '+') : Rule('+', '=', '+', '+'), true, null));
            return lines;
        }
        if (first) lines.Add(new Line(Rule('+', '-', '+', '+'), true, null));
        var borders = TableWrap.Borders(widths);
        int height = Math.Max(Math.Max(1, minimumLines), cells.Max(c => c.Count));
        for (int l = 0; l < height; l++)
        {
            var parts = new List<(int, StyledLine)>();
            for (int c = 0; c < widths.Length; c++)
            {
                var text = l < cells[c].Count ? cells[c][l] : new StyledLine("", []);
                int free = Math.Max(0, widths[c] - TextWidth.Of(text.Text));
                int shift = aligns[c] switch { ColumnAlignment.Right => free, ColumnAlignment.Center => free / 2, _ => 0 };
                parts.Add((borders[c] + 2 + shift, text));
            }
            // The vertical borders as a line of its own: │ at every border position.
            var border = new char[TableWrap.GridWidth(widths)];
            Array.Fill(border, ' ');
            for (int c = 0; c <= widths.Length; c++) border[borders[c]] = '|';
            lines.Add(new Line(new string(border), false, parts));
        }
        if (kind == MdLineKind.TableHeader && headerRule && !last)
            lines.Add(new Line(Rule('+', '=', '+', '+'), true, null));
        else if (kind != MdLineKind.TableHeader || last)
            lines.Add(new Line(Rule('+', '-', '+', '+'), true, null));
        return lines;
    }
}

internal sealed class TableRowRun(TextRunProperties properties, double charWidth, double lineHeight, List<BoxLines.Line> lines,
    MdLineKind kind, EditorPalette palette, int[]? widths = null, (int From, int To)? flagged = null) : DrawableTextRun
{
    public override TextRunProperties Properties { get; } = properties;

    /// <summary>
    /// The columns drawn: as in a line of text (<see cref="LongLineCut"/>), only the first
    /// <see cref="LongLines.ShownLength"/>; the frame lines end with "…" there. A row of a CSV file of 50 000 columns,
    /// 200 000 characters wide, was shaped again at every frame and took two minutes to show.
    /// </summary>
    private readonly int _columns = Math.Min(lines.Count == 0 ? 1 : lines.Max(l => l.Text.Length), LongLines.ShownLength + 1);

    private static string Shown(string frame) => frame.Length > LongLines.ShownLength ? frame[..LongLines.ShownLength] + "…" : frame;

    public override Size Size => new(_columns * charWidth, Math.Max(1, lines.Count) * lineHeight);

    public override double Baseline => lineHeight * 0.8;

    /// <summary>
    /// The shaped text, built on the first draw and kept: a row is repainted many times (scrolling, the caret, the
    /// height primer moving the view) but its text changes only when the row is built again.
    /// </summary>
    private (List<(IBrush Brush, Rect Rect)> Fills, List<(ShapedLine Text, Point At, double Scale)> Texts)? _shaped;

    public override void Draw(DrawingContext context, Point origin)
    {
        var (fills, texts) = _shaped ??= Build();
        var offset = new Vector(origin.X, origin.Y);
        foreach (var (brush, rect) in fills) context.FillRectangle(brush, rect.Translate(offset));
        foreach (var (text, at, scale) in texts)
        {
            if (scale == 1) { text.Draw(context, at + offset); continue; }
            var p = at + offset;
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(p.X, p.Y)))
                text.Draw(context, default);
        }
    }

    /// <summary>The advance of a piece of text in a face, measured once per piece, face and size.</summary>
    private static readonly Dictionary<(string Text, Typeface Face, double Size), double> Advances = [];

    private static double Advance(string text, Typeface face, double size)
    {
        if (Advances.TryGetValue((text, face, size), out double width)) return width;
        if (Advances.Count > 20_000) Advances.Clear();
        width = new ShapedLine(text, face, size, null, System.Globalization.CultureInfo.InvariantCulture).WidthIncludingTrailingWhitespace;
        return Advances[(text, face, size)] = width;
    }

    /// <summary>
    /// A run of one style, cut where a character is drawn wider or narrower than the columns it is counted for (an
    /// emoji or a symbol from a fallback font, a non-breaking hyphen): drawn as one piece, such a character pushed the
    /// rest of the run into the next characters or over the cell's border. Each piece: its text, its first column
    /// (relative to the run) and whether it fits its columns.
    /// </summary>
    private static IEnumerable<(string Text, int Column, int Columns, bool Fits)> Pieces(string run, Typeface face, double size, double charWidth)
    {
        int start = 0, column = 0, pieceColumn = 0;
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(run);
        while (e.MoveNext())
        {
            string element = e.GetTextElement();
            int at = e.ElementIndex, columns = TextWidth.Of(element);
            // Symbols are measured (and drawn) at normal weight: never bold, see SymbolText.
            var measureFace = face.Weight != FontWeight.Normal && SymbolText.HasSymbol(element)
                ? new Typeface(face.FontFamily, face.Style, FontWeight.Normal, face.Stretch) : face;
            bool fits = element.Length == 1 && element[0] is >= ' ' and < '\u007f'
                || columns > 0 && Math.Abs(Advance(element, measureFace, size) - columns * charWidth) <= 0.5;
            if (!fits)
            {
                if (at > start) yield return (run[start..at], pieceColumn, column - pieceColumn, true);
                yield return (element, column, columns, false);
                start = at + element.Length;
                pieceColumn = column + columns;
            }
            column += columns;
        }
        if (start < run.Length) yield return (run[start..], pieceColumn, column - pieceColumn, true);
    }

    /// <summary>
    /// The frame lines (borders) as shaped: the same few for every row of a table, and long ones, so shaping them again
    /// for each row scrolled into view was a good part of the work of scrolling a large table.
    /// </summary>
    private static readonly Dictionary<(string Text, Typeface Face, double Size, IBrush Brush, System.Globalization.CultureInfo Culture), ShapedLine> Frames = [];

    private static ShapedLine Frame(string text, Typeface face, double size, IBrush brush, System.Globalization.CultureInfo culture)
    {
        if (Frames.TryGetValue((text, face, size, brush, culture), out var shaped)) return shaped;
        if (Frames.Count > 500) Frames.Clear();
        return Frames[(text, face, size, brush, culture)] = new ShapedLine(text, face, size, brush, culture);
    }

    /// <summary>Shapes the row once: the frame lines and every styled run, at positions relative to the run's origin.</summary>
    private (List<(IBrush Brush, Rect Rect)> Fills, List<(ShapedLine Text, Point At, double Scale)> Texts) Build()
    {
        var tf = Properties.Typeface;
        double size = Properties.FontRenderingEmSize;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        // Not the run's brush: the Markdown colorizer dims the pipes, which are part of this element.
        var textBrush = kind == MdLineKind.TableHeader ? palette.Accent : palette.Foreground;
        var fills = new List<(IBrush, Rect)>();
        var texts = new List<(ShapedLine, Point, double)>();
        var faces = new Dictionary<(FontStyle, FontWeight), Typeface>();
        Typeface Face(FontStyle style, FontWeight weight) =>
            faces.TryGetValue((style, weight), out var f) ? f : faces[(style, weight)] = new Typeface(tf.FontFamily, style, weight, tf.Stretch);
        // The missing or extra fields of an irregular CSV row: tinted on every text line between their borders.
        int[]? borders = flagged is not null && widths is not null ? TableWrap.Borders(widths) : null;
        if (flagged is var (from, to) && borders is not null)
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Cells is null) continue;
                for (int c = from; c < Math.Min(to, borders.Length - 1) && borders[c] < LongLines.ShownLength; c++)
                {
                    int left = borders[c] + 1, right = borders[c + 1];
                    fills.Add((palette.Warning, new Rect(left * charWidth, i * lineHeight, (right - left) * charWidth, lineHeight)));
                }
            }
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            double y = i * lineHeight;
            var frame = Frame(Shown(line.Text), tf, size, palette.Dim, culture);
            double dy = (lineHeight - frame.Height) / 2;
            texts.Add((frame, new Point(0, y + dy), 1));
            if (line.Cells is null) continue;
            foreach (var (column, text) in line.Cells)
            {
                // Runs of equal style, drawn like the Markdown colorizer draws them in the text.
                int x = column, k = 0;
                while (k < text.Text.Length && x < LongLines.ShownLength)
                {
                    var style = text.Styles[k];
                    int j = k + 1;
                    while (j < text.Text.Length && text.Styles[j] == style) j++;
                    j = Math.Min(j, k + LongLines.ShownLength - x);
                    string run = text.Text[k..j].Replace('\t', ' ');
                    int width = TextWidth.Of(run);
                    bool isBold = kind == MdLineKind.TableHeader || style.HasFlag(MdStyle.Bold);
                    var face = Face(style.HasFlag(MdStyle.Italic) || style.HasFlag(MdStyle.Image) || style.HasFlag(MdStyle.Math)
                        || style.HasFlag(MdStyle.Comment) ? FontStyle.Italic : tf.Style, isBold ? FontWeight.Bold : tf.Weight);
                    IBrush brush = style.HasFlag(MdStyle.Code) || style.HasFlag(MdStyle.Kbd) || style.HasFlag(MdStyle.Math) ? palette.CodeForeground
                        : style.HasFlag(MdStyle.Link) || style.HasFlag(MdStyle.Footnote) ? palette.Accent
                        : style.HasFlag(MdStyle.TaskDone) || style.HasFlag(MdStyle.Image) || style.HasFlag(MdStyle.Comment)
                            || style.HasFlag(MdStyle.HtmlTag) ? palette.Dim
                        : textBrush;
                    var rect = new Rect(x * charWidth, y, width * charWidth, lineHeight);
                    if (style.HasFlag(MdStyle.Code) || style.HasFlag(MdStyle.Kbd)) fills.Add((palette.CodeBackground, rect));
                    if (style.HasFlag(MdStyle.Highlight)) fills.Add((palette.Highlight, rect));
                    // Sub- and superscripts: smaller and shifted, but in their own cells, so the grid stays aligned.
                    bool sub = style.HasFlag(MdStyle.Subscript), sup = style.HasFlag(MdStyle.Superscript);
                    double shift = sup ? -lineHeight * 0.12 : sub ? lineHeight * 0.22 : 0;
                    ShapedLine Shape(string s, double em)
                    {
                        // Symbols and emoji never bold (see SymbolText).
                        var pieceFace = face.Weight != FontWeight.Normal && SymbolText.HasSymbol(s) ? Face(face.Style, FontWeight.Normal) : face;
                        return new ShapedLine(s, pieceFace, em, brush, culture,
                            style.HasFlag(MdStyle.Strike) ? TextDecorations.Strikethrough : style.HasFlag(MdStyle.Link) ? TextDecorations.Underline : null);
                    }
                    if (sub || sup) texts.Add((Shape(run, size * 0.75), new Point(rect.X, y + dy + shift), 1));
                    else
                        // Every character on its own columns: one drawn wider than counted is made smaller to fit them,
                        // one drawn narrower is centred on them.
                        foreach (var (piece, column0, columns, fits) in Pieces(run, face, size, charWidth))
                        {
                            var ft = Shape(piece, size);
                            double left = (x + column0) * charWidth, room = columns * charWidth, advance = ft.WidthIncludingTrailingWhitespace;
                            if (fits || advance <= 0) texts.Add((ft, new Point(left, y + dy), 1));
                            else if (advance > room)
                            {
                                double scale = Math.Max(0.3, room / advance);
                                texts.Add((ft, new Point(left, y + dy + ft.Height * (1 - scale) / 2), scale));
                            }
                            // On the text's baseline: a fallback font has its own (a non-breaking hyphen sat low, like "_").
                            else texts.Add((ft, new Point(left + (room - advance) / 2, y + dy + frame.Baseline - ft.Baseline), 1));
                        }
                    x += width;
                    k = j;
                }
            }
        }
        return (fills, texts);
    }
}





/// <summary>A horizontal rule line (<c>---</c>): its characters are replaced by one empty element; <see cref="RuleRenderer"/> draws the line.</summary>
/// <summary>
/// Outlines the current cell of a grid on the grid's own lines (above the text layer, so the borders it covers show
/// in the accent colour and nothing — text, the in-place cell editor — ever overlaps the outline).
/// </summary>
internal sealed class CurrentCellRenderer(MarkdownView view, TextView textView) : Control
{
    private (Typeface Face, double Size, double Height, (double Upper, double Lower) Strokes)? _separatorStrokes;

    public CurrentCellRenderer Attach()
    {
        IsHitTestVisible = false;
        textView.InsertLayer(this, KnownLayer.Text, LayerInsertionPosition.Above);
        textView.ScrollOffsetChanged += Redraw;
        textView.VisualLinesChanged += Redraw;
        return this;
    }

    public void Detach()
    {
        textView.ScrollOffsetChanged -= Redraw;
        textView.VisualLinesChanged -= Redraw;
        textView.Layers.Remove(this);
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    internal (double Upper, double Lower) SeparatorStrokes(TableRowElement row, double lineHeight)
    {
        var face = row.TextRunProperties.Typeface;
        double size = row.TextRunProperties.FontRenderingEmSize;
        if (_separatorStrokes is { } cached && cached.Face == face && cached.Size == size && cached.Height == lineHeight)
            return cached.Strokes;

        FormattedText Measure(string glyph) => new(glyph, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, face, size, null);
        var equals = Measure("=");
        double dashHeight = Measure("-").Extent;
        // Use the bottom of the glyph's ink and the font's horizontal stroke thickness.
        // The text run centres the glyph's line box inside the grid line.
        double inkBottom = (lineHeight + equals.Height) / 2 + equals.OverhangAfter;
        var strokes = equals.Extent > dashHeight && dashHeight > 0
            ? (Math.Clamp(inkBottom - equals.Extent + dashHeight / 2, 0, lineHeight),
               Math.Clamp(inkBottom - dashHeight / 2, 0, lineHeight))
            : (lineHeight * 0.35, lineHeight * 0.65);
        _separatorStrokes = (face, size, lineHeight, strokes);
        return strokes;
    }

    internal Rect? FrameBounds(int line, int cell)
    {
        double lh = textView.DefaultLineHeight;
        static TableRowElement? Row(VisualLine? v) => v is { Elements.Count: > 0 } && v.Elements[0] is TableRowElement e ? e : null;
        // The middle of drawn line `index` of a grid row (the run draws its lines one line height apart from the top).
        double Middle(VisualLine v, int index) => v.VisualTop - textView.ScrollOffset.Y + (index + 0.5) * lh;
        var visual = textView.GetVisualLine(line);
        if (Row(visual) is not { } el || el.CellFrame(cell, textView.WideSpaceWidth, lh) is not { } frame) return null;
        int firstText = el.Lines.FindIndex(l => l.Cells is not null), lastText = el.Lines.FindLastIndex(l => l.Cells is not null);
        // The +---+ lines around the text: this row's own, or the neighbouring row's (measured where it really is,
        // so the frames of neighbouring rows meet on the same line).
        double top = Middle(visual!, firstText) - lh;
        if (firstText > 0) top = Middle(visual!, firstText - 1);
        else if (textView.GetVisualLine(line - 1) is { } previous && Row(previous) is { } p)
        {
            top = Middle(previous, p.Lines.Count - 1);
            // Under a separator row, or under a CSV header (it draws the +===+ line itself).
            if (p.Kind == MdLineKind.TableSeparator && p.Lines[0].Text.Contains('=')
                || p.Kind == MdLineKind.TableHeader && p.Lines[^1].Text.Contains('='))
                top += SeparatorStrokes(p, lh).Lower - lh / 2;
        }
        double bottom = lastText + 1 < el.Lines.Count ? Middle(visual!, lastText + 1)
            : textView.GetVisualLine(line + 1) is { } next && Row(next) is not null ? Middle(next, 0)
            : Middle(visual!, lastText) + lh;
        if (el.Kind == MdLineKind.TableHeader && (el.Lines[^1].Text.Contains('=') || view.Model.TableAtLine(line - 1) is { Syntax: TableSyntax.Markdown, Rows.Count: > 2 }))
            bottom += SeparatorStrokes(el, lh).Upper - lh / 2;
        double x0 = visual!.GetVisualPosition(0, VisualYPosition.LineTop).X - textView.ScrollOffset.X;
        return new Rect(x0 + frame.X, top, frame.Width, bottom - top);
    }

    public override void Render(DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        var root = TopLevel.GetTopLevel(this);
        double scale = root?.RenderScaling ?? 1;
        var origin = root is null ? default : this.TranslatePoint(default, root) ?? default;
        double pixels = Math.Max(1, Math.Round(1.5 * scale));
        var pen = new Pen(view.Palette.Accent, pixels / scale);
        double parity = pixels % 2 / 2;
        double Snap(double value, double start) =>
            (Math.Round((value + start) * scale - parity) + parity) / scale - start;
        void Frame(int line, int cell)
        {
            if (FrameBounds(line, cell) is not { } frame) return;
            double left = Snap(frame.X, origin.X), right = Snap(frame.Right, origin.X);
            double top = Snap(frame.Top, origin.Y), bottom = Snap(frame.Bottom, origin.Y);
            drawingContext.DrawRectangle(null, pen, new Rect(left, top, right - left, bottom - top));
        }
        // Selected cells (several), then the current one; neighbours share their edges, as the grid's cells do.
        if (view.TablesAsGrid && view.GridSelection.CellBlock is { } block)
            foreach (int line in block.Lines)
                for (int cell = block.FirstCell; cell <= block.LastCell; cell++) Frame(line, cell);
        if (view.CurrentCell is { } current) Frame(current.Line, current.Cell);
    }
}

internal sealed class RuleGenerator(MarkdownView view) : VisualLineElementGenerator
{
    private int _offset = -1, _length;

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        var line = context.VisualLine.FirstDocumentLine;
        bool rule = line.Length > 0 && view.RenderFor(line).Kind == MdLineKind.Rule;
        (_offset, _length) = rule ? (line.Offset, line.Length) : (-1, 0);
    }

    public override int GetFirstInterestedOffset(int startOffset) => _offset >= startOffset ? _offset : -1;

    public override VisualLineElement? ConstructElement(int offset) => offset == _offset ? new RuleElement(_length) : null;
}

/// <summary>The characters of a rule: nothing is drawn, the line keeps its height; one caret stop.</summary>
internal sealed class RuleElement(int documentLength) : WholeElement(documentLength)
{
    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
        new ZeroWidthRun(TextRunProperties, context.TextView.DefaultLineHeight, RunLength(startVisualColumn));
}

/// <summary>Draws every horizontal rule across the whole width of the view (in the accent colour on the caret's line).</summary>
internal sealed class RuleRenderer(MarkdownView view) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        int caretLine = view.Editor.TextArea.Caret.Line;
        foreach (var visual in textView.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            if (line.Length == 0 || view.RenderFor(line).Kind != MdLineKind.Rule) continue;
            double x = visual.GetVisualPosition(0, VisualYPosition.LineTop).X - textView.ScrollOffset.X;
            double y = Math.Round(visual.VisualTop - textView.ScrollOffset.Y + visual.Height / 2) + 0.5;
            bool atCaret = line.LineNumber == caretLine;
            var pen = new Pen(atCaret ? view.Palette.Accent : view.Palette.Dim, atCaret ? 2 : 1);
            drawingContext.DrawLine(pen, new Point(Math.Max(0, x), y), new Point(textView.Bounds.Width - 6, y));
        }
    }
}

