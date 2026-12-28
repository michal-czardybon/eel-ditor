using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>Tabs stay tabs (typed and pasted); "Show line endings" does not change the layout.</summary>
public class TabsAndLineEndingsTests
{
    private static (MainWindow W, EditorDocument Doc) Open(string name, string text, AppSettings? settings = null)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(settings ?? new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    [Fact]
    public void Defaults_TabIsATab_FourWide()
    {
        var s = new AppSettings();
        Assert.False(s.UseSpaces);
        Assert.Equal(4, s.TabSize);
    }

    [AvaloniaFact]
    public void TabKey_TypesATab_ByDefault()
    {
        var (w, doc) = Open("a.txt", "x");
        w.Editor.CaretOffset = 1;
        w.Editor.TextArea.Focus();
        w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("x\t", doc.Document.Text);
    }

    /// <summary>
    /// Regression: AvaloniaEdit's paste turned every tab into spaces when "Insert spaces" was on. Pasted text keeps
    /// its tabs whatever that setting is; only the line endings follow the file's.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("a.txt")]
    [InlineData("a.md")]
    public async Task Paste_KeepsTabs_EvenWithInsertSpacesOn(string name)
    {
        var (w, doc) = Open(name, "x\r\n", new AppSettings { UseSpaces = true });
        Assert.True(w.Editor.Options.ConvertTabsToSpaces);
        await w.Clipboard!.SetTextAsync("a\tb\n\tc");
        w.Editor.CaretOffset = doc.Document.TextLength;
        w.RunCommand("edit.paste");
        for (int i = 0; i < 20; i++) Dispatcher.UIThread.RunJobs();
        Assert.Equal("x\r\na\tb\r\n\tc", doc.Document.Text);
        Assert.Equal(doc.Document.TextLength, w.Editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task Paste_ReplacesTheSelection_AsOneUndoStep()
    {
        var (w, doc) = Open("a.txt", "one two three");
        await w.Clipboard!.SetTextAsync("2\t2");
        w.Editor.Select(4, 3);
        w.RunCommand("edit.paste");
        for (int i = 0; i < 20; i++) Dispatcher.UIThread.RunJobs();
        Assert.Equal("one 2\t2 three", doc.Document.Text);
        doc.Document.UndoStack.Undo();
        Assert.Equal("one two three", doc.Document.Text);
    }

    /// <summary>The marks are drawn (spaces, tabs, line ends, also in Markdown with hidden markup and wrapping).</summary>
    [AvaloniaFact]
    public void WhitespaceMarks_Draw()
    {
        var editor = new AvaloniaEdit.TextEditor
        {
            Document = new AvaloniaEdit.Document.TextDocument("# Tytuł z\tsłowami\r\n**gruby tekst** i\tdalej " + string.Join(" ", Enumerable.Repeat("słowo", 80)) + "\r\nkoniec\n"),
            WordWrap = true,
        };
        var window = new Avalonia.Controls.Window { Width = 500, Height = 400, Content = editor };
        window.Show();
        var view = new EelDitor.App.Editor.MarkdownView(editor, editor.Document, EelDitor.App.Editor.EditorPalette.Dark);
        var marks = new EelDitor.App.Editor.WhitespaceMarks(editor) { Spaces = true, LineEnds = true };
        Dispatcher.UIThread.RunJobs();
        var tv = editor.TextArea.TextView;
        tv.EnsureVisualLines();
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(500, 400));
        using (var context = bitmap.CreateDrawingContext()) marks.Render(context);
        view.Dispose();
        window.Close();
    }

    /// <summary>
    /// Regression: AvaloniaEdit's marks are elements in the line. ␍ ␊ come from a fallback font with a taller line
    /// (lines changed height), and a space mark is as wide as a space in the normal size (headings, drawn larger, got
    /// narrower). The marks are now drawn outside the layout: showing them changes no line's height or width.
    /// </summary>
    [AvaloniaFact]
    public void ShowAllCharacters_ChangesNoLineHeightOrWidth()
    {
        string paragraph = string.Join(" ", Enumerable.Repeat("słowo", 120));
        var (w, _) = Open("a.md", "# Tytuł z kilkoma słowami\r\n\r\n## Drugi\tnagłówek\r\n\r\n" + paragraph + "\r\n\r\nkrótka\tlinia\r\n",
            new AppSettings { WordWrap = true, WindowWidth = 900 });
        var tv = w.Editor.TextArea.TextView;
        List<(double Height, double Width)> Lines()
        {
            tv.Redraw();
            w.UpdateLayout();
            return tv.VisualLines.SelectMany(vl => vl.TextLines.Select(t => (t.Height, t.WidthIncludingTrailingWhitespace))).ToList();
        }
        var before = Lines();
        w.RunCommand("view.allChars");
        Assert.True(w.ShowsEndOfLine && w.ShowsSpaces);
        var o = w.Editor.Options;
        Assert.False(o.ShowEndOfLine || o.ShowSpaces || o.ShowTabs); // AvaloniaEdit's own marks stay off
        Assert.Equal(before, Lines());
        w.RunCommand("view.allChars");
        Assert.False(w.ShowsEndOfLine || w.ShowsSpaces);
    }

    private static T Part<T>(Avalonia.Visual root, string name) where T : Avalonia.Controls.Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Settle() { for (int i = 0; i < 20; i++) Dispatcher.UIThread.RunJobs(); }

    // User's request: tabs and line endings in a window like Preferences, with a sample.
    [AvaloniaFact]
    public void TheIndentationWindow_ShowsASample_AndItsChoicesHoldForNewDocuments()
    {
        var (w, doc) = Open("a.txt", "x\r\n\ty\r\n");
        w.NewDocument();
        var empty = ((OpenFilesModel)w.DataContext!).Active!;
        w.RunCommand("settings.indent");
        Settle();
        var dialog = w.OwnedWindows.OfType<IndentationWindow>().Single();
        string system = Environment.NewLine;
        Assert.StartsWith("if (ready)" + system + "{" + system + "\tstart();", dialog.Sample.Text);

        Part<Avalonia.Controls.RadioButton>(dialog, "IndentSpaces").IsChecked = true;
        Part<Avalonia.Controls.NumericUpDown>(dialog, "IndentWidth").Value = 3;
        Part<Avalonia.Controls.ComboBox>(dialog, "NewLineEndings").SelectedIndex = 2; // Unix
        Assert.Contains("{\n   start();\n   while (busy)\n      wait();\n}", dialog.Sample.Text);
        Assert.False(w.Settings.UseSpaces); // only a sample until OK
        dialog.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(b => b.Content as string == Loc.T("Button.Ok"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Settle();
        Assert.Equal((true, 3, EelDitor.Core.Text.EolKind.Lf), (w.Settings.UseSpaces, w.Settings.TabSize, w.Settings.NewLineEndings!.Value));
        Assert.Equal((true, 3), (w.Editor.Options.ConvertTabsToSpaces, w.Editor.Options.IndentationSize));
        Assert.Equal(EelDitor.Core.Text.EolKind.Lf, SettingsStore.Load().NewLineEndings);

        // The empty document that was there already, and the next one.
        foreach (bool another in new[] { false, true })
        {
            if (another) w.NewDocument();
            var fresh = ((OpenFilesModel)w.DataContext!).Active!;
            Assert.Equal(another, !ReferenceEquals(fresh, empty));
            Assert.False(fresh.IsDirty);
            w.Editor.TextArea.Focus();
            w.KeyTextInput("a");
            w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle();
            Assert.Equal("a\n   ", fresh.Document.Text);
        }
        // A file with lines keeps its own.
        Assert.Equal(("x\r\n\ty\r\n", EelDitor.Core.Text.EolKind.CrLf, false), (doc.Document.Text, doc.Eol, doc.IsDirty));
        w.Close();
    }

    [AvaloniaFact]
    public void TheIndentationWindow_Cancelled_ChangesNothing()
    {
        var (w, _) = Open("a.txt", "x");
        w.RunCommand("settings.indent");
        Settle();
        var dialog = w.OwnedWindows.OfType<IndentationWindow>().Single();
        Part<Avalonia.Controls.RadioButton>(dialog, "IndentSpaces").IsChecked = true;
        dialog.Close();
        Settle();
        Assert.Equal((false, 4, null), (w.Settings.UseSpaces, w.Settings.TabSize, w.Settings.NewLineEndings));
        w.Close();
    }

    // The place of a line was counted twice: no marks below the middle of the window, and none at all further down a file.
    [AvaloniaFact]
    public void MarksOfTabs_AreDrawnInEveryLineInView()
    {
        var (w, _) = Open("a.txt", string.Concat(Enumerable.Repeat("\tx\r\n", 400)), new AppSettings { ShowSpacesAndTabs = true });
        var view = w.Editor.TextArea.TextView;
        var marks = w.Editor.GetVisualDescendants().OfType<EelDitor.App.Editor.WhitespaceMarks>().Single();
        foreach (int line in new[] { 1, 200 })
        {
            w.Editor.ScrollToVerticalOffset((line - 1) * view.DefaultLineHeight);
            Settle();
            w.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Settle();
            int inView = view.VisualLines.Count(l => l.FirstDocumentLine.Length > 0);
            Assert.True(inView > 10);
            Assert.InRange(marks.SpacesDrawn, inView - 1, inView);
        }
        w.Close();
    }

    // Enter in a document without a line end inserted the system's, whatever was chosen for it in the status bar.
    [AvaloniaTheory]
    [InlineData("a.txt")]
    [InlineData("a.md")]
    public void Enter_InADocumentOfOneLine_InsertsTheChosenLineEnd(string name)
    {
        var (w, doc) = Open(name, "  one two");
        doc.Eol = EelDitor.Core.Text.EolKind.Cr; // not the default of any system
        w.Editor.TextArea.Focus();
        w.Editor.Select(5, 1);
        w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Settle();
        Assert.Equal("  one\r  \r  two", doc.Document.Text);
        w.RunCommand("edit.undo");
        w.RunCommand("edit.undo");
        Assert.Equal("  one two", doc.Document.Text);
        // One Enter is one step to undo.
        w.Editor.Select(5, 1);
        w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(("  one\r  two", 8), (doc.Document.Text, w.Editor.CaretOffset));
        w.RunCommand("edit.undo");
        Assert.Equal("  one two", doc.Document.Text);
        w.Close();
    }
}
