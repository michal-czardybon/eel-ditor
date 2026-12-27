using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// Editing one table cell in a small Markdown editor over it: used when tables are drawn as grids (word wrap on),
/// where the caret cannot go inside a cell, and available with F2 anywhere in a table.
/// <list type="bullet">
/// <item>The cell's Markdown is shown like in the main editor: markers hidden, bold/italic/code/links styled, and
/// Ctrl+B, Ctrl+I, Ctrl+Shift+X, Ctrl+` toggle styles.</item>
/// <item>Saving goes through <see cref="TableCellEdit.ApplySource"/>: | is escaped, backticks that would swallow
/// the next cells are escaped, and the row must stay the same table row with the other cells unchanged —
/// otherwise nothing is written and the editor says why. Only the changed part of the line is replaced.</item>
/// <item>Enter (and Shift+Enter) starts a new line in the cell (a <c>&lt;br&gt;</c>); Ctrl+Enter, Esc, clicking
/// elsewhere or scrolling end the edit and keep it; Tab / Shift+Tab and the arrows at the edge of the text go on to the
/// next / previous / neighbouring cell.</item>
/// <item>In a grid it looks like editing in place: no frame, the cell's background, exactly over the cell's text and
/// as wide; every change is written into the row at once (the row and its neighbours follow), the whole edit is one
/// undo step (Ctrl+Z puts the row back as it was). Problems are reported on the status bar.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private Border? _cellEditorHost;
    private Action? _endCellEdit;

    /// <summary>
    /// Writes the cell being edited into its row for a save, keeping the edit open (null when no cell is edited).
    /// What is typed after the save is an undo step of its own.
    /// </summary>
    private Action? _cellEditCheckpoint;
    private TextEditor? _cellEditor;
    private WhitespaceMarks? _cellWhitespaceMarks;
    private MarkdownView? _cellView;

    private sealed class CellTextEditor : TextEditor
    {
        private sealed class CellTextArea(CellTextView view) : TextArea(view)
        {
            protected override Type StyleKeyOverride => typeof(TextArea);
        }

        private sealed class CellTextView : TextView
        {
            protected override Type StyleKeyOverride => typeof(TextView);
            public Action? RevealCaret { get; set; }

            // AvaloniaEdit also calls MakeVisible directly, bypassing routed BringIntoView handlers.
            public override void MakeVisible(Rect rectangle) => RevealCaret?.Invoke();
        }

        public CellTextEditor() : this(new CellTextView()) { }

        private CellTextEditor(CellTextView view) : base(new CellTextArea(view))
        {
            view.RevealCaret = () => CaretRevealRequested?.Invoke();
        }

        public event Action? CaretRevealRequested;
        protected override Type StyleKeyOverride => typeof(TextEditor);
    }

    internal TextEditor? CellEditor => _cellEditor;

    internal MarkdownView? CellViewForTests => CellEditor is null ? null : _cellView;

    internal string? CellEditorError { get; private set; }

    /// <summary>Ends a cell edit (keeping it, as a click elsewhere does).</summary>
    private void CloseCellEditor() => _endCellEdit?.Invoke();

    /// <summary>The keyboard goes back to the text: the cell being edited, or the editor.</summary>
    private void FocusEditor()
    {
        (_diffView?.ActiveEditor ?? CellEditor ?? Editor).TextArea.Focus();
    }

    /// <summary>
    /// A click outside the cell editor ends the edit (keeping it), like in a spreadsheet; the click still does what it
    /// does there. The menu and the toolbar are exceptions: their style commands apply to the cell's text, and every
    /// other command ends the edit itself. (Not the popup's light dismiss: it swallowed the click, so a toolbar button
    /// clicked during an edit only closed the editor, and styles went to the whole cell.)
    /// </summary>
    private void SetupCellEditorDismiss()
    {
        ScrollViewer.SetBringIntoViewOnFocusChange(Editor.TextArea, false);
        bool gridCaretScrollPosted = false;
        Editor.TextArea.AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (_markdown?.CaretGridRow is null) return;
            e.Handled = true;
            if (gridCaretScrollPosted || CellEditor is not null) return;
            gridCaretScrollPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                gridCaretScrollPosted = false;
                if (CellEditor is null && _markdown?.CaretGridRow is { } row)
                    RevealGridRow(row.LineNumber);
            }, DispatcherPriority.Background);
        }, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_cellEditorHost is not { } host || e.Source is not Avalonia.Visual source) return;
            // A click in a popup (the cell editor itself, an open menu's items, a context menu) reaches this window's
            // handlers too, but it is not a click elsewhere in the window: the menu items are in a popup of their own,
            // not under the menu bar, so they closed the editor and a style from the menu went to the whole cell.
            if (TopLevel.GetTopLevel(source) is { } top && !ReferenceEquals(top, this)) return;
            if (ReferenceEquals(host, source) || host.IsVisualAncestorOf(source)) return;
            if (Toolbar.IsVisualAncestorOf(source) || MainMenu.IsVisualAncestorOf(source)) return;
            // Let Avalonia finish routing the click before removing the focused overlay.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_cellEditorHost, host)) CloseCellEditor();
            }, DispatcherPriority.Input);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Leaving the window ends the edit, just like clicking outside the cell; a window of its own (special
        // characters, which types into the cell) does not (user's report: it closed the cell).
        Deactivated += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsActive && !OwnedWindows.Any(w => w.IsActive)) CloseCellEditor();
        });
    }

    private void RevealGridRow(int lineNumber)
    {
        var tv = Editor.TextArea.TextView;
        double top = tv.GetVisualTopByDocumentLine(lineNumber);
        double offset = tv.ScrollOffset.Y;
        double target = top < offset ? top : Math.Max(offset, top - tv.Bounds.Height + tv.DefaultLineHeight);
        if (Math.Abs(target - offset) > 0.5) Editor.SetVerticalOffset(target);
    }

    /// <summary>F2: edit the current cell.</summary>
    private void EditCellAtCaret()
    {
        if (_markdown is not { } view || MarkdownCommands.TableAtCaret(Editor, view) is not { } at) return;
        if (view.TablesAsGrid && view.CurrentCell is { } current)
        {
            EditTableCell(current.Line, current.Cell);
            return;
        }
        int row = at.Row;
        if (at.Table.Rows[row].Kind == MdLineKind.TableSeparator) row++;
        if (row >= at.Table.Rows.Count) return;
        EditTableCell(at.Table.FirstLine + row + 1, Math.Max(0, at.Column));
    }

    /// <param name="shownOffset">Where the caret goes in the cell's shown text (a double click); null: all selected.</param>
    internal void EditTableCell(int lineNumber, int cellIndex, int? shownOffset = null)
    {
        CloseCellEditor();
        if (_markdown is not { } view || Editor.IsReadOnly || lineNumber < 1 || lineNumber > Editor.Document.LineCount) return;
        var row = view.Model.TableAtLine(lineNumber - 1)?.RowAtLine(lineNumber - 1);
        if (row is null || row.Kind == MdLineKind.TableSeparator || row.Cells.Count == 0) return;
        cellIndex = Math.Clamp(cellIndex, 0, row.Cells.Count - 1);
        // The edited cell is the current one (also when Tab moves the editor to the next cell).
        {
            var l = Editor.Document.GetLineByNumber(lineNumber);
            Editor.TextArea.ClearSelection();
            Editor.CaretOffset = l.Offset + row.Cells[cellIndex].ContentStart(Editor.Document.GetText(l));
        }

        Editor.TextArea.TextView.EnsureVisualLines();
        var bounds = view.CellRect(lineNumber, cellIndex);
        if (bounds is null)
        {
            RevealGridRow(lineNumber);
            Editor.UpdateLayout();
            bounds = view.CellRect(lineNumber, cellIndex);
        }
        if (bounds is not { } rect) return;
        var line = Editor.Document.GetLineByNumber(lineNumber);
        string lineText = Editor.Document.GetText(line);
        var cell = row.Cells[cellIndex];
        // <br> tags are line breaks in the editor (Enter); saving turns the line breaks back into <br>. Styles running
        // over a <br> are closed and opened again around the line break (their markers would show), and joined on saving.
        // A CSV cell is edited as its value: without its quotes, a doubled quote as one (it is no Markdown).
        bool csvCell = view.IsCsv;
        var (original, splits) = csvCell ? (CsvDocument.Value(lineText[cell.Start..cell.End]), [])
            : TableCellEdit.CellEditorText(lineText, cell, view.RenderFor(line));

        // In a grid the editor lies exactly over the cell's text and wraps at the cell's width, so the text keeps its
        // layout while it is edited; it is as tall as the text (plus a line to type into), so no scroll bar is needed.
        var table = view.Model.TableAtLine(lineNumber - 1);
        int? gridColumns = view.TablesAsGrid && table is not null && view.GridLayout(table) is { } layout && cellIndex < layout.Widths.Length
            ? layout.Widths[cellIndex] : null;
        var mainView = Editor.TextArea.TextView;
        if (gridColumns is not null && rect.Y < 2)
        {
            // Scrolling to a tall row can leave its first visual line above the viewport.
            // Anchor the popup at the first line, then scroll to the requested caret inside it.
            Editor.SetVerticalOffset(mainView.ScrollOffset.Y + rect.Y - mainView.DefaultLineHeight);
            Editor.UpdateLayout();
            if (view.CellRect(lineNumber, cellIndex) is { } visible) rect = visible;
        }
        var (width, height) = gridColumns is int columns ? GridCellEditorSize(original, columns) : CellEditorSize(original, rect.Width);
        bool inPlace = gridColumns is not null;
        double horizontalPadding = inPlace ? GridCellEditorPadding() : 4;
        int currentColumns = gridColumns ?? 0;
        double GridHeightLimit(Rect cellRect) => Math.Max(mainView.DefaultLineHeight + 6,
            mainView.Bounds.Height - cellRect.Y + 2);
        double heightLimit = inPlace ? GridHeightLimit(rect) : height;
        height = Math.Min(height, heightLimit);
        bool gridHeader = inPlace && row.Kind == MdLineKind.TableHeader;
        // The editor's padding puts the text that far from the popup's corner;
        // the text then lies exactly on the cell's text, inside the current cell's outline.
        Rect Place(Rect cellRect) =>
            new(cellRect.X + 2 * Editor.TextArea.TextView.WideSpaceWidth - horizontalPadding, cellRect.Y - 2, cellRect.Width, cellRect.Height);
        var editor = new CellTextEditor
        {
            Document = new TextDocument(original),
            FontFamily = Editor.FontFamily,
            FontSize = Editor.FontSize,
            FontWeight = gridHeader ? Avalonia.Media.FontWeight.Bold : Editor.FontWeight,
            WordWrap = !inPlace,
            ShowLineNumbers = false,
            Width = width,
            Height = height,
            MaxHeight = inPlace ? heightLimit : double.PositiveInfinity,
            Padding = new Thickness(horizontalPadding, 2),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            // Hidden still permits scrolling. A visible bar would steal text columns from the grid cell.
            VerticalScrollBarVisibility = inPlace ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto,
            Background = Palette.Background,
            Foreground = gridHeader ? Palette.Accent : Palette.Foreground,
        };
        editor.Options.EnableHyperlinks = false;
        editor.Options.HighlightCurrentLine = false;
        var whitespaceMarks = new WhitespaceMarks(editor) { Spaces = ShowsSpaces, LineEnds = ShowsEndOfLine };
        var splitAnchors = splits.Select(sp => (Anchor: editor.Document.CreateAnchor(sp.Newline), Split: sp)).ToList();
        // The editor's text as it goes into the row: the styles split at line breaks joined again.
        string ForRow(string text) => splitAnchors.Count == 0 ? text
            : TableCellEdit.JoinSplitStyles(text, splitAnchors.Where(a => !a.Anchor.IsDeleted).Select(a => a.Split with { Newline = a.Anchor.Offset }));
        editor.TextArea.SelectionBrush = Palette.Selection;
        // After typing, the next vertical move starts from the caret's new visual column.
        editor.TextChanged += (_, _) => editor.TextArea.Caret.DesiredXPos = double.NaN;
        var cellView = new MarkdownView(editor, editor.Document, Palette, _active?.DirectoryPath, cellContent: true, plain: csvCell) { ShowImages = false };
        var cellLayout = new CellLayoutGenerator(cellView) { Columns = currentColumns };
        editor.TextArea.TextView.ElementGenerators.Add(cellLayout);
        // Ctrl+click on a link (and its tooltip) works in the cell being edited too.
        var fromDocument = _active;
        cellView.LinkActivated += url => { if (fromDocument is not null) OpenLinkAsync(url, fromDocument).Watch(); };

        // Problems (a change that would break the row) go to the status bar; in text mode also under the editor.
        var error = new TextBlock { FontSize = 12, Margin = new Thickness(4, 3, 4, 1), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = Math.Max(width, 300), IsVisible = false }
            .Res(TextBlock.ForegroundProperty, "GitDeletedBrush");
        var panel = new StackPanel { Orientation = Orientation.Vertical };
        panel.Children.Add(editor);
        if (!inPlace) panel.Children.Add(error);

        var host = inPlace
            ? new Border { Child = panel, Background = Palette.Background }
            : new Border { Child = panel, Padding = new Thickness(3), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) }
                .Res(Border.BackgroundProperty, "PanelBrush").Res(Border.BorderBrushProperty, "AccentTextBrush");
        host.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            // The cell editor and document are siblings. Route the wheel through the document's scroll presenter.
            var point = e.GetCurrentPoint(Editor);
            Editor.TextArea.RaiseEvent(new PointerWheelEventArgs(Editor.TextArea, e.Pointer, Editor,
                point.Position, e.Timestamp, point.Properties, e.KeyModifiers, e.Delta));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        bool IsOpen() => ReferenceEquals(_cellEditorHost, host);
        ScrollViewer.SetBringIntoViewOnFocusChange(editor, false);
        ScrollViewer.SetBringIntoViewOnFocusChange(editor.TextArea, false);

        bool caretScrollPosted = false;
        void RevealCellCaret()
        {
            if (!IsOpen() || caretScrollPosted) return;
            caretScrollPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                caretScrollPosted = false;
                if (!IsOpen()) return;
                var tv = editor.TextArea.TextView;
                tv.EnsureVisualLines();
                double top = tv.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.LineTop).Y;
                double bottom = tv.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.LineBottom).Y;
                double y = tv.ScrollOffset.Y;
                if (top < y) editor.SetVerticalOffset(top);
                else if (bottom > y + tv.Bounds.Height) editor.SetVerticalOffset(Math.Min(top, bottom - tv.Bounds.Height));
            }, DispatcherPriority.Background);
        }
        // Keep the request out of the enclosing scroll presenter and update the offset after input and layout.
        editor.TextArea.AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            e.Handled = true;
            RevealCellCaret();
        }, RoutingStrategies.Bubble);
        editor.TextArea.Caret.PositionChanged += (_, _) => RevealCellCaret();
        editor.CaretRevealRequested += RevealCellCaret;
        CellEditorError = null;
        var mainDoc = Editor.Document;
        string originalLine = lineText;
        string committed = original;
        bool liveChanged = false;
        // In place: the whole edit is one undo step (each change is written into the row as it is typed).
        if (inPlace) mainDoc.UndoStack.StartUndoGroup();
        // Typing does not make the column narrower than it has been during this edit.
        if (inPlace) view.KeptCellWidth = (lineNumber, cellIndex, gridColumns!.Value);

        bool saved = false, cancelled = false;
        // Saves; false when the text cannot be written without breaking the table (the editor stays open and says why).
        bool Save()
        {
            if (saved || cancelled) return true;
            if (!Write(editor.Document.Text)) return false;
            saved = true;
            return true;
        }

        // Writes the cell's text into the row; the text as it was puts the row back exactly (keeps <br/> as written).
        bool Write(string text)
        {
            if (text == committed) return true;
            if (text == original)
            {
                // Only the part that differs (replacing the whole line would move the caret to its end: the last cell).
                var l = mainDoc.GetLineByNumber(lineNumber);
                string now = mainDoc.GetText(l);
                if (now != originalLine) ReplaceChangedPart(mainDoc, l.Offset, now, originalLine);
                committed = text;
                KeepCaretInCell();
                return true;
            }
            var problem = CommitCell(lineNumber, cellIndex, ForRow(text));
            if (problem is null)
            {
                committed = text;
                liveChanged = true;
                CellEditorError = null;
                error.IsVisible = false;
                KeepCaretInCell();
                return true;
            }
            CellEditorError = Loc.T(problem);
            error.Text = CellEditorError;
            error.IsVisible = true;
            SetStatusMessage(CellEditorError);
            return false;
        }

        // The edited cell stays the current one whatever the writes did to the main caret.
        void KeepCaretInCell()
        {
            if (view.Model.TableAtLine(lineNumber - 1)?.RowAtLine(lineNumber - 1) is not { } r || cellIndex >= r.Cells.Count) return;
            var l = mainDoc.GetLineByNumber(lineNumber);
            int column = Editor.CaretOffset - l.Offset;
            var c = r.Cells[cellIndex];
            if (Editor.CaretOffset >= l.Offset && column >= c.Start && column <= c.End) return;
            Editor.CaretOffset = l.Offset + c.ContentStart(mainDoc.GetText(l));
        }

        // In place: the row follows the typing; the editor follows the cell (its column can get wider).
        void Live()
        {
            if (!IsOpen() || saved || cancelled) return;
            string text = editor.Document.Text;
            if (!Write(text)) return;
            // Markdown treats the outer spaces as padding, but they still take up columns while typing.
            int width = 0;
            if (text.Length > 0 && (text[0] is ' ' or '\t' || text[^1] is ' ' or '\t'))
                foreach (var line in editor.Document.Lines)
                {
                    string raw = editor.Document.GetText(line);
                    var render = cellView.RenderFor(line);
                    string shown = new(Enumerable.Range(0, raw.Length).Where(i => !render.IsHidden(i)).Select(i => raw[i]).ToArray());
                    width = Math.Max(width, TextWidth.Of(shown));
                }
            view.SetDraftCellWidth(lineNumber, cellIndex, width);
            if (inPlace && view.Model.TableAtLine(lineNumber - 1) is { } t
                && view.GridLayout(t) is { } grid && cellIndex < grid.Widths.Length)
            {
                currentColumns = grid.Widths[cellIndex];
                if (currentColumns > (view.KeptCellWidth?.Width ?? 0)) view.KeptCellWidth = (lineNumber, cellIndex, currentColumns);
                if (cellLayout.Columns != currentColumns)
                {
                    cellLayout.Columns = currentColumns;
                    editor.TextArea.TextView.Redraw();
                }
            }
            Reposition();
        }

        void Reposition()
        {
            if (view.CellRect(lineNumber, cellIndex) is { } now)
            {
                PositionHost(now);
            }
        }

        void PositionHost(Rect cellRect)
        {
            if (inPlace)
            {
                heightLimit = GridHeightLimit(cellRect);
                editor.MaxHeight = heightLimit;
                cellRect = Place(cellRect);
                int indent = view.SingleLineCellIndent(lineNumber, cellIndex);
                double shift = indent * mainView.WideSpaceWidth;
                cellRect = cellRect.WithX(cellRect.X + shift);
                editor.Width = GridCellEditorWidth(currentColumns - indent);
            }
            if (mainView.TranslatePoint(cellRect.TopLeft, CellEditorLayer) is not { } at) return;
            if (!inPlace)
                at = new Point(Math.Clamp(at.X, 0, Math.Max(0, CellEditorLayer.Bounds.Width - editor.Width - 8)),
                    Math.Clamp(at.Y, 0, Math.Max(0, CellEditorLayer.Bounds.Height - editor.Height - 8)));
            Canvas.SetLeft(host, at.X);
            Canvas.SetTop(host, at.Y);
        }
        // Update the column and the popup in the same input turn, before Avalonia lays out the inserted text.
        if (inPlace) editor.TextChanged += (_, _) => Live();

        bool positionPosted = false, outOfSight = false;
        EventHandler scrolled = (_, _) =>
        {
            if (!IsOpen() || positionPosted) return;
            positionPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                positionPosted = false;
                if (!IsOpen()) return;
                // Scrolling never ends the edit (user's decision: a tall cell closed as soon as its first line left the
                // view). The editor moves with its row; a row out of the view takes it out of sight too, and typing or
                // moving the caret in it brings the row back.
                var document = mainView.Document;
                double rowTop = mainView.GetVisualTopByDocumentLine(lineNumber) - mainView.ScrollOffset.Y;
                double rowBottom = (lineNumber < document.LineCount ? mainView.GetVisualTopByDocumentLine(lineNumber + 1) : mainView.DocumentHeight)
                    - mainView.ScrollOffset.Y;
                if (rowBottom > 0 && rowTop < mainView.Bounds.Height && view.CellRect(lineNumber, cellIndex) is { } current)
                {
                    outOfSight = false;
                    PositionHost(current);
                }
                else
                {
                    outOfSight = true;
                    Canvas.SetLeft(host, -100_000); // in the clipped layer: not seen, still focused
                    Canvas.SetTop(host, -100_000);
                }
            }, DispatcherPriority.Background);
        };
        mainView.ScrollOffsetChanged += scrolled;
        void BringBack(object? sender, EventArgs e)
        {
            if (outOfSight && IsOpen()) RevealGridRow(lineNumber);
        }
        editor.TextArea.TextEntering += BringBack;
        editor.TextArea.Caret.PositionChanged += BringBack;
        _cellEditCheckpoint = () =>
        {
            // The text that cannot go into the row stays in the editor with its reason shown; the file is saved without it.
            if (!Write(editor.Document.Text)) return;
            if (inPlace)
            {
                // The saved state ends the undo step; what follows is a new one (it would otherwise make the
                // document unsaved again when the edit ends).
                mainDoc.UndoStack.EndUndoGroup();
                mainDoc.UndoStack.StartUndoGroup();
            }
            originalLine = mainDoc.GetText(mainDoc.GetLineByNumber(lineNumber));
            original = committed;
            liveChanged = false;
        };
        _endCellEdit = () =>
        {
            _endCellEdit = null;
            _cellEditCheckpoint = null;
            // Hand focus back before detaching the focused overlay, so Avalonia does not choose the menu.
            if (host.IsKeyboardFocusWithin && Editor.IsEffectivelyVisible) Editor.TextArea.Focus();
            _cellEditorHost = null;
            _cellEditor = null;
            _cellView = null;
            _cellWhitespaceMarks = null;
            mainView.ScrollOffsetChanged -= scrolled;
            CellEditorLayer.Children.Remove(host);
            if (inPlace)
            {
                view.SetDraftCellWidth(lineNumber, cellIndex, 0);
                view.KeptCellWidth = null;
                view.SetCellEditorRowHeight(lineNumber, 0);
            }
            // Clicking elsewhere saves, like in a spreadsheet; if that is impossible, the edit is dropped and reported.
            if (!saved && !cancelled && !Save()) SetStatusMessage(Loc.T("Table.CellNotSaved", CellEditorError ?? ""));
            if (inPlace)
            {
                mainDoc.UndoStack.EndUndoGroup();
                // Esc: the row as it was before the edit (undoing the live changes, as one step).
                if (cancelled && liveChanged && mainDoc.UndoStack.CanUndo) mainDoc.UndoStack.Undo();
            }
            cellView.Dispose();
            RefreshToolbarStates();
        };
        editor.TextArea.AddHandler(KeyDownEvent, (_, e) =>
        {
            // Ctrl+Alt is AltGr: Ctrl+Alt(+Shift)+X types ź/Ź in Polish, it is not a shortcut.
            bool ctrl = e.KeyModifiers.HasFlag(Shortcuts.Command) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            bool plain = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
            switch (e.Key)
            {
                // Esc and Ctrl+Enter end the edit and keep it (Ctrl+Z takes it back in one step); a change that cannot be
                // written is dropped and reported.
                case Key.Escape:
                case Key.Enter when ctrl:
                    e.Handled = true;
                    if (!Save()) cancelled = true;
                    CloseCellEditor();
                    if (cancelled) SetStatusMessage(Loc.T("Table.CellNotSaved", CellEditorError ?? ""));
                    break;
                case Key.Enter when csvCell:
                    // A CSV record is one line: Enter ends the edit and keeps it (a line break would need a field over
                    // several lines, which the table cannot show).
                    e.Handled = true;
                    if (!Save()) cancelled = true;
                    CloseCellEditor();
                    if (cancelled) SetStatusMessage(Loc.T("Table.CellNotSaved", CellEditorError ?? ""));
                    break;
                case Key.Enter:
                    break; // AvaloniaEdit inserts the line break, including for Shift+Enter.
                case Key.Left or Key.Right or Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.None && AtCellEdge(editor, cellView, e.Key):
                    var next = NeighbourCell(lineNumber, cellIndex, e.Key);
                    var tableAtCell = view.Model.TableAtLine(lineNumber - 1);
                    if (next is null && (e.Key is not (Key.Right or Key.Down) || tableAtCell is null)) break;
                    e.Handled = true;
                    if (!Save()) return;
                    CloseCellEditor();
                    int atOffset = e.Key is Key.Left or Key.Up ? int.MaxValue : 0;
                    if (next is { } target)
                        EditTableCellLater(target.Line, target.Cell, atOffset);
                    else
                    {
                        MoveCaretBelowTable(tableAtCell!);
                    }
                    break;
                case Key.Tab:
                    e.Handled = true;
                    if (!Save()) return;
                    CloseCellEditor();
                    MoveToCell(lineNumber, cellIndex, shift);
                    break;
                // The Markdown styles, as in the main editor.
                case Key.B when ctrl && !shift: MarkdownCommands.ToggleStyle(editor, cellView, "**", MdStyle.Bold); e.Handled = true; break;
                case Key.I when ctrl && !shift: MarkdownCommands.ToggleStyle(editor, cellView, "*", MdStyle.Italic); e.Handled = true; break;
                case Key.X when ctrl && shift: MarkdownCommands.ToggleStyle(editor, cellView, "~~", MdStyle.Strike); e.Handled = true; break;
                case Key.A when ctrl && shift: MarkdownCommands.ToggleStyle(editor, cellView, "==", MdStyle.Highlight); e.Handled = true; break;
                case Key.D8 or Key.CapsLock when ctrl && shift: ToggleAllCharacters(); e.Handled = true; break;
                case Key.OemTilde when ctrl: MarkdownCommands.ToggleStyle(editor, cellView, "`", MdStyle.Code); e.Handled = true; break;
                case Key.Left when plain:
                case Key.Right when plain:
                    if (MarkdownCommands.HandleHorizontalMove(editor, cellView, e.Key == Key.Right, shift)) e.Handled = true;
                    break;
                case Key.Back when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                case Key.Delete when e.KeyModifiers == KeyModifiers.None:
                    if (MarkdownCommands.HandleDelete(editor, cellView, e.Key == Key.Back)) e.Handled = true;
                    break;
                case Key.Back when e.KeyModifiers == Shortcuts.Word:
                case Key.Delete when e.KeyModifiers == Shortcuts.Word:
                    if (MarkdownCommands.HandleDeleteWord(editor, cellView, e.Key == Key.Back)) e.Handled = true;
                    break;
            }
        }, RoutingStrategies.Tunnel);

        Action? fitOnOpen = null;
        if (inPlace)
        {
            // Fit the viewport to the text and keep the caret visible after the final arrangement.
            void Fit()
            {
                if (!IsOpen()) return;
                var tv = editor.TextArea.TextView;
                editor.UpdateLayout();
                tv.EnsureVisualLines();
                double wanted = tv.DocumentHeight + editor.Padding.Top + editor.Padding.Bottom + 2;
                // Spaces at the edge of the cell are padding in Markdown. The popup still needs its visual
                // lines while typing them, so extend the drawn row without inserting anything into the source.
                int lines = (int)Math.Round((Math.Min(mainView.Bounds.Height, wanted) - editor.Padding.Top - editor.Padding.Bottom - 2)
                    / mainView.DefaultLineHeight);
                view.SetCellEditorRowHeight(lineNumber, Math.Max(1, lines));
                double needed = Math.Min(wanted, mainView.Bounds.Height) - heightLimit;
                if (needed > 0.5)
                {
                    Editor.UpdateLayout();
                    Editor.SetVerticalOffset(mainView.ScrollOffset.Y + needed);
                    Editor.UpdateLayout();
                    Reposition();
                }
                editor.Height = Math.Min(heightLimit, wanted);
                editor.UpdateLayout();
                if (wanted > heightLimit + 0.5) RevealCellCaret();
                else editor.SetVerticalOffset(0);
            }
            editor.TextChanged += (_, _) => Dispatcher.UIThread.Post(Fit, DispatcherPriority.Background);
            fitOnOpen = Fit;
        }

        _cellEditorHost = host;
        _cellEditor = editor;
        editor.TextArea.SelectionChanged += (_, _) => RefreshToolbarStates();
        editor.TextChanged += (_, _) => RefreshToolbarStates();
        _cellWhitespaceMarks = whitespaceMarks;
        _cellView = cellView;
        PositionHost(rect);
        CellEditorLayer.Children.Add(host);
        editor.ApplyTemplate();
        if (shownOffset is int shown) editor.CaretOffset = EditorOffsetOfShown(editor.Document, cellView, shown);
        else editor.SelectAll();
        RefreshToolbarStates();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen()) editor.TextArea.Focus();
        }, DispatcherPriority.Loaded);
        if (fitOnOpen is not null) Dispatcher.UIThread.Post(fitOnOpen, DispatcherPriority.Background);
    }

    /// <summary>The offset in the cell editor's text of the <paramref name="shown"/>-th shown character (markup hidden).</summary>
    private static int EditorOffsetOfShown(TextDocument doc, MarkdownView view, int shown)
    {
        int count = 0;
        foreach (var line in doc.Lines)
        {
            var render = view.RenderFor(line);
            for (int col = 0; col < line.Length; col++)
            {
                if (render.IsHidden(col)) continue;
                if (count == shown) return line.Offset + col;
                count++;
            }
            if (count == shown) return line.EndOffset;
            count++; // the line break
        }
        return doc.TextLength;
    }

    /// <summary>
    /// The cell editor's size: at least the cell, wider for long text, and tall enough for the whole text plus room
    /// to type, so that a scroll bar is needed only for very long cells (more than most of the window).
    /// </summary>
    /// <summary>The cell editor over a grid cell: exactly the cell's text columns wide, as tall as the text.</summary>
    internal (double Width, double Height) GridCellEditorSize(string text, int columns)
    {
        var tv = Editor.TextArea.TextView;
        double height = WrappedLineCount(text, Math.Max(1, columns)) * tv.DefaultLineHeight + 2 * 2 + 2;
        return (GridCellEditorWidth(columns), height);
    }

    private double GridCellEditorWidth(int columns)
    {
        double charWidth = Math.Max(1, Editor.TextArea.TextView.WideSpaceWidth);
        // Keep the caret within the viewport after rounding. CellLayoutGenerator uses whole columns for wrapping.
        return (columns + 0.9) * charWidth + 2 * GridCellEditorPadding();
    }

    private double GridCellEditorPadding() => Math.Min(4, Editor.TextArea.TextView.WideSpaceWidth * 0.3);

    internal (double Width, double Height) CellEditorSize(string text, double cellWidth)
    {
        var tv = Editor.TextArea.TextView;
        double charWidth = Math.Max(1, tv.WideSpaceWidth), lineHeight = tv.DefaultLineHeight;
        double viewWidth = tv.Bounds.Width > 0 ? tv.Bounds.Width : 1000, viewHeight = tv.Bounds.Height > 0 ? tv.Bounds.Height : 700;
        const double chrome = 4 * 2 + 20; // padding and a possible scroll bar
        double maxWidth = Math.Max(320, Math.Min(viewWidth - 24, 110 * charWidth + chrome));
        int Lines(double w) => WrappedLineCount(text, Math.Max(10, (int)((w - chrome) / charWidth)));
        double width = Math.Clamp(cellWidth, Math.Min(320, maxWidth), maxWidth);
        // Long text: rather wider than very tall.
        if (Lines(width) > 6) width = maxWidth;
        double maxHeight = Math.Max(4 * lineHeight, viewHeight * 0.75);
        double height = Math.Min(maxHeight, (Lines(width) + 2) * lineHeight + 6);
        return (width, height);
    }

    /// <summary>How many lines <paramref name="text"/> takes when word-wrapped at <paramref name="columns"/>.</summary>
    internal static int WrappedLineCount(string text, int columns) => TableWrap.WrapRanges(text, columns).Count;

    /// <summary>
    /// On a grid row, like in a spreadsheet: Left / Right go to the neighbouring cell (stopping at the row's edge),
    /// Up / Down to the same cell of the row above / below (past the table's edge: the line before / after it), and
    /// Enter edits the current cell, Backspace clears it and edits it (Delete only clears). False when the caret is not
    /// on a grid row.
    /// </summary>
    private bool HandleGridKey(Key key)
    {
        if (_markdown is not { TablesAsGrid: true } view) return false;
        if (view.CaretGridRow is not { } line) return key != Key.Back && EnterGridFromAdjacentLine(view, key);
        if (view.CurrentCell is not { } current
            || view.Model.TableAtLine(line.LineNumber - 1) is not { } table) return false;
        if (Editor.SelectionLength > 0) Editor.TextArea.ClearSelection();
        int row = line.LineNumber - 1 - table.FirstLine;
        if (row < 0 || row >= table.Rows.Count) return false;
        var doc = Editor.Document;
        void GoTo(int r, int cell)
        {
            var l = doc.GetLineByNumber(table.FirstLine + r + 1);
            var cells = table.Rows[r].Cells;
            cell = Math.Clamp(cell, 0, cells.Count - 1);
            Editor.CaretOffset = l.Offset + cells[cell].ContentStart(doc.GetText(l));
            Editor.TextArea.Caret.BringCaretToView();
        }
        switch (key)
        {
            case Key.Enter:
                if (Editor.IsReadOnly) return false;
                EditTableCell(current.Line, current.Cell);
                return true;
            case Key.Back:
                // Like in a spreadsheet: the current cell starts again empty. Its editor writes the change into the
                // row and the whole edit is one undo step, so Ctrl+Z after the edit brings the text back.
                if (!Editor.IsReadOnly)
                {
                    EditTableCell(current.Line, current.Cell);
                    if (CellEditor is { } cell && cell.Document.TextLength > 0) cell.Document.Remove(0, cell.Document.TextLength);
                }
                return true;
            case Key.Left when current.Cell > 0:
                GoTo(row, current.Cell - 1);
                return true;
            case Key.Right when current.Cell < table.Rows[row].Cells.Count - 1:
                GoTo(row, current.Cell + 1);
                return true;
            default:
                // Left / Right at the row's edge: the last / first cell of the previous / next row.
                bool horizontal = key is Key.Left or Key.Right;
                int step = key is Key.Up or Key.Left ? -1 : 1, target = row + step;
                while (target >= 0 && target < table.Rows.Count && table.Rows[target].Kind == MdLineKind.TableSeparator) target += step;
                if (target >= 0 && target < table.Rows.Count && table.Rows[target].Cells.Count > 0)
                {
                    GoTo(target, horizontal ? (step < 0 ? int.MaxValue : 0) : current.Cell);
                    return true;
                }
                if (step > 0) MoveCaretBelowTable(table);
                else if (table.FirstLine > 0)
                {
                    Editor.CaretOffset = doc.GetLineByNumber(table.FirstLine).Offset;
                    Editor.TextArea.Caret.BringCaretToView();
                }
                return true;
        }
    }

    /// <summary>
    /// Text typed on a selected grid cell (<see cref="AppSettings.TypeToEditTableCell"/>): it replaces the cell's text
    /// and the edit goes on, as in a spreadsheet and as Backspace does. The whole edit is one undo step.
    /// </summary>
    private void TypeIntoCurrentGridCell(string text)
    {
        if (!_settings.TypeToEditTableCell || Editor.IsReadOnly || text.Length == 0 || char.IsControl(text[0])) return;
        if (_markdown is not { TablesAsGrid: true, CurrentCell: { } current }) return;
        EditTableCell(current.Line, current.Cell);
        if (CellEditor is not { } cell) return;
        cell.Document.Replace(0, cell.Document.TextLength, text);
        // Not only the caret: the editor opens with its text selected, and the next letter replaced the first one.
        cell.Select(cell.Document.TextLength, 0);
    }

    private bool EnterGridFromAdjacentLine(MarkdownView view, Key key)
    {
        if (key is not (Key.Up or Key.Down) || Editor.SelectionLength > 0) return false;
        var doc = Editor.Document;
        var line = doc.GetLineByOffset(Editor.CaretOffset);
        var target = key == Key.Up ? line.PreviousLine : line.NextLine;
        if (target is null || view.Model.TableAtLine(target.LineNumber - 1)?.RowAtLine(target.LineNumber - 1) is not { } row)
            return false;
        if (row.Kind == MdLineKind.TableSeparator)
        {
            target = key == Key.Up ? target.PreviousLine : target.NextLine;
            if (target is null || view.Model.TableAtLine(target.LineNumber - 1)?.RowAtLine(target.LineNumber - 1) is not { } cells)
                return false;
            row = cells;
        }
        if (row.Cells.Count == 0) return false;

        var tv = Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        int edge = key == Key.Up ? line.Offset : line.EndOffset;
        double edgeY = tv.GetVisualPosition(new TextViewPosition(doc.GetLocation(edge)), VisualYPosition.LineTop).Y;
        double caretY = tv.GetVisualPosition(Editor.TextArea.Caret.Position, VisualYPosition.LineTop).Y;
        if (Math.Abs(edgeY - caretY) > 0.5) return false;

        Editor.CaretOffset = target.Offset + row.Cells[0].ContentStart(doc.GetText(target));
        Editor.TextArea.Caret.BringCaretToView();
        return true;
    }

    private void MoveCaretBelowTable(MarkdownTable table)
    {
        var doc = Editor.Document;
        int outside = table.Rows[^1].LineIndex + 2;
        if (outside == doc.LineCount + 1 && !Editor.IsReadOnly)
            doc.Insert(doc.TextLength, NewLineAt(doc.LineCount));
        if (outside > doc.LineCount) return;
        Editor.CaretOffset = doc.GetLineByNumber(outside).Offset;
        Editor.TextArea.Caret.BringCaretToView();
    }

    /// <summary>
    /// Whether the cell editor's caret is at the edge of its text in the arrow's direction: before the first shown
    /// character (Left), after the last one (Right), on the first drawn line (Up) or on the last one (Down).
    /// Hidden markup at the ends does not count.
    /// </summary>
    internal static bool AtCellEdge(TextEditor editor, MarkdownView view, Key key)
    {
        if (editor.SelectionLength > 0) return false;
        var doc = editor.Document;
        int caret = editor.CaretOffset;
        bool HiddenBetween(int from, int to)
        {
            for (int o = from; o < to; o++)
            {
                var line = doc.GetLineByOffset(o);
                if (o == line.EndOffset || !view.RenderFor(line).IsHidden(o - line.Offset)) return false;
            }
            return true;
        }
        switch (key)
        {
            case Key.Left: return HiddenBetween(0, caret);
            case Key.Right: return HiddenBetween(caret, doc.TextLength);
        }
        var tv = editor.TextArea.TextView;
        tv.EnsureVisualLines();
        double Top(int offset)
        {
            var location = doc.GetLocation(offset);
            return tv.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop).Y;
        }
        double here = editor.TextArea.TextView.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.LineTop).Y;
        return key == Key.Up ? here <= Top(0) + 0.5 : here >= Top(doc.TextLength) - 0.5;
    }

    /// <summary>
    /// The cell an arrow key leads to from a cell: Left / Right the previous / next cell (at a row's edge the
    /// previous row's last / the next row's first), Up / Down the same cell of the row above / below; the separator
    /// is skipped. Null past the table's edge.
    /// </summary>
    private (int Line, int Cell)? NeighbourCell(int lineNumber, int cellIndex, Key key)
    {
        if (_markdown?.Model.TableAtLine(lineNumber - 1) is not { } table) return null;
        int row = lineNumber - 1 - table.FirstLine;
        bool horizontal = key is Key.Left or Key.Right;
        int step = key is Key.Left or Key.Up ? -1 : 1;
        if (horizontal)
        {
            int cell = cellIndex + step;
            if (row >= 0 && row < table.Rows.Count && cell >= 0 && cell < table.Rows[row].Cells.Count) return (lineNumber, cell);
        }
        int target = row + step;
        while (target >= 0 && target < table.Rows.Count && table.Rows[target].Kind == MdLineKind.TableSeparator) target += step;
        if (target < 0 || target >= table.Rows.Count || table.Rows[target].Cells.Count == 0) return null;
        int count = table.Rows[target].Cells.Count;
        int to = horizontal ? (step < 0 ? count - 1 : 0) : Math.Min(cellIndex, count - 1);
        return (table.FirstLine + target + 1, to);
    }

    private void MoveToCell(int lineNumber, int cellIndex, bool backwards)
    {
        if (_markdown?.Model.TableAtLine(lineNumber - 1) is not { } table) return;
        int row = lineNumber - 1 - table.FirstLine;
        int cell = cellIndex + (backwards ? -1 : 1);
        while (true)
        {
            var r = table.Rows[row];
            if (r.Kind != MdLineKind.TableSeparator && cell >= 0 && cell < r.Cells.Count) break;
            row += backwards ? -1 : 1;
            if (row < 0 || row >= table.Rows.Count) return;
            cell = backwards ? table.Rows[row].Cells.Count - 1 : 0;
        }
        int target = table.FirstLine + row + 1;
        EditTableCellLater(target, cell);
    }

    /// <summary>
    /// Edits a cell once the model and the visual lines have been rebuilt after the last edit; not when another
    /// document is shown by then (a key pressed right after Tab), whose line of that number is another text.
    /// </summary>
    private void EditTableCellLater(int lineNumber, int cellIndex, int? shownOffset = null)
    {
        var document = Editor.Document;
        Dispatcher.UIThread.Post(() =>
        {
            if (Editor.Document == document) EditTableCell(lineNumber, cellIndex, shownOffset);
        }, DispatcherPriority.Background);
    }

    /// <summary>Replaces only the part of a line (at <paramref name="offset"/>) that differs between the two texts.</summary>
    private static void ReplaceChangedPart(TextDocument doc, int offset, string text, string updated)
    {
        int prefix = 0;
        while (prefix < text.Length && prefix < updated.Length && text[prefix] == updated[prefix]) prefix++;
        int suffix = 0;
        while (suffix < text.Length - prefix && suffix < updated.Length - prefix && text[^(suffix + 1)] == updated[^(suffix + 1)]) suffix++;
        doc.Replace(offset + prefix, text.Length - prefix - suffix, updated[prefix..(updated.Length - suffix)]);
    }

    /// <summary>Writes the cell's new Markdown into the source; returns the message key of a problem, or null.</summary>
    private string? CommitCell(int lineNumber, int cellIndex, string edited)
    {
        if (_markdown is not { } view || lineNumber > Editor.Document.LineCount) return null;
        var table = view.Model.TableAtLine(lineNumber - 1);
        if (table is null) return "Table.CellProblem.CellCount";
        var doc = Editor.Document;
        string LineText(int index) => doc.GetText(doc.GetLineByNumber(index + 1));
        var line = doc.GetLineByNumber(lineNumber);
        string text = doc.GetText(line);
        bool isHeader = lineNumber - 1 == table.FirstLine;
        if (table.Syntax == TableSyntax.Csv)
        {
            // The value as one field (quoted when it must be); line breaks pasted into it become spaces.
            string value = edited.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            MarkdownCommands.Apply(doc, CsvEdit.SetCell(table, view.Source, lineNumber - 1, cellIndex, value));
            return null;
        }
        var result = TableCellEdit.ApplySource(text, cellIndex, edited, LineText(table.FirstLine), LineText(table.FirstLine + 1), isHeader);
        if (!result.Ok) return "Table.CellProblem." + result.Problem;
        string updated = result.NewLine!;
        if (updated == text) return null;
        // Replace only the part of the line that differs (keeps the caret, bookmarks and the undo step small).
        ReplaceChangedPart(doc, line.Offset, text, updated);
        return null;
    }
}
