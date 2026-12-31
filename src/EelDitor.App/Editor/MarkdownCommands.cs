using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>Editing commands for Markdown that work on the source text while it is displayed styled.</summary>
public static class MarkdownCommands
{
    /// <summary>
    /// Toggles a style marker (e.g. ** for bold) on the selection or the word at the caret. A selection is styled
    /// piece by piece — each selected table cell, each line after its heading/list/quote prefix — and every change
    /// is checked first (<see cref="InlineStyleEdit"/>): the text must look the same apart from the style and a table
    /// row must keep its cells. Pieces that cannot be styled that way are left alone; returns how many.
    /// </summary>
    public static int ToggleStyle(TextEditor editor, MarkdownView view, string marker, MdStyle style)
    {
        if (view.IsCsv) return 0; // CSV has no styles
        var doc = editor.Document;
        int firstLine = doc.GetLineByOffset(editor.SelectionLength > 0 ? editor.SelectionStart : editor.CaretOffset).LineNumber;
        int lastLine = doc.GetLineByOffset(editor.SelectionLength > 0 ? editor.SelectionStart + editor.SelectionLength : editor.CaretOffset).LineNumber;
        // Selected table cells: their lines are the ones changed (and to be tidied up), wherever the caret is.
        if (editor.SelectionLength == 0 && view.CellSelectionPieces() is { Count: > 0 } cells)
            (firstLine, lastLine) = (cells.Min(c => c.Line), cells.Max(c => c.Line));
        // Parsers and line kinds taken before the change: inside the update the model is not reparsed per line.
        var parsers = ParsersFor(view, doc, Enumerable.Range(firstLine, Math.Max(0, Math.Min(lastLine, doc.LineCount) - firstLine + 1)));
        // One undo step for the whole change.
        using (doc.RunUpdate())
        {
            int failed = ToggleStyleCore(editor, view, marker, style, parsers);
            // "**Prost****y**" → "**Prosty**": neighbouring spans of the same style become one.
            for (int n = Math.Min(lastLine, doc.LineCount); n >= firstLine; n--)
                if (parsers.TryGetValue(n, out var p) && p is not null) MergeAdjacentSpans(doc, view, n, p);
            // A selection whose text went with the markers is empty, but stays a selection object: the next typed
            // character would then not move the caret (and "ab" would come out as "ba").
            if (editor.SelectionLength == 0) editor.TextArea.ClearSelection();
            return failed;
        }
    }

    private static int ToggleStyleCore(TextEditor editor, MarkdownView view, string marker, MdStyle style, Dictionary<int, Func<string, LineRender?>?> parsers)
    {
        var doc = editor.Document;
        List<(int Line, int Start, int End)> pieces;
        if (editor.SelectionLength == 0 && view.CellSelectionPieces() is { Count: > 0 } cells)
            pieces = cells; // selected table cells (a column, a row, part of a grid cell)
        else if (editor.SelectionLength == 0 || editor.TextArea.Selection is RectangleSelection)
        {
            // The caret on a table row but not in a cell's text (at the start or end of the line, on a pipe, or
            // anywhere when the table is drawn as a grid): the whole row.
            if (RowPiecesAtCaret(editor, view) is not { } row) return ToggleAtCaret(editor, view, marker, style);
            pieces = row;
        }
        else pieces = SelectedPieces(editor, view);
        if (pieces.Count == 0) return 0;
        // Off when every selected letter and digit already has the style. Punctuation and spaces do not count: in
        // "**adjective agreement**:" a selection up to the line end takes the plain colon, and the user means the
        // bold words (it used to add bold instead, which looked like nothing happened). Only a selection of
        // punctuation alone is judged by all its characters.
        bool HasStyle(LineRender render, int i) => render.StylesAt(i).Any(s => s.Style.HasFlag(style));
        bool remove = pieces.All(p =>
        {
            var line = doc.GetLineByNumber(p.Line);
            var render = view.RenderFor(line);
            string lineText = doc.GetText(line);
            bool anyWord = false;
            for (int i = p.Start; i < p.End && i < lineText.Length; i++)
            {
                if (render.IsHidden(i) || !char.IsLetterOrDigit(lineText[i])) continue;
                anyWord = true;
                if (!HasStyle(render, i)) return false;
            }
            if (anyWord) return true;
            for (int i = p.Start; i < p.End; i++)
                if (!render.IsHidden(i) && !HasStyle(render, i)) return false;
            return true;
        });
        int failed = 0;
        using (doc.RunUpdate())
        {
            foreach (var group in pieces.GroupBy(p => p.Line).Reverse())
            {
                var line = doc.GetLineByNumber(group.Key);
                string old = doc.GetText(line);
                string text = old;
                var parse = parsers.TryGetValue(group.Key, out var known) && known is not null ? known : ParserFor(view, doc, group.Key);
                foreach (var p in group.OrderByDescending(p => p.Start))
                {
                    string? result = remove ? Unwrap(text, p.Start, p.End, marker, style, parse)
                        : InlineStyleEdit.TryWrap(text, p.Start, p.End, marker, style, parse) ?? WrapInParts(text, p.Start, p.End, marker, style, parse);
                    if (result is null) { failed++; continue; }
                    text = result;
                }
                if (text != old) ReplaceDifference(doc, line.Offset, old, text);
            }
        }
        return failed;
    }

    /// <summary>
    /// All cells of the table row at the caret, when the caret is not inside a cell's text; otherwise null.
    /// </summary>
    private static List<(int Line, int Start, int End)>? RowPiecesAtCaret(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        if (view.Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is not { } row) return null;
        if (row.Kind == MdLineKind.TableSeparator) return [];
        string text = doc.GetText(line);
        int col = editor.CaretOffset - line.Offset;
        var cells = row.Cells.Select(c => (Start: c.ContentStart(text), End: c.ContentEnd(text))).Where(c => c.End > c.Start).ToList();
        if (!view.TablesAsGrid && cells.Any(c => col >= c.Start && col <= c.End)) return null; // in a cell: the word there
        // A grid: the current cell (the one the caret is in) is what the command acts on.
        if (view.TablesAsGrid && view.CurrentCell is { } current && current.Line == line.LineNumber && current.Cell < row.Cells.Count)
        {
            var cell = row.Cells[current.Cell];
            int cs = cell.ContentStart(text), ce = cell.ContentEnd(text);
            return ce > cs ? [(line.LineNumber, cs, ce)] : [];
        }
        return cells.Select(c => (line.LineNumber, c.Start, c.End)).ToList();
    }

    /// <summary>No selection: inside a styled span its markers are removed; on a word the word is styled.</summary>
    private static int ToggleAtCaret(TextEditor editor, MarkdownView view, string marker, MdStyle style)
    {
        if (view.SwitchTypedStyle(marker)) return 0;
        var doc = editor.Document;
        int caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        var render = view.RenderFor(line);
        int col = caret - line.Offset;
        string text = doc.GetText(line);
        var parse = ParserFor(view, doc, line.LineNumber);
        foreach (var s in render.Styles)
        {
            if (!s.Style.HasFlag(style) || col < s.Start || col > s.End) continue;
            if (Unwrap(text, s.Start, s.End, marker, style, parse) is { } removed)
            {
                ReplaceDifference(doc, line.Offset, text, removed);
                return 0;
            }
        }
        var (ws, we) = WordAt(doc, caret);
        if (we > ws)
        {
            if (InlineStyleEdit.TryWrap(text, ws - line.Offset, we - line.Offset, marker, style, parse) is not { } wrapped) return 1;
            ReplaceDifference(doc, line.Offset, text, wrapped);
            editor.CaretOffset = Math.Min(caret + marker.Length, line.Offset + wrapped.Length);
            return 0;
        }
        // No word: the style for what is typed next here — but never outside a table cell's content.
        if (view.Model.TableAtLine(line.LineNumber - 1)?.RowAtLine(line.LineNumber - 1) is { } row
            && !row.Cells.Any(c => col >= c.Start && col <= c.End))
            return 1;
        view.TogglePendingStyle(marker);
        return 0;
    }

    /// <summary>
    /// A range that crosses other markup ("ab **cd** ef" with "b **c" selected) cannot get one pair of markers
    /// without restyling the text around it: each part between the markers it crosses is wrapped on its own
    /// ("a*b* ***c***d"). Null when a part cannot be wrapped either.
    /// </summary>
    private static string? WrapInParts(string text, int start, int end, string marker, MdStyle style, Func<string, LineRender?> parse)
    {
        if (parse(text) is not { } render) return null;
        // Parts: runs of visible characters with the same styles, without the hidden markup between them.
        var parts = new List<(int Start, int End)>();
        MdStyle StyleAt(int i) { var st = MdStyle.None; foreach (var s in render.StylesAt(i)) st |= s.Style; return st; }
        int ps = -1;
        for (int i = start; i <= end; i++)
        {
            bool visible = i < end && !render.IsHidden(i);
            if (ps >= 0 && (!visible || StyleAt(i) != StyleAt(ps)))
            {
                int pe = i;
                while (pe > ps && char.IsWhiteSpace(text[pe - 1])) pe--;
                int s0 = ps;
                while (s0 < pe && char.IsWhiteSpace(text[s0])) s0++;
                if (pe > s0) parts.Add((s0, pe));
                ps = -1;
            }
            if (visible && ps < 0) ps = i;
        }
        if (parts.Count < 2) return null;
        string result = text;
        foreach (var (s, e) in Enumerable.Reverse(parts))
        {
            if (StyleAt(s).HasFlag(style)) continue;
            if (InlineStyleEdit.TryWrap(result, s, e, marker, style, parse) is not { } wrapped) return null;
            result = wrapped;
        }
        return result;
    }

    /// <summary>Removes the style of the span around [start, end): the markers right outside it, or those of the enclosing span.</summary>
    /// <summary>The ways a style may be written: bold as ** or __, italic as * or _ (files from elsewhere use both).</summary>
    private static string[] MarkerVariants(string marker) => marker switch
    {
        "**" => ["**", "__"],
        "*" => ["*", "_"],
        _ => [marker],
    };

    private static string? TryUnwrapAny(string text, int start, int end, string marker, Func<string, LineRender?> parse) =>
        MarkerVariants(marker).Select(m => InlineStyleEdit.TryUnwrap(text, start, end, m, parse)).FirstOrDefault(r => r is not null);

    private static string? Unwrap(string text, int start, int end, string marker, MdStyle style, Func<string, LineRender?> parse)
    {
        if (TryUnwrapAny(text, start, end, marker, parse) is { } direct) return direct;
        if (parse(text) is not { } render) return null;
        // Part of a span: the style ends before the range and starts again after it ("**p**ogr**ubieniem**").
        if (UnwrapPart(text, start, end, marker, style, parse, render) is { } part) return part;
        // Every styled span that overlaps the range (the range may include the markers themselves), right to left
        // so the earlier positions stay valid.
        var spans = render.Styles.Where(s => s.Style.HasFlag(style) && s.Start < end + marker.Length && s.End > start - marker.Length)
            .OrderByDescending(s => s.Start).ToList();
        if (spans.Count == 0) return null;
        string result = text;
        foreach (var s in spans)
        {
            if (TryUnwrapAny(result, s.Start, s.End, marker, parse) is not { } next) return null;
            result = next;
        }
        return result;
    }

    /// <summary>
    /// Removes the style from [start, end) only, when that is a part of one styled span: the span is closed before
    /// the range and opened again after it (spaces at the edges stay outside the markers). Null when the range is
    /// the whole span (the markers just go) or the result would show anything else.
    /// </summary>
    private static string? UnwrapPart(string text, int start, int end, string marker, MdStyle style, Func<string, LineRender?> parse, LineRender render)
    {
        // Only the visible characters of the range count.
        while (start < end && (render.IsHidden(start) || char.IsWhiteSpace(text[start]))) start++;
        while (end > start && (render.IsHidden(end - 1) || char.IsWhiteSpace(text[end - 1]))) end--;
        if (end <= start) return null;
        var span = render.Styles.Where(s => s.Style.HasFlag(style) && s.Start <= start && s.End >= end)
            .OrderBy(s => s.End - s.Start).FirstOrDefault();
        if (span.Style == MdStyle.None) return null;
        // Punctuation left alone at an edge of the span goes with the range: it cannot keep the style by itself
        // ("**Ważna uwaga:**" without "uwaga" would be "**Ważna** uwaga**:**", and a ** between a letter and a colon
        // opens nothing), so "uwaga:" loses it and "Ważna" stays bold.
        bool OnlyPunctuation(int a, int b)
        {
            for (int i = a; i < b; i++)
                if (!render.IsHidden(i) && char.IsLetterOrDigit(text[i])) return false;
            return true;
        }
        if (end < span.End && OnlyPunctuation(end, span.End)) end = span.End;
        if (start > span.Start && OnlyPunctuation(span.Start, start)) start = span.Start;
        if (span.Start == start && span.End == end) return null;
        var open = render.Hidden.LastOrDefault(h => h.End == span.Start);
        if (open.Length == 0) return null;
        string m = new(text[open.Start], marker.Length); // "**" or "__"
        int close = start, reopen = end;
        while (close > span.Start && char.IsWhiteSpace(text[close - 1])) close--;
        while (reopen < span.End && char.IsWhiteSpace(text[reopen])) reopen++;
        if (close == span.Start && reopen == span.End) return null;
        string r = text;
        if (reopen == span.End)
        {
            if (span.End + m.Length > r.Length || r.Substring(span.End, m.Length) != m) return null;
            r = r.Remove(span.End, m.Length);
        }
        else r = r.Insert(reopen, m);
        if (close == span.Start)
        {
            if (span.Start < m.Length || r.Substring(span.Start - m.Length, m.Length) != m) return null;
            r = r.Remove(span.Start - m.Length, m.Length);
        }
        else r = r.Insert(close, m);

        // The same characters; the range (and the spaces at its edges) lose the style, nothing else changes.
        if (parse(r) is not { } after) return null;
        var (oldText, oldStyles) = InlineStyleEdit.Visible(text, render);
        var (newText, newStyles) = InlineStyleEdit.Visible(r, after);
        if (newText != oldText) return null;
        int Vis(int p) { int n = 0; for (int i = 0; i < p; i++) if (!render.IsHidden(i)) n++; return n; }
        int vc = Vis(close), vs = Vis(start), ve = Vis(end), vr = Vis(reopen);
        for (int i = 0; i < newStyles.Length; i++)
        {
            var without = oldStyles[i] & ~style;
            bool ok = i >= vs && i < ve ? newStyles[i] == without
                : i >= vc && i < vr ? newStyles[i] == without || newStyles[i] == oldStyles[i]
                : newStyles[i] == oldStyles[i];
            if (!ok) return null;
        }
        return r;
    }

