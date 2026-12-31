using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    // ---------------------------------------------------------------- line operations

    /// <summary>First and last (1-based) line touched by the selection, or the caret line.</summary>
    private (int First, int Last) SelectedLineRange()
    {
        var doc = Editor.Document;
        if (Editor.SelectionLength == 0)
        {
            int l = Editor.TextArea.Caret.Line;
            return (l, l);
        }
        var seg = Editor.TextArea.Selection.SurroundingSegment;
        int first = doc.GetLineByOffset(seg.Offset).LineNumber;
        var lastLine = doc.GetLineByOffset(seg.EndOffset);
        int last = lastLine.LineNumber;
        // A selection ending at column 1 does not include that line.
        if (last > first && seg.EndOffset == lastLine.Offset) last--;
        return (first, last);
    }

    private string NewLineAt(int lineNumber) => NewLines.At(Editor.Document, lineNumber);

    private void DuplicateLines()
    {
        var doc = Editor.Document;
        if (Editor.SelectionLength > 0 && !Editor.TextArea.Selection.IsMultiline)
        {
            int start = Editor.SelectionStart;
            string sel = Editor.SelectedText;
            doc.Insert(start + sel.Length, sel);
            return;
        }
        var (first, last) = SelectedLineRange();
        var fl = doc.GetLineByNumber(first);
        var ll = doc.GetLineByNumber(last);
        string block = doc.GetText(fl.Offset, ll.EndOffset - fl.Offset);
        doc.Insert(ll.EndOffset, NewLineAt(last) + block);
    }

    private void DeleteLines()
    {
        var doc = Editor.Document;
        var (first, last) = SelectedLineRange();
        var fl = doc.GetLineByNumber(first);
        var ll = doc.GetLineByNumber(last);
        int start = fl.Offset, end = ll.EndOffset + ll.DelimiterLength;
        if (ll.DelimiterLength == 0 && fl.PreviousLine is { } prev) start = prev.EndOffset;
        doc.Remove(start, end - start);
    }

    private void MoveLines(int direction)
    {
        var doc = Editor.Document;
        var (first, last) = SelectedLineRange();
        if (direction < 0 && first == 1 || direction > 0 && last == doc.LineCount) return;
        // The last row of a CSV file stays the last: past the end of the file it left an empty row in the table.
        if (direction > 0 && _active is { IsCsv: true } && last == doc.LineCount - 1 && doc.GetLineByNumber(doc.LineCount).Length == 0) return;
        var area = Editor.TextArea;
        int caretLine = area.Caret.Line, caretCol = area.Caret.Column;
        bool hadSelection = Editor.SelectionLength > 0;

        var fl = doc.GetLineByNumber(first);
        var ll = doc.GetLineByNumber(last);
        string block = doc.GetText(fl.Offset, ll.Length + ll.EndOffset - fl.Offset - ll.Length);
        using (doc.RunUpdate())
        {
            if (direction < 0)
            {
                var above = doc.GetLineByNumber(first - 1);
                string aboveText = doc.GetText(above);
                string nlAbove = doc.GetText(above.EndOffset, above.DelimiterLength);
                // Replace "above\nblock" with "block\nabove" keeping each line's own terminator.
                doc.Replace(above.Offset, ll.EndOffset - above.Offset, block + nlAbove + aboveText);
            }
            else
            {
                var below = doc.GetLineByNumber(last + 1);
                string belowText = doc.GetText(below);
                string nlBlock = doc.GetText(ll.EndOffset, ll.DelimiterLength);
                doc.Replace(fl.Offset, below.EndOffset - fl.Offset, belowText + nlBlock + block);
            }
        }
        int newFirst = first + direction, newLast = last + direction;
        area.Caret.Position = new TextViewPosition(caretLine + direction, caretCol);
        if (hadSelection)
        {
            var nf = doc.GetLineByNumber(newFirst);
            var nl = doc.GetLineByNumber(newLast);
            Editor.Select(nf.Offset, nl.EndOffset - nf.Offset);
        }
    }

    /// <summary>The comment signs of the language the document is shown as ("Display as"), else of its file's type.</summary>
    private (string? Line, string? BlockStart, string? BlockEnd) CommentTokens()
    {
        if (_active?.SyntaxOverride is { } syntax)
        {
            var extensions = syntax == EditorDocument.MarkdownSyntax ? [".md"]
                : _textMateRegistry.GetAvailableLanguages().FirstOrDefault(l => l.Id == syntax)?.Extensions ?? [];
            foreach (string extension in extensions)
                if (CommentTokens(extension.ToLowerInvariant()) is { } known) return known;
        }
        return CommentTokens(Path.GetExtension(_active?.FilePath ?? "").ToLowerInvariant()) ?? ("#", null, null);
    }

    private static (string? Line, string? BlockStart, string? BlockEnd)? CommentTokens(string extension)
    {
        return extension switch
        {
            ".cs" or ".c" or ".h" or ".cpp" or ".hpp" or ".cc" or ".cxx" or ".java" or ".js" or ".mjs" or ".ts" or ".tsx" or ".jsx"
                or ".go" or ".rs" or ".swift" or ".kt" or ".kts" or ".scala" or ".dart" or ".php" or ".fs" or ".groovy" or ".gradle"
                or ".json" or ".jsonc" or ".proto" or ".zig" or ".v" or ".sv" => ("//", "/*", "*/"),
            ".css" or ".scss" or ".less" => (null, "/*", "*/"),
            ".py" or ".ps1" or ".psm1" or ".sh" or ".bash" or ".zsh" or ".yml" or ".yaml" or ".toml" or ".r" or ".pl" or ".rb"
                or ".cmake" or ".mk" or ".dockerfile" or ".conf" or ".properties" or ".gitignore" or ".tf" or ".nim" => ("#", null, null),
            ".sql" or ".lua" or ".hs" or ".elm" => ("--", null, null),
            ".ini" or ".asm" or ".s" or ".reg" => (";", null, null),
            ".bat" or ".cmd" => ("REM ", null, null),
            ".vb" or ".vbs" => ("'", null, null),
            ".tex" or ".erl" => ("%", null, null),
            ".html" or ".htm" or ".xml" or ".xaml" or ".axaml" or ".csproj" or ".props" or ".targets" or ".svg" or ".md" or ".vue" or ".config" => (null, "<!--", "-->"),
            _ => null,
        };
    }

    /// <summary>Toggles (null), adds (true) or removes (false) line comments on the selected lines.</summary>
    private void ToggleComment(bool? add)
    {
        var (lineToken, blockStart, blockEnd) = CommentTokens();
        var doc = Editor.Document;
        var (first, last) = SelectedLineRange();
        if (lineToken is null && blockStart is not null && blockEnd is not null)
        {
            ToggleBlockComment(first, last, blockStart, blockEnd, add);
            return;
        }
        if (lineToken is null) return;
        string token = lineToken.TrimEnd();

        var lines = Enumerable.Range(first, last - first + 1).Select(doc.GetLineByNumber).ToList();
        bool allCommented = lines.Where(l => doc.GetText(l).Trim().Length > 0)
            .All(l => doc.GetText(l).TrimStart().StartsWith(token, StringComparison.Ordinal));
        bool doAdd = add ?? !allCommented;
        int indent = lines.Where(l => doc.GetText(l).Trim().Length > 0)
            .Select(l => doc.GetText(l).TakeWhile(c => c is ' ' or '\t').Count()).DefaultIfEmpty(0).Min();

        using (doc.RunUpdate())
        {
            foreach (var l in lines)
            {
                string text = doc.GetText(l);
                if (text.Trim().Length == 0) continue;
                if (doAdd)
                {
                    doc.Insert(l.Offset + indent, token + " ");
                }
                else
                {
                    int i = text.TakeWhile(c => c is ' ' or '\t').Count();
                    if (!text.AsSpan(i).StartsWith(token, StringComparison.Ordinal)) continue;
                    int len = token.Length + (i + token.Length < text.Length && text[i + token.Length] == ' ' ? 1 : 0);
                    doc.Remove(l.Offset + i, len);
                }
            }
        }
    }

    private void ToggleBlockComment(int first, int last, string start, string end, bool? add)
    {
        var doc = Editor.Document;
        var fl = doc.GetLineByNumber(first);
        var ll = doc.GetLineByNumber(last);
        int s = Editor.SelectionLength > 0 ? Editor.SelectionStart : fl.Offset;
        int e = Editor.SelectionLength > 0 ? Editor.SelectionStart + Editor.SelectionLength : ll.EndOffset;
        string text = doc.GetText(s, e - s);
        string trimmed = text.Trim();
        bool commented = trimmed.StartsWith(start, StringComparison.Ordinal) && trimmed.EndsWith(end, StringComparison.Ordinal);
        if (add ?? !commented)
        {
            using (doc.RunUpdate())
            {
                doc.Insert(e, " " + end);
                doc.Insert(s, start + " ");
            }
        }
        else if (commented)
        {
            int a = text.IndexOf(start, StringComparison.Ordinal);
            int b = text.LastIndexOf(end, StringComparison.Ordinal);
            string inner = text[(a + start.Length)..b];
            if (inner.StartsWith(' ')) inner = inner[1..];
            if (inner.EndsWith(' ')) inner = inner[..^1];
            doc.Replace(s, e - s, text[..a] + inner + text[(b + end.Length)..]);
        }
    }

    private void ChangeCase(bool upper)
    {
        var area = Editor.TextArea;
        var doc = Editor.Document;
        if (area.Selection.IsEmpty)
        {
            int c = Editor.CaretOffset;
            if (c >= doc.TextLength) return;
            string ch = doc.GetText(c, 1);
            doc.Replace(c, 1, upper ? ch.ToUpperInvariant() : ch.ToLowerInvariant());
            return;
        }
        using (doc.RunUpdate())
        {
            foreach (var seg in area.Selection.Segments.Reverse().ToList())
            {
                string t = doc.GetText(seg.StartOffset, seg.Length);
                doc.Replace(seg.StartOffset, seg.Length, upper ? t.ToUpper(System.Globalization.CultureInfo.CurrentCulture) : t.ToLower(System.Globalization.CultureInfo.CurrentCulture));
            }
        }
    }

    private void TrimTrailingWhitespace()
    {
        var doc = Editor.Document;
        var edits = new List<(int Offset, int Length, string Text)>();
        foreach (var line in doc.Lines)
        {
            string t = doc.GetText(line);
            int n = t.Length;
            while (n > 0 && t[n - 1] is ' ' or '\t') n--;
            // A Markdown hard line break (two or more trailing spaces) is significant: two spaces are kept.
            if (_active?.IsMarkdown == true && t.Length - n >= 2 && t.AsSpan(n).Trim(' ').IsEmpty) n += 2;
            if (n < t.Length) edits.Add((line.Offset + n, t.Length - n, ""));
        }
        ReplaceAtOnce(doc, edits);
    }

    private async Task GoToLineAsync()
    {
        if (ActiveHex is not null) { await HexGoToAsync(); return; }
        var input = await Dialogs.Input(this, Loc.T("Menu.Search.GotoLine"), Loc.T("GotoLine.Prompt", Editor.Document.LineCount), Editor.TextArea.Caret.Line.ToString());
        if (input is null) return;
        var parts = input.Split(':', ',');
        if (!int.TryParse(parts[0].Trim(), out int line)) return;
        int col = parts.Length > 1 && int.TryParse(parts[1].Trim(), out int c) ? c : 1;
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        Editor.TextArea.Caret.Position = new TextViewPosition(line, Math.Max(1, col));
        Editor.ScrollTo(line, col);
        Editor.Focus();
    }

    private void GoToMatchingBrace()
    {
        var doc = Editor.Document;
        int offset = Editor.CaretOffset;
        const string open = "([{<", close = ")]}>";
        for (int probe = offset; probe >= Math.Max(0, offset - 1); probe--)
        {
            if (probe >= doc.TextLength) continue;
            char c = doc.GetCharAt(probe);
            int oi = open.IndexOf(c), ci = close.IndexOf(c);
            if (oi < 0 && ci < 0) continue;
            bool forward = oi >= 0;
            char me = c, other = forward ? close[oi] : open[ci];
            int depth = 0;
            for (int i = probe; forward ? i < doc.TextLength : i >= 0; i += forward ? 1 : -1)
            {
                char x = doc.GetCharAt(i);
                if (x == me) depth++;
                else if (x == other && --depth == 0)
                {
                    Editor.CaretOffset = forward ? i + 1 : i;
                    Editor.TextArea.Caret.BringCaretToView();
                    return;
                }
            }
            return;
        }
    }

    // ---------------------------------------------------------------- bookmarks

    private readonly Dictionary<AvaloniaEdit.Document.TextDocument, TextSegmentCollection<TextSegment>> _bookmarks = new();
    private BookmarkRenderer? _bookmarkRenderer;

    private TextSegmentCollection<TextSegment> Bookmarks
    {
        get
        {
            if (!_bookmarks.TryGetValue(Editor.Document, out var set))
            {
                set = new TextSegmentCollection<TextSegment>(Editor.Document);
                _bookmarks[Editor.Document] = set;
            }
            if (_bookmarkRenderer is null)
            {
                _bookmarkRenderer = new BookmarkRenderer(this);
                Editor.TextArea.TextView.BackgroundRenderers.Add(_bookmarkRenderer);
            }
            return set;
        }
    }

    internal TextSegmentCollection<TextSegment>? CurrentBookmarks => _bookmarks.GetValueOrDefault(Editor.Document);

    private void ToggleBookmark()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var set = Bookmarks;
        var existing = set.FindSegmentsContaining(line.Offset).FirstOrDefault(s => Editor.Document.GetLineByOffset(s.StartOffset).LineNumber == line.LineNumber);
        if (existing is not null) set.Remove(existing);
        else set.Add(new TextSegment { StartOffset = line.Offset, Length = 0 });
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    private void GoToBookmark(int direction)
    {
        var set = Bookmarks;
        if (set.Count == 0) return;
        int caretLine = Editor.TextArea.Caret.Line;
        var lines = set.Select(s => Editor.Document.GetLineByOffset(s.StartOffset).LineNumber).Distinct().OrderBy(l => l).ToList();
        int target = direction > 0
            ? lines.FirstOrDefault(l => l > caretLine, lines[0])
            : lines.LastOrDefault(l => l < caretLine, lines[^1]);
        Editor.TextArea.Caret.Position = new TextViewPosition(target, 1);
        Editor.ScrollTo(target, 1);
    }

    private void ClearBookmarks()
    {
        Bookmarks.Clear();
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    private sealed class BookmarkRenderer(MainWindow window) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            var set = window.CurrentBookmarks;
            if (set is null || set.Count == 0 || !textView.VisualLinesValid) return;
            var brush = window.Palette.Accent;
            foreach (var vl in textView.VisualLines)
            {
                var dl = vl.FirstDocumentLine;
                if (!set.FindSegmentsContaining(dl.Offset).Any() && !set.FindOverlappingSegments(dl.Offset, dl.Length).Any()) continue;
                double y = vl.VisualTop - textView.VerticalOffset;
                drawingContext.FillRectangle(brush, new Rect(0, y, 3, vl.Height));
            }
        }
    }

    // ---------------------------------------------------------------- view options

    private void ToggleWordWrap()
    {
        bool csvGrid = _markdown is { Csv: not null };
        _settings.WordWrap = !(_active is { IsLarge: false } && !csvGrid ? Editor.WordWrap : _settings.WordWrap);
        ApplyWordWrap();
        SyncSecondaryOptions();
    }

    /// <summary>
    /// Word wrap for the document shown: a CSV file shown as a table never wraps its lines (a record is a line, and the
    /// grid scrolls sideways when it is wider than the window); there the setting makes the columns fit the window.
    /// </summary>
    private void ApplyWordWrap()
    {
        bool csvGrid = _markdown is { Csv: not null };
        Editor.WordWrap = _active is { IsLarge: false } && _settings.WordWrap && !csvGrid;
        if (csvGrid) _markdown!.FitTablesToWindow = _settings.WordWrap;
    }

    private EelDitor.App.Editor.WhitespaceMarks? _whitespaceMarks;

    /// <summary>The end-of-line marks are shown (View → Show line endings).</summary>
    internal bool ShowsEndOfLine => _whitespaceMarks?.LineEnds == true;

    /// <summary>The marks for spaces and tabs are shown (View → Show spaces and tabs).</summary>
    internal bool ShowsSpaces => _whitespaceMarks?.Spaces == true;

    private void SetWhitespace(bool spaces, bool eol)
    {
        _whitespaceMarks!.Spaces = spaces;
        _whitespaceMarks.LineEnds = eol;
        if (_cellWhitespaceMarks is { } marks)
        {
            marks.Spaces = spaces;
            marks.LineEnds = eol;
        }
        _settings.ShowSpacesAndTabs = spaces;
        _settings.ShowEndOfLine = eol;
        _diffView?.SetWhitespace(spaces, eol);
        SyncSecondaryOptions();
        RefreshCommandStates();
    }

    private void ToggleAllCharacters()
    {
        bool all = ShowsSpaces && ShowsEndOfLine;
        SetWhitespace(!all, !all);
    }

    /// <summary>View → Images: how large images in Markdown are drawn; the views are laid out again.</summary>
    internal void SetImageScale(ImageScale scale)
    {
        _settings.ImageScale = WidgetGenerator.Scale = scale;
        Editor.TextArea.TextView.Redraw();
        _secondaryEditor?.TextArea.TextView.Redraw();
        RefreshCommandStates();
    }

    private void ToggleLineNumbers()
    {
        Editor.ShowLineNumbers = !Editor.ShowLineNumbers;
        _settings.ShowLineNumbers = Editor.ShowLineNumbers;
    }

    private void ToggleCurrentLine()
    {
        _settings.HighlightCurrentLine = !_settings.HighlightCurrentLine;
        // On a grid row the band is off for the moment; the Markdown view applies the choice when the caret leaves it.
        if (_markdown is not null) _markdown.SetCurrentLineHighlight(_settings.HighlightCurrentLine);
        else Editor.Options.HighlightCurrentLine = _settings.HighlightCurrentLine;
        SyncSecondaryOptions();
    }

    private double _sidebarWidthBeforeHide = 260;

    private void ToggleSidebar()
    {
        var col = MainGrid.ColumnDefinitions[0];
        if (col.Width.Value > 0)
        {
            _sidebarWidthBeforeHide = col.ActualWidth;
            col.Width = new GridLength(0);
        }
        else col.Width = new GridLength(_sidebarWidthBeforeHide);
    }

    private bool SidebarCollapsed => MainGrid.ColumnDefinitions[0].Width.Value == 0;

    private void SetupSidebarButtons()
    {
        var col = MainGrid.ColumnDefinitions[0];
        _sidebarWidthBeforeHide = col.Width.Value;
        ToolTip.SetTip(SideCollapse, Loc.T("Side.Collapse") + " (Ctrl+Shift+B)");
        ToolTip.SetTip(SideExpand, Loc.T("Side.Expand") + " (Ctrl+Shift+B)");
        SideCollapse.Click += (_, _) => { ToggleSidebar(); Editor.TextArea.Focus(); };
        SideExpand.Click += (_, _) => { ToggleSidebar(); Editor.TextArea.Focus(); };
        // Also when the menu, the keyboard or the splitter changes the width.
        col.PropertyChanged += (_, e) => { if (e.Property == ColumnDefinition.WidthProperty) ShowSidebarButtons(); };
        if (_settings.SidebarCollapsed) col.Width = new GridLength(0);
        ShowSidebarButtons();
    }

    private void ShowSidebarButtons()
    {
        SideStrip.IsVisible = SidebarCollapsed;
        SideCollapse.IsVisible = !SidebarCollapsed;
    }

    /// <summary>The zoom keys and commands: of the file's history while the keyboard is in it, else of the text.</summary>
    private void ZoomHere(int step)
    {
        if (ResultsHost.Child is HistoryPanel { IsKeyboardFocusWithin: true } history) history.Zoom(step);
        else Zoom(step);
    }

    private void SaveLogTextSize(double size)
    {
        _settings.GitLogFontSize = size;
        SettingsStore.Save(_settings);
    }

    private void Zoom(int step)
    {
        Editor.FontSize = step == 0 ? AppSettings.DefaultFontSize : Math.Clamp(Editor.FontSize + step, 6, 48);
        _settings.FontSize = Editor.FontSize;
        SchedulePreview();
        _diffView?.SetFontSize(Editor.FontSize);
        _diffLinePanel?.SetFont(Editor.FontFamily, Editor.FontSize);
        SetStatusMessage($"{Editor.FontSize:0} px");
    }

    private void CycleVisual(int direction)
    {
        var order = _files.VisualOrder().ToList();
        if (order.Count == 0) return;
        int i = _active is null ? -1 : order.IndexOf(_active);
        Activate(order[((i + direction) % order.Count + order.Count) % order.Count]);
    }

    private void SetTheme(AppTheme theme)
    {
        _settings.Theme = theme;
        App.ApplyTheme(theme);
        RefreshCommandStates();
    }

    private async Task CopyToClipboardAsync(string? text)
    {
        if (text is null || Clipboard is null) return;
        await Clipboard.SetTextAsync(text);
        SetStatusMessage(Loc.T("Status.Copied"));
    }

    private static void RevealInFileManager(string? path, bool isDirectory = false)
    {
        if (path is null) return;
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(EelDitor.Core.Files.Executables.System("explorer.exe"), isDirectory ? $"\"{path}\"" : $"/select,\"{path}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", isDirectory ? new[] { path } : ["-R", path]);
            else
                Process.Start("xdg-open", isDirectory ? path : Path.GetDirectoryName(path) ?? path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private SpecialCharacters? _specialCharacters;

    /// <summary>The special-character window (one at a time; it stays open while characters are inserted).</summary>
    private void ShowSpecialCharacters()
    {
        if (_specialCharacters is { } open) { open.Activate(); return; }
        var window = _specialCharacters = new SpecialCharacters(InsertCharacter, _settings.RecentCharacters, Editor.FontFamily);
        window.Closed += (_, _) =>
        {
            _specialCharacters = null;
            if (CellEditor is { } cell) cell.TextArea.Focus(); // back to the cell being edited
            else Editor.Focus();
        };
        window.Show(this);
    }

    /// <summary>Puts a character at the caret (over the selection), into the cell being edited if there is one.</summary>
    internal void InsertCharacter(string text)
    {
        var editor = CellEditor ?? Editor;
        if (editor.IsReadOnly) return;
        editor.TextArea.Selection.ReplaceSelectionWithText(text);
        editor.TextArea.Caret.BringCaretToView();
    }

    // ---------------------------------------------------------------- markdown

    private void ClearFormatting()
    {
        if (_markdown is null || Editor.IsReadOnly) return;
        (int cleared, int skipped) result;
        if (CellEditor is { } cellEditor && _cellView is { } cellView)
        {
            // A table cell being edited: its own text (from the menu or toolbar).
            result = MarkdownCommands.ClearFormatting(cellEditor, cellView);
            FocusEditor();
        }
        else result = EditSelectedCellContents(() => MarkdownCommands.ClearFormatting(Editor, _markdown));
        var (cleared, skipped) = result;
        SetStatusMessage(skipped > 0 ? Loc.T("Md.ClearedSkipped", cleared, skipped) : Loc.T("Md.Cleared", cleared));
    }

    private void ConvertStyle(MdStyle from, MdStyle to)
    {
        if (_markdown is null || Editor.IsReadOnly) return;
        var result = EditSelectedCellContents(() => MarkdownCommands.ConvertStyle(Editor, _markdown, from, to));
        var (converted, skipped) = result;
        SetStatusMessage(skipped > 0 ? Loc.T("Convert.DoneSkipped", converted, skipped) : Loc.T("Convert.Done", converted));
    }

    private void MdStyleToggle(string marker, MdStyle style)
    {
        if (_markdown is null) return;
        int failed;
        if (CellEditor is { } cellEditor && _cellView is { } cellView)
        {
            // A table cell being edited: the style goes to the selected text there, not to the whole cell.
            failed = MarkdownCommands.ToggleStyle(cellEditor, cellView, marker, style);
            FocusEditor();
        }
        else failed = EditSelectedCellContents(() => MarkdownCommands.ToggleStyle(Editor, _markdown, marker, style));
        if (failed > 0) SetStatusMessage(Loc.T("Md.StyleSkipped", failed));
    }

    /// <summary>CSV: the first row is a header or data (the guess overridden, kept for the file in the session).</summary>
    private void ToggleCsvHeader()
    {
        if (_active is not { IsCsv: true } doc || _markdown is not { Csv: not null } view) return;
        doc.CsvHeader = !(view.Model.Tables is [{ HasHeader: true }]);
        CloseCellEditor();
        _markdown.Dispose();
        _markdown = CreateMarkdownView(doc);
        ApplyWordWrap();
        ScheduleSessionSave();
        RefreshCommandStates();
        UpdateStatus(); // the header is not counted in the rows
    }

    private void ToggleMarkdownRaw()
    {
        _settings.MarkdownRaw = !_settings.MarkdownRaw;
        if (_active is { IsMarkdown: true, IsLarge: false } or { IsCsv: true, IsLarge: false })
        {
            _markdown?.Dispose();
            _markdown = _settings.MarkdownRaw ? null : CreateMarkdownView(_active);
            if (_cyrillicView is not null) ApplyCyrillicView(_active);
            ApplyWordWrap();
        }
        RefreshSecondarySyntax();
        RefreshCommandStates();
        UpdateStatus();
    }

    private async Task InsertTableAsync()
    {
        var input = await Dialogs.Input(this, Loc.T("Menu.Md.Table.Insert"), Loc.T("Table.SizePrompt"), "3x2");
        if (input is null) return;
        var parts = input.ToLowerInvariant().Split('x', '×', '*', ' ');
        if (parts.Length < 2 || !int.TryParse(parts[0], out int cols) || !int.TryParse(parts[^1], out int rows)) return;
        MarkdownCommands.InsertTable(Editor, Math.Clamp(cols, 1, 50), Math.Clamp(rows, 0, 500), Loc.T("Table.ColumnHeader"), _markdown);
        Editor.Focus();
    }

    private TableSelectionRenderer? _tableSelection;
    private bool _keepingCells;

    private sealed record CellSelectionState(
        GridTextSelection.Point? Anchor, GridTextSelection.Point? Active,
        int CaretOffset, int TableLine, int RowLine, int Column, CellRange[] Ranges)
    {
        public bool IsSelected => Anchor is { } a && Active is { } b && a != b || Ranges.Length > 0;
    }

    private CellSelectionState CaptureCellSelection()
    {
        var grid = _markdown?.GridSelection;
        var text = _tableSelection;
        return new(grid?.Anchor, grid?.Active, Editor.CaretOffset, text?.TableLine ?? -1, text?.RowLine ?? -1, text?.Column ?? -1,
            text?.Ranges.ToArray() ?? []);
    }

    private void ApplyWithCellSelectionUndo(Action edit)
    {
        var before = CaptureCellSelection();
        if (!before.IsSelected) { edit(); return; }
        var doc = Editor.Document;
        var after = before;
        void Restore(CellSelectionState state) => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(Editor.Document, doc) || _markdown is not { } view) return;
            Editor.CaretOffset = Math.Clamp(state.CaretOffset, 0, doc.TextLength);
            view.GridSelection.Clear();
            if (view.TablesAsGrid && state.Anchor is { } anchor && state.Active is { } active)
                view.GridSelection.Select(anchor, active);
            if (_tableSelection is { } text)
            {
                text.TableLine = state.TableLine;
                text.RowLine = state.RowLine;
                text.Column = state.Column;
                text.Ranges = view.TablesAsGrid ? [] : [.. state.Ranges];
                Editor.TextArea.TextView.InvalidateLayer(text.Layer);
            }
        }, DispatcherPriority.Send);

        doc.UndoStack.StartUndoGroup();
        try
        {
            doc.UndoStack.PushOptional(new CellSelectionUndo(() => Restore(before), () => Restore(after)));
            edit();
            after = CaptureCellSelection();
        }
        finally { doc.UndoStack.EndUndoGroup(); }
    }

    private sealed class CellSelectionUndo(Action undo, Action redo) : IUndoableOperation
    {
        public void Undo() => undo();
        public void Redo() => redo();
    }

    private T EditSelectedCellContents<T>(Func<T> edit)
    {
        T result = default!;
        ApplyWithCellSelectionUndo(() =>
        {
            using var selection = KeepCellSelection();
            result = edit();
        });
        return result;
    }

    private bool ClearSelectedCells()
    {
        if (_markdown is not { } view || Editor.SelectionLength > 0
            || MarkdownCommands.TableAtCaret(Editor, view) is not var (table, row, column)) return false;

        var block = SelectedCellBlock();
        if (block is null)
        {
            if (!view.TablesAsGrid || view.GridSelection.HasSelection || table.Rows[row].Kind == MdLineKind.TableSeparator)
                return false;
            block = ([table.Rows[row].LineIndex + 1], column, column);
        }
        if (Editor.IsReadOnly) return true;
        ClearCellBlock(view, block.Value);
        return true;
    }

    private void ClearCellBlock(MarkdownView view, (List<int> Lines, int FirstCell, int LastCell) block)
    {
        var (lines, first, last) = block;
        if (lines.Count == 0 || view.Model.TableAtLine(lines[0] - 1) is not { } table) return;
        var caret = MarkdownCommands.TableAtCaret(Editor, view);
        var edits = table.Syntax == TableSyntax.Csv
            ? CsvEdit.ClearCells(table, view.Source, lines.Select(line => line - 1), first, last)
            : TableEditor.ClearCells(table, view.Source, lines.Select(line => line - 1), first, last);
        if (edits.Count == 0) return;

        ApplyWithCellSelectionUndo(() =>
        {
            using var selection = KeepCellSelection();
            MarkdownCommands.Apply(Editor.Document, edits);
            if (caret is not { } location || !ReferenceEquals(table, location.Table)) return;
            int rowIndex = table.Rows[location.Row].LineIndex, column = location.Column;
            var line = Editor.Document.GetLineByNumber(rowIndex + 1);
            if (view.Model.TableAtLine(rowIndex)?.RowAtLine(rowIndex) is { } updated && column < updated.Cells.Count)
                Editor.CaretOffset = line.Offset + updated.Cells[column].ContentStart(Editor.Document.GetText(line));
        });
    }

    private bool DeleteSelectedTableParts(TableCommand command)
    {
        if (command is not (TableCommand.DeleteRow or TableCommand.DeleteColumn) || _markdown is not { } view
            || SelectedCellBlock() is not { } block
            || view.Model.TableAtLine(block.Lines[0] - 1) is not { } table) return false;
        if (Editor.IsReadOnly) return true;

        bool csv = table.Syntax == TableSyntax.Csv;
        // A CSV file is the table: it is not deleted as a whole (all its columns).
        if (csv && command == TableCommand.DeleteColumn && block.FirstCell == 0 && block.LastCell >= table.ColumnCount - 1) return true;
        if (command == TableCommand.DeleteColumn && block.FirstCell == 0 && block.LastCell >= table.ColumnCount - 1)
        {
            MarkdownCommands.RunTableCommand(Editor, view, TableCommand.DeleteTable);
            return true;
        }

        var edits = csv
            ? command == TableCommand.DeleteColumn
                ? CsvEdit.DeleteColumns(table, view.Source, block.FirstCell, block.LastCell)
                : CsvEdit.DeleteRows(table, block.Lines.Select(line => line - 1))
            : command == TableCommand.DeleteColumn
                ? TableEditor.DeleteColumns(table, block.FirstCell, block.LastCell)
                : block.Lines.SelectMany(line => TableEditor.DeleteRow(table, line - 1 - table.FirstLine)).ToList();
        if (edits.Count == 0) return true;
        view.GridSelection.Clear();
        if (_tableSelection is { } selection)
        {
            selection.Ranges = [];
            Editor.TextArea.TextView.InvalidateLayer(selection.Layer);
        }
        MarkdownCommands.Apply(Editor.Document, edits);
        return true;
    }

    /// <summary>
    /// Keeps the selected cells (a grid selection, or Select column / row in a table shown as text) while a style
    /// command changes them, so the next command applies to the same cells. A text-mode selection is held as source
    /// ranges, so they are recomputed for the changed text afterwards.
    /// </summary>
    private IDisposable KeepCellSelection()
    {
        var grid = _markdown?.GridSelection.KeepWhileStyling();
        _keepingCells = true;
        return new Disposer(() =>
        {
            _keepingCells = false;
            grid?.Dispose();
            if (_tableSelection is not { Ranges.Count: > 0 } sel || _markdown?.Model.TableAtLine(sel.TableLine) is not { } table) return;
            sel.Ranges = sel.Column >= 0 ? [.. TableEditor.ColumnRanges(table, sel.Column)]
                : table.RowAtLine(sel.RowLine) is { } r ? [.. TableEditor.RowRanges(table, sel.RowLine - table.FirstLine)] : [];
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        });
    }

    private sealed class Disposer(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>Highlights a table column (or row) for styling or copying.</summary>
    private void SelectTablePart(bool column)
    {
        if (_markdown is null || MarkdownCommands.TableAtCaret(Editor, _markdown) is not var (table, row, col)) return;
        Editor.TextArea.ClearSelection();
        if (_markdown.TablesAsGrid)
        {
            // A table drawn as a grid shows no source text: the grid's own selection takes the cells (Ctrl+C copies them).
            int line = table.Rows[row].LineIndex + 1;
            int cells = Math.Max(1, table.ColumnCount);
            if (column) _markdown.GridSelection.Select(new(table.FirstLine + 1, col, 0), new(table.LastLine + 1, col, 0));
            else _markdown.GridSelection.Select(new(line, 0, 0), new(line, cells - 1, 0));
            SetStatusMessage(Loc.T(column ? "Table.ColumnSelected" : "Table.RowSelected"));
            return;
        }
        var ranges = column ? TableEditor.ColumnRanges(table, col) : TableEditor.RowRanges(table, row);
        if (_tableSelection is null)
        {
            _tableSelection = new TableSelectionRenderer(this);
            Editor.TextArea.TextView.BackgroundRenderers.Add(_tableSelection);
            // The selected cells are places in the text as it was: moving the caret, or the text changing by anything
            // but a style command on those cells (a file reloaded from the disk, another document shown), ends it.
            void Drop()
            {
                if (_tableSelection.Ranges.Count > 0 && !_keepingCells)
                {
                    _tableSelection.Ranges = [];
                    Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                }
            }
            Editor.TextArea.Caret.PositionChanged += (_, _) => Drop();
            Editor.TextChanged += (_, _) => Drop();
        }
        _tableSelection.Ranges = ranges.ToList();
        _tableSelection.Column = column ? col : -1;
        _tableSelection.TableLine = table.FirstLine;
        _tableSelection.RowLine = table.Rows[row].LineIndex;
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        SetStatusMessage(Loc.T(column ? "Table.ColumnSelected" : "Table.RowSelected"));
    }

    private async Task CopyTableColumnAsync()
    {
        if (_markdown is null || MarkdownCommands.TableAtCaret(Editor, _markdown) is not var (table, _, col)) return;
        var lines = table.Rows.Where(r => r.Kind != MdLineKind.TableSeparator).Select(r => r.LineIndex + 1).ToList();
        await CopyCellsAsync((lines, col, col));
    }

    private sealed class TableSelectionRenderer(MainWindow window) : IBackgroundRenderer
    {
        public List<CellRange> Ranges { get; set; } = [];
        public int Column { get; set; } = -1;
        public int TableLine { get; set; }
        public int RowLine { get; set; }
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Ranges.Count == 0) return;
            var doc = textView.Document;
            var builder = new BackgroundGeometryBuilder { CornerRadius = 2 };
            foreach (var r in Ranges)
            {
                if (r.Line + 1 > doc.LineCount) continue;
                var line = doc.GetLineByNumber(r.Line + 1);
                int s = Math.Min(line.Offset + r.Start, line.EndOffset), e = Math.Min(line.Offset + r.End, line.EndOffset);
                if (e > s) builder.AddSegment(textView, new TextSegment { StartOffset = s, EndOffset = e });
                builder.CloseFigure();
            }
            if (builder.CreateGeometry() is { } g) drawingContext.DrawGeometry(window.Palette.TableSelection, null, g);
        }
    }

    // ---------------------------------------------------------------- dialogs

    private ShortcutsPopup? _shortcuts;

    private void ShowShortcuts()
    {
        if (_shortcuts is null)
        {
            _shortcuts = new ShortcutsPopup(MainGrid, CommandsByMenu());
            EditorHost.Children.Add(_shortcuts.Popup);
        }
        _shortcuts.Show();
    }

    private QuickStartWindow? _quickStart;

    private void ShowQuickStart()
    {
        if (_quickStart is { } open) { open.Activate(); return; }
        _quickStart = new QuickStartWindow(Palette, new FontFamily(_settings.FontFamily));
        _quickStart.Closed += (_, _) => _quickStart = null;
        _quickStart.Show(this);
    }

    /// <summary>Set by the program, not by tests: a new user is greeted.</summary>
    internal bool GreetsNewUsers { get; init; }

    internal const string WelcomeHint = "welcome";

    /// <summary>
    /// The welcome screen, once ever, at a start with nothing to show: not over a file the user has just opened, a restored
    /// session, or a window for a solution, a folder or another program.
    /// </summary>
    internal void WelcomeOnce()
    {
        if (_settings.SeenHints.Contains(WelcomeHint) || _modeKey is not null) return;
        if (_files.Documents is not [{ FilePath: null, Document.TextLength: 0 }]) return;
        _settings.SeenHints.Add(WelcomeHint);
        SettingsStore.Save(_settings);
        ShowQuickStart();
    }

    /// <summary>The size of the log set in the preferences, in what is open already.</summary>
    internal void ApplyLogTextSize()
    {
        double size = _settings.GitLogFontSize;
        (ResultsHost.Child as HistoryPanel)?.SetTextSize(size);
        foreach (var window in OwnedWindows.ToList())
        {
            if (window is GitLogWindow log) log.SetTextSize(size);
            else if (window is GitConsoleWindow console) console.SetTextSize(size);
        }
    }

    private async Task ShowIndentationSettingsAsync()
    {
        var dlg = new IndentationWindow(_settings, Palette);
        await dlg.ShowDialog(this);
        if (!dlg.Saved) return;
        SetIndentation(_settings.UseSpaces, _settings.TabSize);
        // New documents nothing was written in yet are still new.
        foreach (var doc in _files.Documents)
            if (doc is { FilePath: null, Version: null, Document.TextLength: 0 }) doc.Eol = NewLineEndings;
        UpdateStatus();
        SettingsStore.Save(_settings);
    }

    private async Task ShowSettingsAsync()
    {
        var dlg = new SettingsWindow(_settings);
        await dlg.ShowDialog(this);
        if (!dlg.Saved) return;
        Editor.FontFamily = new FontFamily(_settings.FontFamily);
        SymbolWidths.Use(Editor.FontFamily);
        Editor.FontSize = _settings.FontSize;
        _diffView?.SetFontSize(Editor.FontSize);
        _diffLinePanel?.SetFont(Editor.FontFamily, Editor.FontSize);
        ApplyLogTextSize();
        SetIndentation(_settings.UseSpaces, _settings.TabSize);
        App.ApplyTheme(_settings.Theme);
        UpdateNavigationButtons(); // the tabs
        SettingsStore.Save(_settings);
        RefreshCommandStates();
        if (dlg.LanguageChanged)
        {
            // Show the notice in the new language, which is what the user will see after the restart.
            string current = Loc.Language;
            Loc.Load(_settings.Language);
            string notice = Loc.T("Settings.LanguageRestart");
            Loc.Load(current);
            await Dialogs.Info(this, AppInfo.Name, notice);
        }
    }
}
