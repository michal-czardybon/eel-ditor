using Avalonia;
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

namespace EelDitor.App.Tests;

/// <summary>Tabs of the documents shown lately (a setting, off by default): the same row as Back and Forward.</summary>
public class DocumentTabsTests
{
    private static void Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(done(), what);
    }

    private static (MainWindow Window, EditorDocument[] Docs) Open(int files, bool tabs = true)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        var paths = Enumerable.Range(0, files).Select(i => Path.Combine(dir, $"dokument {i:00}.txt")).ToArray();
        foreach (var p in paths) File.WriteAllText(p, p);
        var w = new MainWindow(new AppSettings { ShowDocumentTabs = tabs }, paths) { Width = 1200, Height = 600 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        var model = (OpenFilesModel)w.DataContext!;
        var docs = paths.Select(p => model.FindByPath(p)!).ToArray();
        foreach (var d in docs) w.Activate(d);
        Dispatcher.UIThread.RunJobs();
        return (w, docs);
    }

    private static EditorDocument? Active(MainWindow w) => ((OpenFilesModel)w.DataContext!).Active;

    private static void Click(MainWindow w, EditorDocument doc, MouseButton button = MouseButton.Left)
    {
        var tab = w.DocTabs.TabOf(doc);
        var at = tab.TranslatePoint(new Point(12, tab.Bounds.Height / 2), w)!.Value;
        w.MouseDown(at, button);
        w.MouseUp(at, button);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void OnlyTheCurrentTab_ReachesTheDocument_TheOthersStandOnALine()
    {
        var (w, d) = Open(3);
        foreach (var current in new[] { d[2], d[0] })
        {
            w.Activate(current);
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Assert.True(w.DocTabsLine.IsVisible);
            Assert.Equal(w.DocTabs.Bounds.Bottom, w.DocTabsLine.Bounds.Bottom);
            foreach (var doc in d)
                Assert.Equal(w.DocTabs.Bounds.Height - (doc == current ? 0 : 1), w.DocTabs.TabOf(doc).Bounds.Bottom);
            // The current tab is one piece with the header below; the others have another colour.
            var header = ((Border)w.DocHeader.Content!).Background;
            Assert.Equal(header, ((Border)w.DocTabs.TabOf(current)).Background);
            Assert.NotEqual(header, ((Border)w.DocTabs.TabOf(d[1])).Background);
        }
        w.Close();
    }

    [AvaloniaFact]
    public void WithoutTheSetting_ThereAreNoTabs()
    {
        Assert.False(new AppSettings().ShowDocumentTabs);
        var (w, _) = Open(3, tabs: false);
        Assert.False(w.DocTabs.IsVisible);
        Assert.False(w.DocTabsLine.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void ATab_IsAsManyStepsOfBackOrForward_AndNeitherMovesTheTabs()
    {
        var (w, d) = Open(4);
        Assert.Equal(d, w.DocTabs.Shown);
        w.NavigateDocuments(back: true);
        w.NavigateDocuments(back: true);
        Assert.Same(d[1], Active(w));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(d, w.DocTabs.Shown);

        Click(w, d[3]);                       // = two steps of Forward
        Assert.Same(d[3], Active(w));
        Assert.Null(w.HistoryForTests.ForwardTarget);
        Click(w, d[0]);                       // = three steps of Back
        Assert.Same(d[0], Active(w));
        Assert.Null(w.HistoryForTests.BackTarget);
        Assert.Same(d[1], w.HistoryForTests.ForwardTarget);
        Assert.Equal(d, w.DocTabs.Shown);
        Assert.True(w.Editor.TextArea.IsKeyboardFocusWithin);
        w.Close();
    }

    [AvaloniaFact]
    public void AnOpenedDocument_IsLast_BackReturnsWhereItWasOpenedFrom_AndNoTabIsLost()
    {
        var (w, d) = Open(4);
        Click(w, d[0]);
        w.NewDocument();
        Dispatcher.UIThread.RunJobs();
        var added = Active(w)!;
        Assert.Equal([d[1], d[2], d[3], d[0], added], w.DocTabs.Shown);
        Assert.Same(d[0], w.HistoryForTests.BackTarget);
        w.Close();
    }

    [AvaloniaFact]
    public void AMiddleClick_ClosesTheDocument_AndTheOthersStayInPlace()
    {
        var (w, d) = Open(4);
        Click(w, d[1], MouseButton.Middle);
        Until(() => d[1].IsClosed, "closed");
        Assert.Same(d[3], Active(w));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([d[0], d[2], d[3]], w.DocTabs.Shown);
        // The current one: its neighbour comes, whose tab stays where it was.
        Click(w, d[0]);
        Click(w, d[0], MouseButton.Middle);
        Until(() => d[0].IsClosed, "closed");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([d[2], d[3]], w.DocTabs.Shown);
        Assert.Same(d[2], Active(w));
        w.Close();
    }

    [AvaloniaFact]
    public void AfterClosing_TheTabToTheLeftIsShown_OrToTheRightOfTheFirst()
    {
        var (w, d) = Open(5);
        // Looked at in another order than that of the tabs: the one used last does not matter.
        foreach (int i in new[] { 0, 4, 3 }) Click(w, d[i]);
        void CloseShown(EditorDocument shown, EditorDocument next)
        {
            Assert.Same(shown, Active(w));
            Click(w, shown, MouseButton.Middle);
            Until(() => shown.IsClosed, "closed");
            Assert.Same(next, Active(w));
        }
        CloseShown(d[3], d[2]);
        CloseShown(d[2], d[1]);
        CloseShown(d[1], d[0]);
        CloseShown(d[0], d[4]); // the first: to the right
        w.Close();
    }

    [AvaloniaFact]
    public void TheCross_ClosesTheDocument_WithoutShowingIt()
    {
        var (w, d) = Open(4);
        var tab = w.DocTabs.TabOf(d[1]);
        var cross = tab.GetVisualDescendants().OfType<Button>().Single();
        double before = tab.Bounds.Width;
        Assert.Equal(0, cross.Opacity);
        var at = cross.TranslatePoint(new Point(cross.Bounds.Width / 2, cross.Bounds.Height / 2), w)!.Value;
        w.MouseMove(at);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, cross.Opacity);
        Assert.Equal(before, tab.Bounds.Width);
        w.MouseDown(at, MouseButton.Left);
        Assert.Same(d[3], Active(w));
        w.MouseUp(at, MouseButton.Left);
        Until(() => d[1].IsClosed, "closed");
        Assert.Same(d[3], Active(w));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([d[0], d[2], d[3]], w.DocTabs.Shown);
        w.Close();
    }

    [AvaloniaFact]
    public void TheContextMenu_IsForItsOwnTab_AndDoesNotShowTheDocument()
    {
        var (w, d) = Open(4);
        ContextMenu MenuOf(EditorDocument doc)
        {
            Click(w, doc, MouseButton.Right);
            var menu = w.DocTabs.TabOf(doc).ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Same(d[3], Active(w));
            return menu;
        }
        void Choose(ContextMenu menu, string key)
        {
            var item = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Loc.T(key)));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Dispatcher.UIThread.RunJobs();
        }
        Choose(MenuOf(d[1]), "Menu.File.Close");
        Until(() => d[1].IsClosed, "closed");
        Assert.Equal([d[0], d[2], d[3]], w.DocTabs.Shown);

        Choose(MenuOf(d[2]), "Menu.File.CloseOthers");
        Until(() => d[0].IsClosed && d[3].IsClosed, "the others closed");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([d[2]], w.DocTabs.Shown);
        Assert.Same(d[2], Active(w));
        w.Close();
    }

    [AvaloniaFact]
    public void TabsThatDoNotFit_AreLeftOut_AndTheArrowsStillReachThem()
    {
        var (w, d) = Open(25);
        var shown = w.DocTabs.Shown.ToList();
        Assert.InRange(shown.Count, 3, 20);
        Assert.Equal(d[^shown.Count..], shown);      // the newest, up to the end
        for (int i = 0; i < 24; i++) w.NavigateDocuments(back: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(d[0], Active(w));
        Assert.Same(d[0], w.DocTabs.Shown.First()); // the current one always has its tab
        // Only whole tabs.
        Assert.All(w.DocTabs.Shown, x => Assert.True(w.DocTabs.TabOf(x).Bounds.Right <= w.DocTabs.Bounds.Width));
        w.Close();
    }

    private static MainWindow Start(params string[] launched)
    {
        var w = new MainWindow(new AppSettings { ShowDocumentTabs = true }, launched) { Width = 1200, Height = 600 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static IEnumerable<string> Tabs(MainWindow w) => w.DocTabs.Shown.Select(d => d.FilePath!);

    [AvaloniaFact]
    public void AfterARestart_EveryOpenFileHasItsTab_InTheSameOrder()
    {
        // The row started anew: the files were open, their tabs were gone, and closing the only tab showed one of them.
        var (w, d) = Open(4);
        Click(w, d[1]);
        w.Activate(d[0]);
        Click(w, d[3]);
        Assert.Equal([d[2], d[3], d[1], d[0]], w.DocTabs.Shown);
        var paths = Tabs(w).ToList();
        w.Close();

        w = Start();
        Assert.Equal(paths, Tabs(w));
        Assert.Equal(d[3].FilePath, Active(w)!.FilePath);
        Assert.Equal(paths[0], w.HistoryForTests.BackTarget!.FilePath);
        Assert.Equal(paths[2], w.HistoryForTests.ForwardTarget!.FilePath);
        // The tab to the left follows a closed document, also one not shown since the start, and stays where it was.
        var shown = Active(w)!;
        Click(w, shown, MouseButton.Middle);
        Until(() => shown.IsClosed, "closed");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(paths[0], Active(w)!.FilePath);
        Assert.Equal([paths[0], paths[2], paths[3]], Tabs(w));
        w.Close();
    }

    [AvaloniaFact]
    public void AFileOpenedWithTheProgram_IsTheLastTab_AfterTheSessions()
    {
        var (w, d) = Open(3);
        w.Close();
        string added = Path.Combine(Path.GetDirectoryName(d[0].FilePath)!, "nowy.txt");
        File.WriteAllText(added, "x");
        w = Start(added);
        Assert.Equal([d[0].FilePath!, d[1].FilePath!, d[2].FilePath!, added], Tabs(w));
        Assert.Equal(added, Active(w)!.FilePath);
        w.Close();
        // One of the session's files opened again is the newest.
        w = Start(d[1].FilePath!);
        Assert.Equal([d[0].FilePath!, d[2].FilePath!, added, d[1].FilePath!], Tabs(w));
        w.Close();
    }

    [AvaloniaFact]
    public void ASessionOfAnOlderVersion_HasItsFilesInTheOrderOfOpening()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        var paths = new[] { "c.txt", "a.txt", "b.txt" }.Select(n => Path.Combine(dir, n)).ToArray();
        foreach (var p in paths) File.WriteAllText(p, p);
        SettingsStore.SaveSession(new Session { ActivePath = paths[1], Files = [.. paths.Select(p => new SessionFile { Path = p })] });
        var w = Start();
        Assert.Equal(paths, Tabs(w));
        Assert.Equal(paths[1], Active(w)!.FilePath);
        w.Close();
    }
}