    /// <summary>How a candidate line is checked: as a row of its table, or as an ordinary line.</summary>
    /// <summary>
    /// Writes the spans of one style as another (highlight ↔ bold ↔ italic) in the selection, or in the whole document
    /// without one; one undo step. Returns how many spans were converted and how many had to be left as they are.
    /// </summary>
    public static (int Converted, int Skipped) ConvertStyle(TextEditor editor, MarkdownView view, MdStyle from, MdStyle to)
    {
        var doc = editor.Document;
        if (editor.SelectionLength == 0 && view.CellSelectionPieces() is { Count: > 0 } cells)
            return ApplyToPieces(view, doc, cells, (text, s, e, parse) => (StyleConversion.Convert(text, from, to, s, e, parse, out int c, out int k), c, k));
        bool selection = editor.SelectionLength > 0;
        int selStart = selection ? editor.SelectionStart : 0, selEnd = selection ? editor.SelectionStart + editor.SelectionLength : doc.TextLength;
        int first = doc.GetLineByOffset(selStart).LineNumber, last = doc.GetLineByOffset(selEnd).LineNumber;
        int converted = 0, skipped = 0;
        var parsers = ParsersFor(view, doc, Enumerable.Range(first, last - first + 1));
        using (doc.RunUpdate())
        {
            for (int n = first; n <= last; n++)
            {
                var line = doc.GetLineByNumber(n);
                if (parsers[n] is null) continue;
                string text = doc.GetText(line);
                int start = Math.Max(0, selStart - line.Offset), end = Math.Min(text.Length, selEnd - line.Offset);
                if (end <= start && selection) continue;
                string result = StyleConversion.Convert(text, from, to, start, selection ? end : text.Length, parsers[n]!, out int c, out int s);
                converted += c;
                skipped += s;
                if (result != text) ReplaceDifference(doc, line.Offset, text, result);
            }
        }
        return (converted, skipped);
    }

    /// <summary>
    /// Removes all inline formatting (bold, italic, strikethrough, highlight, code, sub/superscript, links) from the
    /// selection, or from the spans at the caret; one undo step. Returns the spans cleared and those left as they are.
    /// </summary>
    public static (int Cleared, int Skipped) ClearFormatting(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        if (editor.SelectionLength == 0 && view.CellSelectionPieces() is { Count: > 0 } cells)
            return ApplyToPieces(view, doc, cells, (text, s, e, parse) => (StyleConversion.Clear(text, s, e, parse, out int c, out int k), c, k));
        int selStart = editor.SelectionLength > 0 ? editor.SelectionStart : editor.CaretOffset;
        int selEnd = editor.SelectionLength > 0 ? editor.SelectionStart + editor.SelectionLength : editor.CaretOffset;
        int first = doc.GetLineByOffset(selStart).LineNumber, last = doc.GetLineByOffset(selEnd).LineNumber;
        int cleared = 0, skipped = 0;
        var parsers = ParsersFor(view, doc, Enumerable.Range(first, last - first + 1));
        using (doc.RunUpdate())
        {
            for (int n = first; n <= last; n++)
            {
                var line = doc.GetLineByNumber(n);
                if (parsers[n] is null) continue;
                string text = doc.GetText(line);
                int start = Math.Clamp(selStart - line.Offset, 0, text.Length), end = Math.Clamp(selEnd - line.Offset, 0, text.Length);
                if (end <= start && selStart != selEnd) continue;
                string result = StyleConversion.Clear(text, start, end, parsers[n]!, out int c, out int s);
                cleared += c;
                skipped += s;
                if (result != text) ReplaceDifference(doc, line.Offset, text, result);
            }
        }
        return (cleared, skipped);
    }

    /// <summary>
    /// Runs a line change on each of the given pieces (selected table cells), right to left within a line so the
    /// columns of the others stay valid; one undo step. Returns the summed counts.
    /// </summary>
    private static (int, int) ApplyToPieces(MarkdownView view, TextDocument doc, List<(int Line, int Start, int End)> pieces,
        Func<string, int, int, Func<string, LineRender?>, (string Text, int Done, int Skipped)> change)
    {
        int done = 0, skipped = 0;
        var parsers = ParsersFor(view, doc, pieces.Select(p => p.Line).Distinct());
        using (doc.RunUpdate())
        {
            foreach (var group in pieces.GroupBy(p => p.Line))
            {
                var line = doc.GetLineByNumber(group.Key);
                string old = doc.GetText(line), text = old;
                if (parsers[group.Key] is not { } parse) continue;
                foreach (var p in group.OrderByDescending(p => p.Start))
                {
                    var (result, d, s) = change(text, p.Start, Math.Min(p.End, text.Length), parse);
                    text = result;
                    done += d;
                    skipped += s;
                }
                if (text != old) ReplaceDifference(doc, line.Offset, old, text);
            }
        }
        return (done, skipped);
    }

    // ---------------------------------------------------------------- lists

    private static List<string> AllLines(TextDocument doc) => doc.Lines.Select(l => doc.GetText(l)).ToList();

    /// <summary>Applies a list change: the new line, the renumbered items, the caret at the new item's text.</summary>
    private static void Apply(TextEditor editor, ListEdit.Change change, int? replaceFrom = null)
    {
        var doc = editor.Document;
        string nl = NewLines.At(doc, Math.Max(1, Math.Min(change.InsertAt, doc.LineCount)));
        using (doc.RunUpdate())
        {
            if (replaceFrom is int from)
            {
                // Enter inside an item: the rest of the line goes to the new item.
                var line = doc.GetLineByNumber(change.InsertAt);
                doc.Replace(from, line.EndOffset - from, nl + change.Text);
            }
            else if (change.InsertAt < doc.LineCount)
                doc.Insert(doc.GetLineByNumber(change.InsertAt + 1).Offset, change.Text + nl);
            else
                doc.Insert(doc.TextLength, nl + change.Text);
            foreach (var (index, text) in change.Renumbered)
            {
                var l = doc.GetLineByNumber(index + 1);
                ReplaceDifference(doc, l.Offset, doc.GetText(l), text);
            }
            var newLine = doc.GetLineByNumber(change.InsertAt + 1);
            editor.TextArea.ClearSelection();
            editor.CaretOffset = newLine.Offset + Math.Min(change.CaretColumn, newLine.Length);
        }
    }

    /// <summary>The caret's line is a Markdown list item (or a line of one), outside tables and code.</summary>
    public static bool InList(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        if (view.RenderFor(line).Kind != MdLineKind.Normal || view.Model.TableAtLine(line.LineNumber - 1) is not null) return false;
        if (ListEdit.Parse(doc.GetText(line)) is not null) return true;
        // A continuation line: look up a few lines for its item.
        var lines = new List<string>();
        for (int n = Math.Max(1, line.LineNumber - 50); n <= line.LineNumber; n++) lines.Add(doc.GetText(doc.GetLineByNumber(n)));
        return ListEdit.ItemStart(lines, lines.Count - 1) >= 0;
    }

    /// <summary>The caret is in an ordered list (one that <see cref="RenumberList"/> can number).</summary>
    public static bool InOrderedList(TextEditor editor, MarkdownView view)
    {
        if (!InList(editor, view)) return false;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        var lines = new List<string>();
        for (int n = Math.Max(1, line.LineNumber - 50); n <= line.LineNumber; n++) lines.Add(doc.GetText(doc.GetLineByNumber(n)));
        int start = ListEdit.ItemStart(lines, lines.Count - 1);
        return start >= 0 && ListEdit.Parse(lines[start]) is { Ordered: true };
    }

    /// <summary>Numbers the caret's ordered list 1…N, as one undo step; only the numbers change.</summary>
    public static bool RenumberList(TextEditor editor, MarkdownView view)
    {
        if (!InList(editor, view)) return false;
        var doc = editor.Document;
        int index = doc.GetLineByOffset(editor.CaretOffset).LineNumber - 1;
        if (ListEdit.RenumberList(AllLines(doc), index) is not { } changes) return false;
        using (doc.RunUpdate())
            foreach (var (i, text) in changes)
            {
                var l = doc.GetLineByNumber(i + 1);
                ReplaceDifference(doc, l.Offset, doc.GetText(l), text);
            }
        return true;
    }

    /// <summary>A new empty item before or after the caret's item; an ordered list is renumbered.</summary>
    public static bool InsertListItem(TextEditor editor, MarkdownView view, bool after)
    {
        if (!InList(editor, view)) return false;
        var doc = editor.Document;
        int index = doc.GetLineByOffset(editor.CaretOffset).LineNumber - 1;
        if (ListEdit.InsertItem(AllLines(doc), index, after) is not { } change) return false;
        Apply(editor, change);
        return true;
    }

    /// <summary>
    /// Enter on a list item's line: the rest of the line becomes the next item (renumbered); on an empty item the
    /// marker goes and the list ends. Shift+Enter: a new line inside the item, indented to its text.
    /// </summary>
    public static bool HandleListEnter(TextEditor editor, MarkdownView view, bool shift)
    {
        if (editor.SelectionLength > 0 || editor.IsReadOnly || view.IsCsv) return false;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        string text = doc.GetText(line);
        if (view.RenderFor(line).Kind != MdLineKind.Normal || view.Model.TableAtLine(line.LineNumber - 1) is not null) return false;
        if (ListEdit.Parse(text) is not { } item) return false;
        int col = editor.CaretOffset - line.Offset;
        if (col < item.ContentStart) return false;
        string nl = NewLines.At(doc, line.LineNumber);
        if (shift)
        {
            string indent = item.Prefix + new string(' ', item.ContentStart - item.Prefix.Length);
            doc.Insert(editor.CaretOffset, nl + indent);
            return true;
        }
        if (ListEdit.IsEmptyItem(text))
        {
            doc.Replace(line.Offset, line.Length, "");
            return true;
        }
        using (doc.RunUpdate())
        {
            // Enter inside bold, italic…: the markers are closed and reopened around the break.
            PrepareLineBreakInStyle(editor, view);
            line = doc.GetLineByOffset(editor.CaretOffset);
            int caretCol = editor.CaretOffset - line.Offset;
            if (ListEdit.SplitItem(AllLines(doc), line.LineNumber - 1, caretCol) is not { } change) return false;
            Apply(editor, change, editor.CaretOffset);
        }
        return true;
    }

    /// <summary>
    /// Line parsers for the given lines, taken from the model once (before a change): null for code lines, which are
    /// never restyled. Commands use these inside their update instead of the model.
    /// </summary>
    private static Dictionary<int, Func<string, LineRender?>?> ParsersFor(MarkdownView view, TextDocument doc, IEnumerable<int> lineNumbers)
    {
        var result = new Dictionary<int, Func<string, LineRender?>?>();
        foreach (int n in lineNumbers)
        {
            if (n < 1 || n > doc.LineCount || result.ContainsKey(n)) continue;
            result[n] = view.Model.GetLine(n - 1).Kind is MdLineKind.Code or MdLineKind.FenceDelimiter ? null : ParserFor(view, doc, n);
        }
        return result;
    }

    private static Func<string, LineRender?> ParserFor(MarkdownView view, TextDocument doc, int lineNumber)
    {
        if (view.IsCsv && view.Csv is null) return _ => new LineRender { Kind = MdLineKind.Normal };
        if (view.Csv is { } csv)
        {
            // A CSV row is checked as a CSV row; the other lines of a CSV file are plain text.
            bool header = view.Model.TableAtLine(lineNumber - 1)?.RowAtLine(lineNumber - 1)?.Kind == MdLineKind.TableHeader;
            return line => view.Model.TableAtLine(lineNumber - 1) is null ? new LineRender { Kind = MdLineKind.Normal }
                : CsvDocument.ParseLine(line, csv.Delimiter, header);
        }
        if (view.Model.TableAtLine(lineNumber - 1) is { } table && table.RowAtLine(lineNumber - 1) is { } row)
        {
            string Line(int index) => doc.GetText(doc.GetLineByNumber(index + 1));
            bool isHeader = lineNumber - 1 == table.FirstLine;
            return InlineStyleEdit.TableRowParser(Line(table.FirstLine), Line(table.FirstLine + 1), isHeader, row.Cells.Count);
        }
        return InlineStyleEdit.LineParser;
    }

