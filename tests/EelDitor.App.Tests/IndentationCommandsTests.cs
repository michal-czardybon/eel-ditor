using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>Converting indentation, and comment signs by the language shown (user's report).</summary>
public class IndentationCommandsTests
{
    private sealed class Answers : IDisposable
    {
        private readonly Queue<string> _buttons;
        public List<string> Messages { get; } = [];

        public Answers(params string[] buttons)
        {
            _buttons = new Queue<string>(buttons);
            Dialogs.DialogOpened += Opened;
        }

        private void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            Messages.Add(string.Join("\n", dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text)));
            string wanted = _buttons.Count > 0 ? _buttons.Dequeue() : "";
            var button = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == wanted);
            if (button is null) dialog.Close();
            else button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        public void Dispose() => Dialogs.DialogOpened -= Opened;
    }

    private static void Settle() { for (int i = 0; i < 20; i++) Dispatcher.UIThread.RunJobs(); }

    private static (MainWindow W, EditorDocument Doc) Open(string name, string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    // Two spaces a level, a tab four wide: only the second level became a tab, and only in the caret's line.
    [AvaloniaFact]
    public void ToTabs_ConvertsTheWholeDocument_ByItsOwnUnit()
    {
        const string text = "a\n  b\n    c\n  d\n";
        var (w, doc) = Open("a.cs", text);
        w.Editor.CaretOffset = text.IndexOf('c');
        using (var none = new Answers())
        {
            w.RunCommand("edit.indentToTabs");
            Settle();
            Assert.Empty(none.Messages);
        }
        Assert.Equal("a\n\tb\n\t\tc\n\td\n", doc.Document.Text);
        Assert.Equal('c', doc.Document.GetCharAt(w.Editor.CaretOffset));
        w.RunCommand("edit.indentToSpaces");
        Settle();
        Assert.Equal("a\n    b\n        c\n    d\n", doc.Document.Text);
        w.RunCommand("edit.undo");
        w.RunCommand("edit.undo");
        Assert.Equal(text, doc.Document.Text);

        // Only the selected lines, by the unit of the whole file.
        w.Editor.Select(text.IndexOf("    c", StringComparison.Ordinal), 5);
        w.RunCommand("edit.indentToTabs");
        Settle();
        Assert.Equal("a\n  b\n\t\tc\n  d\n", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ToTabs_OfUnevenIndentation_Asks()
    {
        const string text = "a\n  b\nc\n  d\ne\n    f\ng\n    h\ni\n  j\n";
        var (w, doc) = Open("a.cs", text);
        using (var cancel = new Answers(Loc.T("Button.Cancel")))
        {
            w.RunCommand("edit.indentToTabs");
            Settle();
            Assert.Contains("2 (3×), 4 (2×)", cancel.Messages.Single());
        }
        Assert.Equal(text, doc.Document.Text);
        using (new Answers("2"))
        {
            w.RunCommand("edit.indentToTabs");
            Settle();
        }
        Assert.Equal("a\n\tb\nc\n\td\ne\n\t\tf\ng\n\t\th\ni\n\tj\n", doc.Document.Text);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("a.cs")]
    [InlineData("a.md")]
    public void ToTabs_OfALongFile_IsQuick(string name)
    {
        var (w, doc) = Open(name, string.Concat(Enumerable.Repeat("a\n  b\n    c\n", 20000)));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        w.RunCommand("edit.indentToTabs");
        Settle();
        Assert.StartsWith("a\n\tb\n\t\tc\n", doc.Document.Text);
        Assert.EndsWith("a\n\tb\n\t\tc\n", doc.Document.Text);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
        Console.WriteLine($"TIMING {name} {watch.ElapsedMilliseconds} ms");
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("a.cs", null, "// x")]
    [InlineData("a.py", null, "# x")]
    [InlineData("a.json", null, "// x")]
    [InlineData("a.txt", "csharp", "// x")]
    [InlineData("a.txt", "sql", "-- x")]
    [InlineData("a.cs", "python", "# x")]
    [InlineData("a.txt", "markdown", "<!-- x -->")]
    public void Comments_AreThoseOfTheLanguageShown(string name, string? shownAs, string expected)
    {
        var (w, doc) = Open(name, "x");
        doc.SyntaxOverride = shownAs;
        w.RunCommand("edit.comment");
        Assert.Equal(expected, doc.Document.Text);
        w.RunCommand("edit.comment");
        Assert.Equal("x", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TheRepositoryCommands_AreASectionOfTheFileMenu()
    {
        var (w, _) = Open("a.txt", "x");
        var file = w.GetVisualDescendants().OfType<Menu>().First().Items.OfType<MenuItem>().First();
        var items = file.Items.Select(i => (i as MenuItem)?.Header?.ToString()?.Replace("_", "")).ToList();
        int clone = items.IndexOf(Loc.T("Menu.File.Clone"));
        Assert.Equal([null, Loc.T("Menu.File.Clone"), Loc.T("Menu.File.Checkout"), Loc.T("Menu.File.Init"), null], items.GetRange(clone - 1, 5));
        w.Close();
    }
}
