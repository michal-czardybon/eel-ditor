using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;

namespace EelDitor.App.Tests;

/// <summary>Subversion in the Git tab: one list with boxes, commit and update with a server (a local repository), history and blame.</summary>
public partial class GitConsoleTests
{
    private static string SvnAdmin => Path.Combine(Path.GetDirectoryName(Executables.Find("svn.exe") ?? Executables.Find("svn")
        ?? @"C:\Program Files\TortoiseSVN\bin\svn.exe")!, OperatingSystem.IsWindows() ? "svnadmin.exe" : "svnadmin");

    private static bool SvnAvailable => SvnService.IsAvailable && File.Exists(SvnAdmin);

    /// <summary>A repository with a.txt, b.txt and src/c.txt, and two working copies of it.</summary>
    private static async Task<(string Mine, string Theirs, string Url)> SvnCopies()
    {
        SvnService.ConfigDirectory ??= Directory.CreateTempSubdirectory("eel-svn-config").FullName;
        string dir = NewDir(), repository = Path.Combine(dir, "repo"), url = new Uri(repository).AbsoluteUri;
        Process.Start(new ProcessStartInfo(SvnAdmin, ["create", repository]) { CreateNoWindow = true })!.WaitForExit();
        string mine = Path.Combine(dir, "mine"), theirs = Path.Combine(dir, "theirs");
        Assert.Equal(0, (await SvnService.CheckoutAsync(url, mine)).ExitCode);
        Directory.CreateDirectory(Path.Combine(mine, "src"));
        foreach (string file in new[] { "a.txt", "b.txt", "src/c.txt" }) File.WriteAllText(Path.Combine(mine, file), "1\n2\n3\n");
        await SvnCommitAll(mine, "start");
        Assert.Equal(0, (await SvnService.CheckoutAsync(url, theirs)).ExitCode);
        return (mine, theirs, url);
    }

    private static async Task SvnCommitAll(string root, string message)
    {
        var r = await SvnService.CommitAsync(root, message, (await SvnService.StatusAsync(root)).Status!.Entries);
        Assert.True(r.ExitCode == 0, r.Error);
    }

    private static CheckBox Box(MainWindow w, Func<object?, bool> of) =>
        Panel(w).GetVisualDescendants().OfType<ListBox>().First().GetVisualDescendants().OfType<CheckBox>().Single(b => of(b.Tag));

    private static CheckBox FileBox(MainWindow w, string name) => Box(w, t => t is GitRow r && r.Name == name);

    private static void Tick(CheckBox box)
    {
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static EelDitor.App.Documents.EditorDocument Active(MainWindow w) => ((EelDitor.App.Documents.OpenFilesModel)w.DataContext!).Active!;

    private static string[] ChosenNames(MainWindow w) => [.. Panel(w).Chosen.Select(e => e.RelativePath).Order(StringComparer.Ordinal)];

    [AvaloniaFact]
    public async Task Svn_TheBoxesChooseWhatIsCommitted_NewFilesAreNotTicked()
    {
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        foreach (string file in new[] { "a.txt", "b.txt", "src/c.txt" }) File.WriteAllText(Path.Combine(mine, file), "1\nchanged\n3\n");
        foreach (string file in new[] { "nowy.txt", "wynik.log" }) File.WriteAllText(Path.Combine(mine, file), "n\n");
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Rows(w, false).Count() == 5, () => Info(w) + string.Join(",", Rows(w, false).Select(r => r.Entry.RelativePath)) + w.GitConsole?.Text);
        w.UpdateLayout();
        Assert.Equal("Git/SVN", w.GitTab.Header);
        Assert.Equal(["a.txt", "b.txt", "src/c.txt"], ChosenNames(w));
        // Only what svn has: no staging, push or filter.
        var shown = Panel(w).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string).ToList();
        Assert.Contains("Update", shown);
        Assert.DoesNotContain("Push", shown);
        Assert.DoesNotContain("Stage", shown);
        Assert.False(Panel(w).ListsSplitter.IsVisible);

