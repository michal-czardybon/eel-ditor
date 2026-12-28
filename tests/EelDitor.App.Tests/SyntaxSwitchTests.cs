using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>Highlighting when the editor goes from one kind of file to another.</summary>
public class SyntaxSwitchTests
{
    private static IBrush? Foreground(MainWindow w, int lineNumber, string word)
    {
        var doc = w.Editor.Document;
        var line = doc.GetLineByNumber(lineNumber);
        int column = doc.GetText(line).IndexOf(word, StringComparison.Ordinal);
        Assert.True(column >= 0);
        var visual = w.Editor.TextArea.TextView.GetOrConstructVisualLine(line);
        return visual.Elements.First(e => e.RelativeTextOffset <= column && column < e.RelativeTextOffset + e.DocumentLength)
            .TextRunProperties.ForegroundBrush;
    }

    private static void Settle(MainWindow w)
    {
        // TextMate tokenizes on a worker and colours the lines when it is done.
        for (int i = 0; i < 30; i++)
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Thread.Sleep(10);
        }
    }

    [AvaloniaFact]
    public void Markdown_AfterPython_HasNoPythonKeywordsColoured()
    {
        // "for" and "and" in a Markdown file were coloured as Python keywords after a Python file was shown.
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string py = Path.Combine(dir, "script.py"), md = Path.Combine(dir, "notes.md");
        File.WriteAllText(py, "for item in items and others:\n    pass\n");
        File.WriteAllText(md, "Words for you and me.\n\nPlain words for all and sundry.\n");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [py, md]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var docs = ((OpenFilesModel)w.DataContext!).Documents;
        var pyDoc = docs.Single(d => d.FilePath == py);
        var mdDoc = docs.Single(d => d.FilePath == md);

        w.Activate(pyDoc);
        Settle(w);
        Assert.NotEqual(Foreground(w, 1, "item"), Foreground(w, 1, "for")); // Python is highlighted

        w.Activate(mdDoc);
        Settle(w);
        foreach (int line in new[] { 1, 3 })
        {
            var plain = Foreground(w, line, line == 1 ? "Words" : "Plain");
            Assert.Equal(plain, Foreground(w, line, "for"));
            Assert.Equal(plain, Foreground(w, line, "and"));
        }
        w.Close();
    }

    private static IBrush? Foreground(AvaloniaEdit.TextEditor editor, int lineNumber, string word)
    {
        var doc = editor.Document;
        var line = doc.GetLineByNumber(lineNumber);
        int column = doc.GetText(line).IndexOf(word, StringComparison.Ordinal);
        Assert.True(column >= 0);
        var visual = editor.TextArea.TextView.GetOrConstructVisualLine(line);
        return visual.Elements.First(e => e.RelativeTextOffset <= column && column < e.RelativeTextOffset + e.DocumentLength)
            .TextRunProperties.ForegroundBrush;
    }

    /// <summary>Until <paramref name="done"/> (colouring a long line on the worker takes a while), at most 15 seconds.</summary>
    private static void Eventually(MainWindow w, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done() && DateTime.UtcNow < until) Settle(w);
        Assert.True(done());
    }

    [AvaloniaFact]
    public void AFileWithALineTooLongToColour_IsShownAndComparedAsPlainText()
    {
        // The comparison of a one-line JSON file of 1.9 MB froze the window for tens of seconds: the colouring cut its
        // line into a piece per token, and the editor laid them all out at once (user's report).
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string json = Path.Combine(dir, "data.json");
        string longLine = "[" + string.Join(",", Enumerable.Range(0, 2_000).Select(i => $"{{\"n\":{i}}}")) + "]";
        Assert.True(longLine.Length > 20_000);
        string text = "{\"key\": 12345}\n" + longLine + "\n";
        File.WriteAllText(json, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [json]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == json);
        Settle(w);
        Assert.Equal(Foreground(w, 1, "key"), Foreground(w, 1, "12345"));
        Assert.Equal(Loc.T("Syntax.PlainText"), doc.SyntaxName);

        // Chosen with "Display as", it is coloured all the same.
        w.SetSyntax(doc, "json");
        Eventually(w, () => !Equals(Foreground(w, 1, "key"), Foreground(w, 1, "12345")));

        // The comparison of it: plain text on both sides; of a short JSON file: coloured.
        w.OpenDiff("HEAD", text.Replace("12345", "54321"), "working", doc.Document, true, json);
        Settle(w);
        var diff = w.CurrentDiffView!;
        Assert.Equal(Foreground(diff.LeftEditor, 1, "key"), Foreground(diff.LeftEditor, 1, "54321"));
        Assert.Equal(Foreground(diff.RightEditor, 1, "key"), Foreground(diff.RightEditor, 1, "12345"));
        w.CloseDiff();
        w.OpenDiff("HEAD", "{\"key\": 54321}\n", "working", new AvaloniaEdit.Document.TextDocument("{\"key\": 12345}\n"), false, json);
        Eventually(w, () => !Equals(Foreground(w.CurrentDiffView!.LeftEditor, 1, "key"), Foreground(w.CurrentDiffView!.LeftEditor, 1, "54321")));
        w.CloseDiff();
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(EditorDocument.MarkdownSyntax)]
    [InlineData(EditorDocument.PlainTextSyntax)]
    public void APythonFile_DisplayedAsAnotherSyntax_LosesItsPythonColours(string syntax)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string py = Path.Combine(dir, "script.py");
        File.WriteAllText(py, "Words for you and me\n");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [py]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == py);
        Settle(w);
        Assert.NotEqual(Foreground(w, 1, "Words"), Foreground(w, 1, "for"));

        w.SetSyntax(doc, syntax);
        Settle(w);
        Assert.Equal(Foreground(w, 1, "Words"), Foreground(w, 1, "for"));
        Assert.Equal(Foreground(w, 1, "Words"), Foreground(w, 1, "and"));
        w.Close();
    }

    /// <summary>The brush of a word in the lines laid out, as they would be drawn now.</summary>
    private static IBrush? Shown(AvaloniaEdit.TextEditor editor, int lineNumber, string word)
    {
        editor.UpdateLayout();
        Assert.Contains(editor.TextArea.TextView.VisualLines, l => l.FirstDocumentLine.LineNumber == lineNumber);
        return Foreground(editor, lineNumber, word);
    }

    // User's report: a file just opened was without colours for a moment; so was each one shown again, and a comparison,
    // which was also seen at its first line before it went to the first change.
    [AvaloniaFact]
    public void AFile_IsColouredWhenItIsFirstDrawn_AndAComparisonIsAtItsFirstChange()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string cs = Path.Combine(dir, "a.cs"), txt = Path.Combine(dir, "b.txt");
        string text = "class Words\n{\n" + string.Concat(Enumerable.Range(3, 600).Select(i => $"    int Number{i} = 0; /* {i} */\n")) + "}\n";
        File.WriteAllText(cs, text);
        File.WriteAllText(txt, "plain\n");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [cs, txt]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var docs = ((OpenFilesModel)w.DataContext!).Documents;
        var csDoc = docs.Single(d => d.FilePath == cs);
        var txtDoc = docs.Single(d => d.FilePath == txt);
        w.Activate(csDoc);
        Settle(w);
        w.Editor.ScrollToLine(400);
        Settle(w);
        int top = w.Editor.TextArea.TextView.VisualLines[0].FirstDocumentLine.LineNumber + 2;
        Assert.True(top > 300);
        w.Activate(txtDoc);
        Settle(w);

        // No turn of the dispatcher from here on: what is laid out now is the first picture.
        w.Activate(csDoc);
        Assert.NotEqual(Shown(w.Editor, top, "Number"), Shown(w.Editor, top, "int"));

        Settle(w);
        w.OpenDiff("HEAD", text.Replace("Number500 = 0", "Number500 = 1"), "working", csDoc.Document, true, cs);
        var diff = w.CurrentDiffView!;
        foreach (var side in new[] { diff.LeftEditor, diff.RightEditor })
            Assert.NotEqual(Shown(side, 500, "Number"), Shown(side, 500, "int"));
        w.CloseDiff();
        w.Close();
    }

    [AvaloniaFact]
    public void AnEditThatChangesTheColoursBelow_DrawsThoseLinesAgain()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string cs = Path.Combine(dir, "a.cs");
        File.WriteAllText(cs, "class A\n{\n    int first;\n    int second;\n}\n");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [cs]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle(w);
        Assert.NotEqual(Shown(w.Editor, 4, "second"), Shown(w.Editor, 4, "int"));
        w.Editor.Document.Insert(0, "/*");
        Eventually(w, () => Equals(Shown(w.Editor, 4, "second"), Shown(w.Editor, 4, "int")));   // all of it a comment now
        w.Editor.Document.Remove(0, 2);
        Eventually(w, () => !Equals(Shown(w.Editor, 4, "second"), Shown(w.Editor, 4, "int")));
        w.Editor.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    // User's question: the contents of a file that has not changed are not read again when it is shown again.
    [AvaloniaFact]
    public void TheContentsOfAFile_AreReadOnceForEachText()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "a.cs"), b = Path.Combine(dir, "b.cs"), md = Path.Combine(dir, "c.md");
        File.WriteAllText(a, "class A { void One() { } }\n");
        File.WriteAllText(b, "class B { void Two() { } }\n");
        File.WriteAllText(md, "# Title\n");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [a, b, md]);
        w.Show();
        Eventually(w, () => w.StartupCompleted);
        var docs = ((OpenFilesModel)w.DataContext!).Documents;
        EditorDocument Doc(string path) => docs.Single(d => d.FilePath == path);
        void ShowDoc(string path, string first)
        {
            w.Activate(Doc(path));
            Eventually(w, () => w.Outline!.Headings.FirstOrDefault()?.Text.EndsWith(first) == true);
        }
        w.Activate(Doc(a));
        w.RunCommand("view.outline");
        ShowDoc(a, "A");
        ShowDoc(b, "B");
        Assert.Equal(2, w.OutlineReads);
        for (int i = 0; i < 2; i++) { ShowDoc(md, "Title"); ShowDoc(a, "A"); ShowDoc(b, "B"); }
        Assert.Equal(2, w.OutlineReads);

        // Known already: listed at once, with no other file's entries in between.
        w.Activate(Doc(a));
        Assert.EndsWith("A", w.Outline!.Headings[0].Text);

        // Several keys are read once, when the typing pauses.
        for (int i = 0; i < 5; i++) w.Editor.Document.Insert(6, "X");
        Assert.Equal(2, w.OutlineReads);
        Eventually(w, () => w.Outline.Headings[0].Text.EndsWith("XXXXXA"));
        Assert.Equal(3, w.OutlineReads);
        w.Editor.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }
}
