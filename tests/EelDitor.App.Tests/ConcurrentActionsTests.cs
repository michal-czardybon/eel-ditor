using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Search;

namespace EelDitor.App.Tests;

/// <summary>What the user does while something else is still going on: a save, a read, a comparison over the editor.</summary>
public class ConcurrentActionsTests
{
    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static (MainWindow W, EditorDocument Doc, string Dir) Open(string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "d.txt");
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WindowWidth = 900 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path), dir);
    }

    [AvaloniaFact]
    public void TextTypedWhileTheFileIsWritten_StaysUnsaved()
    {
        var (w, doc, _) = Open("start\n");
        doc.Document.Insert(doc.Document.TextLength, "saved line\n");
        w.RunCommand("file.save");
        doc.Document.Insert(doc.Document.TextLength, "typed during the save\n"); // before the write has finished
        Pump(1000);

        string disk = File.ReadAllText(doc.FilePath!);
        Assert.Contains("saved line", disk);
        Assert.DoesNotContain("typed during", disk);
        Assert.True(doc.IsDirty); // closing asks to save it

        // Undoing the typing brings back what the file holds: unmodified again.
        doc.Document.UndoStack.Undo();
        Pump(800);
        Assert.False(doc.IsDirty);
        w.Close();
    }

    [AvaloniaFact]
    public void TextTypedWhileTheFileIsReloaded_IsKept()
    {
        var (w, doc, _) = Open("old\n");
        File.WriteAllText(doc.FilePath!, "changed by another program\n");
        w.RunCommand("file.reload");
        doc.Document.Insert(0, "typed "); // while the file is being read
        Pump(800);

        Assert.Equal("typed old\n", doc.Document.Text);
        Assert.Equal(DiskState.ChangedOnDisk, doc.DiskState); // the bar offers to reload or compare
        w.Close();
    }

    [AvaloniaFact]
    public void AFileOpenedTwiceWhileItIsRead_IsOneDocument()
    {
        var (w, _, dir) = Open("x");
        string big = Path.Combine(dir, "big.txt");
        File.WriteAllText(big, string.Concat(Enumerable.Repeat("line of text\n", 200_000)));
        var first = w.OpenFileAsync(big);
        var second = w.OpenFileAsync(big);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!(first.IsCompleted && second.IsCompleted) && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }

        Assert.Single(((OpenFilesModel)w.DataContext!).Documents, d => d.FilePath == big);
        Assert.Same(first.Result, second.Result);
        Assert.Same(first.Result, ((OpenFilesModel)w.DataContext!).Active);
        w.Close();
    }

    [AvaloniaFact]
    public void TwoLargeFilesRead_LoadingIsShownUntilTheLastOneIsRead()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string smaller = Path.Combine(dir, "smaller.txt"), larger = Path.Combine(dir, "larger.txt");
        File.WriteAllText(smaller, string.Concat(Enumerable.Repeat("line of text\n", 160_000)));   // 2 MB
        File.WriteAllText(larger, string.Concat(Enumerable.Repeat("line of text\n", 2_500_000))); // 30 MB
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { LargeFileThresholdMb = 1 }, []);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }

        var second = w.OpenFileAsync(larger, activate: false);
        var first = w.OpenFileAsync(smaller, activate: false);
        bool sawOneRead = false;
        until = DateTime.UtcNow.AddSeconds(60);
        while (!second.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            if (first.IsCompleted && !second.IsCompleted)
            {
                sawOneRead = true;
                Assert.True(w.LoadingText.IsVisible); // the larger one is still being read
            }
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(sawOneRead);
        Assert.False(w.LoadingText.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void ASearchStillRunning_AddsToItsOwnResults_NotToTheNewSearchs()
    {
        static SearchHit Hit(string file, int line) => new(file, 0, 1, line, 1, "x", 0, 1);
        var panel = new ResultsPanel();
        var old = panel.Begin("old search");
        panel.AddHits(old, [Hit("a.txt", 1)]);
        var shown = panel.Begin("new search");
        panel.AddHits(shown, [Hit("a.txt", 5)]);
        // The old search's last hits and its end arrive after the new one has begun.
        panel.AddHits(old, [Hit("a.txt", 2), Hit("b.txt", 3)]);
        panel.Finish(old, "old: done");
        panel.AddHits(shown, [Hit("b.txt", 7)]);

        Assert.Equal(["a.txt", "1", "2", "b.txt", "3"], old.Rows.Select(r => r.FileHeader ?? r.Hit!.Line.ToString()));
        Assert.Equal(["a.txt", "5", "b.txt", "7"], shown.Rows.Select(r => r.FileHeader ?? r.Hit!.Line.ToString()));
        Assert.Equal(Loc.T("Results.Summary", 2, 2), panel.SummaryText);
    }

    [AvaloniaFact]
    public void WhileFilesAreAddedTogether_AClosedOrShownFileIsUpdatedInTheListAtOnce()
    {
        string dir = TestDirs.New();
        EditorDocument Doc(string name) => new(new TextDocument(""), Path.Combine(dir, name));
        var model = new OpenFilesModel();
        var shown = Doc("shown.txt");
        model.Add(shown);
        var restored = Doc("restored.txt");
        var opened = Doc("opened.txt");
        using (model.DeferRebuild())
        {
            model.Add(restored);
            Assert.DoesNotContain(restored, model.VisualOrder()); // added together, at the end

            model.Remove(shown); // closed meanwhile: gone from the list, not left to be clicked
            Assert.DoesNotContain(shown, model.VisualOrder());

            model.Add(opened);
            model.Active = opened; // opened by the user meanwhile: in the list as it is shown
            Assert.Contains(opened, model.VisualOrder());
        }
        Assert.Equal(2, model.VisualOrder().Count());
    }

    [AvaloniaFact]
    public void AComparisonOfAnotherFile_LeavesTheHiddenDocumentAlone()
    {
        var (w, doc, dir) = Open("alpha   \nbeta   \n");
        // As a file of a commit from the git log: a read-only comparison of another file, with no document under it.
        w.SetActiveDocumentAside();
        w.OpenDiff("abc: other.txt", "old\n", "def: commit", new TextDocument("new\n"), false, Path.Combine(dir, "other.txt"));
        Pump(100);
        Assert.Null(((OpenFilesModel)w.DataContext!).Active);

        foreach (var id in new[] { "edit.trimTrailing", "edit.upper", "edit.duplicate", "edit.eolLf", "wrap.reflow", "wrap.joinLines",
                     "csv.repair", "md.bold", "file.reload", "view.hex" })
            Assert.False(w.CommandCanExecute(id), id);
        Assert.True(w.CommandCanExecute("edit.copy"));
        Assert.True(w.CommandCanExecute("diff.close"));
        Assert.Equal("alpha   \nbeta   \n", doc.Document.Text);

        // Comparing the active document itself: its file commands work.
        w.CloseDiff();
        Assert.Same(doc, ((OpenFilesModel)w.DataContext!).Active); // back when the comparison ends
        w.OpenDiff("HEAD", "alpha\n", "working", doc.Document, true, doc.FilePath);
        Pump(100);
        Assert.True(w.CommandCanExecute("file.reload"));
        Assert.False(w.CommandCanExecute("edit.trimTrailing")); // it would act at the hidden editor's caret
        w.Close();
    }

    // ---------------------------------------------------------------- documents closed meanwhile

    private static (MainWindow W, EditorDocument A, EditorDocument B) OpenTwo()
    {
        var (w, a, dir) = Open("alpha text\n");
        string bPath = Path.Combine(dir, "b.txt");
        File.WriteAllText(bPath, "beta text\n");
        var opening = w.OpenFileAsync(bPath);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!opening.IsCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        return (w, a, opening.Result ?? throw new InvalidOperationException());
    }

    private static List<EditorDocument> Docs(MainWindow w) => [.. ((OpenFilesModel)w.DataContext!).Documents];

    [AvaloniaFact]
    public async Task AResultOfAFileClosedSince_OpensTheFileAgain()
    {
        var (w, _, b) = OpenTwo();
        var hit = new SearchHit(b.FilePath, 0, 4, 1, 1, "beta text", 0, 4) { DocumentKey = b };
        w.RunCommand("file.close"); // b, the active one
        Assert.True(b.IsClosed);

        await w.GoToHitAsync(hit);
        var active = ((OpenFilesModel)w.DataContext!).Active!;
        Assert.NotSame(b, active); // not the closed document: its edits would be in no list and no backup
        Assert.Equal(b.FilePath, active.FilePath);
        Assert.Contains(active, Docs(w));
        Assert.Equal("beta", w.Editor.SelectedText);
        w.Close();
    }

    [AvaloniaFact]
    public void AComparisonAskedForAFileClosedWhileItWasRead_IsNotShown()
    {
        var (w, a, b) = OpenTwo();
        File.WriteAllText(b.FilePath!, "beta changed\n");
        var compare = w.CompareWithDiskAsync(b);
        w.RunCommand("file.close"); // closed before the file has been read
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!(compare.IsCompleted && b.IsClosed) && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();

        Assert.Null(w.CurrentDiffView);
        Assert.Same(a, ((OpenFilesModel)w.DataContext!).Active);
        w.Close();
    }

    [AvaloniaFact]
    public void ClosingTheOtherFileOfAComparison_EndsTheComparison()
    {
        var (w, a, b) = OpenTwo();
        // "Compare with an open file": a on the left, editable, b (active) on the right.
        w.OpenDiff(a.FilePath!, a.Document, true, b.FilePath!, b.Document, true, b.FilePath);
        Pump(100);
        w.RunCommand("file.closeOthers");
        Pump(100);
        Assert.True(a.IsClosed);
        Assert.Null(w.CurrentDiffView); // its left side was a closed document, edited into nothing
        w.Close();
    }

    [AvaloniaFact]
    public void SavingAsAFileOpenInAnotherDocument_IsRefused()
    {
        var (w, a, b) = OpenTwo();
        a.Document.Insert(0, "changed ");
        var save = w.SaveToAsync(a, b.FilePath!);
        Pump(200);
        var dialog = Assert.Single(w.OwnedWindows); // "A file with that name is already open."
        dialog.Close();
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!save.IsCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }

        Assert.False(save.Result);
        Assert.Equal("beta text\n", File.ReadAllText(b.FilePath!));
        Assert.Single(Docs(w), d => d.FilePath == b.FilePath);
        Assert.NotEqual(b.FilePath, a.FilePath);
        w.Close();
    }

    [AvaloniaFact]
    public void AComparisonOfAHiddenConfidentialDocument_IsCoveredToo()
    {
        var (w, doc, _) = Open("secret text\n");
        w.SetConfidential(doc, true);
        w.OpenDiff("HEAD", "public text\n", "working", doc.Document, true, doc.FilePath);
        Pump(100);
        w.HideConfidential();
        Pump(100);

        var host = w.EditorHost.Children;
        Assert.True(w.ConfidentialCover.IsVisible);
        Assert.True(host.IndexOf(w.CurrentDiffView!) < host.IndexOf(w.ConfidentialCover)); // under the cover, not over it
        Assert.False(w.DiffLineHost.IsVisible); // the panel with the current line of each side shows text too
        Assert.False(w.CurrentDiffView!.IsHitTestVisible);

        w.RevealConfidential(doc);
        Assert.True(w.DiffLineHost.IsVisible);
        w.Close();
    }
}