        Tick(FileBox(w, "b.txt"));
        Assert.Null(Box(w, t => t is SvnGroupRow { Group: "c" }).IsChecked); // some of them
        Tick(Box(w, t => t is GitFolderRow));
        Tick(FileBox(w, "nowy.txt"));
        Assert.Equal(["a.txt", "nowy.txt"], ChosenNames(w));
        // The choice holds when the status is read again.
        Click(w, Loc.T("Git.Rescan"));
        File.WriteAllText(Path.Combine(mine, "jeszcze.txt"), "n\n");
        Click(w, Loc.T("Git.Rescan"));
        Until(() => Rows(w, false).Count() == 6, () => Info(w) + string.Join(",", Rows(w, false).Select(r => r.Entry.RelativePath)) + w.GitConsole?.Text);
        Assert.Equal(["a.txt", "nowy.txt"], ChosenNames(w));

        Panel(w).CommitMessage = "część";
        Click(w, Loc.T("Git.Commit"));
        Until(() => Rows(w, false).Count() == 4, () => Info(w) + w.GitConsole?.Text);
        Assert.Equal(Loc.T("Git.Committed", "r2"), Info(w));
        Assert.Equal("", Panel(w).CommitMessage);
        Assert.Contains("svn commit", w.GitConsole!.Text);
        var (log, _) = await SvnService.LogAsync(mine);
        Assert.Equal(["/a.txt", "/nowy.txt"], log[0].Changes.Select(c => c.Path).Order());
        Assert.Equal([], ChosenNames(w)); // unticked files stay unticked
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_AClickComparesWithBase_AndAGitRepositoryHasItsOwnPanelAgain()
    {
        if (!SvnAvailable || !GitService.IsAvailable) return;
        var (mine, _, _) = await SvnCopies();
        string a = Path.Combine(mine, "a.txt");
        File.WriteAllText(a, "1\nchanged\n3\n");
        string git = await Init(NewDir()), g = Path.Combine(git, "g.txt");
        File.WriteAllText(g, "g\n");
        var w = Open(g, a);
        Until(() => Panel(w).Root == mine && Rows(w, false).Count() == 1);
        Panel(w).SelectRows(staged: false, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null);
        Assert.Contains(w.CurrentDiffView!.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("BASE: a.txt") == true);
        Assert.True(w.CurrentDiffView!.HasChanges);

        var picker = Panel(w).GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "GitRepositories");
        picker.SelectedItem = git;
        Until(() => Panel(w).Root == git && Rows(w, false).Any(r => r.Name == "g.txt"));
        Assert.True(Panel(w).ListsSplitter.IsVisible);
        Assert.Empty(Panel(w).GetVisualDescendants().OfType<ListBox>().First().GetVisualDescendants().OfType<CheckBox>());
        Assert.Contains("Push", Panel(w).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_ACommitBehindTheServer_OffersUpdate_AndAConflictIsSettledInTheEditor()
    {
        if (!SvnAvailable) return;
        var (mine, theirs, _) = await SvnCopies();
        File.WriteAllText(Path.Combine(theirs, "a.txt"), "1\ntheirs\n3\n");
        await SvnCommitAll(theirs, "theirs");
        string a = Path.Combine(mine, "a.txt");
        File.WriteAllText(a, "1\nmine\n3\n");
        var w = Open(a);
        Until(() => Rows(w, false).Count() == 1, () => Info(w) + string.Join(",", Rows(w, false).Select(r => r.Entry.RelativePath)) + w.GitConsole?.Text);
        using (var dialogs = new Answers("Update", Loc.T("Button.Ok")))
        {
            Panel(w).CommitMessage = "mine";
            Click(w, Loc.T("Git.Commit"));
            Until(() => dialogs.Messages.Count == 2, () => Info(w) + w.GitConsole?.Text);
            Assert.Equal([Loc.T("Svn.OutOfDate"), Loc.T("Svn.Conflicts")], dialogs.Messages);
        }
        Until(() => Active(w).GitConflict && Active(w).Document.Text.Contains("<<<<<<<"));
        Assert.Equal("mine", Panel(w).CommitMessage); // still to be committed
        Assert.Empty(ChosenNames(w));                 // svn refuses a file in conflict
        w.ScanConflicts();
        w.ResolveConflict(EelDitor.Core.Git.ConflictChoice.Both);
        var resolved = w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.T("Svn.MarkResolved")));
        resolved.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // A status read while svn resolves can still list its a.txt.mine for a moment.
        Until(() => Rows(w, false).ToList() is [{ Letter: "M" }], () => w.GitConsole?.Text ?? "");
        Assert.Equal("1\nmine\ntheirs\n3\n", File.ReadAllText(a).ReplaceLineEndings("\n"));
        Assert.Equal(["a.txt"], ChosenNames(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_HistoryLogAndBlame()
    {
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        string a = Path.Combine(mine, "a.txt");
        File.WriteAllText(a, "1\nsecond\n3\n");
        await SvnCommitAll(mine, "druga");
        var w = Open(a);
        Until(() => Panel(w).Root == mine);
        w.RunCommand("git.blame");
        Until(() => w.BlameMarginForTests!.Lines.Count >= 3);
        Assert.Equal(["r1", "r2", "r1"], w.BlameMarginForTests!.Lines.Take(3).Select(l => l.Hash));
        w.Editor.Document.Insert(0, "new\n");
        await w.RefreshBlameAsync();
        Assert.Equal(["0", "r1", "r2", "r1"], w.BlameMarginForTests!.Lines.Take(4).Select(l => l.Hash));
        w.Editor.Document.UndoStack.Undo();

        w.RunCommand("git.log");
        HistoryPanel? history = null;
        Until(() => (history = w.GetVisualDescendants().OfType<HistoryPanel>().SingleOrDefault()) is not null);
        w.UpdateLayout();
        // The panel is made anew when the revisions are read.
        Until(() => (history = w.BottomPanel as HistoryPanel)?.List.ItemCount == 2);
        w.UpdateLayout();
        var commits = history!.List;
        Assert.Equal(["r2", "r1"], commits.Items.OfType<GitCommit>().Select(c => c.Hash));
        commits.SelectedIndex = 0;
        history!.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.T("Git.LogShowChanges"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => w.CurrentDiffView is { HasChanges: true });
        w.CloseDiff();

        w.RunCommand("git.repoLog");
        Until(() => w.SvnLog is { Loaded.Count: 2 });
        var files = w.SvnLog!.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SvnFiles");
        Assert.Equal("/a.txt", files.Items.OfType<SvnChange>().Single().Path);
        files.SelectedIndex = 0;
        Until(() => w.CurrentDiffView is { HasChanges: true });
        w.SvnLog!.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_Checkout_FromTheMenu_OpensTheNewFolder()
    {
        if (!SvnAvailable) return;
        var (_, _, url) = await SvnCopies();
        string into = NewDir();
        var started = new List<string>();
        var before = MainWindow.StartSolutionWindow;
        MainWindow.StartSolutionWindow = started.Add;
        try
        {
            var w = Open();
            using (new Forms().Then("Checkout", url, into, "projekt żółw"))
            {
                w.RunCommand("file.checkout");
                Until(() => started.Count == 1, () => w.GitConsole?.Text ?? "");
            }
            Assert.Equal(Path.Combine(into, "projekt żółw"), started[0]);
            Assert.True(File.Exists(Path.Combine(started[0], "src", "c.txt")));
            w.Close();
        }
        finally { MainWindow.StartSolutionWindow = before; }
    }

    /// <summary>The menu of a row of the first list, opened by a right click on it.</summary>
    private static List<MenuItem> RowMenu(MainWindow w, Func<object?, bool> of)
    {
        w.UpdateLayout();
        var list = Panel(w).GetVisualDescendants().OfType<ListBox>().First();
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single(i => of(i.Content));
        var at = Avalonia.VisualExtensions.TranslatePoint(row, new Avalonia.Point(row.Bounds.Width / 2, row.Bounds.Height / 2), w)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(w, at, Avalonia.Input.MouseButton.Right);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(w, at, Avalonia.Input.MouseButton.Right);
        Until(() => list.ContextMenu!.IsOpen);
        return list.ContextMenu!.Items.OfType<MenuItem>().ToList();
    }

    private static void ClickItem(MainWindow w, List<MenuItem> menu, string key)
    {
        menu.Single(m => Equals(m.Header, Loc.T(key))).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Panel(w).GetVisualDescendants().OfType<ListBox>().First().ContextMenu!.Close();
    }

    [AvaloniaFact]
    public async Task Svn_TheMenusShowTheLogOfAFileOrFolder_AndBlame()
    {
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        string a = Path.Combine(mine, "a.txt"), c = Path.Combine(mine, "src", "c.txt");
        File.WriteAllText(c, "1\nsecond\n3\n");
        await SvnCommitAll(mine, "only c");
        File.WriteAllText(a, "x\n");
        File.WriteAllText(c, "1\nsecond\n3\n4\n");
        File.WriteAllText(Path.Combine(mine, "new.txt"), "n\n");
        var w = Open(a);
        Until(() => Rows(w, false).Count() == 3);
        ClickItem(w, RowMenu(w, i => i is GitRow { Name: "a.txt" }), "Git.FileRepoLog");
        Until(() => w.SvnLog is { Loaded.Count: 1 });
        Assert.Equal(1, w.SvnLog!.Loaded[0].Number);
        ClickItem(w, RowMenu(w, i => i is GitFolderRow), "Git.FolderLog");
        Until(() => w.SvnLog!.Loaded.Count == 2 && w.SvnLog.Loaded[0].Number == 2);
        Click(w, Loc.T("Git.Log")); // the whole one again
        Until(() => w.SvnLog!.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SvnPath").Text == "");
        w.SvnLog!.Close();
        Assert.DoesNotContain(RowMenu(w, i => i is GitRow { Name: "new.txt" }), m => Equals(m.Header, Loc.T("Git.Blame")));
        ClickItem(w, RowMenu(w, i => i is GitRow { Name: "c.txt" }), "Git.Blame");
        Until(() => w.BlameMarginForTests?.Lines.Count >= 4);
        Assert.Equal(c, Active(w).FilePath);
        Assert.Equal(["r1", "r2", "r1", "0"], w.BlameMarginForTests!.Lines.Take(4).Select(l => l.Hash));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Git_TheMenusShowTheLogOfAFileOrFolder_AndBlame()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir()), a = Path.Combine(root, "a.txt"), c = Path.Combine(root, "src", "c.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(c)!);
        File.WriteAllText(a, "a\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "first");
        File.WriteAllText(c, "c\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "second");
        File.WriteAllText(a, "a\nb\n");
        File.WriteAllText(c, "c\nd\n");
        var w = Open(a);
        Until(() => Rows(w, false).Count() == 2);
        ClickItem(w, RowMenu(w, i => i is GitFolderRow), "Git.FolderLog");
        var log = w.OwnedWindows.OfType<GitLogWindow>().Single();
        Until(() => log.Query.Path == "src");
        ClickItem(w, RowMenu(w, i => i is GitRow { Name: "a.txt" }), "Git.FileRepoLog");
        Until(() => log.Query.Path == "a.txt");
        Click(w, Loc.T("Git.Log"));
        Until(() => log.Query.Path is null);
        log.Close();
        ClickItem(w, RowMenu(w, i => i is GitRow { Name: "c.txt" }), "Git.Blame");
        Until(() => w.BlameMarginForTests?.Lines.Count >= 2);
        Assert.Equal(c, Active(w).FilePath);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_AWindowStartedForAWorkingCopy_SaysSvn()
    {
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        var w = Open(SingleInstance.GitArgumentPrefix + mine);
        Until(() => Panel(w).Root == mine);
        Assert.Equal(Loc.T("Mode.Svn"), w.ModeText);
        w.Close();
    }

    [AvaloniaFact]
    public async Task AFoldersBadge_NamesTheSystemOfItsRepository_AlsoOfOneCreatedLater_AndTheTabIsAlwaysGitSvn()
    {
        if (!GitService.IsAvailable) return;
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        var w = Open(SingleInstance.SolutionArgumentPrefix + dir);
        string Badge() => ((TextBlock)w.ModeBadge!.Child!).Text!;
        Assert.Equal(Loc.T("Mode.Folder"), Badge());
        await Git(dir, "init", "-q");
        w.SideTabs.SelectedItem = w.FilesTab;
        w.SideTabs.SelectedItem = w.GitTab;
        Until(() => Badge() == Loc.T("Mode.Folder") + " (Git)");
        Assert.Equal("Git/SVN", w.GitTab.Header);
        w.Close();
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        w = Open(SingleInstance.SolutionArgumentPrefix + mine);
        Assert.Equal(Loc.T("Mode.Folder") + " (SVN)", Badge());
        Assert.Equal("Git/SVN", w.GitTab.Header);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_RowsOfEveryKind_ShowWhatTheyAre_AndRevertAndTicksWork()
    {
        if (!SvnAvailable) return;
        var (mine, _, _) = await SvnCopies();
        string a = Path.Combine(mine, "a.txt"), b = Path.Combine(mine, "b.txt"), c = Path.Combine(mine, "src", "c.txt");
        File.WriteAllText(a, "1\nchanged\n3\n");
        File.Delete(b);
        File.WriteAllText(c, "x\n");
        File.WriteAllText(Path.Combine(mine, "new.txt"), "n\n");
        Directory.CreateDirectory(Path.Combine(mine, "folder"));
        File.WriteAllText(Path.Combine(mine, "folder", "in.txt"), "n\n");
        var w = Open(a);
        Until(() => Rows(w, false).Count() == 5);
        GitRow Row(string path) => Rows(w, false).Single(r => r.Entry.RelativePath == path);
        // A file deleted from the disk: what was in it.
        Panel(w).SelectRows(staged: false, r => r.Name == "b.txt");
        Until(() => w.CurrentDiffView is { HasChanges: true });
        // A folder has nothing to compare, and says so.
        Panel(w).SelectRows(staged: false, r => r.Entry.IsDirectory);
        Until(() => Info(w) == Loc.T("Svn.IsFolder", "folder") && w.CurrentDiffView is null);
        // A new file: all of it is new.
        Panel(w).SelectRows(staged: false, r => r.Name == "new.txt");
        Until(() => w.CurrentDiffView is { HasChanges: true });

        // The heading ticks and unticks its part; Space the selected rows; the ways to list the files keep the ticks.
        w.UpdateLayout();
        Tick(Box(w, t => t is SvnGroupRow { Group: "c" }));
        Tick(Box(w, t => t is SvnGroupRow { Group: "n" }));
        Assert.Equal(["folder", "new.txt"], ChosenNames(w));
        Panel(w).SelectRows(staged: false, r => r.Name is "a.txt" or "new.txt");
        var list = Panel(w).GetVisualDescendants().OfType<ListBox>().First();
        void Space() => list.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space });
        Space(); // one of them was ticked: both are
        Assert.Equal(["a.txt", "folder", "new.txt"], ChosenNames(w));
        Space();
        Assert.Equal(["folder"], ChosenNames(w));
        foreach (var mode in new[] { FileListMode.Name, FileListMode.Modified, FileListMode.Folders })
        {
            Panel(w).ListMode = mode;
            w.UpdateLayout();
            Assert.Equal(5, Rows(w, false).Count());
            Assert.Equal(["folder"], ChosenNames(w));
            Assert.False(FileBox(w, "new.txt").IsChecked);
        }

        // Revert, after a question; the deleted file comes back too.
        using (var dialogs = new Answers(Loc.T("Git.Discard")))
        {
            Panel(w).SelectRows(staged: false, r => r.Name is "a.txt" or "b.txt");
            ClickItem(w, RowMenu(w, i => i is GitRow { Name: "a.txt" }), "Git.Discard");
            Until(() => Rows(w, false).Count() == 3, () => w.GitConsole?.Text ?? "");
            Assert.Single(dialogs.Messages);
        }
        Assert.Equal("1\n2\n3\n", File.ReadAllText(a).ReplaceLineEndings("\n"));
        Assert.True(File.Exists(b));

        // Only a new folder is ticked: it goes with its file, the changed file stays.
        Panel(w).CommitMessage = "folder";
        Click(w, Loc.T("Git.Commit"));
        Until(() => Rows(w, false).Count() == 2, () => Info(w) + w.GitConsole?.Text);
        Assert.Equal(["/folder", "/folder/in.txt"], (await SvnService.LogAsync(mine)).Revisions[0].Changes.Select(x => x.Path).Order(StringComparer.Ordinal));
        // Nothing ticked: no commit, and it says why.
        Assert.Empty(ChosenNames(w));
        Panel(w).CommitMessage = "nothing";
        Assert.False(Panel(w).GetVisualDescendants().OfType<Button>().Single(x => Equals(x.Content, Loc.T("Git.Commit"))).IsEnabled);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Svn_AServerWithAPassword_IsAskedInADialog_AndCancelLeavesTheMessage()
    {
        string serve = Path.Combine(Path.GetDirectoryName(SvnAdmin)!, OperatingSystem.IsWindows() ? "svnserve.exe" : "svnserve");
        if (!SvnAvailable || !File.Exists(serve)) return;
        SvnService.ConfigDirectory ??= Directory.CreateTempSubdirectory("eel-svn-config").FullName;
        string dir = NewDir(), repository = Path.Combine(dir, "repo"), root = Path.Combine(dir, "wc");
        Process.Start(new ProcessStartInfo(SvnAdmin, ["create", repository]) { CreateNoWindow = true })!.WaitForExit();
        File.WriteAllText(Path.Combine(repository, "conf", "svnserve.conf"), "[general]\nanon-access = read\nauth-access = write\npassword-db = passwd\n");
        File.WriteAllText(Path.Combine(repository, "conf", "passwd"), "[users]\neel = tajne\n");
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = Process.Start(new ProcessStartInfo(serve, ["-d", "--foreground", "--listen-host", "127.0.0.1", "--listen-port", port.ToString(), "-r", dir]) { CreateNoWindow = true })!;
        try
        {
            for (int i = 0; i < 50 && (await SvnService.CheckoutAsync($"svn://127.0.0.1:{port}/repo", root)).ExitCode != 0; i++) await Task.Delay(100);
            string a = Path.Combine(root, "a.txt");
            File.WriteAllText(a, "1\n");
            var w = Open(a);
            Until(() => Rows(w, false).Count() == 1);
            w.UpdateLayout();
            Tick(FileBox(w, "a.txt"));
            Panel(w).CommitMessage = "first";
            using (var forms = new Forms().Then(Loc.T("Button.Cancel")))
            {
                Click(w, Loc.T("Git.Commit"));
                Until(() => Info(w) == Loc.T("Git.Failed"), () => Info(w) + w.GitConsole?.Text);
                Assert.Equal(1, forms.Opened);
            }
            Assert.Equal("first", Panel(w).CommitMessage);
            // The file was added on the way: still listed, now as a file of the repository.
            Until(() => Rows(w, false).Single().Letter == "A");
            using (var forms = new Forms().Then(Loc.T("Svn.SignIn"), "eel", "zle").Then(Loc.T("Svn.SignIn"), null, "tajne"))
            {
                Click(w, Loc.T("Git.Commit"));
                Until(() => !Rows(w, false).Any(), () => Info(w) + w.GitConsole?.Text);
                Assert.Equal(2, forms.Opened);
            }
            Assert.DoesNotContain("tajne", w.GitConsole!.Text);
            w.Close();
        }
        finally { server.Kill(); }
    }

    [AvaloniaFact]
    public async Task Svn_AWorkingCopyThatCannotBeRead_SaysWhatSvnSays()
    {
        if (!SvnAvailable) return;
        string root = NewDir(), a = Path.Combine(root, "a.txt");
        Directory.CreateDirectory(Path.Combine(root, ".svn"));
        File.WriteAllText(a, "1\n");
        var w = Open(a);
        Until(() => Info(w).Contains("svn: "), () => Info(w));
        w.Close();
    }
}
