using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>The Git tab: files opened from it for a look, and how its lists are shown.</summary>
public class GitTabTests
{
    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    /// <summary>A repository with a committed file in the root and two in folders, all changed, and one more in the root.</summary>
    private static async Task<string> Repository()
    {
        string root = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "src", "views"));
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "user.email", "t@example.invalid");
        await Git(root, "config", "user.name", "T");
        foreach (string file in new[] { "a.txt", "b.txt", "src/main.cs", "src/views/panel.cs" })
            File.WriteAllText(Path.Combine(root, file), "one\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        foreach (string file in new[] { "a.txt", "b.txt", "src/main.cs", "src/views/panel.cs" })
            File.WriteAllText(Path.Combine(root, file), "two\n");
        return root;
    }

    private static MainWindow Open(AppSettings settings, params string[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(settings, files);
        w.Show();
        Until(() => w.StartupCompleted);
        w.SideTabs.SelectedItem = w.GitTab;
        return w;
    }

    [AvaloniaFact]
    public async Task TheLists_ShowSizesAndChangedLines_AndTheBranchIsInTheTooltip()
    {
        string root = await Repository();
        File.WriteAllText(Path.Combine(root, "a.txt"), "one\ntwo\nthree\n"); // two lines more
        await Git(root, "add", "b.txt"); // one line replaced, staged
        File.WriteAllText(Path.Combine(root, "new.txt"), "x\ny");
        var w = Open(new AppSettings(), Path.Combine(root, "a.txt"));
        string Lines(string name) => string.Concat(((Border)w.GitTab.Content!).GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t is { Name: "Lines", IsVisible: true, Tag: GitRow r } && r.Name == name).SelectMany(t => t.Inlines!)
            .Select(i => ((Avalonia.Controls.Documents.Run)i).Text));
        Until(() => Lines("a.txt") == "+2" && Lines("b.txt") == "+1 −1" && Lines("new.txt") == "+2");

        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single();
        Assert.Equal("14 B", doc.SizeText);
        w.SideTabs.SelectedIndex = 0;
        Pump();
        var texts = w.SideTabs.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
        Assert.Contains("14 B", texts);
        Assert.DoesNotContain(texts, t => t.Contains("main ·"));
        var group = ((OpenFilesModel)w.DataContext!).AllGroups().First();
        Assert.True(group.IsRepository);
        Assert.Contains("main", group.Tooltip);

        // Each is turned off by itself.
        w.RunCommand("view.fileSizes");
        Assert.Equal("", doc.SizeText);
        w.SideTabs.SelectedItem = w.GitTab;
        Until(() => Lines("a.txt") == "+2");
        w.RunCommand("view.changedLines");
        Pump();
        Assert.Equal("", Lines("a.txt"));
        w.RunCommand("view.fileSizes");
        Assert.Equal("14 B", doc.SizeText);
        Assert.Equal("", Lines("a.txt"));
        w.RunCommand("view.changedLines");
        Until(() => Lines("a.txt") == "+2");
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheLogClosedWhileItIsRead_IsNoError()
    {
        string root = await Repository();
        var w = Open(new AppSettings(), Path.Combine(root, "a.txt"));
        var errors = new List<Exception>();
        void Handler(object sender, DispatcherUnhandledExceptionEventArgs e) { errors.Add(e.Exception); e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Handler;
        try
        {
            foreach (int wait in new[] { 0, 30, 90, 150 })
            {
                var log = w.ShowGitLog(root);
                Pump(wait / 20);
                log.Close();
                Pump(40);
            }
            Assert.Empty(errors);
        }
        finally { Dispatcher.UIThread.UnhandledException -= Handler; }
        w.Close();
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(120 * 1024, "120 KB")]
    [InlineData(1023 * 1024, "1 MB")]
    [InlineData(50L * 1024 * 1024 * 1024, "50 GB")]
    public void Sizes_AreShort(long bytes, string text) => Assert.Equal(text, EditorDocument.FormatSize(bytes));

    private static void Until(Func<bool> done, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(done(), "timed out");
    }

    private static void Pump(int times = 20)
    {
        for (int i = 0; i < times; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static GitPanel Panel(MainWindow w) => w.GetVisualDescendants().OfType<GitPanel>().Single();

    private static ListBox Unstaged(MainWindow w) => Panel(w).GetVisualDescendants().OfType<ListBox>().First();

    private static OpenFilesModel Files(MainWindow w) => (OpenFilesModel)w.DataContext!;

    private static IEnumerable<EditorDocument> Listed(MainWindow w) => Files(w).TopItems.SelectMany(Flatten);

    private static IEnumerable<EditorDocument> Flatten(object item) => item switch
    {
        EditorDocument doc => [doc],
        FileGroup group => group.Items.SelectMany(Flatten),
        _ => [],
    };

    [AvaloniaFact]
    public async Task FilesOpenedFromTheGitTab_AreForALook_UntilEditedOrAddedToOpenFiles()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        string a = Path.Combine(root, "a.txt"), b = Path.Combine(root, "b.txt"), main = Path.Combine(root, "src", "main.cs");
        string mine = Path.Combine(root, "src", "views", "panel.cs");
        var w = Open(new AppSettings(), mine);
        var panel = Panel(w);
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        EditorDocument Doc(string path) => Files(w).FindByPath(path)!;

        // A click on a row: the comparison of a file opened for a look, not added to Open files.
        panel.SelectRows(staged: false, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null && Files(w).FindByPath(a) is not null);
        Assert.True(Doc(a).Temporary);
        Assert.Same(Doc(a), Files(w).Active);
        Assert.DoesNotContain(Doc(a), Listed(w));
        Assert.Contains(Doc(mine), Listed(w));
        Assert.DoesNotContain(Files(w).MostRecentlyUsed(), d => d.FilePath == a);

        // The next row's file takes its place: the first one is closed.
        var first = Doc(a);
        panel.SelectRows(staged: false, r => r.Name == "b.txt");
        Until(() => Files(w).FindByPath(b) is not null && first.IsClosed);
        Assert.Null(Files(w).FindByPath(a));
        Assert.True(Doc(b).Temporary);

        // "Open file" from the Git tab is for a look too.
        panel.RequestOpen(GitPanel.AllRows(Unstaged(w)).Single(r => r.Name == "main.cs"));
        Until(() => Files(w).FindByPath(main) is { } opened && ReferenceEquals(opened, Files(w).Active) && w.CurrentDiffView is null);
        Pump();
        Assert.True(Doc(main).Temporary);
        Assert.Null(Files(w).FindByPath(b));
        Assert.DoesNotContain(Doc(main), Listed(w));

        // Edited, it is the user's: listed, and kept when another file is shown.
        Doc(main).Document.Insert(0, "edited ");
        Pump();
        Assert.False(Doc(main).Temporary);
        Assert.Contains(Doc(main), Listed(w));

        // "Add to Open files" keeps a file without editing it.
        panel.SelectRows(staged: false, r => r.Name == "b.txt");
        Until(() => Files(w).FindByPath(b) is { Temporary: true } && w.CurrentDiffView is not null);
        panel.RequestKeep(GitPanel.AllRows(Unstaged(w)).Single(r => r.Name == "b.txt"));
        Until(() => Files(w).FindByPath(b) is { Temporary: false });
        Assert.NotNull(w.CurrentDiffView); // the comparison of it stays
        Assert.Contains(Doc(b), Listed(w));

        // A file shown for a look is not in the session.
        panel.SelectRows(staged: false, r => r.Name == "a.txt");
        Until(() => Files(w).FindByPath(a) is { Temporary: true });
        Assert.Equal([mine, main, b], w.SessionFilesForTests());
        Doc(main).Document.UndoStack.MarkAsOriginalFile();
        w.Close();
    }

    // The old name of the file stayed among the staged ones, as a deleted file (user's report).
    [AvaloniaFact]
    public async Task ARenamedStagedFile_DeletedAndUnstaged_LeavesNothingStaged()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        await Git(root, "checkout", "-q", "--", ".");
        await Git(root, "mv", "a.txt", "renamed.txt");
        File.Delete(Path.Combine(root, "renamed.txt"));
        var w = Open(new AppSettings(), Path.Combine(root, "b.txt"));
        var panel = Panel(w);
        var staged = panel.GetVisualDescendants().OfType<ListBox>().ElementAt(1);
        Until(() => GitPanel.AllRows(staged).SingleOrDefault() is { Name: "renamed.txt", State: 'R' });
        panel.SelectRows(staged: true, _ => true);
        Pump();
        panel.UnstageButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Until(() => !GitPanel.AllRows(staged).Any());
        Until(() => GitPanel.AllRows(Unstaged(w)).SingleOrDefault() is { Name: "a.txt", State: 'D' });
        w.Close();
    }

    // Deleting a file in the tab closes it: with no open file of the repository its status was never read again.
    [AvaloniaFact]
    public async Task AFileBroughtBackOutsideTheEditor_IsNoLongerListedAsDeleted_AfterTheWindowIsActivated()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        string a = Path.Combine(root, "a.txt");
        await Git(root, "checkout", "-q", "--", ".");
        File.Delete(a);
        var w = Open(new AppSettings(), SingleInstance.GitArgumentPrefix + root);
        Until(() => GitPanel.AllRows(Unstaged(w)).SingleOrDefault() is { Name: "a.txt", State: 'D' });
        Assert.Empty(Files(w).Documents);
        await Git(root, "checkout", "-q", "--", ".");
        typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, null);
        Until(() => !GitPanel.AllRows(Unstaged(w)).Any());
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheGitLists_ByFolder_AreATreeThatFolds_ByNameAndByDate_FlatLists()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        File.SetLastWriteTimeUtc(Path.Combine(root, "src", "main.cs"), DateTime.UtcNow.AddHours(1));
        var settings = new AppSettings();
        var w = Open(settings, Path.Combine(root, "a.txt"));
        var panel = Panel(w);
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);

        static string Item(object item) => item switch
        {
            GitFolderRow f => $"{new string(' ', f.Depth)}[{f.Display}]",
            GitRow r => $"{new string(' ', Math.Max(0, r.Depth))}{r.Name}",
            _ => "?",
        };
        string[] Shown() => ((System.Collections.IEnumerable)Unstaged(w).ItemsSource!).Cast<object>().Select(Item).ToArray();

        // By folder (the default): folders first, nested, then the files of the root.
        Assert.Equal(FileListMode.Folders, panel.ListMode);
        Assert.Equal(["[src]", " [views]", "  panel.cs", " main.cs", "a.txt", "b.txt"], Shown());

        // A click on a folder folds it (it is not selected), another unfolds it.
        var src = ((System.Collections.IEnumerable)Unstaged(w).ItemsSource!).OfType<GitFolderRow>().First();
        Unstaged(w).SelectedItems!.Add(src);
        Pump();
        Assert.Equal(["[src]", "a.txt", "b.txt"], Shown());
        Assert.Empty(Unstaged(w).SelectedItems!);
        Assert.Null(w.CurrentDiffView);
        Assert.Equal(2, ((System.Collections.IEnumerable)Unstaged(w).ItemsSource!).OfType<GitFolderRow>().Single().Count);
        Unstaged(w).SelectedItems!.Add(((System.Collections.IEnumerable)Unstaged(w).ItemsSource!).OfType<GitFolderRow>().Single());
        Pump();
        Assert.Equal(6, Shown().Length);

        // By name and by date: one list, each file with its folder.
        var modes = panel.ListModes.Children.OfType<ToggleButton>().ToList();
        Assert.Equal(3, modes.Count);
        modes[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["a.txt", "b.txt", "main.cs", "panel.cs"], Shown());
        Assert.Equal([false, true, false], modes.Select(m => m.IsChecked == true));
        modes[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("main.cs", Shown()[0]);
        Assert.Equal("Modified", settings.GitListMode);
        w.Close();
    }

    [AvaloniaFact]
    public async Task ARightClickOnAFile_SelectsItForItsMenu_AndShowsNothing()
    {
        // The first right click on a file showed its changes, which took the focus and closed the menu as it opened
        // (user's report).
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        string a = Path.Combine(root, "a.txt");
        var w = Open(new AppSettings(), Path.Combine(root, "b.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        w.UpdateLayout();
        var list = Unstaged(w);
        var row = GitPanel.AllRows(list).Single(r => r.Name == "a.txt");
        var item = (Control)list.ContainerFromItem(row)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), w)!.Value;
        w.MouseDown(point, MouseButton.Right);
        w.MouseUp(point, MouseButton.Right);
        Pump();
        Assert.Contains(row, list.SelectedItems!.OfType<GitRow>());
        Assert.Null(w.CurrentDiffView);
        Assert.Null(Files(w).FindByPath(a));

        // Its menu: "Preview file" (for a look) and "Open file" (one of the open files).
        var menu = list.ContextMenu!;
        menu.Open(list);
        Pump();
        var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Assert.Contains(Loc.T("Git.PeekFile"), headers);
        Assert.Contains(Loc.T("Git.OpenFile"), headers);
        Assert.True(headers.IndexOf(Loc.T("Git.PeekFile")) < headers.IndexOf(Loc.T("Git.OpenFile")));
        menu.Close();

        // A left click shows its changes, as before.
        list.SelectedItems!.Clear();
        Pump();
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        Until(() => w.CurrentDiffView is not null);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheMenuOfAFile_StaysOpen_WhenTheListIsRefreshed(bool mouse)
    {
        // A right click in a window without the focus activates it, which refreshes the status: the clicked row was made
        // anew, and the menu closed with the old one as soon as it opened (user's report).
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        var w = Open(new AppSettings(), Path.Combine(root, "b.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        w.UpdateLayout();
        var list = Unstaged(w);
        var item = (Control)list.ContainerFromItem(GitPanel.AllRows(list).Single(r => r.Name == "a.txt"))!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), w)!.Value;
        if (mouse)
        {
            w.MouseDown(point, MouseButton.Right);
            w.MouseUp(point, MouseButton.Right);
        }
        else
        {
            Panel(w).SelectRows(staged: false, r => r.Name == "a.txt");
            Pump();
            item.RaiseEvent(new ContextRequestedEventArgs()); // the menu key
        }
        Pump();
        Assert.True(list.ContextMenu!.IsOpen);

        File.WriteAllText(Path.Combine(root, "new.txt"), "n");
        Panel(w).GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == Loc.T("Git.Rescan"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Until(() => GitPanel.AllRows(list).Count() == 5);
        Pump();
        Assert.True(list.ContextMenu.IsOpen);
        list.ContextMenu.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task EveryContextMenuOfTheWindow_StaysOpen_WhenTheWindowIsActivated()
    {
        // The general case of the one above: what the window refreshes when it gets the focus closes no menu.
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        var w = Open(new AppSettings { ShowDocumentTabs = true }, Path.Combine(root, "a.txt"), Path.Combine(root, "b.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        int activated = 0, files = 4;
        w.Activated += (_, _) => activated++;
        var tabs = w.GetVisualDescendants().OfType<TabControl>().First();
        var tried = new List<string>();
        for (int tab = 0; tab < tabs.ItemCount; tab++)
        {
            tabs.SelectedIndex = tab;
            Pump();
            w.UpdateLayout();
            foreach (var owner in w.GetVisualDescendants().OfType<Control>().Where(c => c.ContextMenu is not null && c.IsEffectivelyVisible).ToList())
            {
                // On its text, as the pointer finds it: the first row's, in a list.
                var row = owner is ListBox list ? list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => i.Content is GitRow) : owner;
                if (row is null) continue;
                if (row is ListBoxItem { Content: GitRow git }) { Panel(w).SelectRows(staged: false, r => r == git); Pump(); }
                (row.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c is TextBlock or PathTextBlock) ?? row).RaiseEvent(new ContextRequestedEventArgs());
                Pump();
                var menu = owner.ContextMenu!;
                Assert.True(menu.IsOpen, $"not opened: {owner.GetType().Name} {owner.Name}");
                File.WriteAllText(Path.Combine(root, $"new{files}.txt"), "n");
                files++;
                int before = activated;
                // What the system's message does; the headless platform sends none.
                typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, null);
                Assert.True(activated > before);
                // Awaited, not pumped: the refresh waits for a timer, which only the dispatcher's own loop runs.
                if (owner is ListBox shown)
                {
                    for (int i = 0; i < 200 && GitPanel.AllRows(shown).Count() != files; i++) await Task.Delay(50);
                    Assert.True(GitPanel.AllRows(shown).Count() == files, $"{files} expected in tab {tab} after {string.Join(' ', tried)}: {string.Join(' ', GitPanel.AllRows(shown).Select(r => r.Name))}");
                }
                else await Task.Delay(900);
                Pump();
                Assert.True(menu.IsOpen, $"{owner.GetType().Name} {owner.Name}");
                menu.Close();
                Pump();
                tried.Add(owner.GetType().Name);
            }
        }
        Assert.Contains("ListBox", tried);
        Assert.Contains("TreeViewItem", tried);
        Assert.Contains("TextEditor", tried);
        Assert.Contains("Border", tried); // a document's tab
        w.Close();
    }

    [AvaloniaFact]
    public async Task ARightClickOnAFolder_StagesOrUnstagesTheWholeFolder_AndNoEmptyMenuOpens()
    {
        // A right click on a folder opened an empty menu, seen as a thin black line beside it; the user expected
        // "Stage the whole folder" there (user's report).
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        var w = Open(new AppSettings(), Path.Combine(root, "a.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        w.UpdateLayout();
        var panel = Panel(w);
        var unstaged = Unstaged(w);
        var staged = panel.GetVisualDescendants().OfType<ListBox>().Skip(1).First();

        // Nothing selected and no folder clicked: the menu does not open at all.
        unstaged.SelectedItems!.Clear();
        Pump();
        unstaged.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = unstaged });
        Pump();
        Assert.False(unstaged.ContextMenu!.IsOpen);

        List<string> RightClickFolder(ListBox list, string name)
        {
            w.UpdateLayout();
            var folder = ((System.Collections.IEnumerable)list.ItemsSource!).OfType<GitFolderRow>().Single(f => f.Display == name);
            var item = (Control)list.ContainerFromItem(folder)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), w)!.Value;
            w.MouseDown(point, MouseButton.Right);
            w.MouseUp(point, MouseButton.Right);
            Pump();
            Assert.True(list.ContextMenu!.IsOpen);
            return list.ContextMenu.Items.OfType<MenuItem>().Select(m => (string)m.Header!).ToList();
        }

        // The folder "src" with its subfolder "views": both files are staged, the root's are not; the folder stays unfolded.
        Assert.Equal([Loc.T("Git.StageFolder"), Loc.T("Git.FolderLog")], RightClickFolder(unstaged, "src"));
        unstaged.ContextMenu!.Items.OfType<MenuItem>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        unstaged.ContextMenu.Close();
        Until(() => GitPanel.AllRows(staged).Count() == 2);
        Assert.Equal(["main.cs", "panel.cs"], GitPanel.AllRows(staged).Select(r => r.Name).Order());
        Assert.Equal(["a.txt", "b.txt"], GitPanel.AllRows(Unstaged(w)).Select(r => r.Name).Order());

        // In the staged list, the subfolder alone goes back.
        Assert.Equal([Loc.T("Git.UnstageFolder"), Loc.T("Git.FolderLog")], RightClickFolder(staged, "views"));
        staged.ContextMenu!.Items.OfType<MenuItem>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        staged.ContextMenu.Close();
        Until(() => GitPanel.AllRows(staged).Count() == 1);
        Assert.Equal("main.cs", GitPanel.AllRows(staged).Single().Name);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheFoldArrows_OfTheOpenFilesTree_AndOfTheGitTree_AreOneShape()
    {
        // The Open files tree had the theme's filled chevron (12×6), the Git tab its own stroked arrow (8×4) (user's report).
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [Path.Combine(root, "src", "main.cs"), Path.Combine(root, "a.txt")]);
        w.Show();
        Until(() => w.StartupCompleted);
        Pump();
        w.UpdateLayout();
        static Avalonia.Controls.Shapes.Path Arrow(Visual where) =>
            where.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.Name == "TreeArrow" || p.StrokeThickness == 1.3);
        var group = w.GetVisualDescendants().OfType<TreeViewItem>().First(i => i.DataContext is FileGroup && i.IsExpanded);
        var files = Arrow(group);
        Assert.Equal("TreeArrow", files.Name);
        var expanded = Application.Current!.FindResource("TreeArrowExpanded");
        Assert.Same(expanded, files.Data);

        w.SideTabs.SelectedItem = w.GitTab;
        Until(() => GitPanel.AllRows(Unstaged(w)).Count() == 4);
        w.UpdateLayout();
        var folder = Unstaged(w).ContainerFromItem(((System.Collections.IEnumerable)Unstaged(w).ItemsSource!).OfType<GitFolderRow>().First())!;
        var git = Arrow(folder);
        Assert.Same(expanded, git.Data);
        Assert.Equal((files.Bounds.Width, files.Bounds.Height, files.StrokeThickness), (git.Bounds.Width, git.Bounds.Height, git.StrokeThickness));
        Assert.Equal(((Avalonia.Media.ISolidColorBrush)files.Stroke!).Color, ((Avalonia.Media.ISolidColorBrush)git.Stroke!).Color);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheTwoLists_ShareTheHeight_AsTheSplitterBetweenThemIsMoved()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        var settings = new AppSettings();
        var w = Open(settings, Path.Combine(root, "a.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Any());
        var panel = Panel(w);
        Assert.InRange(panel.ListsSplit, 0.49, 0.51);
        Assert.True(panel.ListsSplitter.IsVisible);
        Assert.NotEqual(Avalonia.Media.Brushes.Transparent, panel.ListsSplitter.Background);
        w.UpdateLayout();
        double before = Unstaged(w).Bounds.Height;
        panel.ListsSplit = 0.75;
        panel.ListsSplitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent });
        w.UpdateLayout();
        Assert.True(Unstaged(w).Bounds.Height > before + 20, $"{before} -> {Unstaged(w).Bounds.Height}");
        Assert.InRange(settings.GitListsSplit, 0.74, 0.76);
        w.Close();

        // The next window has them so.
        var next = Open(settings, Path.Combine(root, "a.txt"));
        Assert.InRange(Panel(next).ListsSplit, 0.74, 0.76);
        next.Close();
    }

    [AvaloniaFact]
    public void TheChosenSideTab_IsOnePieceWithThePanelBelowIt()
    {
        // The tabs were set apart from the panel by a line under the chosen one too, and in another colour (user's report).
        var w = Open(new AppSettings());
        w.UpdateLayout();
        double Bottom(TabItem tab) => tab.TranslatePoint(new Point(0, tab.Bounds.Height), w)!.Value.Y;
        // A tab of the row next to the panel (the test's text shaper makes the words wider, and the tabs can wrap).
        var tabs = w.SideTabs.Items.OfType<TabItem>().Where(t => t.IsVisible).ToList();
        var chosen = tabs.MaxBy(Bottom)!;
        var other = tabs.Where(t => t != chosen).MaxBy(Bottom)!;
        w.SideTabs.SelectedItem = chosen;
        w.UpdateLayout();
        var host = w.SideTabs.GetVisualDescendants().OfType<ContentPresenter>().Single(c => c.Name == "PART_SelectedContentHost");
        double hostTop = host.TranslatePoint(default, w)!.Value.Y;
        Assert.Equal(1, host.BorderThickness.Top);
        Assert.True(Bottom(chosen) >= hostTop + host.BorderThickness.Top - 0.01, $"tab bottom {Bottom(chosen)}, panel top {hostTop}");
        Assert.True(Bottom(other) <= hostTop + 0.01, $"other tab bottom {Bottom(other)}, panel top {hostTop}");
        Assert.Equal(((Avalonia.Media.ISolidColorBrush)host.Background!).Color, ((Avalonia.Media.ISolidColorBrush)chosen.Background!).Color);
        // The chosen tab is drawn over the panel's line.
        var strip = w.SideTabs.GetVisualDescendants().OfType<ItemsPresenter>().First();
        Assert.True(strip.ZIndex > host.ZIndex);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheListOptions_AreTheFirstRow_OfBothTabs_AsRadioButtons()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository();
        var w = Open(new AppSettings(), Path.Combine(root, "a.txt"));
        Until(() => GitPanel.AllRows(Unstaged(w)).Any());
        w.UpdateLayout();
        var git = Panel(w).ListModes;
        double gitTop = git.TranslatePoint(default, w)!.Value.Y;
        w.SideTabs.SelectedItem = w.FilesTab;
        Pump();
        w.UpdateLayout();
        double filesTop = w.FileListModes.TranslatePoint(default, w)!.Value.Y;
        Assert.InRange(gitTop, filesTop - 0.5, filesTop + 0.5);
        Assert.All(git.Children.Concat(w.FileListModes.Children), option => Assert.Contains("option", option.Classes));

        // Radio buttons, a dot in the chosen one only: one excludes the others, and nothing in the row is a box, so
        // it is not taken for a second row of tabs (user's request: the segments of a framed group were).
        foreach (var options in new[] { git, w.FileListModes })
        {
            var buttons = options.Children.Cast<RadioButton>().ToList();
            Assert.Single(buttons, b => b.IsChecked == true);
            bool Dot(RadioButton b) => b.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(e => e.Name == "Dot").IsVisible;
            Assert.Equal(buttons.Select(b => b.IsChecked == true), buttons.Select(Dot));
            Assert.All(options.GetSelfAndVisualAncestors().TakeWhile(v => v is not TabControl).Concat(options.GetVisualDescendants())
                    .OfType<Border>(), border => Assert.Equal(default, border.BorderThickness));
        }
        w.Close();
    }
}