    /// <summary>Replaces only the part of a line that changed (small undo step, caret and anchors kept).</summary>
    private static void ReplaceDifference(TextDocument doc, int lineOffset, string oldText, string newText)
    {
        int prefix = 0;
        while (prefix < oldText.Length && prefix < newText.Length && oldText[prefix] == newText[prefix]) prefix++;
        int suffix = 0;
        while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix && oldText[^(suffix + 1)] == newText[^(suffix + 1)]) suffix++;
        doc.Replace(lineOffset + prefix, oldText.Length - prefix - suffix, newText[prefix..(newText.Length - suffix)]);
    }

    /// <summary>
    /// The pieces of a selection to style (line number, start and end column): the selected part of each table
    /// cell, of each ordinary line after its heading/list/quote prefix; never pipes, prefixes or code blocks.
    /// </summary>
    private static List<(int Line, int Start, int End)> SelectedPieces(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        int selStart = editor.SelectionStart, selEnd = selStart + editor.SelectionLength;
        var firstLine = doc.GetLineByOffset(selStart);
        var lastLine = doc.GetLineByOffset(selEnd);
        var pieces = new List<(int, int, int)>();
        for (int n = firstLine.LineNumber; n <= lastLine.LineNumber; n++)
        {
            var line = doc.GetLineByNumber(n);
            string text = doc.GetText(line);
            void Add(int start, int end)
            {
                start = Math.Max(start, selStart - line.Offset);
                end = Math.Min(end, selEnd - line.Offset);
                // Spaces and hidden markers at the edges do not count (a selection of a lone "**" is nothing).
                var render = view.RenderFor(line);
                while (start < end && (char.IsWhiteSpace(text[start]) || render.IsHidden(start))) start++;
                while (end > start && (char.IsWhiteSpace(text[end - 1]) || render.IsHidden(end - 1))) end--;
                if (end > start) pieces.Add((n, start, end));
            }
            if (view.Model.TableAtLine(n - 1)?.RowAtLine(n - 1) is { } row)
            {
                if (row.Kind == MdLineKind.TableSeparator) continue;
                foreach (var cell in row.Cells)
                {
                    int cs = cell.ContentStart(text), ce = cell.ContentEnd(text);
                    if (ce > cs) Add(cs, ce);
                }
                continue;
            }
            if (view.RenderFor(line).Kind is MdLineKind.Code or MdLineKind.FenceDelimiter) continue;
            int prefix = System.Text.RegularExpressions.Regex.Match(text, @"^\s*(#{1,6}\s+|(>\s*)+|[-*+]\s+(\[[ xX]\]\s+)?|\d{1,9}[.)]\s+)*").Length;
            Add(prefix, text.Length);
        }
        return pieces;
    }

    private static (int Start, int End) WordAt(TextDocument doc, int offset)
    {
        var line = doc.GetLineByOffset(offset);
        string text = doc.GetText(line);
        int col = offset - line.Offset;
        int s = col, e = col;
        while (s > 0 && char.IsLetterOrDigit(text[s - 1])) s--;
        while (e < text.Length && char.IsLetterOrDigit(text[e])) e++;
        return (line.Offset + s, line.Offset + e);
    }

    /// <summary>
    /// Toggles the task box on the caret line: <c>[ ]</c> ↔ <c>[x]</c>; a list item gets a box,
    /// any other line becomes a task (<c>- [ ] </c>).
    /// </summary>
    public static void ToggleTask(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        if (view.ToggleTask(line.LineNumber)) return;
        string text = doc.GetText(line);
        var bullet = System.Text.RegularExpressions.Regex.Match(text, @"^(\s*(?:>\s*)*(?:[-*+]|\d{1,9}[.)])\s+)");
        if (bullet.Success) doc.Insert(line.Offset + bullet.Length, "[ ] ");
        else
        {
            int indent = text.Length - text.TrimStart().Length;
            doc.Insert(line.Offset + indent, "- [ ] ");
        }
    }

    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico"];

    public static bool IsImageFile(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// <c>![name](path)</c> for an image file: the path is relative to the Markdown file's folder (with forward
    /// slashes, so it works on GitHub too) or absolute when the file has no folder or is on another drive.
    /// Paths with spaces or parentheses are written in angle brackets.
    /// </summary>
    public static string ImageMarkdown(string? markdownDirectory, string imagePath)
    {
        string full = Path.GetFullPath(imagePath);
        string target = full;
        if (markdownDirectory is { Length: > 0 }
            && string.Equals(Path.GetPathRoot(full), Path.GetPathRoot(Path.GetFullPath(markdownDirectory)), StringComparison.OrdinalIgnoreCase))
            target = Path.GetRelativePath(markdownDirectory, full);
        // A link destination is a URL: "#" starts a fragment, "?" a query, "%xx" is decoded ("C# notes.png" named "C"
        // on GitHub and in exported HTML, "100%25.png" named "100%.png", in the editor's preview too).
        target = target.Replace('\\', '/').Replace("%", "%25").Replace("#", "%23").Replace("?", "%3F");
        if (target.IndexOfAny([' ', '(', ')', '<', '>']) >= 0) target = "<" + target + ">";
        string alt = Path.GetFileNameWithoutExtension(full).Replace('[', '(').Replace(']', ')');
        return $"![{alt}]({target})";
    }

    /// <summary>
    /// The path of a file as seen from a document's folder: relative with forward slashes (works on the web and on
    /// GitHub), or absolute when the document has no folder or the file is on another drive.
    /// </summary>
    private static (string Path, bool Relative) PathFrom(string? directory, string file)
    {
        string full = Path.GetFullPath(file);
        if (directory is { Length: > 0 }
            && string.Equals(Path.GetPathRoot(full), Path.GetPathRoot(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase))
            return (Path.GetRelativePath(directory, full).Replace('\\', '/'), true);
        return (full, false);
    }

    /// <summary><c>&lt;img src="path" alt="name"&gt;</c> for an HTML document: the path relative to its folder, as a URL.</summary>
    public static string ImageHtml(string? directory, string imagePath)
    {
        var (path, relative) = PathFrom(directory, imagePath);
        string src = relative
            ? string.Join("/", path.Split('/').Select(Uri.EscapeDataString))
            : new Uri(path).AbsoluteUri;
        string alt = Path.GetFileNameWithoutExtension(imagePath);
        return $"<img src=\"{System.Net.WebUtility.HtmlEncode(src)}\" alt=\"{System.Net.WebUtility.HtmlEncode(alt)}\">";
    }

    /// <summary>A file dropped into plain text or source code: its path from the document's folder.</summary>
    public static string FilePath(string? directory, string file)
    {
        var (path, relative) = PathFrom(directory, file);
        return relative ? path : Path.GetFullPath(file);
    }

    /// <summary>How a dropped image is written: Markdown, HTML, or its path (plain text and source code).</summary>
    public enum ImageReference { Markdown, Html, Path }

    /// <summary>Whether images dropped into a document of this name are written as HTML.</summary>
    public static bool IsHtmlFile(string? path) => Path.GetExtension(path)?.ToLowerInvariant() is ".html" or ".htm" or ".xhtml";

    /// <summary>Inserts image references at <paramref name="offset"/>, one per line when there are several.</summary>
    public static void InsertImages(TextEditor editor, string? markdownDirectory, IReadOnlyList<string> images, int offset,
        ImageReference kind = ImageReference.Markdown)
    {
        if (images.Count == 0) return;
        var doc = editor.Document;
        offset = Math.Clamp(offset, 0, doc.TextLength);
        string newLine = NewLines.At(doc, 1);
        string text = string.Join(newLine, images.Select(i => kind switch
        {
            ImageReference.Html => ImageHtml(markdownDirectory, i),
            ImageReference.Path => FilePath(markdownDirectory, i),
            _ => ImageMarkdown(markdownDirectory, i),
        }));
        doc.Insert(offset, text);
        editor.CaretOffset = offset + text.Length;
    }

    /// <summary>Sets the heading level of the caret line (0 removes it).</summary>
    public static void SetHeading(TextEditor editor, int level)
    {
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        string text = doc.GetText(line);
        // The marker as the display reads it (up to three spaces, 1–6 "#", a space or the line end): the "#" of
        // "#hashtag" is text and stays, and " ## Title" is a heading already (it got a second marker).
        var marker = System.Text.RegularExpressions.Regex.Match(text, @"^ {0,3}#{1,6}(?:[ \t]+|$)");
        int remove = marker.Length;
        string prefix = level > 0 ? new string('#', level) + " " : "";
        // A setext heading (the line above "===" or "---"): its underline goes, so that one marking stays.
        using (doc.RunUpdate())
        {
            if (!marker.Success && text.Trim().Length > 0 && line.NextLine is { } next
                && System.Text.RegularExpressions.Regex.IsMatch(doc.GetText(next), @"^ {0,3}(=+|-{2,})[ \t]*$"))
                doc.Remove(line.EndOffset, next.EndOffset - line.EndOffset);
            doc.Replace(line.Offset, remove, prefix);
        }
    }

    /// <summary>
    /// A new table on lines of its own, with a blank line between it and the text around it: in the middle of a
    /// line the text before and after the caret become paragraphs of their own (before, the rest of the line was
    /// joined to the table's last row). In a table the new table goes after it: a table cannot hold a table, and
    /// inserted in a row it split the row. The caret goes into the first header cell.
    /// </summary>
    public static void InsertTable(TextEditor editor, int columns, int rows, string headerPrefix, MarkdownView? view = null)
    {
        var doc = editor.Document;
        int offset = editor.CaretOffset;
        var line = doc.GetLineByOffset(offset);
        if (view?.Model.TableAtLine(line.LineNumber - 1) is { } inTable)
        {
            line = doc.GetLineByNumber(inTable.LastLine + 1);
            offset = line.EndOffset;
        }
        string nl = NewLines.At(doc, line.LineNumber);
        string table = TableEditor.NewTable(columns, rows, nl, headerPrefix);
        bool before = !string.IsNullOrWhiteSpace(doc.GetText(line.Offset, offset - line.Offset));
        bool after = !string.IsNullOrWhiteSpace(doc.GetText(offset, line.EndOffset - offset));
        string prefix = before ? nl + nl
            : line.PreviousLine is { } previous && !string.IsNullOrWhiteSpace(doc.GetText(previous)) ? nl : "";
        string suffix = after ? nl + nl
            : line.NextLine is { } next && !string.IsNullOrWhiteSpace(doc.GetText(next)) ? nl
            : line.DelimiterLength == 0 ? nl : "";
        doc.Insert(offset, prefix + table + suffix);
        editor.TextArea.ClearSelection();
        editor.CaretOffset = offset + prefix.Length + 2;
    }

    private const string MarkerChars = "*_~=`^<";

    /// <summary>
    /// Pastes <paramref name="text"/> (line ends already the document's) so that it shows as pasted and no marker
    /// of the line or of the text turns into text. Pasted as it was, "x " at the end of "**ab**" gave "**abx **" and
    /// ":" before a letter "**ab:**c"; "*x*" inside "**abcd**" broke the bold. Over a selection, the selection is
    /// deleted as by Delete (whole spans with their markers, the markers of partly selected ones kept). Then:
    /// - in a style, pasted markup or a line break closes the style before it and opens it again after it
    ///   ("**ab|cd**" → "**ab**" + "*x*" + "**cd**"), so the pasted text keeps its own formatting;
    /// - next to hidden markers the text goes where, in that run of markers, the line shows what it should
    ///   (" x" at "**|ab**" goes before the "**");
    /// - otherwise a marker left showing is moved over a space or dropped (<see cref="RepairMarkers"/>).
    /// Code blocks and code spans get the text as it is. One undo step.
    /// </summary>
    public static void PasteText(TextEditor editor, MarkdownView view, string text, string newLine)
    {
        var doc = editor.Document;
        doc.UndoStack.StartUndoGroup();
        try
        {
            if (editor.SelectionLength > 0 && editor.TextArea.Selection is not RectangleSelection)
            {
                int s = editor.SelectionStart;
                if (SelectionShowsNothing(editor, view))
                {
                    // Only hidden markers selected: pasted where the selection starts, the markers kept.
                    editor.TextArea.ClearSelection();
                    editor.CaretOffset = s;
                }
                else if (!DeleteSelectionKeepingMarkers(editor, view))
                {
                    doc.Remove(s, editor.SelectionLength);
                    editor.TextArea.ClearSelection();
                    editor.CaretOffset = s;
                }
                editor.TextArea.ClearSelection();
            }
            PasteAtCaret(editor, view, text, newLine);
        }
        finally { doc.UndoStack.EndUndoGroup(); }
    }

    /// <summary>
    /// Text dragged within the document and dropped at <paramref name="dropOffset"/>: moved (copied when
    /// <paramref name="copy"/>) as Cut and Paste would move it, as one undo step. AvaloniaEdit's own drop moved the
    /// raw selection, and a mouse selection easily takes in a hidden "**" without its partner, which then showed in
    /// both places. Nothing happens when the text is dropped onto itself. The dropped text ends up selected.
    /// </summary>
    public static void MoveSelection(TextEditor editor, MarkdownView view, int dropOffset, bool copy)
    {
        var doc = editor.Document;
        int a = editor.SelectionStart, b = a + editor.SelectionLength;
        if (editor.SelectionLength == 0 || !copy && dropOffset >= a && dropOffset <= b) return;
        string newLine = NewLines.At(doc, doc.GetLineByOffset(dropOffset).LineNumber);
        string text = TextUtilities.NormalizeNewLines(BalancedSelectionText(editor, view) ?? editor.SelectedText, newLine);
        var anchor = doc.CreateAnchor(dropOffset);
        anchor.SurviveDeletion = true;
        doc.UndoStack.StartUndoGroup();
        try
        {
            if (!copy && !DeleteSelectionKeepingMarkers(editor, view)) doc.Remove(a, b - a);
            editor.TextArea.ClearSelection();
            int start = anchor.Offset;
            editor.CaretOffset = start;
            PasteAtCaret(editor, view, text, newLine);
            int end = editor.CaretOffset;
            if (end > start) editor.Select(start, end - start);
        }
        finally { doc.UndoStack.EndUndoGroup(); }
    }

    private static void PasteAtCaret(TextEditor editor, MarkdownView view, string text, string newLine)
    {
        var doc = editor.Document;
        int caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        int col = caret - line.Offset;
        string lineText = doc.GetText(line);
        string[] parts = text.Split(newLine);
        bool single = parts.Length == 1;
        var kind = view.RenderFor(line).Kind;
        bool tableRow = view.Model.TableAtLine(line.LineNumber - 1) is not null;
        var parse = single ? ParserFor(view, doc, line.LineNumber) : InlineStyleEdit.LineParser;
        void Plain()
        {
            doc.Insert(line.Offset + col, text);
            editor.CaretOffset = line.Offset + col + text.Length;
        }
        if (kind is not (MdLineKind.Normal or MdLineKind.Heading) && !(tableRow && single) || parse(lineText) is not { } render
            || render.Styles.Any(s => s.Style.HasFlag(MdStyle.Code) && s.Start <= col && col <= s.End))
        {
            Plain();
            return;
        }
        // Inside a style: closed before the pasted markup or line break and opened after it.
        if ((!single || parts.Any(p => p.IndexOfAny(MarkerChars.ToCharArray()) >= 0)) && SplitStylesAt(lineText, col, parse) is { } split)
        {
            ReplaceDifference(doc, line.Offset, lineText, split.Text);
            (lineText, col) = (split.Text, split.Col);
            if (parse(lineText) is not { } again) { Plain(); return; }
            render = again;
        }
        string shown = InlineStyleEdit.Visible(lineText, render).Text;
        int v = 0;
        for (int i = 0; i < col; i++) if (!render.IsHidden(i)) v++;
        string first = parts[0], last = parts[^1];
        string firstShown = InlineShown(first), lastShown = single ? firstShown : InlineShown(last);
        string expFirst = shown[..v] + firstShown + (single ? shown[v..] : "");
        string expLast = lastShown + shown[v..];
        bool Shows(string candidate, string expected, Func<string, LineRender?> p) =>
            p(candidate) is { } r && InlineStyleEdit.Visible(candidate, r).Text == expected;
        bool Fits(int p) => single
            ? Shows(lineText[..p] + first + lineText[p..], expFirst, parse)
            : Shows(lineText[..p] + first, expFirst, parse) && Shows(last + lineText[p..], expLast, parse);
        int rs = col, re = col;
        while (rs > 0 && render.IsHidden(rs - 1)) rs--;
        while (re < lineText.Length && render.IsHidden(re)) re++;
        // Of the places that work, the one that needs the fewest markers once touching spans are joined: "**bo**"
        // pasted before "**ld**" goes before its "**" ("**bold**"), not after it ("****bo**ld**", which other
        // Markdown readers show with stars).
        int at = col;
        bool fits = false;
        int best = int.MaxValue;
        foreach (int p in new[] { col }.Concat(Enumerable.Range(rs, re - rs + 1)))
        {
            if (!Fits(p)) continue;
            int length = single ? MergedSpans(lineText[..p] + first + lineText[p..], parse).Length
                : MergedSpans(lineText[..p] + first, parse).Length + MergedSpans(last + lineText[p..], parse).Length;
            if (length < best) (at, best, fits) = (p, length, true);
        }
        doc.Insert(line.Offset + at, text);
        int endLine = line.LineNumber + parts.Length - 1;
        editor.CaretOffset = line.Offset + at + text.Length;
        if (!fits)
        {
            // A marker left showing: moved over a space, or the style dropped (the text stays).
            var firstLine = doc.GetLineByNumber(line.LineNumber);
            string now = doc.GetText(firstLine);
            if ((EscapeRevealed(now, expFirst, parse) ?? RepairMarkers(now, expFirst, parse)) is { } repaired && repaired != now)
            {
                ReplaceDifference(doc, firstLine.Offset, now, repaired);
                if (single) editor.CaretOffset = firstLine.Offset + CaretAtVisible(repaired, parse, v + firstShown.Length);
            }
            if (!single)
            {
                var lastLine = doc.GetLineByNumber(endLine);
                now = doc.GetText(lastLine);
                if ((EscapeRevealed(now, expLast, parse) ?? RepairMarkers(now, expLast, parse)) is { } repairedLast && repairedLast != now)
                    ReplaceDifference(doc, lastLine.Offset, now, repairedLast);
                lastLine = doc.GetLineByNumber(endLine);
                editor.CaretOffset = lastLine.Offset + CaretAtVisible(doc.GetText(lastLine), parse, lastShown.Length);
            }
        }
        // "**ab****x**" → "**abx**".
        MergeAdjacentSpans(doc, view, endLine, parse);
        if (!single) MergeAdjacentSpans(doc, view, line.LineNumber, parse);
    }

    /// <summary>
    /// The line with the inline styles open at <paramref name="col"/> closed there and opened again
    /// ("**ab|cd**" → "**ab**|**cd**"), and the column between them; spaces at the column stay outside the markers
    /// ("**ab |cd**" → "**ab** |**cd**"). Null when no style is open there (at a span's edge too), inside a link, or
    /// when the line would then show anything else.
    /// </summary>
    private static (string Text, int Col)? SplitStylesAt(string text, int col, Func<string, LineRender?> parse)
    {
        if (parse(text) is not { } render) return null;
        if (col < text.Length && render.IsHidden(col) || col > 0 && render.IsHidden(col - 1)) return null;
        int headingStart = HeadingPrefix(render, text) is { } hp ? hp.End : -1;
        var open = render.Styles.Where(s => s.Start < col && col < s.End && s.Start != headingStart).ToList();
        if (open.Any(s => (s.Style & (MdStyle.Link | MdStyle.Code)) != 0)) return null;
        var spans = open.Where(s => (s.Style & MergeableStyles) != 0).OrderBy(s => s.Start).ThenByDescending(s => s.End).ToList();
        if (spans.Count == 0) return null;
        int left = col, right = col;
        while (left > 0 && text[left - 1] == ' ') left--;
        while (right < text.Length && text[right] == ' ') right++;
        if (spans.Any(s => left <= s.Start || right >= s.End)) return null;
        var markers = new List<string>();
        foreach (var s in spans)
        {
            var o = render.Hidden.LastOrDefault(h => h.End == s.Start);
            if (o.Length == 0) return null;
            char c = text[o.Start];
            string? marker = (s.Style & MergeableStyles) switch
            {
                MdStyle.Bold => new string(c, 2),
                MdStyle.Italic => c.ToString(),
                MdStyle.Bold | MdStyle.Italic => new string(c, 3),
                MdStyle.Strike => "~~",
                MdStyle.Highlight => "==",
                _ => null,
            };
            if (marker is null) return null;
            markers.Add(marker);
        }
        string closing = string.Concat(Enumerable.Reverse(markers)), opening = string.Concat(markers);
        string result = text[..left] + closing + text[left..right] + opening + text[right..];
        if (parse(result) is not { } after) return null;
        var (oldText, oldStyles) = InlineStyleEdit.Visible(text, render);
        var (newText, newStyles) = InlineStyleEdit.Visible(result, after);
        if (newText != oldText) return null;
        for (int i = 0; i < newText.Length; i++)
            if (!char.IsWhiteSpace(newText[i]) && newStyles[i] != oldStyles[i]) return null;
        return (result, col + closing.Length);
    }

    /// <summary>Applies table edits in one undo step, bottom-up so earlier positions stay valid.</summary>
    public static void Apply(TextDocument doc, IReadOnlyList<TableEdit> edits)
    {
        if (edits.Count == 0) return;
        using (doc.RunUpdate())
        {
            foreach (var e in edits.OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
            {
                var line = doc.GetLineByNumber(e.Line + 1);
                string nl = line.DelimiterLength > 0
                    ? doc.GetText(line.EndOffset, line.DelimiterLength)
                    : NewLines.At(doc, line.LineNumber);
                switch (e.Kind)
                {
                    case TableEditKind.Replace:
                        doc.Replace(line.Offset + e.Column, e.Length, e.Text);
                        break;
                    case TableEditKind.InsertLineAfter:
                        doc.Insert(line.EndOffset, nl + e.Text);
                        break;
                    case TableEditKind.InsertLineBefore:
                        doc.Insert(line.Offset, e.Text + nl);
                        break;
                    case TableEditKind.DeleteLine:
                        if (line.DelimiterLength > 0) doc.Remove(line.Offset, line.TotalLength);
                        else if (line.PreviousLine is { } prev) doc.Remove(prev.EndOffset, line.EndOffset - prev.EndOffset);
                        else doc.Remove(line.Offset, line.Length);
                        break;
                }
            }
        }
    }

    /// <summary>Context for table commands at the caret, or null when the caret is not in a table.</summary>
    public static (MarkdownTable Table, int Row, int Column)? TableAtCaret(TextEditor editor, MarkdownView view)
    {
        var line = editor.Document.GetLineByOffset(editor.CaretOffset);
        var table = view.Model.TableAtLine(line.LineNumber - 1);
        if (table is null) return null;
        int row = line.LineNumber - 1 - table.FirstLine;
        int col = TableEditor.CellIndexAt(table.Rows[row], editor.CaretOffset - line.Offset);
        return (table, row, col);
    }

    public static bool RunTableCommand(TextEditor editor, MarkdownView view, TableCommand command)
    {
        if (TableAtCaret(editor, view) is not var (table, row, col)) return false;
        var doc = editor.Document;
        if (table.Syntax == TableSyntax.Csv) return RunCsvTableCommand(editor, view, table, row, col, command);
        if (command == TableCommand.DeleteTable || (command == TableCommand.DeleteColumn && table.ColumnCount == 1))
        {
            if (editor.IsReadOnly) return false;
            var first = doc.GetLineByNumber(table.FirstLine + 1);
            var last = doc.GetLineByNumber(table.Rows[^1].LineIndex + 1);
            int start = first.Offset;
            doc.Remove(start, last.Offset + last.TotalLength - start);
            editor.TextArea.ClearSelection();
            editor.CaretOffset = start;
            editor.TextArea.Caret.BringCaretToView();
            return true;
        }

        var src = view.Source;
        int caretLine = editor.TextArea.Caret.Line;
        int caretCol = editor.TextArea.Caret.Column;
        IReadOnlyList<TableEdit> edits = command switch
        {
            TableCommand.InsertRowAbove => TableEditor.InsertRow(table, src, row, below: false),
            TableCommand.Split => TableEditor.Split(table, src, row),
            TableCommand.InsertRowBelow => TableEditor.InsertRow(table, src, row, below: true),
            TableCommand.InsertColumnLeft => TableEditor.InsertColumn(table, src, col, right: false),
            TableCommand.InsertColumnRight => TableEditor.InsertColumn(table, src, col, right: true),
            TableCommand.DeleteRow => TableEditor.DeleteRow(table, row),
            TableCommand.DeleteColumn => TableEditor.DeleteColumn(table, col),
            TableCommand.MoveRowUp => TableEditor.MoveRow(table, src, row, down: false),
            TableCommand.MoveRowDown => TableEditor.MoveRow(table, src, row, down: true),
            TableCommand.MoveColumnLeft => TableEditor.MoveColumn(table, src, col, right: false),
            TableCommand.MoveColumnRight => TableEditor.MoveColumn(table, src, col, right: true),
            TableCommand.FormatInSource => TableEditor.FormatInSource(table, src, view.Model),
            _ => [],
        };
        if (edits.Count == 0) return true;
        Apply(doc, edits);

        // Keep the caret in a sensible place.
        int targetLine = command switch
        {
            TableCommand.InsertRowBelow => row <= 1 ? table.FirstLine + 3 : caretLine + 1,
            TableCommand.InsertRowAbove => row <= 1 ? table.FirstLine + 3 : caretLine,
            TableCommand.MoveRowUp => caretLine - 1,
            TableCommand.Split => row >= 2 ? caretLine + 3 : caretLine,
            TableCommand.MoveRowDown => caretLine + 1,
            TableCommand.DeleteRow => Math.Min(caretLine, doc.LineCount),
            _ => caretLine,
        };
        targetLine = Math.Clamp(targetLine, 1, doc.LineCount);
        var newTable = view.Model.TableAtLine(targetLine - 1);
        int newCol = command switch
        {
            TableCommand.InsertColumnRight or TableCommand.MoveColumnRight => col + 1,
            TableCommand.MoveColumnLeft => Math.Max(0, col - 1),
            TableCommand.InsertRowAbove or TableCommand.InsertRowBelow => 0,
            _ => col,
        };
        if (newTable?.RowAtLine(targetLine - 1) is { } newRow && newRow.Cells.Count > 0)
        {
            var cell = newRow.Cells[Math.Min(newCol, newRow.Cells.Count - 1)];
            var dl = doc.GetLineByNumber(targetLine);
            string text = doc.GetText(dl);
            int end = cell.ContentEnd(text), start = cell.ContentStart(text);
            editor.CaretOffset = dl.Offset + (start < end ? end : Math.Min(cell.Start + 1, cell.End));
        }
        else
        {
            editor.TextArea.Caret.Position = new TextViewPosition(targetLine, Math.Min(caretCol, doc.GetLineByNumber(targetLine).Length + 1));
        }
        return true;
    }

    /// <summary>
    /// The table commands for a CSV file (<see cref="CsvEdit"/>): rows and columns inserted, deleted and moved. The whole
    /// file is the table, so Delete table, Split table and Format table do not apply (and the last column stays).
    /// </summary>
    private static bool RunCsvTableCommand(TextEditor editor, MarkdownView view, MarkdownTable table, int row, int col, TableCommand command)
    {
        var src = view.Source;
        var doc = editor.Document;
        IReadOnlyList<TableEdit> edits = command switch
        {
            TableCommand.InsertRowAbove => CsvEdit.InsertRow(table, row, below: false),
            TableCommand.InsertRowBelow => CsvEdit.InsertRow(table, row, below: true),
            TableCommand.InsertColumnLeft => CsvEdit.InsertColumn(table, src, col, right: false),
            TableCommand.InsertColumnRight => CsvEdit.InsertColumn(table, src, col, right: true),
            TableCommand.DeleteRow => table.Rows.Count > 1 ? CsvEdit.DeleteRows(table, [table.Rows[row].LineIndex]) : [],
            TableCommand.DeleteColumn => CsvEdit.DeleteColumns(table, src, col, col),
            TableCommand.MoveRowUp => CsvEdit.MoveRow(table, src, row, -1),
            TableCommand.MoveRowDown => CsvEdit.MoveRow(table, src, row, 1),
            TableCommand.MoveColumnLeft => CsvEdit.MoveColumn(table, src, col, -1),
            TableCommand.MoveColumnRight => CsvEdit.MoveColumn(table, src, col, 1),
            _ => [],
        };
        if (edits.Count == 0) return command is not (TableCommand.DeleteTable or TableCommand.Split or TableCommand.FormatInSource);
        int line = table.Rows[row].LineIndex + 1;
        Apply(doc, edits);
        int targetLine = command switch
        {
            TableCommand.InsertRowBelow or TableCommand.MoveRowDown => line + 1,
            TableCommand.MoveRowUp => line - 1,
            _ => line,
        };
        targetLine = Math.Clamp(targetLine, 1, doc.LineCount);
        int newCol = command switch
        {
            TableCommand.InsertColumnRight or TableCommand.MoveColumnRight => col + 1,
            TableCommand.MoveColumnLeft => Math.Max(0, col - 1),
            TableCommand.InsertRowAbove or TableCommand.InsertRowBelow => 0,
            TableCommand.DeleteColumn => Math.Max(0, col - 1),
            _ => col,
        };
        if (view.Model.TableAtLine(targetLine - 1)?.RowAtLine(targetLine - 1) is { Cells.Count: > 0 } newRow)
        {
            var cell = newRow.Cells[Math.Min(newCol, newRow.Cells.Count - 1)];
            editor.TextArea.ClearSelection();
            editor.CaretOffset = doc.GetLineByNumber(targetLine).Offset + cell.Start;
        }
        return true;
    }

    /// <summary>Tab / Shift+Tab inside a table moves between cells; Tab in the last cell adds a row.</summary>
    public static bool HandleTab(TextEditor editor, MarkdownView view, bool backwards)
    {
        if (editor.SelectionLength > 0 && editor.TextArea.Selection.IsMultiline) return false;
        if (TableAtCaret(editor, view) is not var (table, _, _)) return editor.SelectionLength == 0 && IndentListItem(editor, view, backwards);
        var line = editor.Document.GetLineByOffset(editor.CaretOffset);
        var target = TableEditor.AdjacentCell(table, view.Source, line.LineNumber - 1, editor.CaretOffset - line.Offset, !backwards);
        if (target is null)
        {
            if (backwards) return true;
            Apply(editor.Document, table.Syntax == TableSyntax.Csv ? CsvEdit.InsertRow(table, table.Rows.Count - 1, below: true)
                : TableEditor.InsertRow(table, view.Source, table.Rows.Count - 1, below: true));
            var newLine = editor.Document.GetLineByNumber(table.LastLine + 2);
            var row = view.Model.TableAtLine(newLine.LineNumber - 1)?.RowAtLine(newLine.LineNumber - 1);
            editor.CaretOffset = newLine.Offset + (row is { Cells.Count: > 0 } ? row.Cells[0].Start + (table.Syntax == TableSyntax.Csv ? 0 : 1) : 0);
            return true;
        }
        var dl = editor.Document.GetLineByNumber(target.Value.Line + 1);
        editor.SelectionLength = 0;
        editor.CaretOffset = dl.Offset + target.Value.Column;
        return true;
    }

    /// <summary>
    /// Tab right after a list marker ("- |", "1. |", "- [ ] |"): the item goes one level deeper, under the item
    /// above it (indented to that item's text, as Markdown nests lists), with its own continuation lines and nested
    /// items. Shift+Tab there takes it one level up. False elsewhere (Tab types as usual), for the first item of a
    /// list (it has nothing to nest under) and for items in quotes.
    /// </summary>
    public static bool IndentListItem(TextEditor editor, MarkdownView view, bool outdent)
    {
        if (view.IsCsv) return false;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        if (view.RenderFor(line).Kind is not (MdLineKind.Normal or MdLineKind.Heading)) return false;
        string text = doc.GetText(line);
        if (ListEdit.Parse(text) is not { } item || item.Prefix.Any(c => c is not (' ' or '\t'))) return false;
        if (editor.CaretOffset - line.Offset != item.ContentStart) return false;
        var lines = AllLines(doc);
        int index = line.LineNumber - 1;
        int newIndent;
        if (!outdent)
        {
            // The item above at the same level: this one goes under its text.
            int above = -1;
            for (int i = index - 1; i >= 0; i--)
            {
                if (lines[i].Trim().Length == 0) continue;
                if (ListEdit.Parse(lines[i]) is not { } other) { if (IndentOf(lines[i]) <= item.Indent) break; continue; }
                if (other.Indent < item.Indent) break;
                if (other.Indent == item.Indent) { above = i; break; }
            }
            if (above < 0) return false;
            var parent = ListEdit.Parse(lines[above])!;
            newIndent = parent.Indent + parent.Marker.Length + parent.Space.Length;
        }
        else
        {
            if (item.Indent == 0) return false;
            // The nearest item above with less indentation: this one goes to its level.
            newIndent = 0;
            for (int i = index - 1; i >= 0; i--)
                if (ListEdit.Parse(lines[i]) is { } other && other.Indent < item.Indent) { newIndent = other.Indent; break; }
        }
        int delta = newIndent - item.Indent;
        int last = ListEdit.ItemEnd(lines, index);
        int caretInLine = editor.CaretOffset - line.Offset + delta;
        using (doc.RunUpdate())
            for (int n = last; n >= index; n--)
            {
                var l = doc.GetLineByNumber(n + 1);
                string t = doc.GetText(l);
                if (t.Trim().Length == 0) continue;
                if (delta > 0) doc.Insert(l.Offset, new string(' ', delta));
                else
                {
                    int remove = 0;
                    while (remove < -delta && remove < t.Length && t[remove] == ' ') remove++;
                    if (remove > 0) doc.Remove(l.Offset, remove);
                }
            }
        editor.CaretOffset = doc.GetLineByNumber(index + 1).Offset + caretInLine;
        return true;
    }

    private static int IndentOf(string line)
    {
        int n = 0;
        while (n < line.Length && line[n] == ' ') n++;
        return n;
    }

    /// <summary>
    /// Left/Right that treat hidden markup as non-existent: one key press always moves over one
    /// visible character. Returns false to let the editor handle the key.
    /// </summary>
    public static bool HandleHorizontalMove(TextEditor editor, MarkdownView view, bool right, bool extend)
    {
        var area = editor.TextArea;
        var doc = editor.Document;
        if (!extend && editor.SelectionLength > 0) return false;
        int caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        var render = view.RenderFor(line);
        if (render.Hidden.Count == 0) return false;
        int col = caret - line.Offset;

        int target = col;
        // Only markers between the caret and the line's edge: go to the edge first, then the default move
        // goes on to the next line (otherwise the first press only steps over the markers and seems to do nothing).
        bool ToEdge(int edge)
        {
            if (edge == col) return false;
            int edgeOffset = line.Offset + edge;
            if (extend)
            {
                var anchor = area.Selection.IsEmpty ? caret : (area.Selection.SurroundingSegment.Offset == caret
                    ? area.Selection.SurroundingSegment.EndOffset : area.Selection.SurroundingSegment.Offset);
                area.Caret.Offset = edgeOffset;
                area.Selection = Selection.Create(area, anchor, edgeOffset);
            }
            else area.Caret.Offset = edgeOffset;
            return false;
        }
        if (right)
        {
            target = SkipHiddenForward(render, target);
            if (target >= line.Length) return ToEdge(line.Length);
            target += char.IsHighSurrogate(doc.GetCharAt(line.Offset + target)) && target + 1 < line.Length ? 2 : 1;
        }
        else
        {
            target = SkipHiddenBackward(render, target);
            if (target <= 0) return ToEdge(0);
            target -= target >= 2 && char.IsLowSurrogate(doc.GetCharAt(line.Offset + target - 1)) ? 2 : 1;
        }

        int newOffset = line.Offset + target;
        if (extend)
        {
            var anchor = area.Selection.IsEmpty ? caret : (area.Selection.SurroundingSegment.Offset == caret
                ? area.Selection.SurroundingSegment.EndOffset : area.Selection.SurroundingSegment.Offset);
            area.Caret.Offset = newOffset;
            area.Selection = Selection.Create(area, anchor, newOffset);
        }
        else
        {
            area.Caret.Offset = newOffset;
        }
        area.Caret.BringCaretToView();
        return true;
    }

    private static int SkipHiddenForward(LineRender render, int col)
    {
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (var h in render.Hidden)
                if (h.Start == col) { col = h.End; moved = true; }
        }
        return col;
    }

    private static int SkipHiddenBackward(LineRender render, int col)
    {
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (var h in render.Hidden)
                if (h.End == col) { col = h.Start; moved = true; }
        }
        return col;
    }

    /// <summary>The hidden "## " of a heading (after optional indentation), or null.</summary>
    private static HiddenRange? HeadingPrefix(LineRender render, string text)
    {
        if (render.Kind != MdLineKind.Heading) return null;
        int ws = 0;
        while (ws < text.Length && char.IsWhiteSpace(text[ws])) ws++;
        if (ws >= text.Length || text[ws] != '#') return null;
        var h = render.Hidden.FirstOrDefault(h => h.Start == ws);
        return h.Length > 0 ? h : null;
    }

    /// <summary>
    /// An image drawn as its preview, or a character reference shown as its character, is one unit, as it looks (its
    /// text is hidden): Backspace after it or Delete before it, with or without Ctrl, removes all of it
    /// (<c>![alt](path)</c>, <c>&amp;copy;</c>). A caret inside it (between the hidden text and the drawn character,
    /// the same place on the screen) counts as before it.
    /// </summary>
    private static bool DeleteImage(TextEditor editor, MarkdownView view, bool backwards)
    {
        var line = editor.Document.GetLineByOffset(editor.CaretOffset);
        var units = view.Units(line);
        if (units.Count == 0) return false;
        int col = editor.CaretOffset - line.Offset;
        foreach (var (start, end) in units)
            if (col > start && col < end) { editor.CaretOffset = line.Offset + (col = start); break; }
        foreach (var (start, end) in units)
            if ((backwards ? end : start) == col)
            {
                editor.Document.Remove(line.Offset + start, end - start);
                return true;
            }
        return false;
    }

    /// <summary>
    /// Backspace/Delete next to hidden markup deletes the visible neighbour instead of a marker character.
    /// If that empties a styled span, the markers are removed too.
    /// </summary>
    public static bool HandleDelete(TextEditor editor, MarkdownView view, bool backwards)
    {
        if (SelectionShowsNothing(editor, view))
        {
            // Only hidden markers selected: as without a selection, from where it is seen.
            int at = backwards ? editor.SelectionStart : editor.SelectionStart + editor.SelectionLength;
            editor.TextArea.ClearSelection();
            editor.CaretOffset = at;
        }
        if (editor.SelectionLength > 0) return DeleteSelectionKeepingMarkers(editor, view);
        if (DeleteImage(editor, view, backwards)) return true;
        var doc = editor.Document;
        int caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        if (view.RenderFor(line).Kind == MdLineKind.Rule)
        {
            // A horizontal rule is drawn across the view: Backspace or Delete anywhere on it removes the whole line.
            int start = line.Offset, end = line.EndOffset + line.DelimiterLength;
            if (line.DelimiterLength == 0 && line.PreviousLine is { } previous) start = previous.EndOffset;
            doc.Remove(start, end - start);
            return true;
        }
        int col = caret - line.Offset;
        // A table drawn as a grid shows a row as one element: the default deletion would take the whole row.
        // Rows are edited in the cell editor; only joining with the neighbouring line stays.
        if (view.TablesAsGrid && view.Model.TableAtLine(line.LineNumber - 1) is not null && (backwards ? col > 0 : col < line.Length))
            return true;
        var render = view.RenderFor(line);
        string text = doc.GetText(line);
        // Backspace at the start of a heading's text: the line becomes ordinary text (the hidden "## " goes),
        // instead of joining the previous line with a visible "##".
        if (backwards && HeadingPrefix(render, text) is { } hp && col >= hp.Start && col <= hp.End && (col > hp.Start || hp.Start == 0))
        {
            doc.Remove(line.Offset + hp.Start, hp.Length);
            editor.CaretOffset = line.Offset + hp.Start;
            return true;
        }
        // A blank line can be removed without joining any text into the heading.
        if (!backwards && SkipHiddenForward(render, col) >= line.Length && line.NextLine is { } next)
        {
            var nextRender = view.RenderFor(next);
            if (nextRender.Kind == MdLineKind.Heading && string.IsNullOrWhiteSpace(text))
            {
                int start = line.Offset;
                doc.Remove(start, line.TotalLength);
                editor.CaretOffset = SkipHiddenForward(nextRender, 0) + start;
                return true;
            }
            // Joining into a non-blank line keeps the heading's text as ordinary text.
            if (nextRender.Kind == MdLineKind.Heading && HeadingPrefix(nextRender, doc.GetText(next)) is { Start: 0 } np)
            {
                doc.Remove(line.EndOffset, line.DelimiterLength + np.Length);
                editor.CaretOffset = line.EndOffset;
                return true;
            }
        }
        // Joining two lines: checked like any other deletion ("**Uwaga:**" + "tekst" would show the stars).
        if (JoinLines(editor, view, line, backwards ? SkipHiddenBackward(render, col) == 0 : SkipHiddenForward(render, col) >= line.Length, backwards))
            return true;
        if (render.Hidden.Count == 0 && view.IsCsv) return false;
        if (render.Hidden.Count == 0)
        {
            // No markup yet, but deleting a space between lone stars can make some ("a * b * c" → "a *b* c").
            int at = backwards ? col - 1 : col;
            if (at < 0 || at >= text.Length || IsMarkerChar(text[at]) || text.IndexOfAny(MarkerChars.ToCharArray()) < 0
                || view.Model.TableAtLine(line.LineNumber - 1) is not null && view.TablesAsGrid) return false;
            var lineParse = ParserFor(view, doc, line.LineNumber);
            string plain = text.Remove(at, 1), expected = InlineStyleEdit.Visible(text, render).Text.Remove(at, 1);
            if (lineParse(plain) is not { } after || InlineStyleEdit.Visible(plain, after).Text == expected
                || EscapeRevealed(plain, expected, lineParse) is not { } escaped) return false;
            ReplaceDifference(doc, line.Offset, text, escaped);
            editor.CaretOffset = line.Offset + CaretBeforeEscape(escaped, lineParse, at);
            return true;
        }

        int target = backwards ? SkipHiddenBackward(render, col) : SkipHiddenForward(render, col);
        int charCol = backwards ? target - 1 : target;
        if (charCol < 0 || charCol >= line.Length)
        {
            // Line joins: default behaviour, but from the line's edge, not through the markers before it.
            if (target != col) editor.CaretOffset = line.Offset + target;
            return false;
        }
        if (render.IsHidden(charCol)) return false;

        // The edit that removes just this character from what the line shows (checked with the parser).
        if (CheckedDeletion(doc, view, line, charCol, backwards ? col - 1 : col) is { } edit)
        {
            // Spans that now touch are joined ("**a** **b**" without the space: "**ab**", not "**a****b**").
            var lineParse = ParserFor(view, doc, line.LineNumber);
            string merged = MergedSpans(edit.Text, lineParse);
            if (merged == doc.GetText(line).Remove(charCol, 1) && target == col) return false; // plain: default behaviour
            int caretVisible = 0;
            if (lineParse(edit.Text) is { } r)
                for (int k = 0; k < edit.Caret && k < edit.Text.Length; k++) if (!r.IsHidden(k)) caretVisible++;
            ReplaceDifference(doc, line.Offset, doc.GetText(line), merged);
            editor.CaretOffset = line.Offset + (merged == edit.Text ? edit.Caret : CaretAtVisible(merged, lineParse, caretVisible));
            return true;
        }
        if (target == col && !EmptiesSpan(render, charCol)) return false;

        // Deleting the only character of a styled span: remove the whole span with its markers.
        foreach (var s in render.Styles)
        {
            if (s.Start != charCol || s.End != charCol + 1) continue;
            var open = render.Hidden.LastOrDefault(h => h.End == s.Start);
            var close = render.Hidden.FirstOrDefault(h => h.Start == s.End);
            if (open.Length == 0 || close.Length == 0) break;
            doc.Remove(line.Offset + open.Start, close.End - open.Start);
            editor.CaretOffset = line.Offset + open.Start;
            return true;
        }

        doc.Remove(line.Offset + charCol, 1);
        editor.CaretOffset = line.Offset + (backwards ? col - 1 : col);
        return true;
    }

    /// <summary>
    /// Backspace at the start of a line or Delete at its end, when the joined line would show a marker as text
    /// ("**Uwaga:**" + "tekst": a "**" between a colon and a letter closes nothing; "słowo" + "**(a)**"): the joined
    /// line is repaired as a deletion is (a marker moved or the style dropped, the text kept). False when the plain
    /// join is right, or the lines are table rows or code (left to the default).
    /// </summary>
    private static bool JoinLines(TextEditor editor, MarkdownView view, DocumentLine line, bool atEdge, bool backwards)
    {
        if (!atEdge) return false;
        var doc = editor.Document;
        var first = backwards ? line.PreviousLine : line;
        var second = backwards ? line : line.NextLine;
        if (first is null || second is null) return false;
        static bool Plain(LineRender r) => r.Kind is MdLineKind.Normal or MdLineKind.Heading && r.TableIndex < 0;
        var r1 = view.RenderFor(first);
        var r2 = view.RenderFor(second);
        if (!Plain(r1) || !Plain(r2)) return false;
        string t1 = doc.GetText(first), t2 = doc.GetText(second);
        if (r1.Hidden.Count == 0 && r2.Hidden.Count == 0) return false;
        // What the joined line must show: both lines' text (the second one's inline markup only: a heading's "## "
        // is text in the middle of a line).
        string shown1 = InlineStyleEdit.Visible(t1, r1).Text;
        string shown2 = InlineShown(t2);
        string joined = t1 + t2;
        var parse = InlineStyleEdit.LineParser;
        if (parse(joined) is { } r && InlineStyleEdit.Visible(joined, r).Text == shown1 + shown2) return false;
        // Markers that start working once the lines are one ("**one" + "two**", bold broken over a line by another
        // editor) are left to work: joining is how such a style is mended.
        if (RepairMarkers(joined, shown1 + shown2, parse) is not { } repaired) return false;
        doc.Replace(first.Offset, second.EndOffset - first.Offset, repaired);
        editor.CaretOffset = first.Offset + CaretAtVisible(repaired, parse, shown1.Length);
        return true;
    }

    /// <summary>What one line of Markdown shows in the middle of a line: its inline markup hidden, a "## " or "- " shown.</summary>
    private static string InlineShown(string text) =>
        InlineStyleEdit.Visible(text, MarkdownDocument.ParseCell(new StringLineSource(text)).GetLine(0)).Text;

    /// <summary>
    /// Ctrl+Backspace / Ctrl+Delete: the word before (after) the caret as the line shows it, deleted as a selection
    /// of it would be (<see cref="DeleteSelectionKeepingMarkers"/>): a styled word goes with its markers, part of
    /// one keeps them. AvaloniaEdit's own command saw the hidden "**" as a word and deleted only it, so "**bold**"
    /// became "**bold" with the stars showing. False at the edge of the line (the default joins the lines).
    /// </summary>
    public static bool HandleDeleteWord(TextEditor editor, MarkdownView view, bool backwards)
    {
        if (editor.SelectionLength > 0) return HandleDelete(editor, view, backwards);
        if (DeleteImage(editor, view, backwards)) return true;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        int col = editor.CaretOffset - line.Offset;
        // A grid row is not edited in place (as for Backspace and Delete).
        if (view.TablesAsGrid && view.Model.TableAtLine(line.LineNumber - 1) is not null) return HandleDelete(editor, view, backwards);
        var render = view.RenderFor(line);
        if (render.Hidden.Count == 0) return false;
        string text = doc.GetText(line);
        var cols = new List<int>();
        for (int i = 0; i < text.Length; i++) if (!render.IsHidden(i)) cols.Add(i);
        int v = cols.Count(c => c < col);
        static int Kind(char c) => char.IsWhiteSpace(c) ? 0 : char.IsLetterOrDigit(c) || c == '_' ? 1 : 2;
        int start, end, t = v;
        if (backwards)
        {
            if (v == 0) { editor.CaretOffset = line.Offset + SkipHiddenBackward(render, col); return false; }
            while (t > 0 && Kind(text[cols[t - 1]]) == 0) t--;
            if (t > 0) { int k = Kind(text[cols[t - 1]]); while (t > 0 && Kind(text[cols[t - 1]]) == k) t--; }
            (start, end) = (cols[t], col);
        }
        else
        {
            if (v >= cols.Count) { editor.CaretOffset = line.Offset + SkipHiddenForward(render, col); return false; }
            int k = Kind(text[cols[t]]);
            if (k != 0) while (t < cols.Count && Kind(text[cols[t]]) == k) t++;
            while (t < cols.Count && Kind(text[cols[t]]) == 0) t++;
            (start, end) = (col, t < cols.Count ? cols[t] : text.Length);
        }
        if (end <= start) return false;
        editor.Select(line.Offset + start, end - start);
        if (!DeleteSelectionKeepingMarkers(editor, view))
        {
            doc.Remove(line.Offset + start, end - start);
            editor.TextArea.ClearSelection();
            editor.CaretOffset = line.Offset + start;
        }
        return true;
    }

    /// <summary>
    /// The line without the visible character at <paramref name="charCol"/>, such that it shows exactly the other
    /// characters with their styles, and the caret column. Tried in order: the character alone (caret kept next to
    /// the same markers); a space left at the edge of a styled span moved out of it ("**Prosty w**" →
    /// "**Prosty** ", "**w ord**" → " **ord**"); the character with the markers around it, as many as become
    /// empty ("***o***" → ""). Null when none of these works.
    /// </summary>
    private static (string Text, int Caret)? CheckedDeletion(TextDocument doc, MarkdownView view, DocumentLine line, int charCol, int plainCaret)
    {
        string text = doc.GetText(line);
        var parse = ParserFor(view, doc, line.LineNumber);
        if (parse(text) is not { } before) return null;
        var (shown, styles) = InlineStyleEdit.Visible(text, before);
        int v = 0;
        for (int i = 0; i < charCol; i++) if (!before.IsHidden(i)) v++;
        if (v >= shown.Length) return null;
        string expected = shown.Remove(v, 1);
        var expectedStyles = styles.Where((_, i) => i != v).ToArray();
        const MdStyle Inline = SplittableStyles | MdStyle.Link;
        bool Shows(string candidate)
        {
            if (parse(candidate) is not { } r) return false;
            var (t, st) = InlineStyleEdit.Visible(candidate, r);
            if (t != expected) return false;
            for (int i = 0; i < st.Length; i++)
                if (!char.IsWhiteSpace(t[i]) && (st[i] & Inline) != (expectedStyles[i] & Inline)) return false;
            return true;
        }
        var candidates = new List<(string Text, int Caret)>();
        bool HiddenAt(int i) => i >= 0 && i < text.Length && before.IsHidden(i);
        int RunEnd(int i) { while (HiddenAt(i)) i++; return i; }
        int RunStart(int i) { while (HiddenAt(i - 1)) i--; return i; }
        // 1. The character alone.
        candidates.Add((text.Remove(charCol, 1), plainCaret));
        // 2. A space at the edge of the span: the markers go to the other side of it.
        if (charCol > 0 && text[charCol - 1] == ' ' && HiddenAt(charCol + 1))
        {
            int end = RunEnd(charCol + 1);
            string markers = text[(charCol + 1)..end];
            candidates.Add((text[..(charCol - 1)] + markers + " " + text[end..], charCol - 1 + markers.Length + 1));
        }
        if (charCol + 1 < text.Length && text[charCol + 1] == ' ' && HiddenAt(charCol - 1))
        {
            int start = RunStart(charCol);
            string markers = text[start..charCol];
            candidates.Add((text[..start] + " " + markers + text[(charCol + 2)..], start));
        }
        // 3. The character with the markers around it, one pair of hidden runs at a time.
        int a = charCol, b = charCol + 1;
        while (HiddenAt(a - 1) && HiddenAt(b))
        {
            // Hidden ranges are whole markers: step over one range on each side.
            var left = before.Hidden.LastOrDefault(h => h.End == a);
            var right = before.Hidden.FirstOrDefault(h => h.Start == b);
            if (left.Length == 0 || right.Length == 0) break;
            // "*b***" closes italic and bold in one run: take only the partner of the opening marker.
            string open = text[left.Start..left.End];
            int rightEnd = right.Length > open.Length && text.AsSpan(b, open.Length).SequenceEqual(open) ? b + open.Length : right.End;
            a = left.Start;
            b = rightEnd;
            string rest = text[..a] + text[b..];
            candidates.Add((rest, a));
            // The span is gone, and the one around it would end or start with a space now ("**a **").
            const string MarkerChars = "*_~=`";
            int me = a;
            while (me < rest.Length && MarkerChars.Contains(rest[me])) me++;
            if (a > 0 && rest[a - 1] == ' ' && me > a)
                candidates.Add((rest[..(a - 1)] + rest[a..me] + " " + rest[me..], me));
            int ms = a;
            while (ms > 0 && MarkerChars.Contains(rest[ms - 1])) ms--;
            if (a < rest.Length && rest[a] == ' ' && ms < a)
                candidates.Add((rest[..ms] + " " + rest[ms..a] + rest[(a + 1)..], ms));
        }
        foreach (var c in candidates)
            if (Shows(c.Text)) return c;
        // 4. The plain deletion with a marker moved over a space next to it, or (the style cannot stay, as for
        // "r *[x]*" without the space) with that span's markers removed: the same text, without visible markers.
        if (RepairMarkers(text.Remove(charCol, 1), expected, parse) is { } repaired)
            return (repaired, CaretAtVisible(repaired, parse, v));
        // 5. Characters that showed as text became markers ("a * b *c" without the space): they are escaped.
        if (EscapeRevealed(text.Remove(charCol, 1), expected, parse) is { } escaped)
            return (escaped, CaretBeforeEscape(escaped, parse, v));
        return null;
    }

    private static bool IsMarkerChar(char c) => c is '*' or '_' or '~' or '=' or '`';

    /// <summary>
    /// What the line holding <paramref name="start"/> must show after [start, end) (possibly over several lines,
    /// which then become one) is replaced by <paramref name="typed"/>, and where the typed text starts in it.
    /// Null for a table row (its cells are parsed with the table).
    /// </summary>
    private static (string? Shown, int VisibleStart) ShownAfterReplacing(TextDocument doc, MarkdownView view, int start, int end, string typed)
    {
        var first = doc.GetLineByOffset(start);
        var last = doc.GetLineByOffset(end);
        var sb = new System.Text.StringBuilder();
        int visibleStart = -1;
        for (int n = first.LineNumber; n <= last.LineNumber; n++)
        {
            // A table row is parsed with its table: only a change within one row is checked.
            if (view.Model.TableAtLine(n - 1) is not null && first.LineNumber != last.LineNumber) return (null, 0);
            var line = doc.GetLineByNumber(n);
            var render = view.RenderFor(line);
            string text = doc.GetText(line);
            for (int i = 0; i <= text.Length; i++)
            {
                int offset = line.Offset + i;
                if (offset == start && visibleStart < 0) { visibleStart = sb.Length; sb.Append(typed); }
                if (i == text.Length) break;
                if (!render.IsHidden(i) && (offset < start || offset >= end)) sb.Append(text[i]);
            }
        }
        return (sb.ToString(), Math.Max(0, visibleStart));
    }

    /// <summary>True when the selection shows no character (only hidden markers, e.g. a closing "**").</summary>
    public static bool SelectionShowsNothing(TextEditor editor, MarkdownView view)
    {
        if (editor.SelectionLength == 0 || editor.TextArea.Selection is RectangleSelection) return false;
        var doc = editor.Document;
        int a = editor.SelectionStart, b = a + editor.SelectionLength;
        var line = doc.GetLineByOffset(a);
        if (b > line.EndOffset) return false;
        var render = view.RenderFor(line);
        for (int i = a - line.Offset; i < b - line.Offset; i++) if (!render.IsHidden(i)) return false;
        return true;
    }

    /// <summary>
    /// Typing over a selection, like a word processor: the typed text takes the place, and the style, of the
    /// selection's first character; the markers of partly selected spans stay. Within one line the result must
    /// show the old text with the selection replaced by the typed text, without visible markers (a marker left
    /// next to a space is moved over it).
    /// </summary>
    public static void ReplaceSelectionWithTyped(TextEditor editor, MarkdownView view, string typed)
    {
        var doc = editor.Document;
        int start = editor.SelectionStart, length = editor.SelectionLength;
        var line = doc.GetLineByOffset(start);
        var parse = ParserFor(view, doc, line.LineNumber);
        var (expected, visibleStart) = ShownAfterReplacing(doc, view, start, start + length, typed);
        using (doc.RunUpdate())
        {
            doc.Insert(start, typed);
            editor.Select(start + typed.Length, length);
            if (!DeleteSelectionKeepingMarkers(editor, view)) doc.Remove(start + typed.Length, length);
            editor.TextArea.ClearSelection();
            editor.CaretOffset = start + typed.Length;
            if (expected is not null && doc.GetText(line) is var now && parse(now) is { } r && InlineStyleEdit.Visible(now, r).Text != expected
                && RepairMarkers(now, expected, parse) is { } repaired)
            {
                ReplaceDifference(doc, line.Offset, now, repaired);
                editor.CaretOffset = line.Offset + CaretAtVisible(repaired, parse, visibleStart + typed.Length);
            }
            MergeAdjacentSpans(doc, view, doc.GetLineByOffset(editor.CaretOffset).LineNumber);
        }
    }

    /// <summary>
    /// A line whose edit left a marker shown as text ("**Cała** linia" after deleting a word became "** linia"):
    /// the same line with a run of markers moved over the space next to it, or else with a pair of equal marker
    /// runs removed (the style is lost, the text stays), such that it shows <paramref name="expected"/>.
    /// Null when nothing works.
    /// </summary>
    internal static string? RepairMarkers(string text, string expected, Func<string, LineRender?> parse)
    {
        bool Shows(string t) => parse(t) is { } r && InlineStyleEdit.Visible(t, r).Text == expected;
        if (Shows(text)) return text;
        var runs = new List<(int Start, int End)>();
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsMarkerChar(text[i])) continue;
            int e = i;
            while (e < text.Length && text[e] == text[i]) e++;
            runs.Add((i, e));
            i = e - 1;
        }
        foreach (var (s, e) in runs)
        {
            string run = text[s..e];
            if (s > 0 && text[s - 1] == ' ' && Shows(text[..(s - 1)] + run + " " + text[e..])) return text[..(s - 1)] + run + " " + text[e..];
            if (e < text.Length && text[e] == ' ' && Shows(text[..s] + " " + run + text[(e + 1)..])) return text[..s] + " " + run + text[(e + 1)..];
        }
        if (runs.Count > 40) return null;
        // A run whose partner went with the deleted text ("*d gi"): the partner again at the end of the word
        // ("*d* gi"), or at the start of the word before the run.
        foreach (var (s, e) in runs)
        {
            string run = text[s..e];
            int we = e;
            while (we < text.Length && !char.IsWhiteSpace(text[we]) && !IsMarkerChar(text[we])) we++;
            if (we > e && Shows(text[..we] + run + text[we..])) return text[..we] + run + text[we..];
            int ws = s;
            while (ws > 0 && !char.IsWhiteSpace(text[ws - 1]) && !IsMarkerChar(text[ws - 1])) ws--;
            if (ws < s && Shows(text[..ws] + run + text[ws..])) return text[..ws] + run + text[ws..];
        }
        for (int i = 0; i < runs.Count; i++)
            for (int j = i + 1; j < runs.Count; j++)
            {
                var (s1, e1) = runs[i];
                var (s2, e2) = runs[j];
                if (text[s1..e1] != text[s2..e2]) continue;
                string candidate = text[..s1] + text[e1..s2] + text[e2..];
                if (Shows(candidate)) return candidate;
            }
        return null;
    }

    /// <summary>
    /// The opposite of <see cref="RepairMarkers"/>: a line whose edit made characters that showed as text work as
    /// markers ("a * b * c" without the spaces is "a *b* c", in italic: the stars vanished). The markers of the span
    /// that came into being are escaped ("a \*b\* c"), so that the line shows <paramref name="expected"/>, the text
    /// it showed with the edit. Null when no span (or pair of spans) escaped does that.
    /// </summary>
    internal static string? EscapeRevealed(string text, string expected, Func<string, LineRender?> parse)
    {
        if (parse(text) is not { } r) return null;
        bool MarkerRun(HiddenRange h) => h.Length > 0 && text.AsSpan(h.Start, h.Length).IndexOfAnyExcept("*_~=`^") < 0;
        var spans = r.Styles
            .Select(s => (Open: r.Hidden.LastOrDefault(h => h.End == s.Start), Close: r.Hidden.FirstOrDefault(h => h.Start == s.End)))
            .Where(p => MarkerRun(p.Open) && MarkerRun(p.Close)).Distinct().Take(12).ToList();
        string Escaped(params HiddenRange[] runs)
        {
            var sb = new System.Text.StringBuilder(text);
            foreach (int i in runs.SelectMany(h => Enumerable.Range(h.Start, h.Length)).Distinct().OrderByDescending(i => i)) sb.Insert(i, '\\');
            return sb.ToString();
        }
        bool Shows(string t) => parse(t) is { } x && InlineStyleEdit.Visible(t, x).Text == expected;
        foreach (var p in spans)
            if (Escaped(p.Open, p.Close) is var one && Shows(one)) return one;
        for (int i = 0; i < spans.Count; i++)
            for (int j = i + 1; j < spans.Count; j++)
                if (Escaped(spans[i].Open, spans[i].Close, spans[j].Open, spans[j].Close) is var two && Shows(two)) return two;
        return null;
    }

    /// <summary>
    /// <see cref="CaretAtVisible"/>, but before the hidden backslash of an escaped character (between the backslash
    /// and its star the next typed letter would undo the escape).
    /// </summary>
    private static int CaretBeforeEscape(string text, Func<string, LineRender?> parse, int visible)
    {
        int col = CaretAtVisible(text, parse, visible);
        if (col > 0 && col < text.Length && text[col - 1] == '\\' && parse(text) is { } r && r.IsHidden(col - 1)) col--;
        return col;
    }

    /// <summary>The column in <paramref name="text"/> before its visible character number <paramref name="visible"/>.</summary>
    private static int CaretAtVisible(string text, Func<string, LineRender?> parse, int visible)
    {
        if (parse(text) is not { } r) return Math.Min(text.Length, visible);
        int n = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (r.IsHidden(i)) continue;
            if (n == visible) return i;
            n++;
        }
        return text.Length;
    }

    /// <summary>
    /// Deletes the selection without leaving a lone style marker behind. Markers are hidden and have no width, so a
    /// selection made with the mouse easily starts before "**" and ends before the closing "**"; deleting it as it is
    /// would leave the other marker visible. Here a styled span whose whole text is selected goes with both markers,
    /// and the markers of a span that is only partly selected are kept (the text around them is deleted). A
    /// selection end never cuts other hidden markup (a link target). Returns false when the plain deletion is right;
    /// otherwise deletes and leaves the caret where the selection started.
    /// </summary>
    public static bool DeleteSelectionKeepingMarkers(TextEditor editor, MarkdownView view)
    {
        if (editor.SelectionLength == 0 || editor.TextArea.Selection is RectangleSelection) return false;
        var doc = editor.Document;
        // Within one line: what the line must show afterwards, to repair markers left next to a space.
        var selLine = doc.GetLineByOffset(editor.SelectionStart);
        var lineParse = ParserFor(view, doc, selLine.LineNumber);
        var (expectedShown, _) = ShownAfterReplacing(doc, view, editor.SelectionStart, editor.SelectionStart + editor.SelectionLength, "");
        bool done = DeleteSelectionRanges(editor, view);
        if (expectedShown is null) return done;
        using (doc.RunUpdate())
        {
            if (!done)
            {
                // The plain deletion, done here so it can be checked (and repaired) in the same undo step.
                int s = editor.SelectionStart;
                doc.Remove(s, editor.SelectionLength);
                editor.Select(s, 0);
            }
            string now = doc.GetText(selLine);
            if (lineParse(now) is { } after && InlineStyleEdit.Visible(now, after).Text != expectedShown
                && (RepairMarkers(now, expectedShown, lineParse) ?? EscapeRevealed(now, expectedShown, lineParse)) is { } repaired)
            {
                // The deletion left a marker shown as text ("** linia"): moved over the space, or removed.
                int caretCol = editor.CaretOffset - selLine.Offset, visibleCaret = 0;
                for (int k = 0; k < caretCol && k < now.Length; k++) if (!after.IsHidden(k)) visibleCaret++;
                ReplaceDifference(doc, selLine.Offset, now, repaired);
                editor.Select(selLine.Offset + CaretAtVisible(repaired, lineParse, visibleCaret), 0);
            }
            // Spans that now touch are joined ("**ab** **cd**" without "b **c": "**ad**").
            now = doc.GetText(selLine);
            if (MergedSpans(now, lineParse) is var merged && merged != now && lineParse(now) is { } before)
            {
                int caretCol = editor.CaretOffset - selLine.Offset, visibleCaret = 0;
                for (int k = 0; k < caretCol && k < now.Length; k++) if (!before.IsHidden(k)) visibleCaret++;
                ReplaceDifference(doc, selLine.Offset, now, merged);
                editor.Select(selLine.Offset + CaretAtVisible(merged, lineParse, visibleCaret), 0);
            }
            editor.TextArea.ClearSelection();
        }
        return true;
    }

    private static bool DeleteSelectionRanges(TextEditor editor, MarkdownView view)
    {
        var doc = editor.Document;
        int a = editor.SelectionStart, b = a + editor.SelectionLength;
        var keep = new List<(int Start, int End)>();   // marker ranges inside the selection that must stay
        foreach (int n in new[] { doc.GetLineByOffset(a).LineNumber, doc.GetLineByOffset(b).LineNumber }.Distinct())
        {
            var line = doc.GetLineByNumber(n);
            var render = view.RenderFor(line);
            int o = line.Offset;
            var markers = new HashSet<(int, int)>();
            foreach (var s in render.Styles)
            {
                var open = render.Hidden.LastOrDefault(h => h.End == s.Start);
                var close = render.Hidden.FirstOrDefault(h => h.Start == s.End);
                if (open.Length == 0 || close.Length == 0) continue;
                markers.Add((open.Start, open.End));
                markers.Add((close.Start, close.End));
                int os = o + open.Start, cs = o + s.Start, ce = o + s.End, cl = o + close.End;
                if (a <= cs && b >= ce)
                {
                    // The whole text of the span is selected: its markers go too.
                    if (a >= os) a = os;
                    if (b <= cl) b = cl;
                }
                else if (b > os && a < cl)
                {
                    // Partly selected: its markers stay.
                    keep.Add((os, cs));
                    keep.Add((ce, cl));
                }
            }
            // Never cut through other hidden markup (e.g. a link target).
            foreach (var h in render.Hidden)
            {
                if (markers.Contains((h.Start, h.End))) continue;
                int hs = o + h.Start, he = o + h.End;
                if (a > hs && a < he) a = he;
                if (b > hs && b < he) b = hs;
            }
        }
        if (b < a) b = a;
        // The ranges to delete: [a, b) without the kept markers.
        var ranges = new List<(int Start, int End)>();
        int pos = a;
        foreach (var (ks, ke) in keep.Where(k => k.End > a && k.Start < b).Distinct().OrderBy(k => k.Start))
        {
            if (ks > pos) ranges.Add((pos, Math.Min(ks, b)));
            pos = Math.Max(pos, ke);
        }
        if (pos < b) ranges.Add((pos, b));
        if (ranges.Count == 1 && ranges[0] == (editor.SelectionStart, editor.SelectionStart + editor.SelectionLength)) return false;

        using (doc.RunUpdate())
            foreach (var (rs, re) in Enumerable.Reverse(ranges))
                doc.Remove(rs, re - rs);
        int caret = ranges.Count > 0 ? ranges[0].Start : a;
        editor.Select(caret, 0);
        editor.CaretOffset = caret;
        return true;
    }

    /// <summary>
    /// The Markdown to copy for the selection, with every style that overlaps it closed: the selected part of a
    /// styled span is copied between that span's markers, and a marker without its partner is never copied
    /// (it would show as stars after pasting). Null when the selection can be copied as it is.
    /// </summary>
    public static string? BalancedSelectionText(TextEditor editor, MarkdownView view)
    {
        if (editor.SelectionLength == 0 || editor.TextArea.Selection is RectangleSelection) return null;
        var doc = editor.Document;
        int a = editor.SelectionStart, b = a + editor.SelectionLength;
        var sb = new System.Text.StringBuilder(b - a + 16);
        bool changed = false;
        var first = doc.GetLineByOffset(a);
        var last = doc.GetLineByOffset(b);
        for (int n = first.LineNumber; n <= last.LineNumber; n++)
        {
            var line = doc.GetLineByNumber(n);
            string text = doc.GetText(line);
            int from = Math.Max(a, line.Offset) - line.Offset, to = Math.Min(b, line.EndOffset) - line.Offset;
            var render = view.RenderFor(line);
            // Styled spans overlapping the selected part of this line, with their markers.
            var spans = new List<(int Content, int ContentEnd, string Open, string Close, HiddenRange OpenRange, HiddenRange CloseRange)>();
            foreach (var s in render.Styles)
            {
                if (s.Style.HasFlag(MdStyle.Heading) || s.Style.HasFlag(MdStyle.TaskDone)) continue;
                var open = render.Hidden.LastOrDefault(h => h.End == s.Start);
                var close = render.Hidden.FirstOrDefault(h => h.Start == s.End);
                if (open.Length == 0 || close.Length == 0) continue;
                int cs = Math.Max(s.Start, from), ce = Math.Min(s.End, to);
                if (ce <= cs) continue;
                if (from <= open.Start && to >= close.End) continue; // the whole span with both markers: as it is
                spans.Add((cs, ce, text[open.Start..open.End], text[close.Start..close.End], open, close));
            }
            if (spans.Count == 0)
            {
                sb.Append(text, from, to - from);
            }
            else
            {
                changed = true;
                bool IsMarkerOfSpan(int i) => spans.Any(s => i >= s.OpenRange.Start && i < s.OpenRange.End || i >= s.CloseRange.Start && i < s.CloseRange.End);
                for (int i = from; i <= to; i++)
                {
                    foreach (var s in spans.Where(s => s.ContentEnd == i).Reverse()) sb.Append(s.Close);
                    if (i == to) break;
                    foreach (var s in spans.Where(s => s.Content == i)) sb.Append(s.Open);
                    if (!IsMarkerOfSpan(i)) sb.Append(text[i]);
                }
            }
            if (n < last.LineNumber) sb.Append(doc.GetText(line.Offset + line.Length, line.DelimiterLength));
        }
        return changed ? sb.ToString() : null;
    }

    private const MdStyle MergeableStyles = MdStyle.Bold | MdStyle.Italic | MdStyle.Strike | MdStyle.Highlight;

    /// <summary>
    /// Typing: a character typed right after the closing marker of a styled word goes inside the style (the bold,
    /// italic… is extended); a space typed right before a closing marker goes after it (inside, "**word **" would
    /// stop being bold). Moves the caret before the text is inserted.
    /// </summary>
    public static void AdjustCaretForTyping(TextEditor editor, MarkdownView view, string typed)
    {
        if (typed.Length == 0 || editor.SelectionLength > 0) return;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        int col = editor.CaretOffset - line.Offset;
        var render = view.RenderFor(line);
        string text = doc.GetText(line);
        bool space = char.IsWhiteSpace(typed[0]);
        // Typing at the start of a heading's text goes after the hidden "## " (before it, the heading would break).
        if (!typed.Contains('\n') && HeadingPrefix(render, text) is { } hp && col == hp.Start)
        {
            editor.CaretOffset = line.Offset + hp.End;
            return;
        }
        foreach (var s in render.Styles)
        {
            if ((s.Style & MergeableStyles) == 0 || (s.Style & (MdStyle.Code | MdStyle.Link)) != 0 || s.End <= s.Start) continue;
            var close = render.Hidden.FirstOrDefault(h => h.Start == s.End);
            if (close.Length == 0) continue;
            // Several markers can close at the same place ("***"): use the outermost end.
            int closeEnd = close.End;
            while (render.Hidden.FirstOrDefault(h => h.Start == closeEnd) is { Length: > 0 } next) closeEnd = next.End;
            if (!space && col == closeEnd && !char.IsWhiteSpace(text[s.End - 1]))
            {
                editor.CaretOffset = line.Offset + s.End;
                return;
            }
            if (space && col == s.End)
            {
                editor.CaretOffset = line.Offset + closeEnd;
                return;
            }
            // A space or Enter at the start of a styled word goes before its opening marker ("** bold**" is not bold).
            if (space && col == s.Start && render.Hidden.LastOrDefault(h => h.End == s.Start) is { Length: > 0 } open)
            {
                int openStart = open.Start;
                while (render.Hidden.LastOrDefault(h => h.End == openStart) is { Length: > 0 } prev) openStart = prev.Start;
                editor.CaretOffset = line.Offset + openStart;
                return;
            }
        }
    }

    /// <summary>What a line must show once the typed text is in it, and where the caret goes then (in shown characters).</summary>
    public sealed record TypedText(int LineNumber, string Expected, int CaretVisible, Func<string, LineRender?> Parse);

    /// <summary>The text is made of the characters that write Markdown markup (stars, tildes, tags…), typed on purpose.</summary>
    public static bool IsMarkerText(string text) => text.Length > 0 && text.All(c => MarkerChars.Contains(c) || c is '>' or '/' or '[' or ']' or '(' or ')' or '\\');

    /// <summary>
    /// Before a letter, digit or space is inserted at the caret: what the line must show afterwards, when it holds
    /// characters that could start working as markers ("a ** b" + "x" between the stars reads as italic "x"). Null
    /// otherwise. Markers typed on purpose are not checked (typing "*b*" makes italic).
    /// </summary>
    public static TypedText? TypingCheck(TextEditor editor, MarkdownView view, string typed)
    {
        if (typed.Length == 0 || editor.SelectionLength > 0 || !typed.All(c => char.IsLetterOrDigit(c) || c == ' ')) return null;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        string text = doc.GetText(line);
        if (text.IndexOfAny(MarkerChars.ToCharArray()) < 0) return null;
        var render = view.RenderFor(line);
        if (render.Kind is not (MdLineKind.Normal or MdLineKind.Heading or MdLineKind.TableBody or MdLineKind.TableHeader)) return null;
        int col = editor.CaretOffset - line.Offset;
        var (shown, _) = InlineStyleEdit.Visible(text, render);
        int v = 0;
        for (int i = 0; i < col; i++) if (!render.IsHidden(i)) v++;
        return new TypedText(line.LineNumber, shown.Insert(v, typed), v + typed.Length, ParserFor(view, doc, line.LineNumber));
    }

    /// <summary>After the typed text is in: stars that it made work as markers are escaped, so the line shows as typed.</summary>
    public static void KeepTypedTextShown(TextEditor editor, MarkdownView view, TypedText check)
    {
        var doc = editor.Document;
        if (check.LineNumber > doc.LineCount) return;
        var line = doc.GetLineByNumber(check.LineNumber);
        string now = doc.GetText(line);
        if (check.Parse(now) is not { } r || InlineStyleEdit.Visible(now, r).Text == check.Expected) return;
        if (EscapeRevealed(now, check.Expected, check.Parse) is not { } escaped) return;
        ReplaceDifference(doc, line.Offset, now, escaped);
        editor.CaretOffset = line.Offset + CaretBeforeEscape(escaped, check.Parse, check.CaretVisible);
    }

    /// <summary>
    /// Called after <see cref="AdjustCaretForTyping"/>: when the text typed at the caret would not show as typed
    /// there (a space before a closing "**", a letter between "**" and "**" of two neighbouring spans), the caret
    /// goes to another place in the same run of hidden markup where it does, and where no other character changes
    /// its style. Nothing changes when the caret is not next to hidden markup.
    /// </summary>
    public static void EnsureTypingShowsAsTyped(TextEditor editor, MarkdownView view, string typed)
    {
        if (typed.Length == 0 || typed.Contains('\n') || editor.SelectionLength > 0) return;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        int col = editor.CaretOffset - line.Offset;
        string text = doc.GetText(line);
        var parse = ParserFor(view, doc, line.LineNumber);
        if (parse(text) is not { } whole) return;
        if (!whole.IsHidden(col) && !(col > 0 && whole.IsHidden(col - 1))) return;
        var (shown, styles) = InlineStyleEdit.Visible(text, whole);
        int v = 0;
        for (int i = 0; i < col; i++) if (!whole.IsHidden(i)) v++;
        string expected = shown.Insert(v, typed);
        bool Ok(int p)
        {
            if (parse(text[..p] + typed + text[p..]) is not { } r) return false;
            var (t, st) = InlineStyleEdit.Visible(text[..p] + typed + text[p..], r);
            if (t != expected) return false;
            for (int i = 0; i < st.Length; i++)
            {
                int j = i < v ? i : i >= v + typed.Length ? i - typed.Length : -1;
                if (j >= 0 && st[i] != styles[j]) return false;
            }
            return true;
        }
        if (Ok(col)) return;
        int rs = col, re = col;
        while (rs > 0 && whole.IsHidden(rs - 1)) rs--;
        while (re < text.Length && whole.IsHidden(re)) re++;
        for (int p = rs; p <= re; p++)
            if (p != col && Ok(p))
            {
                editor.CaretOffset = line.Offset + p;
                return;
            }
    }

    private const MdStyle SplittableStyles = MergeableStyles | MdStyle.Code;

    /// <summary>
    /// Enter inside styled text ("**bo|ld**"): the styles open at the caret are closed before the line break and
    /// opened again after it ("**bo**" / "**ld**"), so neither line is left with a lone marker. Changes the line so
    /// that the caret stands between the closing and the opening markers (the caller then inserts the line break
    /// there, with its usual indentation). Spaces at the caret are dropped ("**a **" would not be bold). False when
    /// the caret is not inside a style or the split would change what is shown.
    /// </summary>
    public static bool PrepareLineBreakInStyle(TextEditor editor, MarkdownView view)
    {
        if (editor.SelectionLength > 0 || editor.TextArea.Selection is RectangleSelection) return false;
        var doc = editor.Document;
        var line = doc.GetLineByOffset(editor.CaretOffset);
        if (view.Model.TableAtLine(line.LineNumber - 1) is not null) return false;
        int col = editor.CaretOffset - line.Offset;
        string text = doc.GetText(line);
        var render = view.RenderFor(line);
        // Both lines must show the same characters with the same styles as the two parts of the line did.
        var parse = InlineStyleEdit.LineParser;
        if (parse(text) is not { } whole) return false;
        // The inline styles only: a heading's text is bold as a whole, which the new line does not keep.
        static (string Text, MdStyle[] Styles) Inline(string t, LineRender r)
        {
            int headingText = HeadingPrefix(r, t) is { } h ? h.End : -1;
            var sb = new System.Text.StringBuilder();
            var st = new List<MdStyle>();
            for (int i = 0; i < t.Length; i++)
            {
                if (r.IsHidden(i)) continue;
                var style = MdStyle.None;
                foreach (var s in r.Styles)
                    if (i >= s.Start && i < s.End && s.Start != headingText) style |= s.Style;
                sb.Append(t[i]);
                st.Add(style);
            }
            return (sb.ToString(), st.ToArray());
        }
        var (shown, styles) = Inline(text, whole);
        int VisibleBefore(int index) { int n = 0; for (int i = 0; i < index; i++) if (!whole.IsHidden(i)) n++; return n; }
        bool Same(string candidate, int from, int to)
        {
            if (parse(candidate) is not { } r) return false;
            var (t, st) = Inline(candidate, r);
            if (t != shown[from..to]) return false;
            for (int i = 0; i < st.Length; i++) if ((st[i] & SplittableStyles) != (styles[from + i] & SplittableStyles)) return false;
            return true;
        }

        // At the start of a heading's text: the whole heading moves down.
        if (HeadingPrefix(whole, text) is { } hp && col >= hp.Start && col <= hp.End)
        {
            editor.CaretOffset = line.Offset + hp.Start;
            return true;
        }
        // Next to hidden markers ("*b*|**c**", "**word|**"): the break goes where, in that run of markers, both
        // lines show what they showed before (the caret's own place first).
        if (whole.IsHidden(col) || col > 0 && whole.IsHidden(col - 1))
        {
            int rs = col, re = col;
            while (rs > 0 && whole.IsHidden(rs - 1)) rs--;
            while (re < text.Length && whole.IsHidden(re)) re++;
            int v = VisibleBefore(col);
            foreach (int p in new[] { col }.Concat(Enumerable.Range(rs, re - rs + 1)))
                if (Same(text[..p], 0, v) && Same(text[p..], v, shown.Length))
                {
                    editor.CaretOffset = line.Offset + p;
                    return true;
                }
        }

        int headingStart = HeadingPrefix(whole, text) is { } hp2 ? hp2.End : -1;
        var spans = render.Styles.Where(s => s.Start < col && col < s.End && s.Start != headingStart && (s.Style & (SplittableStyles | MdStyle.Link)) != 0)
            .OrderBy(s => s.Start).ThenByDescending(s => s.End).ToList();
        if (spans.Count == 0) return false;
        int left = col, right = col;
        while (left > 0 && text[left - 1] == ' ') left--;
        while (right < text.Length && text[right] == ' ') right++;
        if (spans.Any(s => left <= s.Start || right >= s.End)) return false;
        var opens = new List<string>();
        var closes = new List<string>();
        foreach (var s in spans)
        {
            var open = render.Hidden.LastOrDefault(h => h.End == s.Start);
            if (open.Length == 0) return false;
            if (s.Style.HasFlag(MdStyle.Link))
            {
                // A link becomes two links to the same address ("[ab|cd](url)" → "[ab](url)" / "[cd](url)"); split
                // as it was, its brackets and address showed.
                var close = render.Hidden.FirstOrDefault(h => h.Start == s.End);
                if (close.Length == 0 || text[open.Start] != '[') return false;
                opens.Add(text[open.Start..open.End]);
                closes.Add(text[close.Start..close.End]);
                continue;
            }
            char c = text[open.Start];
            string? marker = s.Style.HasFlag(MdStyle.Code) ? text[open.Start..open.End]
                : (s.Style & MergeableStyles) switch
                {
                    MdStyle.Bold => new string(c, 2),
                    MdStyle.Italic => c.ToString(),
                    MdStyle.Bold | MdStyle.Italic => new string(c, 3),
                    MdStyle.Strike => "~~",
                    MdStyle.Highlight => "==",
                    _ => null,
                };
            if (marker is null) return false;
            opens.Add(marker);
            closes.Add(marker);
        }
        string closing = string.Concat(Enumerable.Reverse(closes)), opening = string.Concat(opens);
        string first = text[..left] + closing, second = opening + text[right..];
        int a = VisibleBefore(left), b = VisibleBefore(right);
        if (!Same(first, 0, a) || !Same(second, b, shown.Length)) return false;
        doc.Replace(line.Offset + left, right - left, closing + opening);
        editor.CaretOffset = line.Offset + left + closing.Length;
        return true;
    }

    /// <summary>
    /// Joins neighbouring spans of the same style on a line ("**Prost****y**" → "**Prosty**"), when the line then
    /// shows the same text with the whole joined range in that style.
    /// </summary>
    public static void MergeAdjacentSpans(TextDocument doc, MarkdownView view, int lineNumber, Func<string, LineRender?>? parser = null)
    {
        var parse = parser ?? ParserFor(view, doc, lineNumber);
        var line = doc.GetLineByNumber(lineNumber);
        string text = doc.GetText(line);
        string merged = MergedSpans(text, parse);
        if (merged != text) ReplaceDifference(doc, line.Offset, text, merged);
    }

    /// <summary>
    /// <paramref name="text"/> with neighbouring spans of the same style joined ("**Prost****y**" → "**Prosty**"),
    /// where the line then shows the same text with the whole joined range in that style. Other Markdown readers
    /// (CommonMark, GitHub) show "**a****b**" with its stars.
    /// </summary>
    internal static string MergedSpans(string text, Func<string, LineRender?> parse)
    {
        for (int guard = 0; guard < 20; guard++)
        {
            if (parse(text) is not { } render) return text;
            string? merged = null;
            foreach (var s1 in render.Styles)
            {
                var kind = s1.Style & MergeableStyles;
                if (kind == 0 || (s1.Style & (MdStyle.Code | MdStyle.Link)) != 0) continue;
                var close1 = render.Hidden.FirstOrDefault(h => h.Start == s1.End);
                if (close1.Length == 0) continue;
                var open2 = render.Hidden.FirstOrDefault(h => h.Start == close1.End);
                if (open2.Length == 0 || text.Substring(close1.Start, close1.Length) != text.Substring(open2.Start, open2.Length)) continue;
                if (!render.Styles.Any(s2 => s2.Start == open2.End && (s2.Style & MergeableStyles) == kind)) continue;
                string candidate = text[..close1.Start] + text[open2.End..];
                if (parse(candidate) is not { } after) continue;
                var (oldText, _) = InlineStyleEdit.Visible(text, render);
                var (newText, newStyles) = InlineStyleEdit.Visible(candidate, after);
                if (oldText != newText) continue;
                // The joined range keeps the style.
                int from = 0;
                for (int i = 0; i < s1.Start; i++) if (!render.IsHidden(i)) from++;
                var s2 = render.Styles.First(s => s.Start == open2.End);
                int count = 0;
                for (int i = s1.Start; i < s2.End; i++) if (!render.IsHidden(i)) count++;
                bool ok = true;
                for (int i = from; i < from + count && ok; i++) ok = (newStyles[i] & kind) == kind;
                if (!ok) continue;
                merged = candidate;
                break;
            }
            if (merged is null) return text;
            text = merged;
        }
        return text;
    }

    private static bool EmptiesSpan(LineRender render, int charCol) =>
        render.Styles.Any(s => s.Start == charCol && s.End == charCol + 1 &&
                               render.Hidden.Any(h => h.End == s.Start) && render.Hidden.Any(h => h.Start == s.End));

}

public enum TableCommand
{
    Split,
    InsertRowAbove,
    InsertRowBelow,
    InsertColumnLeft,
    InsertColumnRight,
    DeleteRow,
    DeleteColumn,
    DeleteTable,
    MoveRowUp,
    MoveRowDown,
    MoveColumnLeft,
    MoveColumnRight,
    FormatInSource,
}
