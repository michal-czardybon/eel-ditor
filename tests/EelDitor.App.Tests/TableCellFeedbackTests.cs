using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>
/// Reported problems with tables and around them: links in cells, Ctrl+click, the cell editor's keys, styles on part
/// of a cell, highlight over a line break, bold symbols, the document map, the open-files list, special characters
/// and text pasted from Word.
/// </summary>
public class TableCellFeedbackTests
{
    private static (MainWindow W, EditorDocument Doc) Open(string source, bool wrap = true, string name = "t.md")
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, source);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = wrap, WindowWidth = 900 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    private static void Settle()
    {
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    private static string Line(EditorDocument doc, int n) => doc.Document.GetText(doc.Document.GetLineByNumber(n));

    private static MarkdownView View(MainWindow w) => w.MarkdownViewForTests!;

    private static void CellKey(MainWindow w, Key key, KeyModifiers mods = KeyModifiers.None)
    {
        w.CellEditor!.TextArea.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });
        Settle();
    }

    /// <summary>The middle of character <paramref name="index"/> of a grid cell's shown text, in window coordinates.</summary>
    private static Point GridPoint(MainWindow w, int line, int cell, int index)
    {
        var tv = w.Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        var visual = tv.GetVisualLine(line)!;
        var el = Assert.IsType<TableRowElement>(Assert.Single(visual.Elements));
        var (column, drawn, _) = el.Spans(cell, index, index + 1).First();
        double x0 = visual.GetVisualPosition(0, VisualYPosition.LineTop).X;
        var p = new Point(x0 + (column + 0.5) * tv.WideSpaceWidth, visual.VisualTop + (drawn + 0.5) * tv.DefaultLineHeight) - tv.ScrollOffset;
        return tv.TranslatePoint(p, w)!.Value;
    }

    [AvaloniaFact]
    public void EditCellCommand_OpensTheSelectedGridColumn()
    {
        var (w, _) = Open("| A | B |\n|---|---|\n| left | right |\n");
        var point = GridPoint(w, 3, 1, 0);
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        w.RunCommand("md.table.editCell");
        Assert.Equal("right", w.CellEditor!.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void SingleClickSelectsTheGridCell_AndTypingRequiresAnOpenCellEditor()
    {
        var (w, doc) = Open("| A | B |\n|---|---|\n| left | right |\n");
        var point = GridPoint(w, 3, 1, 0);
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        Assert.Equal((3, 1), View(w).CurrentCell);
        Assert.Null(w.CellEditor);
        w.Editor.TextArea.PerformTextInput("x");
        Assert.Equal("| left | right |", Line(doc, 3));
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoShiftEnters_KeepTheFirstWordVisible_AndMakeRoomInTheDocumentWhenNeeded(bool nearBottom)
    {
        string before = string.Concat(Enumerable.Repeat("before\n", 90));
        string after = string.Concat(Enumerable.Repeat("after\n", 90));
        var (w, doc) = Open(before + "\n| A | B |\n|---|---|\n| word | x |\n\n" + after);
        try
        {
            const int row = 94;
            var main = w.Editor.TextArea.TextView;
            var outline = main.GetOrConstructVisualLine(doc.Document.GetLineByNumber(row));
            double y = nearBottom ? main.Bounds.Height - 3 * main.DefaultLineHeight : 3 * main.DefaultLineHeight;
            w.Editor.SetVerticalOffset(outline.VisualTop - y);
            Settle();
            double start = main.ScrollOffset.Y;

            var point = GridPoint(w, row, 0, 3);
            for (int click = 0; click < 2; click++)
            {
                w.MouseDown(point, MouseButton.Left);
                w.MouseUp(point, MouseButton.Left);
            }
            Settle();
            var editor = w.CellEditor!;
            Assert.Equal(start, main.ScrollOffset.Y, 1);
            editor.CaretOffset = editor.Document.TextLength;
            CellKey(w, Key.Enter, KeyModifiers.Shift);
            CellKey(w, Key.Enter, KeyModifiers.Shift);
            var tv = editor.TextArea.TextView;
            Assert.Equal("word\n\n", editor.Text.Replace("\r\n", "\n"));
            Assert.Equal("| word<br><br> | x |", Line(doc, row));
            Assert.Equal(0, tv.ScrollOffset.Y, 1);
            tv.EnsureVisualLines();
            Assert.Contains(tv.VisualLines, line => line.FirstDocumentLine.LineNumber == 1);
            if (nearBottom) Assert.True(main.ScrollOffset.Y > start);
            else Assert.Equal(start, main.ScrollOffset.Y, 1);
            CellKey(w, Key.Enter, KeyModifiers.Control);
            doc.Document.UndoStack.MarkAsOriginalFile();
        }
        finally { w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wheel_MovesTheDocumentUntilTheEditedRowLeavesTheViewport(bool overCell)
    {
        string rows = string.Concat(Enumerable.Range(0, 100).Select(i => $"| item{i} | x |\n"));
        var (w, doc) = Open("| A | B |\n|---|---|\n" + rows);
        try
        {
            var tv = w.Editor.TextArea.TextView;
            const int row = 24;
            double target = tv.GetVisualTopByDocumentLine(row) - tv.Bounds.Height / 2;
            w.Editor.SetVerticalOffset(target);
            Settle();
            w.EditTableCell(row, 0, 3);
            Settle();
            var cell = Assert.IsAssignableFrom<AvaloniaEdit.TextEditor>(w.CellEditor);
            var wheel = overCell
                ? cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), w)!.Value
                : tv.TranslatePoint(new Point(tv.Bounds.Width - 12, tv.Bounds.Height / 2), w)!.Value;
            double before = tv.ScrollOffset.Y;
            var start = tv.PointToClient(cell.PointToScreen(default));
            w.MouseWheel(wheel, new Vector(0, -1));
            Settle();
            Assert.Same(cell, w.CellEditor);
            Assert.True(cell.TextArea.IsFocused);
            Assert.Equal(0, cell.TextArea.TextView.ScrollOffset.Y);
            double delta = tv.ScrollOffset.Y - before;
            Assert.True(delta > 0);
            var now = tv.PointToClient(cell.PointToScreen(default));
            Assert.InRange(Math.Abs(start.Y - now.Y - delta), 0, 2);
            cell.TextArea.PerformTextInput("!");
            for (int i = 0; i < 20 && w.CellEditor is not null; i++)
            {
                w.MouseWheel(wheel, new Vector(0, -1));
                Settle();
            }
            Assert.Null(w.CellEditor);
            Assert.True(w.Editor.TextArea.IsFocused);
            Assert.Contains("!", Line(doc, row));
            doc.Document.UndoStack.MarkAsOriginalFile();
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public void DoubleClickingGridCellsFromBottomToTop_ReplacesEachEditorInsideTheMainWindow()
    {
        string rows = string.Concat(Enumerable.Range(0, 18).Select(i => $"| left{i} | right{i} |\n"));
        var (w, doc) = Open("| A | B |\n|---|---|\n" + rows);
        try
        {
            AvaloniaEdit.TextEditor? previous = null;
            for (int line = 20; line >= 3; line--)
            {
                var point = GridPoint(w, line, line % 2, 1);
                for (int click = 0; click < 2; click++)
                {
                    w.MouseDown(point, MouseButton.Left);
                    w.MouseUp(point, MouseButton.Left);
                }
                Settle();
                var editor = Assert.IsAssignableFrom<AvaloniaEdit.TextEditor>(w.CellEditor);
                Assert.NotSame(previous, editor);
                Assert.Same(w, TopLevel.GetTopLevel(editor));
                Assert.Equal((line, line % 2), View(w).CurrentCell);
                previous = editor;
            }
            Assert.Equal("| A | B |\n|---|---|\n" + rows, doc.Document.Text);
        }
        finally { w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(3, 2, 0)]
    [InlineData(12, 5, 8)]
    [InlineData(50, 8, 14)]
    public void RepeatedTableDoubleClicks_SurviveTypingScrollingAndResizing(int rows, int columns, int words)
    {
        string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |\n";
        string source = Row(Enumerable.Range(0, columns).Select(i => $"Header {i}"))
            + Row(Enumerable.Repeat("---", columns))
            + string.Concat(Enumerable.Range(0, rows).Select(row => Row(Enumerable.Range(0, columns).Select(column =>
                $"R{row}C{column}" + (words > 0 ? " " + string.Join(' ', Enumerable.Repeat("long-word", words + column)) : "")))));
        var (w, doc) = Open(source);
        try
        {
            var tv = w.Editor.TextArea.TextView;
            var rowOrder = Enumerable.Range(3, rows).Reverse().ToArray();
            int step = 0;
            foreach (int row in rowOrder.Concat(rowOrder.Reverse()))
            {
                if (step % 7 == 0)
                {
                    w.Width = step % 2 == 0 ? 860 : 1020;
                    w.UpdateLayout();
                    Settle();
                }
                // Open each target through the pointer route, including rows outside the current viewport.
                bool TargetVisible()
                {
                    tv.EnsureVisualLines();
                    return tv.GetVisualLine(row) is { } target && target.VisualTop >= tv.VerticalOffset
                        && target.VisualTop + tv.DefaultLineHeight <= tv.VerticalOffset + tv.Bounds.Height;
                }
                if (!TargetVisible())
                {
                    // Measure before jumping across the whole table. Otherwise the scroll extent can
                    // still be based on one line per row while the height primer is running.
                    foreach (var line in doc.Document.Lines) tv.GetOrConstructVisualLine(line);
                    tv.InvalidateMeasure();
                    w.UpdateLayout();
                }
                for (int attempt = 0; attempt < 5 && !TargetVisible(); attempt++)
                {
                    double top = tv.GetVisualTopByDocumentLine(row);
                    w.Editor.SetVerticalOffset(Math.Max(0, top - 2 * tv.DefaultLineHeight));
                    Settle();
                }
                Assert.True(TargetVisible(), $"Could not scroll to row {row} at step {step}.");
                int column = step % 2 == 0 ? 0 : columns - 1;
                var point = GridPoint(w, row, column, 0);
                var previous = w.CellEditor;
                for (int click = 0; click < 2; click++)
                {
                    w.MouseDown(point, MouseButton.Left);
                    w.MouseUp(point, MouseButton.Left);
                }
                Settle();
                var cell = Assert.IsAssignableFrom<AvaloniaEdit.TextEditor>(w.CellEditor);
                Assert.NotSame(previous, cell);
                Assert.Equal((row, column), View(w).CurrentCell);
                Assert.True(cell.TextArea.IsFocused);
                cell.CaretOffset = cell.Document.TextLength;
                cell.TextArea.PerformTextInput(step % 3 == 0 ? "\n\nextra" : " more");
                cell.TextArea.Caret.BringCaretToView();
                Settle();
                Assert.Contains(step % 3 == 0 ? "extra" : "more", Line(doc, row));
                if (step++ % 2 == 0 && w.CellEditor is not null)
                    CellKey(w, Key.Enter, KeyModifiers.Control);
            }
        }
        finally
        {
            if (w.CellEditor is not null) CellKey(w, Key.Enter, KeyModifiers.Control);
            doc.Document.UndoStack.MarkAsOriginalFile();
            w.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(13)]
    [InlineData(6)]
    public void TrailingSpaces_KeepTheCaretInsideTheGrid_AndAreKeptWhenTypingContinues(int fontSize)
    {
        var (w, doc) = Open("| A | B |\n|---|---|\n| left | hello |\n");
        w.Editor.FontSize = fontSize;
        w.UpdateLayout();
        w.EditTableCell(3, 1, 5);
        Settle();
        var editor = w.CellEditor!;
        var grid = w.Editor.TextArea.TextView;
        var tv = editor.TextArea.TextView;
        Point CaretPoint()
        {
            tv.EnsureVisualLines();
            return tv.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.LineTop) - tv.ScrollOffset;
        }
        var before = CaretPoint();
        double originalHeight = editor.Height;
        editor.TextArea.PerformTextInput(" ");
        Settle();
        w.UpdateLayout();
        var afterOneSpace = CaretPoint();
        Assert.Equal(before.Y, afterOneSpace.Y, 1);
        Assert.InRange(Math.Abs(originalHeight - editor.Height), 0, 2);
        Assert.Equal(grid.WideSpaceWidth, afterOneSpace.X - before.X, 1);

        string spaces = new(' ', 9);
        editor.TextArea.PerformTextInput(spaces[1..]);
        Settle();
        w.UpdateLayout();

        Assert.Equal("hello" + spaces, editor.Text);
        Assert.Equal("| left | hello |", Line(doc, 3));
        var cell = View(w).CellRect(3, 1)!.Value;
        Assert.Equal(afterOneSpace.Y, CaretPoint().Y, 1);
        Assert.InRange(CaretPoint().X + 2 * grid.WideSpaceWidth, 0, cell.Width);
        Assert.True(tv.Bounds.Width - CaretPoint().X >= 2,
            $"The caret needs room inside the text viewport ({tv.Bounds.Width} DIPs).");
        Assert.Equal(1, View(w).CellEditorRowHeight?.Lines);

        w.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Settle();
        Assert.Equal(13, editor.CaretOffset);
        w.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Settle();
        Assert.Equal(14, editor.CaretOffset);
        editor.TextArea.PerformTextInput("n");
        Settle();
        Assert.Equal("hello" + spaces + "n", editor.Text);
        Assert.Equal("| left | hello" + spaces + "n |", Line(doc, 3));
        CellKey(w, Key.Enter, KeyModifiers.Control);
        grid.EnsureVisualLines();
        var row = Assert.IsType<TableRowElement>(Assert.Single(grid.GetVisualLine(3).Elements));
        Assert.Equal(9, WhitespaceMarks.GridMarks(row, spaces: true, lineEnds: false).Count(m => m.Character == ' '));
        w.EditTableCell(3, 1, 0);
        Assert.Equal("hello" + spaces + "n", w.CellEditor!.Text);
        CellKey(w, Key.Enter, KeyModifiers.Control);
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(Key.Down, false, false)]
    [InlineData(Key.Right, false, false)]
    [InlineData(Key.Down, true, false)]
    [InlineData(Key.Right, true, false)]
    [InlineData(Key.Right, false, true)]
    [InlineData(Key.Down, true, true)]
    public void ArrowsAtEndOfGrid_MoveToAnEditableLineBelowTheTable(Key key, bool editing, bool hasLineBelow)
    {
        const string table = "| A | B |\r\n|---|---|\r\n| left | right |";
        string source = hasLineBelow ? table + "\r\n" : table;
        var (w, doc) = Open(source);
        if (editing)
        {
            w.EditTableCell(3, 1, 5);
            CellKey(w, key);
        }
        else
        {
            w.Editor.CaretOffset = doc.Document.GetLineByNumber(3).EndOffset;
            w.Editor.TextArea.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            Settle();
        }
        Assert.Equal(table + "\r\n", doc.Document.Text);
        Assert.Equal(4, w.Editor.TextArea.Caret.Line);
        Assert.Null(w.CellEditor);
        w.Editor.TextArea.PerformTextInput("Tekst za tabelą");
        Assert.Equal(table + "\r\nTekst za tabelą", doc.Document.Text);
        doc.Document.UndoStack.Undo();
        if (!hasLineBelow) doc.Document.UndoStack.Undo();
        Assert.Equal(source, doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void EndingCellEditByKeyboard_ReturnsFocusToTheDocument()
    {
        var (w, _) = Open("| A | B |\n|---|---|\n| first | last |\n\nbelow\n");
        try
        {
            foreach (var (key, modifiers, line, column) in new[]
            {
                (Key.Escape, RawInputModifiers.None, 3, 0),
                (Key.Enter, RawInputModifiers.Control, 3, 1),
                (Key.Tab, RawInputModifiers.None, 3, 1),
                (Key.Tab, RawInputModifiers.Shift, 1, 0),
            })
            {
                w.EditTableCell(line, column, 0);
                Settle();
                Assert.True(w.CellEditor?.TextArea.IsFocused);
                w.KeyPress(key, modifiers, PhysicalKey.None, null);
                Settle();
                Assert.Null(w.CellEditor);
                Assert.True(w.Editor.TextArea.IsFocused, $"{modifiers}+{key} lost document focus.");
            }
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public void RepeatedDownFromAnEditedCell_ContinuesIntoTheDocument()
    {
        var (w, _) = Open("| A | B |\n|---|---|\n| first | x |\n| last | y |\n\nbelow\nnext\n");
        try
        {
            w.EditTableCell(3, 0, 0);
            Settle();
            for (int line = 4; line <= 7; line++)
            {
                w.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Settle();
                Assert.Equal(line, w.Editor.TextArea.Caret.Line);
                if (line >= 5) Assert.True(w.Editor.TextArea.IsFocused);
            }
        }
        finally { w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("md.table.delTable", "| A | B |\n|---|---|\n| left | right |")]
    [InlineData("md.table.delCol", "| A |\n|---|\n| left |")]
    public void DeletingATable_PreservesSurroundingTextAndCanBeUndone(string command, string table)
    {
        string source = "Przed\n\n" + table + "\n\nZa";
        var (w, doc) = Open(source);
        w.Editor.CaretOffset = doc.Document.GetLineByNumber(5).Offset + 2;
        w.RunCommand(command);
        Assert.Equal("Przed\n\n\nZa", doc.Document.Text);
        Assert.Equal(3, w.Editor.TextArea.Caret.Line);
        doc.Document.UndoStack.Undo();
        Assert.Equal(source, doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void EnterAtEndOfLastCell_ExtendsTheGridRowBeforeMoreTextIsTyped()
    {
        var (w, doc) = Open("| A | B |\n|---|---|\n| x | hello |\n\nBelow the table\n");
        w.EditTableCell(3, 1, 5);
        Settle();
        var grid = w.Editor.TextArea.TextView;
        grid.EnsureVisualLines();
        double initialHeight = grid.GetVisualLine(3)!.Height;

        for (int i = 0; i < 3; i++) CellKey(w, Key.Enter);
        w.UpdateLayout();
        grid.EnsureVisualLines();

        Assert.Equal("| x | hello<br><br><br> |", Line(doc, 3));
        Assert.Equal(4, w.CellEditor!.TextArea.Caret.Line);
        Assert.Equal(initialHeight + 3 * grid.DefaultLineHeight, grid.GetVisualLine(3)!.Height, 2);

        CellKey(w, Key.Enter, KeyModifiers.Control);
        w.EditTableCell(3, 1);
        Assert.Equal(4, w.CellEditor!.Document.LineCount);
    }

    [AvaloniaFact]
    public void HighlightOverABr_StaysHiddenInTheCellEditor_AndIsWrittenBackAsOneSpan()
    {
        var (w, doc) = Open("| a | b |\n|---|---|\n| x | ==jeden<br>dwa== |\n");
        w.EditTableCell(3, 1);
        Settle();
        var editor = w.CellEditor!;
        // Closed and opened again around the line break, so no marker shows on either line.
        Assert.Equal("==jeden==\n==dwa==", editor.Text);
        var view = w.CellViewForTests!;
        Assert.True(view.RenderFor(editor.Document.GetLineByNumber(1)).IsHidden(0));
        Assert.True(view.RenderFor(editor.Document.GetLineByNumber(2)).IsHidden(0));
        editor.TextArea.ClearSelection();
        editor.Document.Insert(editor.Document.TextLength - 2, " trzy");
        Settle();
        CellKey(w, Key.Enter, KeyModifiers.Control);
        Assert.Equal("| x | ==jeden<br>dwa trzy== |", Line(doc, 3));
    }

    [AvaloniaFact]
    public void CtrlClickOnALinkInAGridCell_OpensIt_AndCtrlClickElsewhereSelectsNoRows()
    {
        var (w, doc) = Open("| a | b |\n|---|---|\n| raz | (zob. [notatka](brak.md)) |\n| dwa | trzy |\n");
        var opened = new List<string>();
        View(w).LinkActivated += opened.Add;
        var onLink = GridPoint(w, 3, 1, 7);                        // the "o" of "notatka" in "(zob. notatka)"
        w.MouseDown(onLink, MouseButton.Left, RawInputModifiers.Control);
        w.MouseUp(onLink, MouseButton.Left, RawInputModifiers.Control);
        Assert.Equal(["brak.md"], opened);
        var plain = GridPoint(w, 3, 1, 8);
        Thread.Sleep(600);                                         // not a double click
        w.MouseDown(plain, MouseButton.Left);                      // a plain click only places the caret
        w.MouseUp(plain, MouseButton.Left);
        Assert.Single(opened);

        // Ctrl+click off a link: the clicked cell becomes the current one, nothing else (it used to select whole rows).
        var elsewhere = GridPoint(w, 4, 1, 1);
        Thread.Sleep(600);
        w.MouseDown(elsewhere, MouseButton.Left, RawInputModifiers.Control);
        w.MouseUp(elsewhere, MouseButton.Left, RawInputModifiers.Control);
        Settle();
        Assert.Equal(0, w.Editor.SelectionLength);
        Assert.Equal((4, 1), View(w).CurrentCell);
        Assert.Single(opened);
    }

    [AvaloniaFact]
    public void HighlightFromTheMenu_InTheCellEditor_StylesOnlyTheSelectedText()
    {
        var (w, doc) = Open("| a | b |\n|---|---|\n| x | ala ma kota |\n");
        w.EditTableCell(3, 1);
        var editor = w.CellEditor!;
        editor.Select(4, 2);                                       // "ma"
        w.RunCommand("md.highlight");
        Settle();
        Assert.NotNull(w.CellEditor);                              // the edit goes on
        Assert.Equal("ala ==ma== kota", editor.Text);
        editor.Select(6, 2);
        CellKey(w, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal("ala ma kota", editor.Text);
        editor.Select(4, 2);
        CellKey(w, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal("ala ==ma== kota", editor.Text);
        CellKey(w, Key.Enter, KeyModifiers.Control);
        Assert.Equal("| x | ala ==ma== kota |", Line(doc, 3));
    }

    [AvaloniaFact]
    public void ArrowsAtTheEdgeOfTheText_MoveTheEditToTheNeighbouringCell()
    {
        var (w, _) = Open("| a | b |\n|---|---|\n| jeden | dwa |\n| trzy | cztery |\n");
        w.EditTableCell(3, 0);
        var editor = w.CellEditor!;
        editor.TextArea.ClearSelection();
        editor.CaretOffset = 2;
        CellKey(w, Key.Right);                                     // inside the text: an ordinary caret move
        Assert.Same(editor, w.CellEditor);
        editor.CaretOffset = editor.Document.TextLength;
        CellKey(w, Key.Right);                                     // after the last character: the next cell
        Assert.Equal("dwa", w.CellEditor!.Text);
        Assert.Equal(0, w.CellEditor.CaretOffset);
        CellKey(w, Key.Left);                                      // before the first: back, at its end
        Assert.Equal("jeden", w.CellEditor!.Text);
        Assert.Equal(5, w.CellEditor.CaretOffset);
        CellKey(w, Key.Down);                                      // on the last line: the cell below
        Assert.Equal("trzy", w.CellEditor!.Text);
        CellKey(w, Key.Up);                                        // on the first line: the cell above
        Assert.Equal("jeden", w.CellEditor!.Text);
        CellKey(w, Key.Up);                                        // the header
        Assert.Equal("a", w.CellEditor!.Text);
        CellKey(w, Key.Up);                                        // nothing above: stays
        Assert.Equal("a", w.CellEditor!.Text);
        CellKey(w, Key.Escape);
        Assert.Null(w.CellEditor);
    }

    [AvaloniaFact]
    public void SymbolsInBoldText_StayAtNormalWeight()
    {
        var (w, _) = Open("**Legenda ✔ ok** zwykły ◍\n", wrap: false);
        var tv = w.Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        var visual = tv.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(1));
        FontWeight WeightAt(int column) =>
            visual.Elements.First(e => e.RelativeTextOffset <= column && column < e.RelativeTextOffset + e.DocumentLength).TextRunProperties.Typeface.Weight;
        string text = w.Editor.Document.Text;
        Assert.Equal(FontWeight.Bold, WeightAt(text.IndexOf("Legenda", StringComparison.Ordinal)));
        Assert.Equal(FontWeight.Normal, WeightAt(text.IndexOf('✔')));     // drawn bold, it turned white for good
        Assert.Equal(FontWeight.Bold, WeightAt(text.IndexOf("ok", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public void DocumentMap_DraggingToTheBottom_ReachesTheEnd_AndTheFrameFollows()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 40; i++)
            sb.Append($"Akapit {i}.\n\n| a | b |\n|---|---|\n| {new string('x', 30)} | {string.Join(" ", Enumerable.Repeat("długi tekst komórki", 12))} |\n\n");
        var (w, _) = Open(sb.ToString());
        for (int i = 0; i < 100; i++) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); Thread.Sleep(3); }
        w.SideTabs.SelectedItem = w.MapTab;
        Settle();
        w.UpdateLayout();
        var map = w.GetVisualDescendants().OfType<DocumentMap>().Single();
        var tv = w.Editor.TextArea.TextView;
        var top = map.TranslatePoint(new Point(20, 2), w)!.Value;
        var bottom = map.TranslatePoint(new Point(20, map.Bounds.Height - 1), w)!.Value;
        w.MouseDown(top, MouseButton.Left);
        for (int k = 1; k <= 10; k++) { w.MouseMove(top + (bottom - top) * k / 10.0); Settle(); }
        w.MouseMove(bottom + new Point(0, 50));                    // past the map's end
        Settle();
        w.MouseUp(bottom, MouseButton.Left);
        Settle();
        Assert.Equal(tv.DocumentHeight - tv.Bounds.Height, tv.VerticalOffset, 2.0);
        // The frame (the part in view) is at the end of the map's document.
        var mtv = map.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single().TextArea.TextView;
        var (frameTop, frameHeight) = map.Frame();
        Assert.Equal(mtv.DocumentHeight, frameTop + frameHeight, 2.0);
    }

    [AvaloniaFact]
    public void OpenFiles_FlatListByName_OrByModificationTime()
    {
        static EditorDocument Doc(string path, int day) =>
            new(new AvaloniaEdit.Document.TextDocument(""), path) { LastWriteTimeUtc = new DateTime(2026, 1, day) };
        string root = Path.Combine(Path.GetTempPath(), "flat-test");
        var b = Doc(Path.Combine(root, "x", "b.md"), 3);
        var a = Doc(Path.Combine(root, "y", "a.md"), 1);
        var c = Doc(Path.Combine(root, "c.md"), 2);
        var model = new OpenFilesModel();
        foreach (var d in new[] { b, a, c }) model.Add(d);
        Assert.All(model.TopItems, i => Assert.IsType<FileGroup>(i));          // by folder, as before

        model.Mode = FileListMode.Name;
        Assert.Equal(new object[] { a, b, c }, model.TopItems);
        Assert.Empty(model.Groups);
        Assert.Equal([a, b, c], model.VisualOrder());

        model.Mode = FileListMode.Modified;
        Assert.Equal(new object[] { b, c, a }, model.TopItems);                // newest first
        model.Filter = "b.md";
        Assert.Equal(new object[] { b }, model.TopItems);

        model.Filter = "";
        model.Mode = FileListMode.Opened;
        Assert.Equal(new object[] { c, a, b }, model.TopItems);                // last opened first
        model.Active = b;
        model.Rebuild();
        Assert.Equal(new object[] { c, a, b }, model.TopItems);                // using a file does not move it
        a.Pinned = true;
        model.Rebuild();
        Assert.Equal([a, c, b], model.VisualOrder());
    }

    [AvaloniaFact]
    public void OpenFiles_ModeButtons_AreRemembered()
    {
        var (w, _) = Open("x\n", name: "a.txt");
        w.SetFileListMode(FileListMode.Modified);
        var buttons = w.FileListModes.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>().ToList();
        Assert.Equal(4, buttons.Count);
        Assert.Equal([false, false, true, false], buttons.Select(x => x.IsChecked == true));
        w.Close();
        Assert.Equal("Modified", SettingsStore.Load().FileListMode);
    }

    [AvaloniaFact]
    public void SpecialCharacters_ByCategory_SearchAndInsert()
    {
        var inserted = new List<string>();
        var recent = new List<string>();
        var window = new SpecialCharacters(inserted.Add, recent, new FontFamily("Consolas"));
        window.Show();
        int arrows = Array.FindIndex(SpecialCharacters.Categories, c => c.Key == "CharMap.Arrows") + 1;
        window.ShowCategory(arrows);
        Assert.Contains("→", window.Shown);
        Assert.DoesNotContain("а", window.Shown);                                // no Cyrillic among the arrows
        int cyrillic = Array.FindIndex(SpecialCharacters.Categories, c => c.Key == "CharMap.Cyrillic") + 1;
        window.ShowCategory(cyrillic);
        Assert.Contains("Ж", window.Shown);
        window.ShowSearch("U+2713");
        Assert.Equal(["✓"], window.Shown);
        window.Insert("✓");
        window.Insert("→");
        Assert.Equal(["✓", "→"], inserted);
        Assert.Equal(["→", "✓"], recent);                                        // newest first
        window.ShowCategory(0);
        Assert.Equal(["→", "✓"], window.Shown);
        Assert.All(SpecialCharacters.Categories, c => Assert.NotEmpty(c.Characters()));
        window.Close();
    }

    [AvaloniaFact]
    public void SpecialCharacters_InsertAtTheCaret()
    {
        var (w, doc) = Open("ab\n", name: "a.txt");
        w.Editor.CaretOffset = 1;
        w.InsertCharacter("→");
        Assert.Equal("a→b\n", doc.Document.Text);
        Assert.True(w.CommandCanExecute("edit.specialChar"));
    }

    [AvaloniaFact]
    public async Task PastingFromWord_AtTheStartOfALine_PutsTheBlocksOnLinesOfTheirOwn()
    {
        // A table pasted before "# Test" joined that heading into its last row ("| a | b |# Test").
        var (w, doc) = Open("# Test\n", wrap: false);
        w.Editor.CaretOffset = 0;
        const string html = "<html xmlns:w=\"urn:schemas-microsoft-com:office:word\"><body><p class=MsoNormal>Tekst</p>"
            + "<table><tr><td>a</td><td>b</td></tr></table></body></html>";
        await w.PasteContentAsync(html, "Tekst\r\na\tb");
        Settle();
        Assert.Equal("Tekst\n\n|  |  |\n|---|---|\n| a | b |\n\n# Test\n", doc.Document.Text);
        // A single line goes into the line, as typed.
        w.Editor.CaretOffset = doc.Document.Text.IndexOf("Test", StringComparison.Ordinal);
        await w.PasteContentAsync("<html xmlns:w=\"urn:schemas-microsoft-com:office:word\"><body><p class=MsoNormal><b>Duży</b> </p></body></html>", "Duży");
        Settle();
        Assert.EndsWith("# **Duży**Test\n", doc.Document.Text);
    }

    /// <summary>Makes the whole line bold, as a TextMate theme does with **…** in raw mode.</summary>
    private sealed class AllBold : AvaloniaEdit.Rendering.DocumentColorizingTransformer
    {
        protected override void ColorizeLine(AvaloniaEdit.Document.DocumentLine line) =>
            ChangeLinePart(line.Offset, line.EndOffset, el =>
            {
                var tf = el.TextRunProperties.Typeface;
                el.TextRunProperties.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeight.Bold, tf.Stretch));
            });
    }

    [AvaloniaFact]
    public void SymbolsMadeBoldByAnyColorizer_StayAtNormalWeight()
    {
        // Raw mode: the TextMate theme makes **…** bold; a bold emoji was drawn white, and so were all later ones.
        var (w, _) = Open("Legenda ✔ ok\n", wrap: false, name: "a.txt");
        var tv = w.Editor.TextArea.TextView;
        tv.LineTransformers.Insert(0, new AllBold());   // before the editor's own SymbolWeight, as TextMate is
        tv.Redraw();
        tv.EnsureVisualLines();
        var visual = tv.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(1));
        FontWeight WeightAt(int at) =>
            visual.Elements.First(e => e.RelativeTextOffset <= at && at < e.RelativeTextOffset + e.DocumentLength).TextRunProperties.Typeface.Weight;
        string text = w.Editor.Document.Text;
        Assert.Equal(FontWeight.Bold, WeightAt(0));
        Assert.Equal(FontWeight.Normal, WeightAt(text.IndexOf('✔')));
    }

    [AvaloniaFact]
    public void AClosedDocument_IsNotKeptInMemory_ByTheFocusedRowOfTheFileList()
    {
        // The sidebar remembered its last focused element, the closed file's row, and through it the whole document.
        var (w, text) = OpenFocusAndClose();
        for (int i = 0; i < 5; i++) { Settle(); GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(text.IsAlive);
        GC.KeepAlive(w);
    }

    /// <summary>Opens a file, focuses its row in the file list, closes it; only a weak reference to its text is kept.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (MainWindow W, WeakReference Text) OpenFocusAndClose()
    {
        var (w, doc) = Open("a\n", wrap: false, name: "a.txt");
        w.NewDocument();
        Settle();
        var text = new WeakReference(doc.Document);
        FocusRow(w, doc);
        w.RunCommand("file.new");
        w.Editor.TextArea.Focus();                        // the focus goes to the editor, as in the app
        Settle();
        CloseDocument(w, doc);
        return (w, text);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void FocusRow(MainWindow w, EditorDocument doc)
    {
        w.FilesTree.GetVisualDescendants().OfType<TreeViewItem>().First(i => ReferenceEquals(i.DataContext, doc)).Focus();
        Settle();
    }

    private static void CloseDocument(MainWindow w, EditorDocument doc)
    {
        var close = w.FilesTree.GetVisualDescendants().OfType<Button>()
            .Single(x => x.Classes.Contains("rowClose") && ReferenceEquals(x.DataContext, doc));
        close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle();
    }

    [AvaloniaFact]
    public void WhileComparing_TheMapFollowsTheComparison_AndMarksTheChangedLines()
    {
        var (w, doc) = Open("jeden\ndwa\ntrzy\ncztery\n", wrap: false, name: "a.txt");
        w.SideTabs.SelectedItem = w.MapTab;
        Settle();
        var map = w.GetVisualDescendants().OfType<DocumentMap>().Single();
        w.OpenDiff("HEAD", "jeden\nDWA\ntrzy\n", "working", doc.Document, true, null);
        Settle();
        var view = w.CurrentDiffView!;
        Assert.Equal([(1, 1, Core.Diff.DiffKind.Modified), (3, 1, Core.Diff.DiffKind.Inserted)], map.ChangedLines!().ToList());

        w.RunCommand("diff.words");                                    // the word view: its own text and lines
        Settle();
        var mapEditor = map.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single();
        Assert.Same(view.WordsEditor.Document, mapEditor.Document);
        Assert.Contains(map.ChangedLines!(), c => c.Line == 1);

        w.CloseDiff();
        Settle();
        Assert.Null(map.ChangedLines);
        Assert.Same(doc.Document, mapEditor.Document);
    }

    [AvaloniaFact]
    public void NewDocument_WithTextSelected_SwitchesCleanly()
    {
        // The status bar read the old selection's offsets while AvaloniaEdit was switching to the new, empty document;
        // the exception left the switch half done and the window stood still.
        var (w, doc) = Open(string.Concat(Enumerable.Repeat("Akapit z tekstem do zaznaczenia, dość długi.\r\n\r\n", 40)), wrap: true);
        w.Editor.Select(200, 300);
        Settle();
        w.RunCommand("file.new");
        Settle();
        w.UpdateLayout();
        var model = (OpenFilesModel)w.DataContext!;
        Assert.Equal(2, model.Documents.Count);
        Assert.NotSame(doc.Document, w.Editor.Document);
        Assert.Equal(0, w.Editor.Document.TextLength);
        Assert.True(w.Editor.TextArea.Selection.IsEmpty);
        Assert.False(File.Exists(ErrorLog.FilePath) && File.ReadAllText(ErrorLog.FilePath).Contains("ArgumentOutOfRange"),
            File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath) : "");
    }

    [AvaloniaFact]
    public async Task PastingFromWord_KeepsListsAndStyles_AsMarkdown()
    {
        var (w, doc) = Open("Start\n", wrap: false);
        w.Editor.CaretOffset = doc.Document.TextLength;
        const string html = """
            <html xmlns:w="urn:schemas-microsoft-com:office:word"><body>
            <p class=MsoNormal>Tekst z <b>pogrubieniem</b></p>
            <p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><![if !supportLists]><span style='mso-list:Ignore'>1.<span>&nbsp; </span></span><![endif]>Raz</p>
            <p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><![if !supportLists]><span style='mso-list:Ignore'>2.<span>&nbsp; </span></span><![endif]>Dwa</p>
            </body></html>
            """;
        await w.PasteContentAsync(html, "Tekst z pogrubieniem\r\nRaz\r\nDwa");
        Settle();
        Assert.Equal("Start\nTekst z **pogrubieniem**\n\n1. Raz\n2. Dwa", doc.Document.Text);
        doc.Document.UndoStack.Undo();
        Assert.Equal("Start\n", doc.Document.Text);
    }
}
