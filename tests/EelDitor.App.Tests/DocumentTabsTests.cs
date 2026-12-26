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
    public void WithoutTheSetting_ThereAreNoTabs()
    {
        Assert.False(new AppSettings().ShowDocumentTabs);
        var (w, _) = Open(3, tabs: false);
        Assert.False(w.DocTabs.IsVisible);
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
        // The current one: the document shown before it comes, and its tab stays where it was.
        Click(w, d[0]);
        Click(w, d[0], MouseButton.Middle);
        Until(() => d[0].IsClosed, "closed");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([d[2], d[3]], w.DocTabs.Shown);
        Assert.Same(d[3], Active(w));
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
}
