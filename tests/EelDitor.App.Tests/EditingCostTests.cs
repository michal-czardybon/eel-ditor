using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>What typing, scrolling and switching files do not do again, and that what is shown is still right.</summary>
public class EditingCostTests
{
    private static async Task Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Frame(); await Task.Delay(5); }
        Assert.True(done(), what);
    }

    private static void Frame()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static async Task<(MainWindow Window, OpenFilesModel Files)> Open(bool wrap, params (string Name, string Text)[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        var paths = files.Select(f => Path.Combine(dir, f.Name)).ToArray();
        for (int i = 0; i < files.Length; i++) File.WriteAllText(paths[i], files[i].Text);
        var w = new MainWindow(new AppSettings { WordWrap = wrap }, paths) { Width = 1000, Height = 700 };
        w.Show();
        await Until(() => w.StartupCompleted, "started");
        var model = (OpenFilesModel)w.DataContext!;
        w.Activate(model.FindByPath(paths[0])!);
        Frame();
        return (w, model);
    }

    /// <summary>Everything that decides how the lines in view look.</summary>
    private static string Look(TextView view)
    {
        view.EnsureVisualLines();
        var text = new StringBuilder();
        foreach (var line in view.VisualLines)
        {
            text.Append($"{line.FirstDocumentLine.LineNumber} h{line.Height:0.0} c{line.VisualLength}:");
            foreach (var e in line.Elements)
            {
                var p = e.TextRunProperties;
                text.Append($" {e.GetType().Name}/{e.DocumentLength}/{e.VisualLength}/{p.FontRenderingEmSize:0.0}/{p.Typeface.Weight}/{p.Typeface.Style}/{p.ForegroundBrush}/{e.BackgroundBrush}");
                if (e is TableRowElement row) text.Append($" [{string.Join('|', row.Lines.Select(l => l.Text))}]");
            }
            text.AppendLine();
        }
        return text.ToString();
    }

    private static readonly string[] Pieces =
    [
        "a", "x", " ", "**", "`", "\n", "\n\n", "\n```\n", "\n$$\n", "<!--", "-->", "# ", "| a | b |\n|---|---|\n| 1 | long text here |\n", "| q | w |\n", "- [ ] t", "\n---\n",
        "\n===\n", "&amp;", "[a](b)", "==h==", "|",
    ];

    [AvaloniaTheory]
    [InlineData(true, 1), InlineData(true, 2), InlineData(true, 3), InlineData(false, 4), InlineData(false, 5)]
    public async Task LinesDrawnAgainAfterAChange_LookAsWhenAllAreDrawnAgain(bool wrap, int seed)
    {
        string start = "# Title\n\nSome **bold** text\nof two lines\n\n| Name | Value |\n|---|---|\n| one | 1 |\n| two | 22 |\n\n- [ ] task\n- [x] done\n\n"
            + "```cs\nint a;\n\nint b;\n```\n\nParagraph `code` &copy;\n\n<!-- a\n\nb -->\n\n| z | y |\n|---|---|\n| k | l |\n\nlast\n";
        var (w, _) = await Open(wrap, ("a.md", start));
        var (doc, view) = (w.Editor.Document, w.Editor.TextArea.TextView);
        var random = new Random(seed);
        for (int step = 0; step < 120; step++)
        {
            if (doc.TextLength > 3000 || doc.TextLength == 0) doc.Text = start;
            bool grouped = random.Next(5) == 0;
            if (grouped) doc.BeginUpdate();
            for (int k = grouped ? random.Next(1, 4) : 1; k > 0; k--)
            {
                int at = random.Next(doc.TextLength + 1), removed = random.Next(3) == 0 ? Math.Min(random.Next(1, 30), doc.TextLength - at) : 0;
                doc.Replace(at, removed, random.Next(4) == 0 ? "" : Pieces[random.Next(Pieces.Length)]);
            }
            if (grouped) doc.EndUpdate();
            Frame();
            string partly = Look(view);
            view.Redraw();
            Frame();
            string whole = Look(view);
            Assert.True(partly == whole, $"step {step}\n{doc.Text}\n--- after the change\n{partly}\n--- all drawn again\n{whole}");
        }
        w.Close();
    }

    [AvaloniaFact]
    public async Task ALetter_LaysOutOnlyItsLine()
    {
        var (w, _) = await Open(true, ("a.md", string.Concat(Enumerable.Range(0, 60).Select(i => $"Paragraph {i} with **bold**\n\n")) ));
        var view = w.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        var (first, third) = (view.GetVisualLine(1), view.GetVisualLine(3));
        w.Editor.Document.Insert(2, "**x**");
        Frame();
        view.EnsureVisualLines();
        Assert.NotSame(first, view.GetVisualLine(1));
        Assert.Same(third, view.GetVisualLine(3));
        w.Close();
    }

    [AvaloniaFact]
    public async Task ALetterInALongText_DoesNotCopyTheText()
    {
        var (w, _) = await Open(false, ("a.txt", string.Concat(Enumerable.Range(0, 60_000).Select(i => $"line {i} of a long text file\n"))));
        w.Editor.CaretOffset = 5;
        for (int i = 0; i < 5; i++) { w.Editor.TextArea.PerformTextInput("a"); Frame(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) w.Editor.TextArea.PerformTextInput("a");
        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 10;
        Assert.True(each < 1_000_000, $"{each:N0} bytes for a letter in a text of {w.Editor.Document.TextLength:N0} characters");
        w.Close();
    }

    [AvaloniaFact]
    public async Task AFileShownAgain_IsNotReadAgain()
    {
        var (w, files) = await Open(true, ("a.csv", "a,b\n1,2\n3,4\n"), ("b.md", "# b\n\ntext\n"));
        var (csv, md) = (files.Active!, files.Documents.First(d => d.IsMarkdown));
        var model = w.MarkdownViewForTests!.Model;
        w.Activate(md);
        Frame();
        w.Activate(csv);
        Assert.Same(model, w.MarkdownViewForTests!.Model);

        w.Activate(md);
        csv.Document.Insert(4, "5,6,7\n");
        w.Activate(csv);
        Assert.Equal(4, w.MarkdownViewForTests!.Model.Tables[0].Rows.Count);
        w.Close();
    }

    [AvaloniaFact]
    public async Task LineNumbers_AreOursInEveryEditor_AlsoTurnedOnAgain()
    {
        var (w, _) = await Open(false, ("a.cs", "class A { }\n// b\n"));
        static void Ours(TextEditor editor) => Assert.IsType<LineNumbers>(Assert.Single(editor.TextArea.LeftMargins.OfType<LineNumberMargin>()));
        Ours(w.Editor);
        w.Editor.ShowLineNumbers = false;
        Assert.Empty(w.Editor.TextArea.LeftMargins.OfType<LineNumberMargin>());
        w.Editor.ShowLineNumbers = true;
        Ours(w.Editor);
        Assert.Equal(w.Editor.LineNumbersForeground, w.Editor.TextArea.LeftMargins.OfType<LineNumberMargin>().Single().GetValue(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty));

        w.Editor.Document.Insert(0, "x");
        w.RunCommand("diff.disk");
        await Until(() => w.GetVisualDescendants().OfType<DiffView>().Any(), "compared");
        foreach (var editor in w.GetVisualDescendants().OfType<DiffView>().Single().GetVisualDescendants().OfType<TextEditor>()) if (editor.ShowLineNumbers) Ours(editor);
        w.Editor.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }
}
