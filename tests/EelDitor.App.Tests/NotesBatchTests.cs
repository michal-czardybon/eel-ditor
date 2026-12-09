using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Markdown;

namespace EelDitor.App.Tests;

/// <summary>Items from the user's notes (2026-12-05): switching documents, saving during a cell edit, and more.</summary>
public class NotesBatchTests
{
    private static (MainWindow W, List<EditorDocument> Docs) Open(bool wrap, params (string Name, string Text)[] files)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        var paths = files.Select(f => { string p = Path.Combine(dir, f.Name); File.WriteAllText(p, f.Text); return p; }).ToArray();
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = wrap, WindowWidth = 900, WindowHeight = 600 }, paths);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle();
        var all = ((OpenFilesModel)w.DataContext!).Documents;
        return (w, paths.Select(p => all.Single(d => d.FilePath == p)).ToList());
    }

    private static void Settle()
    {
        for (int i = 0; i < 6; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static string LongMarkdown() => string.Join("\n\n", Enumerable.Range(1, 200).Select(i =>
        $"## Section {i}\n\nParagraph {i} with **bold** text that is long enough to wrap in a narrow window, " +
        "and some more words to make the line longer than the view, so that word wrap matters for the height."));

    [AvaloniaTheory]
    [InlineData(true, "a.md")]
    [InlineData(false, "a.md")]
    [InlineData(true, "a.txt")]
    public void GoingBackToADocument_RestoresTheCaretSelectionAndScroll(bool wrap, string name)
    {
        // Back from another document, the view was often somewhere else, and a selection was gone.
        var (w, docs) = Open(wrap, (name, LongMarkdown()), ("b.md", "short"));
        w.Activate(docs[0]);
        Settle();
        // Scrolled down step by step, as a reader does: the lines passed are measured (wrapped ones are taller).
        var tv = w.Editor.TextArea.TextView;
        for (int i = 0; i < 25; i++)
        {
            w.Editor.SetVerticalOffset(w.Editor.VerticalOffset + 300);
            w.Editor.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        Settle();
        int top = tv.GetDocumentLineByVisualTop(tv.VerticalOffset).LineNumber;
        int start = docs[0].Document.GetLineByNumber(top + 3).Offset;
        w.Editor.Select(start, 10);
        Settle();
        Assert.True(top > 50);
        w.Activate(docs[1]);
        Settle();
        w.Activate(docs[0]);
        Settle();
        Assert.Equal(start, w.Editor.SelectionStart);
        Assert.Equal(10, w.Editor.SelectionLength);
        Assert.Equal(top, tv.GetDocumentLineByVisualTop(tv.VerticalOffset).LineNumber);
        w.Close();
    }

    [AvaloniaFact]
    public void ADocumentFromTheLastSession_IsShownWithoutASelection()
    {
        // The session keeps only the caret: a document restored in the background was shown with everything
        // from its start to the caret selected.
        var (w1, docs) = Open(false, ("a.txt", "first file"), ("b.txt", "second file, longer"));
        w1.Activate(docs[1]);
        Settle();
        w1.Editor.CaretOffset = 7;
        w1.Activate(docs[0]);
        var until = DateTime.UtcNow.AddMilliseconds(1600); // the session is saved after a second
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        w1.Close();
        Settle();

        var w2 = new MainWindow(new AppSettings { WindowWidth = 900, WindowHeight = 600 }, []);
        w2.Show();
        var started = DateTime.UtcNow.AddSeconds(30);
        while (!w2.StartupCompleted && DateTime.UtcNow < started) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle();
        var b = ((OpenFilesModel)w2.DataContext!).Documents.Single(d => d.FilePath == docs[1].FilePath);
        w2.Activate(b);
        Settle();
        Assert.Equal(7, w2.Editor.CaretOffset);
        Assert.Equal(0, w2.Editor.SelectionLength);
        w2.Close();
    }

    private static void TypeInto(AvaloniaEdit.TextEditor editor, string text)
    {
        editor.TextArea.Focus();
        foreach (char c in text) { editor.TextArea.PerformTextInput(c.ToString()); Dispatcher.UIThread.RunJobs(); }
        Settle();
    }

    [AvaloniaFact]
    public void AFileWithoutAnExtension_IsPlainText()
    {
        // Words such as "in" and "is" were coloured as keywords of some grammar found for the extension "".
        var (w, docs) = Open(false, ("notes", "This is in a file without an extension.\n"));
        Assert.Equal(Loc.T("Syntax.PlainText"), docs[0].SyntaxName);
        w.Close();
    }

    [AvaloniaFact]
    public void Saving_KeepsTheCellBeingEdited()
    {
        // Ctrl+S ended the cell edit.
        var (w, docs) = Open(true, ("t.md", "| a | b |\n|---|---|\n| c | d |\n"));
        var doc = docs[0];
        w.Editor.CaretOffset = doc.Document.Text.IndexOf("c |", StringComparison.Ordinal);
        w.RunCommand("md.table.editCell");
        Settle();
        var cell = w.CellEditor!;
        cell.TextArea.ClearSelection();
        cell.CaretOffset = cell.Text.Length;
        TypeInto(cell, "x");
        w.RunCommand("file.save");
        Settle();
        Assert.Same(cell, w.CellEditor);                               // still editing
        Assert.Contains("| cx |", File.ReadAllText(doc.FilePath!));    // the typed text is saved
        Assert.False(doc.IsDirty);
        TypeInto(cell, "y");
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);  // Esc ends the edit and keeps it
        Settle();
        Assert.Null(w.CellEditor);
        Assert.Contains("| cxy |", doc.Document.Text);
        Assert.True(doc.IsDirty);                                      // the text typed after the save is unsaved
        doc.Document.UndoStack.Undo();                                 // and is its own undo step
        Assert.Contains("| cx |", doc.Document.Text);
        Assert.False(doc.IsDirty);
        w.Close();
    }

    [AvaloniaFact]
    public void ACellEdit_KeepsItsColumnWidth_UntilItEnds()
    {
        // The layout keeps the edited column at least as wide as it has been during the edit (ColumnWidthKeepTests).
        var (w, docs) = Open(true, ("t.md", "| a | b |\n|---|---|\n| c | d |\n"));
        var view = w.MarkdownViewForTests!;
        w.Editor.CaretOffset = docs[0].Document.Text.IndexOf("d |", StringComparison.Ordinal);
        w.RunCommand("md.table.editCell");
        Settle();
        Assert.Equal((3, 1), (view.KeptCellWidth!.Value.Line, view.KeptCellWidth.Value.Cell));
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle();
        Assert.Null(view.KeptCellWidth);
        w.Close();
    }

    [AvaloniaFact]
    public void TheStatusBar_ShowsTheHeadingLevel()
    {
        var (w, docs) = Open(false, ("t.md", "## Two\n\ntext\n#### Four\n"));
        w.Editor.CaretOffset = 4;
        Settle();
        Assert.True(w.StatusHeading.IsVisible);
        Assert.Equal(Loc.T("Menu.Md.H2"), w.StatusHeading.Text);
        w.Editor.CaretOffset = docs[0].Document.Text.IndexOf("text", StringComparison.Ordinal);
        Settle();
        Assert.False(w.StatusHeading.IsVisible);
        w.Editor.CaretOffset = docs[0].Document.Text.IndexOf("Four", StringComparison.Ordinal);
        Settle();
        Assert.Equal(Loc.T("Menu.Md.H4"), w.StatusHeading.Text);
        w.Close();
    }

    [AvaloniaTheory]
    // Tab right after the marker nests the item under the one above (indented to its text); Shift+Tab undoes it.
    [InlineData("- a\n- b", "- a\n  - b")]
    [InlineData("1. a\n2. b", "1. a\n   2. b")]
    [InlineData("- [ ] a\n- [ ] b", "- [ ] a\n  - [ ] b")]
    [InlineData("- a\n- b\n  more\n  - c", "- a\n  - b\n    more\n    - c")]
    public void TabAfterAListMarker_NestsTheItem(string source, string nested)
    {
        var (w, docs) = Open(false, ("t.md", source));
        var doc = docs[0];
        var second = doc.Document.GetLineByNumber(2);
        w.Editor.CaretOffset = second.Offset + ListEdit.Parse(doc.Document.GetText(second))!.ContentStart;
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Settle();
        Assert.Equal(nested, doc.Document.Text);
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        Settle();
        Assert.Equal(source, doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TabOnTheFirstItem_TypesAsUsual()
    {
        // Nothing to nest under: Tab is a Tab.
        var (w, docs) = Open(false, ("t.md", "- a"));
        w.Editor.CaretOffset = 2;
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Settle();
        Assert.NotEqual("  - a", docs[0].Document.Text);
        Assert.StartsWith("- ", docs[0].Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ALongDocument_ScrollsUntilItsLastLineIsAtTheBottom()
    {
        var (w, docs) = Open(false, ("t.md", string.Join("\n", Enumerable.Range(1, 300).Select(i => "line " + i))));
        var tv = w.Editor.TextArea.TextView;
        w.Editor.SetVerticalOffset(1_000_000);
        Settle();
        double view = tv.Bounds.Height;
        Assert.InRange(tv.VerticalOffset, tv.DocumentHeight - view - 2, tv.DocumentHeight - view + 2);
        w.Close();
    }

    [AvaloniaFact]
    public void ADocumentThatFitsInTheView_HasNothingToScroll()
    {
        // It had half a view of space below its last line: the scrollbar appeared and moved, the text did not.
        var (w, _) = Open(false, ("t.md", "line"));
        var tv = w.Editor.TextArea.TextView;
        var scroll = (Avalonia.Controls.Primitives.ILogicalScrollable)tv;
        int lines = (int)(tv.Bounds.Height * 0.9 / tv.DefaultLineHeight);
        w.Editor.Document.Text = string.Join("\n", Enumerable.Range(1, lines).Select(i => "line " + i));
        Settle();
        Assert.True(tv.DocumentHeight < tv.Bounds.Height, $"{tv.DocumentHeight} vs {tv.Bounds.Height}");
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5, $"extent {scroll.Extent.Height}, view {scroll.Viewport.Height}");
        w.Editor.SetVerticalOffset(500);
        Settle();
        Assert.Equal(0, tv.VerticalOffset);
        w.Close();
    }

    [AvaloniaFact]
    public void AShortDocument_DoesNotScroll()
    {
        var (w, _) = Open(false, ("t.md", "one\ntwo"));
        w.Editor.SetVerticalOffset(500);
        Settle();
        Assert.Equal(0, w.Editor.TextArea.TextView.VerticalOffset);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheSecondaryPane_SaysItIsReadOnly_AndPasteDoesNotReachTheMainEditor()
    {
        var (w, docs) = Open(false, ("a.md", "main text"), ("b.md", "other"));
        w.Activate(docs[0]);
        w.OpenSecondaryPane(docs[1]);
        Settle();
        var secondary = w.SecondaryEditor!;
        secondary.TextArea.Focus();
        Settle();
        w.KeyTextInput("x");
        Settle();
        Assert.Equal(Loc.T("Pane.ReadOnlyTyping"), w.StatusMessage.Text);
        await w.Clipboard!.SetTextAsync("PASTED");
        w.RunCommand("edit.paste");
        Settle();
        Assert.Equal("main text", docs[0].Document.Text);   // it went into the main editor, out of sight
        Assert.Equal("other", docs[1].Document.Text);
        w.Close();
    }
}
