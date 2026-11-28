using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>Follow-ups to the review of the table and search fixes (docs/BUG_REVIEW.md).</summary>
public class SearchScopeAndGridSelectionTests
{
    private static (MainWindow W, EditorDocument Doc) Open(string source, bool wrap)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "t.md");
        File.WriteAllText(path, source);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = wrap, WindowWidth = 900 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    [AvaloniaFact]
    public void ChoosingSelectionByHand_SearchesTheEditorsSelection()
    {
        // "Look in: Selection" chosen in the bar found nothing: only a multi-line selection present when the bar
        // opened became the scope.
        const string source = "# Orchard\nripe outside\nripe north\nripe south\nripe outside";
        var (w, _) = Open(source, wrap: false);
        w.RunCommand("search.replace");
        Dispatcher.UIThread.RunJobs();
        var bar = w.FindBarControl!;
        bar.FindText = "ripe";
        int start = source.IndexOf("ripe north", StringComparison.Ordinal);
        int end = source.IndexOf("ripe south", StringComparison.Ordinal) + "ripe south".Length;
        w.Editor.Select(start, end - start);
        bar.Scope = SearchScope.Selection;
        Dispatcher.UIThread.RunJobs();

        Assert.True(bar.HandleKey(new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Alt })); // Find All
        var results = Assert.Single(w.GetVisualDescendants().OfType<ResultsPanel>());
        Assert.Equal([3, 4], results.Current!.Rows.Where(r => r.Hit is not null).Select(r => r.Hit!.Line));
    }

    [AvaloniaFact]
    public void ShiftArrow_OnATableRowWithoutCells_DoesNotThrow()
    {
        // A lone "|" is a table row without cells; Shift+Left/Right there threw from Math.Clamp(…, 0, -1).
        var (w, doc) = Open("| A | B |\n| --- | --- |\n| 1 | 2 |\n|\n", wrap: true);
        w.UpdateLayout();
        var line = doc.Document.GetLineByNumber(4);
        w.Editor.CaretOffset = line.Offset;
        w.Editor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        w.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("| A | B |\n| --- | --- |\n| 1 | 2 |\n|\n", doc.Document.Text);
    }
}
