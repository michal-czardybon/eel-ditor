using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Html;

namespace EelDitor.App.Tests;

/// <summary>The HTML / Markdown preview drawn by Eel-ditor.</summary>
public class HtmlPreviewTests
{
    private static (Window Window, HtmlPreview Preview, List<string> Opened) Preview(string html, string? baseDirectory = null)
    {
        var preview = new HtmlPreview();
        var window = new Window { Width = 700, Height = 600, Content = preview };
        window.Show();
        var opened = new List<string>();
        preview.LinkActivated += opened.Add;
        preview.Show(html, baseDirectory, EditorPalette.Dark, 14, new FontFamily("Consolas"), PreviewSection.SourceLine);
        Dispatcher.UIThread.RunJobs();
        return (window, preview, opened);
    }

    private static List<SelectableTextBlock> Blocks(Control root) =>
        root.GetVisualDescendants().OfType<SelectableTextBlock>().Where(b => b.Inlines is { Count: > 0 }).ToList();

    private static string Text(SelectableTextBlock b) => b.Inlines!.Text ?? "";

    private static void ScrollEditorTo(MainWindow window, int line)
    {
        var view = window.Editor.TextArea.TextView;
        // The first layout of a wrapped range can change the estimated height above the target.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            window.UpdateLayout();
            window.Editor.SetVerticalOffset(view.GetVisualTopByDocumentLine(line));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            if (view.GetDocumentLineByVisualTop(view.VerticalOffset + 0.01)?.LineNumber == line) break;
        }
    }

    private static void WaitForPreview(MainWindow window, string? expected = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (Blocks(window.Preview!.Content).Any(block => expected is null || Text(block) == expected)) return;
            Thread.Sleep(10);
        }
        Assert.Contains(Blocks(window.Preview!.Content), block => expected is null || Text(block) == expected);
    }

    /// <summary>The text as the layout holds it (independent of how the renderer counts positions).</summary>
    private static string LayoutText(TextLayout layout)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var line in layout.TextLines)
            foreach (var run in line.TextRuns)
                sb.Append(run is ShapedTextRun shaped ? shaped.Text.ToString() : new string('￼', run.Length));
        return sb.ToString();
    }

    private static void Click(Window w, Control target, Point local)
    {
        var p = target.TranslatePoint(local, w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void RendersHeadingsParagraphsListsTablesAndCode()
    {
        var (w, preview, _) = Preview("""
            <!DOCTYPE html><html><head><title>T</title><style>p{color:red}</style><script>alert(1)</script></head>
            <body><h1>Tytuł</h1><p>Zwykły   tekst <b>gruby</b>
            i <i>kursywa</i>.</p>
            <ul><li>jeden<li>dwa</ul>
            <table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>
            <pre>  kod
              wcięty</pre></body></html>
            """);
        var texts = Blocks(preview.Content).Select(Text).ToList();
        Assert.Contains("Tytuł", texts);
        Assert.Contains("Zwykły tekst gruby i kursywa.", texts);
        Assert.Contains("jeden", texts);
        Assert.Contains("dwa", texts);
        Assert.Contains("A", texts);
        Assert.Contains("2", texts);
        Assert.DoesNotContain(texts, t => t.Contains("alert") || t.Contains("color:red") || t == "T");
        var code = preview.Content.GetVisualDescendants().OfType<SelectableTextBlock>().Single(b => b.Text?.Contains("kod") == true);
        Assert.Equal("  kod\n  wcięty", code.Text!.Replace("            ", ""));
        var bullets = preview.Content.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == "•");
        Assert.Equal(2, bullets.Count());
        w.Close();
    }

    [AvaloniaFact]
    public void ClickOnALink_AfterALineBreak_OpensIt_AndAnAnchorScrollsInstead()
    {
        var (w, preview, opened) = Preview("<p>pierwsza linia<br>druga <a href=\"https://example.org/x\">LINK</a> koniec</p><p><a href=\"#cel\">do celu</a></p>"
            + string.Concat(Enumerable.Repeat("<p>wypełnienie</p>", 60)) + "<h2 id=\"cel\" data-source-line=\"63\">Cel</h2>");
        var block = Blocks(preview.Content).First(b => Text(b).Contains("LINK"));
        int start = Text(block).IndexOf("LINK", StringComparison.Ordinal);
        Assert.Equal('L', LayoutText(block.TextLayout)[start]); // the renderer's positions match the layout's
        var rect = block.TextLayout.HitTestTextPosition(start + 1);
        Click(w, block, rect.Center);
        Assert.Equal(["https://example.org/x"], opened);

        // A click on plain text opens nothing.
        Click(w, block, block.TextLayout.HitTestTextPosition(1).Center);
        Assert.Single(opened);

        int? targetLine = null;
        preview.SourceLineRequested += line => targetLine = line;
        var anchorLink = Blocks(preview.Content).First(b => Text(b) == "do celu");
        Click(w, anchorLink, anchorLink.TextLayout.HitTestTextPosition(2).Center);
        Assert.Single(opened);
        Assert.Equal(63, targetLine);
        w.Close();
    }

    [AvaloniaFact]
    public void Images_LocalAreShown_RemoteAreNotFetched()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.png"), Convert.FromBase64String(MarkdownWidgetTests.OnePixelPng));
        var (w, preview, _) = Preview("<p><img src=\"a.png\" alt=\"lokalny\"> <img src=\"https://example.org/b.png\" alt=\"zdalny\"></p>", dir);
        Assert.Single(preview.Content.GetVisualDescendants().OfType<Image>());
        Assert.Contains(preview.Content.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "[zdalny]");
        w.Close();
    }

    internal static (MainWindow W, EditorDocument Doc) Open(string name, string text, string? dir = null)
    {
        dir ??= TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 1200 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    [AvaloniaFact]
    public void RawHtmlEditsMadeWhileHiddenAppearWhenPreviewReopens()
    {
        const string source = "<h1>Community kitchen</h1>\n<p>Wash the jars.</p>\n<p>Chill overnight.</p>";
        var (w, doc) = Open("kitchen.html", source);
        w.RunCommand("view.preview");
        WaitForPreview(w, "Wash the jars.");
        w.RunCommand("view.preview");
        Assert.False(w.PreviewVisible);
        int at = source.IndexOf("<p>Chill", StringComparison.Ordinal);
        doc.Document.Insert(at, "<p>Label each jar.</p>\n");
        w.RunCommand("view.preview");
        WaitForPreview(w, "Label each jar.");
        at = doc.Document.Text.IndexOf("each jar", StringComparison.Ordinal);
        doc.Document.Replace(at, "each jar".Length, "the lids");
        WaitForPreview(w, "Label the lids.");
    }

    [AvaloniaFact]
    public void ALocalMarkdownEditStillHonorsThePreviewSizeLimit()
    {
        string source = "# Field notes\n\n" +
            string.Concat(Enumerable.Range(1, 80).Select(day => $"Weather log {day}\n\n"));
        var (w, doc) = Open("weather.md", source);
        w.Editor.WordWrap = false;
        w.RunCommand("view.preview");
        WaitForPreview(w, "Field notes");
        doc.Document.Insert(source.Length - 2, new string('a', MainWindow.PreviewMaxLength));
        string message = Loc.T("Preview.TooLarge");
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return w.Preview!.Content.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == message);
        }, TimeSpan.FromSeconds(5)));
    }

    [AvaloniaTheory]
    [InlineData(-120)]
    [InlineData(120)]
    public void PreviewSplit_KeepsItsDraggedProportionAndEnforcesBothPaneMinimums(int drag)
    {
        var (w, _) = Open("split.md", "# Preview\n");
        try
        {
            double ordinaryMinimum = w.MinWidth;
            w.RunCommand("view.preview");
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            var area = w.FindControl<Grid>("EditorArea")!;
            var splitter = w.FindControl<GridSplitter>("PreviewSplitter")!;
            var columns = area.ColumnDefinitions;
            double Fraction() => columns[2].ActualWidth / (columns[0].ActualWidth + columns[2].ActualWidth);
            double original = Fraction();
            var point = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), w)!.Value;
            w.MouseDown(point, MouseButton.Left);
            w.MouseMove(point + new Vector(drag, 0), RawInputModifiers.LeftMouseButton);
            w.MouseUp(point + new Vector(drag, 0), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            double fraction = Fraction();
            Assert.True(Math.Abs(fraction - original) > 0.05);

            void Resize(double width)
            {
                w.Width = width;
                w.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
            }
            double oldWidth = area.Bounds.Width;
            Resize(1500);
            Assert.True(area.Bounds.Width > oldWidth);
            Assert.InRange(Math.Abs(Fraction() - fraction), 0, 0.01);
            Resize(w.MinWidth - 100);
            Assert.InRange(columns[0].ActualWidth, 199.9, 201);
            Assert.InRange(columns[2].ActualWidth, 199.9, 201);

            double minimumWithSidebar = w.MinWidth;
            w.RunCommand("view.sidebar");
            Assert.Equal(ordinaryMinimum, w.MinWidth);
            w.RunCommand("view.sidebar");
            Assert.Equal(minimumWithSidebar, w.MinWidth);

            w.RunCommand("view.preview");
            Assert.Equal(ordinaryMinimum, w.MinWidth);
            Resize(1500);
            w.RunCommand("view.preview");
            w.UpdateLayout();
            Assert.InRange(Math.Abs(Fraction() - fraction), 0, 0.01);
        }
        finally { w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("a.html", "<h1>Nagłówek</h1><p>treść</p>", "Nagłówek")]
    [InlineData("a.md", "# Nagłówek\n\ntreść **gruba**\n", "Nagłówek")]
    public void Preview_ShowsHtmlAndMarkdown_AndFollowsTyping(string name, string text, string heading)
    {
        var (w, doc) = Open(name, text);
        Assert.False(w.PreviewVisible);
        w.RunCommand("view.preview");
        Assert.True(w.PreviewVisible);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Blocks(w.Preview!.Content), b => Text(b) == heading);

        // Live edits are shown after the render scheduler's short pause.
        doc.Document.Insert(doc.Document.TextLength, name.EndsWith(".md") ? "\nnowy akapit\n" : "<p>nowy akapit</p>");
        WaitForPreview(w, "nowy akapit");
        // The next change, a moment later, too (the pause after a rendering is twice its time, at least a frame).
        Thread.Sleep(300);
        doc.Document.Insert(doc.Document.TextLength, name.EndsWith(".md") ? "\ndrugi akapit\n" : "<p>drugi akapit</p>");
        WaitForPreview(w, "drugi akapit");

        w.RunCommand("view.preview");
        Assert.False(w.PreviewVisible);
    }

    [AvaloniaFact]
    public void Preview_FollowsTheRightDiffSnapshotAndItsDirectory()
    {
        var (w, _) = Open("active.md", "# Aktywny plik\n");
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.png"), Convert.FromBase64String(MarkdownWidgetTests.OnePixelPng));
        w.RunCommand("view.preview");
        w.OpenDiff("HEAD", "# Wersja przed\n", "working",
            DiffView.ReadOnlyDocument("# Wersja po\n\n![obraz](a.png)\n"), false, Path.Combine(dir, "snapshot.md"));
        WaitForPreview(w, "Wersja po");
        Assert.Contains(Blocks(w.Preview!.Content), b => Text(b) == "Wersja po");
        Assert.DoesNotContain(Blocks(w.Preview.Content), b => Text(b) == "Aktywny plik");
        Assert.Single(w.Preview.Content.GetVisualDescendants().OfType<Image>());

        w.CurrentDiffView!.WordMode = true;
        w.CurrentDiffView.RightEditor.Document.Insert(0, "# Zmieniona\n\n");
        WaitForPreview(w, "Zmieniona");
        Assert.DoesNotContain(Blocks(w.Preview.Content), b => Text(b) == "Wersja przed");
        w.CloseDiff();
        w.UpdatePreviewNow();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Blocks(w.Preview.Content), b => Text(b) == "Aktywny plik");
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_FollowsSourceAndMountsOnlyTheCurrentFragment()
    {
        string source = string.Concat(Enumerable.Range(1, 100).Select(i =>
            i <= 40 ? $"# Sekcja {i}\n\n" : $"Sekcja {i}\n\n"));
        var (w, doc) = Open("long.md", source);
        w.RunCommand("view.preview");
        WaitForPreview(w, "Sekcja 1");
        var preview = w.Preview!;
        int Line(string text) => doc.Document.GetLineByOffset(source.IndexOf(text, StringComparison.Ordinal)).LineNumber;
        Assert.DoesNotContain(Blocks(preview.Content), block => Text(block) == "Sekcja 55");
        Assert.Empty(preview.GetVisualDescendants().OfType<ScrollViewer>());

        int line = Line("Sekcja 55");
        ScrollEditorTo(w, line);
        WaitForPreview(w, "Sekcja 55");
        Assert.Equal(line, preview.RequestedSourceLine);
        var block = Blocks(preview.Content).Single(item => Text(item) == "Sekcja 55");
        double expected = block.TranslatePoint(default, preview.Content)!.Value.Y + preview.Content.Margin.Top;
        Assert.InRange(preview.ViewportOffset, expected - 1, expected + 1);
        Assert.DoesNotContain(Blocks(preview.Content), item => Text(item) == "Sekcja 1");
        double sourceOffset = w.Editor.TextArea.TextView.VerticalOffset;
        var point = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, 80), w)!.Value;
        w.MouseWheel(point, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Editor.TextArea.TextView.VerticalOffset > sourceOffset);
        Assert.True(preview.RequestedSourceLine > line);
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_SkipsBlankMarkdownSeparatorsAtTheTopOfTheEditor()
    {
        string source = string.Concat(Enumerable.Range(1, 100).Select(i => $"Paragraph {i}\n\n"));
        var (w, doc) = Open("paragraphs.md", source);
        w.RunCommand("view.preview");
        WaitForPreview(w, "Paragraph 1");
        int line = doc.Document.GetLineByOffset(source.IndexOf("Paragraph 25\n", StringComparison.Ordinal)).LineNumber;
        ScrollEditorTo(w, line - 1);
        WaitForPreview(w, "Paragraph 25");
        var preview = w.Preview!;
        var block = Blocks(preview.Content).Single(item => Text(item) == "Paragraph 25");
        double expected = block.TranslatePoint(default, preview.Content)!.Value.Y + preview.Content.Margin.Top;
        Assert.Equal(line, preview.RequestedSourceLine);
        Assert.InRange(preview.ViewportOffset, expected - 1, expected + 1);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiffScroll_TracksMatchingLinesAndBothEnds_WithOrWithoutHtmlPreview(bool withPreview)
    {
        var lines = Enumerable.Range(1, 160).Select(i => $"## Sekcja {i}\n\nTreść sekcji {i}.\n\n").ToList();
        string before = string.Concat(lines);
        lines.InsertRange(19, Enumerable.Range(1, 12).Select(i => $"# Wstawiony {i}\n\n"));
        lines.RemoveRange(105, 11);
        string after = string.Concat(lines).TrimEnd();
        var (w, doc) = Open("compare.md", after);
        w.OpenDiff("HEAD", before, "working", doc.Document, true, doc.FilePath);
        if (withPreview) w.RunCommand("view.preview");
        if (withPreview) WaitForPreview(w);
        Settle();
        var view = w.CurrentDiffView!;
        var left = view.LeftEditor;
        var right = view.RightEditor;
        var preview = w.Preview!;

        void Settle()
        {
            w.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        static double End(TextEditor pane)
        {
            var scroll = (ILogicalScrollable)pane.TextArea.TextView;
            return scroll.Extent.Height - scroll.Viewport.Height;
        }
        static int Line(TextEditor pane, int section) =>
            pane.Document.GetLineByOffset(pane.Document.Text.IndexOf($"## Sekcja {section}\n", StringComparison.Ordinal)).LineNumber;
        static void Near(double actual, double expected) => Assert.InRange(actual, expected - 1, expected + 1);
        static double Top(TextEditor pane, int line) => pane.TextArea.TextView.GetVisualTopByDocumentLine(line);
        static double Offset(TextEditor pane) => pane.TextArea.TextView.VerticalOffset;
        void Move(TextEditor pane, double y)
        {
            pane.SetVerticalOffset(y);
            Settle();
        }
        void AtSection(int section)
        {
            Near(Offset(left), Top(left, Line(left, section)));
            Near(Offset(right), Top(right, Line(right, section)));
            if (withPreview) Assert.Equal(Line(right, section), preview.RequestedSourceLine);
        }

        Move(left, Top(left, Line(left, 45)));
        AtSection(45);
        Move(right, Top(right, Line(right, 115)));
        AtSection(115);
        view.SyncScroll = false;
        double independentRight = Offset(right);
        Move(left, Top(left, Line(left, 37)));
        Near(Offset(right), independentRight);
        view.SyncScroll = true;
        Move(left, End(left) + 1000);
        Near(Offset(left), End(left));
        Near(Offset(right), End(right));
        if (withPreview) Assert.True(preview.RequestedSourceLine > 1);
        Move(right, 0);
        Near(Offset(left), 0);
        Near(Offset(right), 0);
        if (withPreview) Assert.Equal(1, preview.RequestedSourceLine);

        view.WordMode = true;
        Settle();
        var words = view.WordsEditor;
        int line = words.Document.GetLineByOffset(view.WordsOffsetOfNewLine(Line(right, 63) - 1)).LineNumber;
        Move(words, Top(words, line));
        if (withPreview) Assert.Equal(Line(right, 63), preview.RequestedSourceLine);
        Move(words, End(words) + 1000);
        Near(Offset(words), End(words));
        foreach (var pane in new[] { left, right, words })
            Assert.False(pane.Options.AllowScrollBelowDocument);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkdownEditor_ScrollsToTheLastLineAndNoFurther(bool withPreview)
    {
        var (w, _) = Open("long.md", string.Join("\n\n", Enumerable.Repeat("Wiersz.", 150)));
        if (withPreview) w.RunCommand("view.preview");
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var tv = w.Editor.TextArea.TextView;
        var scroll = (ILogicalScrollable)tv;
        double bottom = tv.DocumentHeight - scroll.Viewport.Height;
        Assert.True(bottom > 0);
        Assert.Equal(tv.DocumentHeight, scroll.Extent.Height, 2);
        w.Editor.SetVerticalOffset(bottom + scroll.Viewport.Height);
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(tv.VerticalOffset, bottom - 1, bottom + 1);
        if (withPreview) Assert.True(w.Preview!.RequestedSourceLine > 1);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Preview_CanProcessInputDuringControlConstruction()
    {
        var preview = new HtmlPreview();
        var window = new Window { Content = preview };
        window.Show();
        bool first = true;
        var tree = HtmlParser.Parse("<p>First</p><p>Second</p>");
        var render = preview.ShowAsync(tree, null, EditorPalette.Dark, 14, new FontFamily("Consolas"), _ =>
        {
            if (first) Thread.Sleep(20); // Simulate an expensive block and exhaust the first render slice.
            first = false;
            return 1;
        }, () => true, default);

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => Assert.False(render.IsCompleted), DispatcherPriority.Input);
            await render;
            Assert.Equal(2, preview.Content.Children.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Preview_LargePageRendersOffTheInputPath_AndSwitchesToTheNewFile()
    {
        string source = "# Large page\n\n" + string.Concat(Enumerable.Range(1, 520).Select(i =>
            $"Paragraph {i} with **formatted text** and enough content to require background preparation.\n\n"))
            + "| First | Second |\n|---|---|\n"
            + string.Concat(Enumerable.Range(1, 180).Select(i => $"| Row {i} | Value {i} |\n"))
            + "| Empty |   |\n\n## End of large page\n";
        var (w, doc) = Open("large.md", source);
        w.RunCommand("view.preview");
        Assert.Empty(Blocks(w.Preview!.Content)); // toggling returns before parsing and building the page
        WaitForPreview(w, "Large page");
        Assert.DoesNotContain(Blocks(w.Preview.Content), b => Text(b) == "End of large page");
        int tableLine = doc.Document.GetLineByOffset(source.IndexOf("| Row 145 |", StringComparison.Ordinal)).LineNumber;
        ScrollEditorTo(w, tableLine);
        var tableView = w.Editor.TextArea.TextView;
        Assert.Equal(tableLine, tableView.GetDocumentLineByVisualTop(tableView.VerticalOffset + 0.01)?.LineNumber);
        WaitForPreview(w, "Value 145");

        // Queue a fresh large render, then switch documents before its result can be delivered.
        doc.Document.Insert(0, "# Obsolete snapshot\n\n");
        w.UpdatePreviewNow();
        string next = Path.Combine(doc.DirectoryPath!, "next.md");
        File.WriteAllText(next, "# New file\n");
        await w.OpenFileAsync(next);
        Assert.DoesNotContain(Blocks(w.Preview.Content), b => Text(b) == "Value 145");
        WaitForPreview(w, "New file");
        Assert.DoesNotContain(Blocks(w.Preview.Content), b => Text(b) == "Obsolete snapshot" || Text(b) == "Value 145");
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_FollowsTheExactLineInsideAFence_AndUpdatesItInPlace()
    {
        const string open = "```text\n";
        string source = open + string.Concat(Enumerable.Range(1, 90).Select(i => $"Code line {i}\n\n")) + "```\n";
        var (w, doc) = Open("fence.md", source);
        int sourceLine = doc.Document.GetLineByOffset(source.IndexOf("Code line 45\n", StringComparison.Ordinal)).LineNumber;
        ScrollEditorTo(w, sourceLine);
        w.RunCommand("view.preview");
        var preview = w.Preview!;
        SelectableTextBlock Code() => preview.Content.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Single(block => block.Text?.Contains("Code line 46", StringComparison.Ordinal) == true);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var code = Code();
        Assert.Equal(sourceLine, preview.RequestedSourceLine);
        double expected = code.TranslatePoint(default, preview.Content)!.Value.Y + preview.Content.Margin.Top
            + code.TextLayout.TextLines.Take(sourceLine - 2).Sum(line => line.Height);
        Assert.InRange(preview.ViewportOffset, expected - 1, expected + 1);

        var model = w.MarkdownViewForTests!.Model;
        int offset = doc.Document.GetLineByNumber(sourceLine).Offset;
        doc.Document.Insert(offset, "Updated ");
        Assert.Same(model, w.MarkdownViewForTests.Model);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Assert.Contains("Updated Code line 45", Code().Text!);
        Assert.Same(code, Code());
        ScrollEditorTo(w, sourceLine + 1);
        Assert.Equal(sourceLine + 1, preview.RequestedSourceLine);

        w.RunCommand("view.preview");
        doc.Document.Insert(offset, "Again ");
        Assert.Same(model, w.MarkdownViewForTests.Model);
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_EditingOneSectionDoesNotDetachTheNextVisibleSection()
    {
        string source = string.Concat(Enumerable.Range(1, 65).Select(i => $"Paragraph {i}\n\n"));
        var (w, doc) = Open("sections.md", source);
        w.Height = 1050;
        w.RunCommand("view.preview");
        WaitForPreview(w, "Paragraph 25");
        var preview = w.Preview!;
        var following = Blocks(preview.Content).Single(block => Text(block) == "Paragraph 25");
        int detachments = 0;
        following.DetachedFromVisualTree += (_, _) => detachments++;

        doc.Document.Replace(0, "Paragraph 1".Length, "Updated paragraph");
        WaitForPreview(w, "Updated paragraph");
        Assert.Equal(0, detachments);
        Assert.Same(following, Blocks(preview.Content).Single(block => Text(block) == "Paragraph 25"));
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_LargeTableKeepsUnchangedSectionsWhenTheEditorScrolls()
    {
        const string header = "| Name | Definition |\n|---|---|\n";
        var source = header + string.Concat(Enumerable.Range(1, 130).Select(i => $"| Entry {i} | Definition {i} |\n"));
        var (w, doc) = Open("table.md", source);
        w.RunCommand("view.preview");
        WaitForPreview(w, "Definition 1");
        var preview = w.Preview!;
        Assert.DoesNotContain(Blocks(preview.Content), block => Text(block) == "Definition 130");

        int later = doc.Document.GetLineByOffset(source.IndexOf("| Entry 105 |", StringComparison.Ordinal)).LineNumber;
        ScrollEditorTo(w, later);
        WaitForPreview(w, "Definition 105");
        Border SectionFor(string text) => preview.Content.Children.OfType<Border>()
            .Single(section => Blocks(section).Any(block => Text(block) == text));
        var unchanged = SectionFor("Definition 105");
        var unchangedContent = Assert.IsType<StackPanel>(unchanged.Child);
        ScrollEditorTo(w, 1);
        WaitForPreview(w, "Definition 1");

        int start = doc.Document.Text.IndexOf("Definition 1", StringComparison.Ordinal);
        var changed = Assert.IsType<Border>(preview.Content.Children.First());
        var previousContent = changed.Child;
        doc.Document.Replace(start, "Definition 1".Length, "Updated definition");
        Assert.Same(previousContent, changed.Child);
        Assert.Contains(Blocks(preview.Content), block => Text(block) == "Definition 1");
        WaitForPreview(w, "Updated definition");
        Assert.Same(changed, preview.Content.Children.First());
        Assert.NotSame(previousContent, changed.Child);

        doc.Document.Replace(start, "Updated definition".Length, "**Styled definition**");
        w.UpdatePreviewNow();
        Assert.Same(changed, preview.Content.Children.First());
        Assert.NotNull(changed.Child);
        WaitForPreview(w, "Styled definition");
        Assert.Same(changed, preview.Content.Children.First());

        ScrollEditorTo(w, later);
        WaitForPreview(w, "Definition 105");
        Assert.Same(unchanged, SectionFor("Definition 105"));
        Assert.Same(unchangedContent, unchanged.Child);
        doc.Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    [AvaloniaFact]
    public void Preview_ClosesWithItsCross()
    {
        var (w, _) = Open("a.md", "# A\n");
        w.RunCommand("view.preview");
        Assert.True(w.PreviewVisible);
        w.Preview!.CloseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.False(w.PreviewVisible);
    }

    [AvaloniaTheory]
    [InlineData("a.md", "# Tytuł\n\ntekst **gruby**\n", "<h1>Tytuł</h1>")]
    [InlineData("a.txt", "zwykły <tekst>\n", "zwykły &lt;tekst&gt;")]
    [InlineData("a.html", "<html><head><title>T</title></head><body><p>akapit</p></body></html>", "<p>akapit</p>")]
    public void PrintPage_OpensThePrintDialog_AndKeepsTheContent(string name, string text, string expected)
    {
        var (_, doc) = Open(name, text);
        string page = MainWindow.PrintHtml(doc);
        Assert.Contains(expected, page);
        Assert.Contains(EelDitor.Markdown.MarkdownHtml.PrintScript, page);
        Assert.True(page.IndexOf(EelDitor.Markdown.MarkdownHtml.PrintScript, StringComparison.Ordinal) < page.LastIndexOf("</body>", StringComparison.Ordinal));
        Assert.Contains("<base href=\"file:///", page); // relative images and links resolve to the file's folder
        if (!name.EndsWith(".html")) Assert.Contains("script-src 'unsafe-inline'", page);
        Assert.DoesNotContain("window.print", MainWindow.ExportHtml(doc)); // the export stays without scripts
    }

    [AvaloniaFact]
    public void Preview_OfPlainText_SaysItIsNotAvailable()
    {
        var (w, _) = Open("a.txt", "<b>nie HTML</b>");
        w.RunCommand("view.preview");
        Dispatcher.UIThread.RunJobs();
        var texts = w.Preview!.Content.Children.OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Equal([Loc.T("Preview.NotAvailable")], texts);
    }
}
