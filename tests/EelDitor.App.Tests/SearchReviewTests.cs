using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Search;

namespace EelDitor.App.Tests;

/// <summary>Bugs found in the review of Find and Replace (2026-12-25): the bar, the window for files, the results.</summary>
public class SearchReviewTests
{
    private static MainWindow Open(params string[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), files);
        w.Show();
        Until(() => w.StartupCompleted);
        return w;
    }

    private static OpenFilesModel Files(MainWindow w) => (OpenFilesModel)w.DataContext!;

    private static EditorDocument New(MainWindow w, string text)
    {
        w.NewDocument();
        var doc = Files(w).Documents.Last();
        w.Activate(doc);
        doc.Document.Text = text;
        doc.Document.UndoStack.ClearAll();
        w.Editor.CaretOffset = 0;
        return doc;
    }

    private static string Folder(params (string Name, string Text)[] files)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(dir, name), text);
        return dir;
    }

    private static void Until(Func<bool> done, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.True(done(), "timed out");
    }

    private static void Settle(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static void Press(Window w, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, PhysicalKey.None, null);
        w.KeyRelease(key, mods, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static FindBar Bar(MainWindow w, string find, bool replace = false)
    {
        w.RunCommand(replace ? "search.replace" : "search.find");
        Dispatcher.UIThread.RunJobs();
        w.FindBarControl!.FindText = find;
        Dispatcher.UIThread.RunJobs();
        return w.FindBarControl!;
    }

    private static void Alt(FindBar bar, Key key)
    {
        Assert.True(bar.HandleKey(new KeyEventArgs { Key = key, KeyModifiers = KeyModifiers.Alt }));
        Dispatcher.UIThread.RunJobs();
    }

    private static FindWindow FilesWindow(MainWindow w, string find, string replace = "", FilesScope scope = FilesScope.Folder, string? dir = null)
    {
        w.RunCommand("search.findInFiles");
        Dispatcher.UIThread.RunJobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        dlg.FindText = find;
        dlg.GetVisualDescendants().OfType<AutoCompleteBox>().Last().Text = replace;
        dlg.Scope = scope;
        if (dir is not null) dlg.Directory = dir;
        return dlg;
    }

    private static void Click(Window w, string key)
    {
        w.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == Loc.T(key)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Says(Window w, string text) => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);

    [AvaloniaFact]
    public void F3AfterCtrlF3_GoesOnWithTheSelectedWord_WithTheBarOpenOnAnother()
    {
        var w = Open();
        New(w, "one two\none two\none two");
        Bar(w, "one");
        w.Editor.Select(5, 0);
        w.Editor.TextArea.Focus();
        w.RunCommand("search.nextSelected");
        Assert.Equal((12, "two"), (w.Editor.SelectionStart, w.Editor.SelectedText));
        w.RunCommand("search.next");
        Assert.Equal((20, "two"), (w.Editor.SelectionStart, w.Editor.SelectedText));
        w.Close();
    }

    [AvaloniaFact]
    public void TypingInTheBar_SearchesFromWhereTheCaretWasPutSince()
    {
        var w = Open();
        New(w, "alpha beta\nalpha beta\nalpha beta");
        var bar = Bar(w, "alpha");
        w.Editor.TextArea.Focus();
        w.Editor.Select(22, 0);
        Dispatcher.UIThread.RunJobs();
        bar.FocusFind();
        bar.FindText = "b";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(28, w.Editor.SelectionStart);
        bar.FindText = "be"; // typed on: the same match, longer
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((28, 2), (w.Editor.SelectionStart, w.Editor.SelectionLength));
        w.Close();
    }

    [AvaloniaFact]
    public void TheCount_FollowsTheText()
    {
        var w = Open();
        var doc = New(w, "cat cat cat");
        var bar = Bar(w, "cat");
        Assert.Equal(Loc.T("Find.Position", 1, "3"), bar.StatusText);
        doc.Document.Insert(doc.Document.TextLength, " cat");
        Until(() => bar.StatusText == Loc.T("Find.Position", 1, "4"), 5);
        doc.Document.UndoStack.Undo();
        Until(() => bar.StatusText == Loc.T("Find.Position", 1, "3"), 5);
        w.Close();
    }

    [AvaloniaFact]
    public void EmptyMatches_AreCounted_AndReplacedOneByOne()
    {
        var w = Open();
        var doc = New(w, "a\nb\nc");
        var bar = Bar(w, "", replace: true);
        Alt(bar, Key.E);
        bar.FindText = "^";
        bar.ReplaceText = "> ";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("3", bar.StatusText);
        Alt(bar, Key.R);
        Assert.Equal("> a\nb\nc", doc.Document.Text);
        Alt(bar, Key.R);
        Alt(bar, Key.R);
        Assert.Equal("> a\n> b\n> c", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceAll_KeepsTheCaretAtItsText()
    {
        var w = Open();
        var doc = New(w, "x x x\ntarget x");
        w.Editor.CaretOffset = 6;
        var bar = Bar(w, "x", replace: true);
        w.Editor.Select(6, 0);
        bar.ReplaceText = "longer";
        Alt(bar, Key.A);
        Assert.Equal("longer longer longer\ntarget longer", doc.Document.Text);
        Assert.Equal(doc.Document.Text.IndexOf("target", StringComparison.Ordinal), w.Editor.CaretOffset);
        w.Close();
    }

    [AvaloniaFact]
    public void TheSelectionScope_StaysWhenReplaceIsOpenedFromTheOpenBar()
    {
        var w = Open();
        var doc = New(w, "ripe\nripe\nripe\nripe");
        w.Editor.Select(5, 9);
        var bar = Bar(w, "ripe");
        Assert.Equal(SearchScope.Selection, bar.Scope);
        Press(w, Key.Enter);
        w.RunCommand("search.replace");
        Dispatcher.UIThread.RunJobs();
        bar.ReplaceText = "sour";
        Alt(bar, Key.A);
        Assert.Equal("ripe\nsour\nsour\nripe", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ASlowExpression_IsGivenUpOnce_NotInEveryFrame()
    {
        var w = Open();
        New(w, new string('a', 60) + "!");
        var bar = Bar(w, "");
        Alt(bar, Key.E);
        var sw = Stopwatch.StartNew();
        bar.FindText = "^(a+)+$";
        for (int i = 0; i < 3; i++)
        {
            w.Editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Assert.Equal(Loc.T("Find.Timeout"), bar.StatusText);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(9), $"{sw.Elapsed.TotalSeconds:N1} s"); // one timeout is 5 s
        w.Close();
    }

    [AvaloniaFact]
    public void ResultsInUntitledDocuments_AreListedUnderEachDocumentsName()
    {
        var w = Open();
        var a = New(w, "needle");
        var b = New(w, "needle needle");
        var bar = Bar(w, "needle");
        bar.Scope = SearchScope.OpenDocuments;
        Alt(bar, Key.Enter);
        var headers = w.ResultsControl!.Current!.Rows.Where(r => r.FileHeader is not null).Select(r => (r.FileHeader, r.Count)).ToList();
        Assert.Equal([(a.FileName, 1), (b.FileName, 2)], headers);
        w.Close();
    }

    [AvaloniaFact]
    public void FindNext_GoesThroughLineBreaks()
    {
        var w = Open();
        var doc = New(w, "a\r\nb\r\nc\r\n");
        var bar = Bar(w, "", replace: true);
        Alt(bar, Key.X);
        bar.FindText = @"\n";
        Dispatcher.UIThread.RunJobs();
        var lines = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            Press(w, Key.Enter);
            lines.Add(doc.Document.GetLineByOffset(w.Editor.SelectionStart).LineNumber);
        }
        Assert.Equal(4, lines.Zip(lines.Skip(1)).Count(p => p.First != p.Second) + 1);
        // One of them replaced, as Replace all would: the editor selects the whole "\r\n", not the "\n" found.
        bar.ReplaceText = "|";
        Alt(bar, Key.R);
        Assert.Single(doc.Document.Text, '|');
        Assert.Equal(2, doc.Document.Text.Count(c => c == '\n'));
        w.Close();
    }

    [AvaloniaFact]
    public void CtrlFAtAMatch_KeepsTheExpressionThatFoundIt()
    {
        var w = Open();
        New(w, "cat cot");
        var bar = Bar(w, "");
        Alt(bar, Key.E);
        bar.FindText = "c.t";
        Dispatcher.UIThread.RunJobs();
        Press(w, Key.Enter);
        Assert.Equal("cot", w.Editor.SelectedText);
        w.RunCommand("search.replace");
        Assert.Equal("c.t", bar.FindText);
        w.Close();
    }

    [AvaloniaFact]
    public void AResultThatIsALineBreak_IsSelectedWhole()
    {
        var w = Open();
        New(w, "a\r\nb\r\n");
        var bar = Bar(w, "");
        Alt(bar, Key.X);
        bar.FindText = @"\n";
        Alt(bar, Key.Enter);
        var hit = w.ResultsControl!.Current!.Rows.First(r => r.Hit is not null).Hit!;
        _ = w.GoToHitAsync(hit);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((1, 2), (w.Editor.SelectionStart, w.Editor.SelectionLength)); // the editor selects "\r\n" whole
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceAllFromTheFilesWindow_LeavesAReadOnlyViewAlone()
    {
        var w = Open();
        var doc = New(w, "kot");
        w.RunCommand("view.cyr.plA");
        Assert.True(w.Editor.IsReadOnly);
        var dlg = FilesWindow(w, "kot", "pies", FilesScope.CurrentDocument);
        Click(dlg, "Find.ReplaceAll");
        Assert.Equal("kot", doc.Document.Text);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceAllFromTheFilesWindow_TakesTheCellBeingEditedFirst()
    {
        var w = Open();
        var doc = New(w, "| A | B |\n|---|---|\n| cat | dog |\n");
        Settle(300);
        var dlg = FilesWindow(w, "cat", "lion", FilesScope.CurrentDocument);
        w.Editor.CaretOffset = doc.Document.Text.IndexOf("cat", StringComparison.Ordinal);
        w.RunCommand("md.table.editCell");
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.CellEditor);
        w.CellEditor!.Text = "cat cat";
        Dispatcher.UIThread.RunJobs();
        Click(dlg, "Find.ReplaceAll");
        dlg.Close();
        Settle(200);
        w.Activate(New(w, "")); // whatever is still being edited ends
        Assert.Contains("| lion lion |", doc.Document.Text);
        Assert.DoesNotContain("cat", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceInFiles_SaysWhenTheFolderIsMissing_AndWhenItWasCalledOff()
    {
        string dir = Folder(("a.txt", "cat"));
        var w = Open();
        string missing = Path.Combine(dir, "missing");
        var dlg = FilesWindow(w, "cat", "dog", dir: missing);
        Click(dlg, "Find.ReplaceAll");
        Assert.True(Says(dlg, Loc.T("Find.NoDirectory", missing)));

        dlg.Directory = dir;
        Click(dlg, "Find.ReplaceAll");
        Until(() => dlg.OwnedWindows.Count == 1);
        dlg.OwnedWindows[0].Close();
        Settle(200);
        Assert.False(Says(dlg, Loc.T("Find.Searching")));
        Assert.Equal("cat", File.ReadAllText(Path.Combine(dir, "a.txt")));
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceInFiles_ReplacesInOpenAndClosedFiles_AfterTheQuestion()
    {
        string dir = Folder(("a.txt", "cat cat"), ("b.txt", "cat"), ("c.txt", "dog"));
        var w = Open(Path.Combine(dir, "a.txt"));
        Until(() => Files(w).FindByPath(Path.Combine(dir, "a.txt")) is not null);
        var dlg = FilesWindow(w, "cat", "lion", dir: dir);
        Click(dlg, "Find.ReplaceAll");
        Until(() => dlg.OwnedWindows.Count == 1);
        Assert.True(Says(dlg.OwnedWindows[0], Loc.T("Find.PreviewChosen", 3, 3, 2)));
        Click(dlg.OwnedWindows[0], "Find.ReplaceInFiles");
        Until(() => Says(dlg, Loc.T("Find.ReplacedInFiles", 3, 2, 0)));
        Assert.Equal("cat cat", File.ReadAllText(Path.Combine(dir, "a.txt"))); // open: in its buffer, undoable
        var open = Files(w).FindByPath(Path.Combine(dir, "a.txt"))!;
        Assert.Equal("lion lion", open.Document.Text);
        Assert.Equal("lion", File.ReadAllText(Path.Combine(dir, "b.txt")));
        open.Document.UndoStack.Undo();
        Assert.Equal("cat cat", open.Document.Text);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void AFileShownAsBytes_IsSearchedOnDisk_AndNotReplacedIn()
    {
        string dir = Folder(("a.txt", "cat"));
        string path = Path.Combine(dir, "a.txt");
        var w = Open(path);
        Until(() => Files(w).FindByPath(path) is not null);
        var doc = Files(w).FindByPath(path)!;
        w.SetSyntax(doc, EditorDocument.HexSyntax);
        Until(() => doc.IsHex);
        var dlg = FilesWindow(w, "cat", "dog", dir: dir);
        Click(dlg, "Find.FindAll");
        Until(() => w.ResultsControl?.Current?.Summary is not null);
        Assert.Equal(1, w.ResultsControl!.Current!.HitCount);
        _ = w.GoToHitAsync(w.ResultsControl.Current.Rows[1].Hit!);
        Dispatcher.UIThread.RunJobs();
        var hex = w.GetVisualDescendants().OfType<HexView>().Single();
        Assert.Equal((0, 3), (hex.SelectionStart, hex.SelectionLength));

        var result = w.ReplaceInEachFileAsync([path], new SearchOptions("^", Mode: SearchMode.Regex), "x");
        Until(() => result.IsCompleted);
        Assert.Equal((0, 1), result.Result);
        Assert.Equal(0, doc.Document.TextLength);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ManyHitsInManyFiles_AreListedQuickly()
    {
        // The search stops at its limit, and says so.
        string line = string.Concat(Enumerable.Repeat("e\n", 3_000));
        string dir = Folder([.. Enumerable.Range(0, 20).Select(i => ($"f{i}.txt", line))]);
        var w = Open();
        var dlg = FilesWindow(w, "e", dir: dir);
        var sw = Stopwatch.StartNew();
        long worst = 0;
        Click(dlg, "Find.FindAll");
        while (w.ResultsControl?.Current?.Summary is null && sw.Elapsed < TimeSpan.FromSeconds(50))
        {
            long before = sw.ElapsedMilliseconds;
            Dispatcher.UIThread.RunJobs();
            worst = Math.Max(worst, sw.ElapsedMilliseconds - before);
            Thread.Sleep(5);
        }
        Assert.Equal(FileSearch.MaxHits, w.ResultsControl!.Current!.HitCount);
        Assert.Contains(Loc.T("Find.LimitReached", FileSearch.MaxHits), w.ResultsControl.SummaryText);
        Assert.True(worst < 2000, $"the window was busy for {worst} ms, {sw.ElapsedMilliseconds} ms in all");
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ThePreview_ReplacesOnlyWhatIsChosen_AndNotInAFileChangedMeanwhile()
    {
        string dir = Folder(("a.txt", "cat cat\ncat"), ("b.txt", "cat"), ("c.txt", "cat"));
        var w = Open();
        var dlg = FilesWindow(w, "(c)at", "$1ow", dir: dir);
        dlg.Take(new SearchOptions("(c)at", Mode: SearchMode.Regex));
        Click(dlg, "Find.ReplaceAll");
        Until(() => dlg.OwnedWindows.Count == 1);
        var preview = (ReplacePreview)dlg.OwnedWindows[0];
        Assert.Equal(5, preview.Rows.Count(r => r.Hit is not null));
        Assert.All(preview.Rows.Where(r => r.Hit is not null), r => Assert.Equal("cow", r.Hit!.Replacement));
        var a = preview.Rows[0];
        preview.Choose(a.Matches[1], false);
        Assert.Null(a.Chosen);
        preview.Choose(preview.Rows.First(r => r.Hit is null && r.Path.EndsWith("b.txt")), false);
        Assert.True(Says(preview, Loc.T("Find.PreviewChosen", 3, 5, 2)));
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        File.WriteAllText(Path.Combine(dir, "c.txt"), "a cat"); // by another program, while the preview is open
        Click(preview, "Find.ReplaceInFiles");
        Until(() => Says(dlg, Loc.T("Find.ReplacedInFiles", 2, 1, 1)));
        Assert.Equal("cow cat\ncow", File.ReadAllText(Path.Combine(dir, "a.txt")));
        Assert.Equal("cat", File.ReadAllText(Path.Combine(dir, "b.txt")));
        Assert.Equal("a cat", File.ReadAllText(Path.Combine(dir, "c.txt")));
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ConfidentialDocuments_AreSearchedAndReplacedWithTheOthers_OnlyWhenAsked()
    {
        string dir = Folder(("open.txt", "cat"), ("secret.txt", "cat secret"));
        string open = Path.Combine(dir, "open.txt"), secret = Path.Combine(dir, "secret.txt");
        var w = Open(open, secret);
        Until(() => Files(w).FindByPath(open) is not null && Files(w).FindByPath(secret) is not null);
        var doc = Files(w).FindByPath(secret)!;
        doc.Confidential = true; // as the menu does, without the question about backups elsewhere than on Windows
        w.Activate(Files(w).FindByPath(open));

        var bar = Bar(w, "cat", replace: true);
        Assert.False(bar.OffersConfidential);
        bar.Scope = SearchScope.OpenDocuments;
        Dispatcher.UIThread.RunJobs();
        Assert.True(bar.OffersConfidential);
        Alt(bar, Key.Enter);
        Assert.Equal(1, w.ResultsControl!.Current!.HitCount);
        Assert.Contains(Loc.T("Find.Skipped", 1), w.ResultsControl.SummaryText);
        bar.InConfidential = true;
        Alt(bar, Key.Enter);
        Assert.Equal(2, w.ResultsControl!.Current!.HitCount);
        bar.InConfidential = false;
        bar.ReplaceText = "dog";
        Alt(bar, Key.A);
        Until(() => w.OwnedWindows.OfType<ReplacePreview>().Any());
        Click(w.OwnedWindows.OfType<ReplacePreview>().Single(), "Find.ReplaceAll");
        Until(() => Files(w).FindByPath(open)!.Document.Text == "dog");
        Assert.Equal("cat secret", doc.Document.Text);

        var dlg = FilesWindow(w, "secret", dir: dir);
        Click(dlg, "Find.FindAll");
        Until(() => w.ResultsControl.Current?.Summary is not null);
        Assert.Equal(0, w.ResultsControl.Current!.HitCount);
        dlg.InConfidential = true;
        Click(dlg, "Find.FindAll");
        Until(() => w.ResultsControl.Current?.Summary is not null);
        Assert.Equal(1, w.ResultsControl.Current!.HitCount);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void BinaryFiles_AreSearchedOnlyWhenAsked_AndAResultSelectsItsBytes()
    {
        string dir = Folder();
        File.WriteAllBytes(Path.Combine(dir, "x.bin"), [0, 1, 2, 0, .. "Needle"u8, 0, 0xFF]);
        var w = Open();
        var dlg = FilesWindow(w, "needle", dir: dir);
        Click(dlg, "Find.FindAll");
        Until(() => w.ResultsControl?.Current?.Summary is not null);
        Assert.Equal(0, w.ResultsControl!.Current!.HitCount);
        dlg.InBinary = true;
        Click(dlg, "Find.FindAll");
        Until(() => w.ResultsControl.Current?.Summary is not null);
        Assert.Equal(1, w.ResultsControl.Current!.HitCount);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        _ = w.GoToHitAsync(w.ResultsControl.Current.Rows[1].Hit!);
        Until(() => Files(w).Active?.IsHex == true);
        Dispatcher.UIThread.RunJobs();
        var hex = w.GetVisualDescendants().OfType<HexView>().Single();
        Assert.Equal((4, 6), (hex.SelectionStart, hex.SelectionLength));
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void GoingOnFromTheOtherEnd_IsSaid()
    {
        var w = Open();
        New(w, "cat\ncat\nend");
        var bar = Bar(w, "cat");
        Assert.Null(bar.Notice);
        Press(w, Key.Enter);
        Assert.Null(bar.Notice);
        Press(w, Key.Enter);
        Assert.Equal(0, w.Editor.SelectionStart);
        Assert.Equal(Loc.T("Find.WrappedToStart"), bar.Notice);
        Press(w, Key.Enter);
        Assert.Null(bar.Notice);
        Press(w, Key.Enter, RawInputModifiers.Shift);
        Assert.Null(bar.Notice);
        Press(w, Key.Enter, RawInputModifiers.Shift);
        Assert.Equal(Loc.T("Find.WrappedToEnd"), bar.Notice);
        // As you type, too.
        w.Editor.Select(8, 0);
        bar.FocusFind();
        bar.FindText = "ca";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, w.Editor.SelectionStart);
        Assert.Equal(Loc.T("Find.WrappedToStart"), bar.Notice);
        // Without the bar, in the status bar.
        Press(w, Key.Escape);
        w.RunCommand("search.prev");
        Assert.True(Says(w, Loc.T("Find.WrappedToEnd")));
        w.Close();
    }

    [AvaloniaFact]
    public void Results_FollowTheTextAsItIsEdited()
    {
        string dir = Folder(("a.txt", "one cat\ntwo cat\nthree cat\n"));
        string path = Path.Combine(dir, "a.txt");
        var w = Open();
        var dlg = FilesWindow(w, "cat", dir: dir);
        Click(dlg, "Find.FindAll"); // the file is not open yet
        Until(() => w.ResultsControl?.Current?.Summary is not null);
        var hits = w.ResultsControl!.Current!.Rows.Where(r => r.Hit is not null).Select(r => r.Hit!).ToList();
        _ = w.GoToHitAsync(hits[0]);
        Until(() => w.Editor.SelectedText == "cat");
        var doc = Files(w).FindByPath(path)!.Document;
        doc.Insert(0, "new line\nanother cat\n");
        _ = w.GoToHitAsync(hits[1]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((4, "cat"), (doc.GetLineByOffset(w.Editor.SelectionStart).LineNumber, w.Editor.SelectedText));
        doc.Replace(w.Editor.SelectionStart, 3, "lynx"); // the match itself changed: what stands there now
        _ = w.GoToHitAsync(hits[1]);
        Assert.Equal((4, "lynx"), (doc.GetLineByOffset(w.Editor.SelectionStart).LineNumber, w.Editor.SelectedText));
        _ = w.GoToHitAsync(hits[2]);
        Assert.Equal((5, "cat"), (doc.GetLineByOffset(w.Editor.SelectionStart).LineNumber, w.Editor.SelectedText));
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ASelectionTakenAsTheExpression_IsEscaped_ButNotWhenTheModeIsChangedLater()
    {
        var w = Open();
        New(w, "axb( a.b(");
        w.Editor.Select(5, 4);
        var bar = Bar(w, "zzz");
        bar.FindText = "";
        w.Editor.Select(5, 4); // the text typed since took it away
        w.RunCommand("search.find");
        Assert.Equal("a.b(", bar.FindText);
        Alt(bar, Key.E);
        Assert.Equal("a.b(", bar.FindText); // the user's text stays as it is
        bar.FindText = "";
        w.Editor.Select(5, 4);
        w.RunCommand("search.find");
        Assert.Equal(@"a\.b\(", bar.FindText);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Loc.T("Find.Position", 1, "1"), bar.StatusText);
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceInFiles_StartsInTheReplaceField()
    {
        var w = Open();
        New(w, "cat");
        w.Editor.Select(0, 3);
        w.RunCommand("search.replaceInFiles");
        Dispatcher.UIThread.RunJobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        var boxes = dlg.GetVisualDescendants().OfType<AutoCompleteBox>().ToList();
        Assert.True(boxes[1].IsKeyboardFocusWithin);
        w.RunCommand("search.findInFiles");
        Dispatcher.UIThread.RunJobs();
        Assert.True(boxes[0].IsKeyboardFocusWithin);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void ReplaceAllInOpenDocuments_ShowsThePreview_FromTheBarAndFromTheWindow()
    {
        var w = Open();
        var a = New(w, "cat cat");
        var b = New(w, "cat");
        var bar = Bar(w, "cat", replace: true);
        bar.Scope = SearchScope.OpenDocuments;
        bar.ReplaceText = "dog";
        ReplacePreview Preview(Window owner)
        {
            Until(() => owner.OwnedWindows.OfType<ReplacePreview>().Any());
            return owner.OwnedWindows.OfType<ReplacePreview>().Single();
        }
        Alt(bar, Key.A);
        var preview = Preview(w);
        Assert.Equal([a.FileName, b.FileName], preview.Rows.Where(r => r.Hit is null).Select(r => r.Path));
        preview.Close(); // called off
        Settle(50);
        Assert.Equal(("cat cat", "cat"), (a.Document.Text, b.Document.Text));

        Alt(bar, Key.A);
        preview = Preview(w);
        preview.Choose(preview.Rows[0].Matches[0], false);
        Click(preview, "Find.ReplaceAll");
        Until(() => b.Document.Text == "dog");
        Assert.Equal("cat dog", a.Document.Text);
        a.Document.UndoStack.Undo();
        Assert.Equal("cat cat", a.Document.Text);

        var dlg = FilesWindow(w, "cat", "cow", FilesScope.OpenDocuments);
        Click(dlg, "Find.ReplaceAll");
        preview = Preview(dlg);
        a.Document.Insert(0, "x "); // edited behind the preview: left alone
        Click(preview, "Find.ReplaceAll");
        Until(() => Says(dlg, Loc.T("Find.Replaced", 0) + " " + Loc.T("Find.Skipped", 1)));
        Assert.Equal("x cat cat", a.Document.Text);
        dlg.Close();
        w.Close();
    }

    [AvaloniaFact]
    public void UpAndDownInTheBar_BringBackEarlierTexts_AndWhatWasBeingTyped()
    {
        var w = Open();
        New(w, "one two three");
        var bar = Bar(w, "", replace: true);
        bar.FocusFind();
        foreach (string text in new[] { "one", "two" })
        {
            bar.FindText = text;
            Dispatcher.UIThread.RunJobs();
            Press(w, Key.Enter);
        }
        bar.FindText = "thr";
        string Go(Key key) { Press(w, key); return bar.FindText; }
        Assert.Equal(["two", "one", "one", "two", "thr", "thr"],
            [Go(Key.Up), Go(Key.Up), Go(Key.Up), Go(Key.Down), Go(Key.Down), Go(Key.Down)]);
        Assert.Equal("two", Go(Key.Up));
        Assert.Equal("two", w.Editor.SelectedText); // searched as if typed
        Press(w, Key.Enter);
        Assert.Equal("one", Go(Key.Up)); // the text already there is not a step

        bar.ReplaceText = "2";
        Alt(bar, Key.A);
        bar.ReplaceText = "";
        bar.FocusFind(replace: true);
        Press(w, Key.Up);
        Assert.Equal("2", bar.ReplaceText);
        w.Close();
    }
}
