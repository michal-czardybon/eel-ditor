using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>Stage / Unstage on the selected files, Push and Pull, branches, submodules, and the git console.</summary>
public partial class GitConsoleTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    private static async Task<string> Init(string dir)
    {
        await Git(dir, "init", "-q", "-b", "main");
        await Git(dir, "config", "user.email", "t@example.invalid");
        await Git(dir, "config", "user.name", "T");
        return dir;
    }

    private static MainWindow Open(params string[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), files);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        w.SideTabs.SelectedItem = w.GitTab;
        return w;
    }

    /// <summary>Runs the UI until <paramref name="done"/> holds (git runs in the background).</summary>
    private static void Until(Func<bool> done, Func<string>? what = null, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(done(), "timed out: " + what?.Invoke());
    }

    private static GitPanel Panel(MainWindow w) => w.GetVisualDescendants().OfType<GitPanel>().Single();

    private static IEnumerable<GitRow> Rows(MainWindow w, bool staged) =>
        GitPanel.AllRows(Panel(w).GetVisualDescendants().OfType<ListBox>().ElementAt(staged ? 1 : 0));

    private static void Click(MainWindow w, string label) =>
        Panel(w).GetVisualDescendants().OfType<Button>().First(b => (b.Content as string) == label)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task RepositoryPicker_SwitchesStatusAndCommitDraftWithoutSwitchingFiles()
    {
        if (!GitService.IsAvailable) return;
        string first = await Init(NewDir()), second = await Init(NewDir());
        string a = Path.Combine(first, "a.txt"), b = Path.Combine(second, "b.txt");
        File.WriteAllText(a, "one\n");
        File.WriteAllText(b, "two\n");
        var w = Open(a, b);
        Until(() => Panel(w).Root == second);
        var picker = Panel(w).GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "GitRepositories");
        Assert.Equal(new[] { first, second }.Order(StringComparer.OrdinalIgnoreCase), picker.Items.OfType<string>());
        Panel(w).CommitMessage = "second draft";
        picker.SelectedItem = first;
        Until(() => Panel(w).Root == first && Rows(w, staged: false).Any(r => r.Name == "a.txt"));
        Assert.Equal(b, ((OpenFilesModel)w.DataContext!).Active!.FilePath);
        Assert.Equal("", Panel(w).CommitMessage);
        Panel(w).CommitMessage = "first draft";
        picker.SelectedItem = second;
        Until(() => Panel(w).Root == second);
        Assert.Equal("second draft", Panel(w).CommitMessage);
        w.Close();
    }

    [AvaloniaFact]
    public async Task RepositoryLaunch_OpensGitWithoutReplacingTheSavedSession_EvenWhenAComparedFileIsOpened()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string file = Path.Combine(root, "a.txt");
        File.WriteAllText(file, "one\n");
        await Git(root, "add", "a.txt");
        string settingsDir = TestDirs.New();
        SettingsStore.UseDirectory(settingsDir);
        // The user's session elsewhere: the window started on the repository must leave it as it is.
        string mine = Path.Combine(NewDir(), "mine.txt");
        File.WriteAllText(mine, "mine\n");
        SettingsStore.SaveSession(new Session { ActivePath = mine, Files = [new SessionFile { Path = mine }] });

        var w = new MainWindow(new AppSettings(), [SingleInstance.GitArgumentPrefix + root]);
        w.Show();
        Until(() => Panel(w).Root == root && w.StartupCompleted);
        Assert.Same(w.GitTab, w.SideTabs.SelectedItem);
        Assert.Equal(Loc.T("Mode.Git"), w.ModeText);
        Assert.StartsWith(Path.GetFileName(root) + " — ", w.Title);
        var docs = ((OpenFilesModel)w.DataContext!).Documents;
        Assert.Empty(docs);
        Panel(w).SelectRows(staged: true, _ => true);
        Until(() => w.CurrentDiffView is not null);
        // The compared file is opened (the active document), but only to compare it.
        Assert.True(Assert.Single(docs).Temporary);
        Assert.Equal(file, ((OpenFilesModel)w.DataContext!).Active?.FilePath);
        for (int i = 0; i < 100; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); } // a delayed session save
        w.Close();
        // From this test's folder: while it awaits, another test may switch the shared settings folder.
        SettingsStore.UseDirectory(settingsDir);
        Assert.Equal(mine, SettingsStore.LoadSession().ActivePath);
    }

    [AvaloniaFact]
    public async Task StageAndUnstage_TheSelectedFiles_AndTheConsoleShowsTheCommands()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        File.WriteAllText(Path.Combine(root, "a.txt"), "one\n");
        await Git(root, "add", "a.txt");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(root, "a.txt"), "two\n");
        File.WriteAllText(Path.Combine(root, "b.txt"), "new\n");

        var w = Open(Path.Combine(root, "a.txt"));
        Until(() => Rows(w, staged: false).Count() == 2);
        var panel = Panel(w);
        Dispatcher.UIThread.RunJobs();
        // Each section has its own toolbar.
        var bars = panel.GetVisualDescendants().OfType<WrapPanel>().Where(p => p.Children.FirstOrDefault() is Button and not RadioButton)
            .Select(p => string.Join(' ', p.Children.OfType<Button>().Select(b => b.Content)));
        Assert.Equal(["Rescan Stage Pull Log …", $"Unstage Commit Push {Loc.T("Git.Console")}"], bars);
        Assert.False(panel.StageButton.IsEnabled);                     // nothing selected
        panel.SelectRows(staged: false, r => r.Name == "a.txt");
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.StageButton.IsEnabled);
        Click(w, "Stage");
        Until(() => Rows(w, staged: true).Any(r => r.Name == "a.txt"));
        Assert.Equal(["b.txt"], Rows(w, staged: false).Select(r => r.Name));   // only the selected one

        panel.SelectRows(staged: true, r => r.Name == "a.txt");
        Dispatcher.UIThread.RunJobs();
        Click(w, "Unstage");
        Until(() => !Rows(w, staged: true).Any());

        Click(w, Loc.T("Git.Console"));
        Dispatcher.UIThread.RunJobs();
        string text = w.GitConsole!.Text;
        Assert.Contains("$ git add -- a.txt", text);
        Assert.Contains("$ git restore --staged -- a.txt", text);
        Assert.Contains(Loc.T("Git.ConsoleDone"), text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Log_ShowsCommitAuthorsAndChangesFilesWhenAnotherCommitIsSelected()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt");
        File.WriteAllText(path, "first\n");
        await Git(root, "add", "a.txt");
        await Git(root, "commit", "-q", "--author", "Anna <anna@example.invalid>", "-m", "first commit");
        File.WriteAllText(Path.Combine(root, "b.txt"), "second\n");
        await Git(root, "add", "b.txt");
        await Git(root, "commit", "-q", "--author", "Jan <jan@example.invalid>", "-m", "second commit");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);
        Click(w, "Log");
        var log = Assert.Single(w.OwnedWindows.OfType<GitLogWindow>());
        var tables = log.GetVisualDescendants().OfType<ListBox>().ToArray();
        Assert.Equal(2, tables.Length);
        var commits = tables[0];
        var files = tables[1];
        Until(() => (files.ItemsSource as IEnumerable<GitCommitFile>)?.Any() == true);
        Assert.Equal(["Jan", "Anna"], commits.ItemsSource!.Cast<GitCommit>().Select(c => c.Author));
        Assert.Equal("b.txt", Assert.Single(files.ItemsSource!.Cast<GitCommitFile>()).Path);
        commits.SelectedIndex = 1;
        Until(() => files.ItemsSource?.Cast<GitCommitFile>().SingleOrDefault()?.Path == "a.txt");
        log.Close();
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_RefreshesTheOpenHeadComparison(bool stagedComparison)
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt");
        File.WriteAllText(path, "original\n");
        await Git(root, "add", "a.txt");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(path, "staged\n");
        await Git(root, "add", "a.txt");
        File.WriteAllText(path, "working\n");

        var w = Open(path);
        Until(() => Rows(w, staged: true).Any());
        if (stagedComparison) Panel(w).SelectRows(staged: true, _ => true);
        else w.RunCommand("diff.head");
        Until(() => w.CurrentDiffView is not null);
        var diff = w.CurrentDiffView!;
        Assert.Equal("original", diff.LeftEditor.Text.Trim());
        var right = diff.RightEditor.Document;
        Assert.Equal(stagedComparison ? "staged" : "working", right.Text.Trim());
        Assert.False(diff.Diff.Identical);

        Panel(w).CommitMessage = "update a";
        Click(w, "Commit");
        Until(() => diff.LeftEditor.Text.Trim() == "staged" && diff.Diff.Identical == stagedComparison);
        Assert.Same(diff, w.CurrentDiffView);
        Assert.Same(right, diff.RightEditor.Document);
        Assert.Equal(stagedComparison ? "staged" : "working", right.Text.Trim());
        w.Close();
    }

    private static Button Tool(MainWindow w, string id) => w.Toolbar.Children.OfType<Button>().Single(b => (string?)b.Tag == id);

    [AvaloniaFact]
    public async Task AnUnstagedChange_IsAnEditableGitComparison_AndOpenFileLeavesItForTheEditor()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt"), other = Path.Combine(root, "other.txt");
        File.WriteAllText(path, "one\ntwo\n");
        File.WriteAllText(other, "x\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(path, "one\nTWO\n");

        var w = Open(other);                                   // a.txt is not open
        Until(() => Rows(w, staged: false).Any());
        Panel(w).SelectRows(staged: false, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null);
        var diff = w.CurrentDiffView!;
        var doc = ((OpenFilesModel)w.DataContext!).Active!;
        // The working copy is the file itself, opened and editable (it was a read-only snapshot).
        Assert.Equal(path, doc.FilePath);
        Assert.True(diff.RightEditable);
        Assert.Same(doc.Document, diff.RightEditor.Document);
        // A comparison with git: its button is down; "with disk" is about this file.
        Assert.True(Assert.IsType<ToggleButton>(Tool(w, "diff.head")).IsChecked);
        Assert.True(Tool(w, "diff.disk").IsEnabled);

        // Alt+Right on the change takes the index's version back.
        w.RunCommand("diff.next");
        Dispatcher.UIThread.RunJobs();
        w.RunCommand("diff.copyRight");
        Assert.Equal("one\ntwo\n", doc.Document.Text.Replace("\r\n", "\n"));

        // "Open file": the file in the editor, not the comparison again.
        Panel(w).RequestOpen(Rows(w, staged: false).Single(r => r.Name == "a.txt"));
        Until(() => w.CurrentDiffView is null);
        for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.Null(w.CurrentDiffView);
        Assert.Same(doc, ((OpenFilesModel)w.DataContext!).Active);
        Assert.False(Assert.IsType<ToggleButton>(Tool(w, "diff.head")).IsChecked);
        w.Close();
    }

    /// <summary>
    /// A file sent by another start ("Open with" in Explorer) while the Git tab shows a comparison: the file is shown,
    /// not the comparison of the other one. Also when the file is the compared one, or is open already.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("new in the repository", false)]
    [InlineData("new outside", false)]
    [InlineData("open already", false)]
    [InlineData("the compared one", false)]
    [InlineData("new in the repository", true)]
    [InlineData("open already", true)]
    public async Task AFileFromAnotherStart_IsShown_NotTheGitTabsComparison(string which, bool staged)
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt"), other = Path.Combine(root, "other.txt");
        File.WriteAllText(path, "one\n");
        File.WriteAllText(other, "x\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(path, "changed\n");
        if (staged) await Git(root, "add", "a.txt");
        string target = which switch
        {
            "new in the repository" => Path.Combine(root, "new.txt"),
            "new outside" => Path.Combine(NewDir(), "outside.txt"),
            "open already" => other,
            _ => path,
        };
        if (!File.Exists(target)) File.WriteAllText(target, "target\n");

        var w = Open(other);
        Until(() => Rows(w, staged).Any(r => r.Name == "a.txt"));
        Panel(w).SelectRows(staged, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null);

        var opening = w.OpenFromOtherInstanceAsync([target]);
        Until(() => opening.IsCompleted, () => "open");
        // Whatever the Git tab does afterwards (it rescans when a file is opened) must not bring the comparison back.
        var until = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.Null(w.CurrentDiffView);
        Assert.Equal(target, ((OpenFilesModel)w.DataContext!).Active!.FilePath);
        w.Close();
    }

    /// <summary>A rescan selects the same row again in the new list; that is not a click and shows nothing.</summary>
    [AvaloniaFact]
    public async Task AClosedComparison_StaysClosed_WhenTheGitTabRescans()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt");
        File.WriteAllText(path, "one\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(path, "changed\n");

        var w = Open(path);
        Until(() => Rows(w, staged: false).Any());
        Panel(w).SelectRows(staged: false, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null);
        w.RunCommand("diff.close");
        Assert.Null(w.CurrentDiffView);
        File.WriteAllText(Path.Combine(root, "b.txt"), "new\n");   // the rescan finds something new
        Panel(w).RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.F5 });
        Until(() => Rows(w, staged: false).Any(r => r.Name == "b.txt"));
        var until = DateTime.UtcNow.AddSeconds(1);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.Null(w.CurrentDiffView);
        w.Close();
    }

    [AvaloniaFact]
    public async Task AStagedChange_MakesTheComparedFileTheActiveDocument()
    {
        if (!GitService.IsAvailable) return;
        string root = await Init(NewDir());
        string path = Path.Combine(root, "a.txt"), other = Path.Combine(root, "other.txt");
        File.WriteAllText(path, "one\n");
        File.WriteAllText(other, "x\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(path, "staged\n");
        await Git(root, "add", "a.txt");

        var w = Open(other);                                   // a.txt is not open, other.txt is active
        Until(() => Rows(w, staged: true).Any());
        Panel(w).SelectRows(staged: true, r => r.Name == "a.txt");
        Until(() => w.CurrentDiffView is not null);
        Assert.Equal(path, ((OpenFilesModel)w.DataContext!).Active!.FilePath);
        Assert.True(Assert.IsType<ToggleButton>(Tool(w, "diff.head")).IsChecked);
        Assert.True(Tool(w, "diff.disk").IsEnabled);           // about a.txt, not other.txt
        w.Close();
    }

    [AvaloniaFact]
    public async Task PushAndPull_ShowGitsAnswer_AndDivergedBranchesAreAskedAbout()
    {
        if (!GitService.IsAvailable) return;
        string remote = NewDir();
        await Git(remote, "init", "-q", "--bare", "-b", "main");
        string mine = await Init(NewDir());
        await Git(mine, "remote", "add", "origin", remote);
        File.WriteAllText(Path.Combine(mine, "a.txt"), "one\n");
        await Git(mine, "add", "a.txt");
        await Git(mine, "commit", "-q", "-m", "init");
        await Git(mine, "push", "-q", "-u", "origin", "main");
        string theirs = NewDir();
        await Git(theirs, "clone", "-q", remote, ".");
        await Git(theirs, "config", "user.email", "t@example.invalid");
        await Git(theirs, "config", "user.name", "T");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null, () => "root");

        // Push: the console opens with what git said.
        File.WriteAllText(Path.Combine(mine, "b.txt"), "mine\n");
        await Git(mine, "add", "b.txt");
        await Git(mine, "commit", "-q", "-m", "mine");
        Click(w, "Push");
        Until(() => w.GitConsole?.Text.Contains(Loc.T("Git.ConsoleDone")) == true, () => "push: " + w.GitConsole?.Text);
        Assert.Contains("$ git push", w.GitConsole!.Text);

        // Pull fast-forwards: the other clone's commit arrives and the open file is reloaded.
        await Git(theirs, "pull", "-q");
        File.WriteAllText(Path.Combine(theirs, "a.txt"), "theirs\n");
        await Git(theirs, "commit", "-q", "-am", "theirs");
        await Git(theirs, "push", "-q");
        Click(w, "Pull");   // a fast-forward: no question
        Until(() => Info(w) == Loc.T("Git.Pulled"), () => "pull: " + w.GitConsole?.Text);
        // Line ends as core.autocrlf checks them out.
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(mine, "a.txt")).Trim());
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FileName == "a.txt");
        Until(() => doc.Document.Text.Trim() == "theirs", () => "reload: " + doc.Document.Text);

        // Both sides have new commits: nothing happens without the user's choice.
        File.WriteAllText(Path.Combine(theirs, "a.txt"), "theirs again\n");
        await Git(theirs, "commit", "-q", "-am", "theirs again");
        await Git(theirs, "push", "-q");
        File.WriteAllText(Path.Combine(mine, "c.txt"), "mine again\n");
        await Git(mine, "add", "c.txt");
        await Git(mine, "commit", "-q", "-m", "mine again");
        using (var dialogs = new Answers(Loc.T("Button.Cancel")))
        {
            Click(w, "Pull");
            Until(() => Info(w) == Loc.T("Git.PullCancelled"), () => Info(w));
            Assert.Contains(Loc.T("Git.PullDiverged", 1, 1), Assert.Single(dialogs.Messages));
        }
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(mine, "a.txt")).Trim());
        w.Close();
    }

    private static string Info(MainWindow w) =>
        Panel(w).Children.OfType<TextBlock>().Single().Text ?? "";

    /// <summary>Answers the dialogs that open with the buttons of the given names, in order.</summary>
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
            Messages.Add(dialog.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault()?.Text ?? "");
            string wanted = _buttons.Count > 0 ? _buttons.Dequeue() : "";
            var button = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == wanted);
            if (button is null) dialog.Close();
            else button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        public void Dispose() => Dialogs.DialogOpened -= Opened;
    }

    /// <summary>A clone "mine" of a bare repository, and a second clone "theirs" that pushes to it.</summary>
    private static async Task<(string Mine, string Theirs)> TwoClones()
    {
        string remote = NewDir();
        await Git(remote, "init", "-q", "--bare", "-b", "main");
        string mine = await Init(NewDir());
        await Git(mine, "config", "core.autocrlf", "false");
        await Git(mine, "remote", "add", "origin", remote);
        File.WriteAllText(Path.Combine(mine, "a.txt"), "one\ntwo\nthree\nfour\nfive\n");
        await Git(mine, "add", "a.txt");
        await Git(mine, "commit", "-q", "-m", "init");
        await Git(mine, "push", "-q", "-u", "origin", "main");
        string theirs = NewDir();
        await Git(theirs, "clone", "-q", "-c", "core.autocrlf=false", remote, ".");
        await Git(theirs, "config", "user.email", "t@example.invalid");
        await Git(theirs, "config", "user.name", "T");
        return (mine, theirs);
    }

    private static async Task Push(string dir, string file, string content)
    {
        File.WriteAllText(Path.Combine(dir, file), content);
        await Git(dir, "add", file);
        await Git(dir, "commit", "-q", "-m", "change " + file);
        await Git(dir, "push", "-q");
    }

    [AvaloniaFact]
    public async Task TheLog_RefreshesWithF5AndItsButton_AndPulls_AskingOverTheLog()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        w.RunCommand("git.repoLog");
        var log = Assert.Single(w.OwnedWindows.OfType<GitLogWindow>());
        Until(() => log.Commits.Count == 1, () => "log");
        Button LogButton(string text) => log.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text);

        // Commits made outside the log appear on Refresh, or on F5.
        File.WriteAllText(Path.Combine(mine, "c.txt"), "mine\n");
        await Git(mine, "add", "c.txt");
        await Git(mine, "commit", "-q", "-m", "mine");
        LogButton(Loc.T("Git.LogRefresh")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Until(() => log.Commits.Count == 2, () => "refresh: " + log.Commits.Count);
        File.WriteAllText(Path.Combine(mine, "d.txt"), "mine\n");
        await Git(mine, "add", "d.txt");
        await Git(mine, "commit", "-q", "-m", "mine again");
        log.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.F5 });
        Until(() => log.Commits.Count == 3, () => "F5: " + log.Commits.Count);

        // Pull of diverged branches: the question opens over the log, and the merged commits are listed.
        await Push(theirs, "b.txt", "theirs\n");
        var owners = new List<WindowBase?>();
        void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            owners.Add(dialog.Owner);
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Merge")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });
        Dialogs.DialogOpened += Opened;
        try
        {
            LogButton(Loc.T("Git.Pull")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Until(() => log.Commits.Any(c => c.Subject == "change b.txt"), () => Info(w) + w.GitConsole?.Text);
        }
        finally { Dialogs.DialogOpened -= Opened; }
        Assert.Same(log, Assert.Single(owners));
        Assert.True(File.Exists(Path.Combine(mine, "b.txt")));
        Assert.Equal(Loc.T("Git.Pulled"), Info(w));
        log.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Pull_OverUncommittedChanges_OffersToStashThem()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Push(theirs, "a.txt", "ONE\ntwo\nthree\nfour\nfive\n");
        string path = Path.Combine(mine, "a.txt");
        File.WriteAllText(path, "one\ntwo\nthree\nfour\nFIVE\n");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);
        using var dialogs = new Answers("Stash + Pull");
        Click(w, "Pull");
        Until(() => Info(w) == Loc.T("Git.Pulled"), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal("ONE\ntwo\nthree\nfour\nFIVE\n", File.ReadAllText(path));
        Assert.Contains("$ git merge --ff-only --autostash @{u}", w.GitConsole!.Text);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("Rebase", 1)]
    [InlineData("Merge", 2)]
    public async Task Pull_OfDivergedBranches_RebasesOrMerges(string choice, int parents)
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Push(theirs, "b.txt", "theirs\n");
        File.WriteAllText(Path.Combine(mine, "c.txt"), "mine\n");
        await Git(mine, "add", "c.txt");
        await Git(mine, "commit", "-q", "-m", "mine");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using var dialogs = new Answers(choice);
        Click(w, "Pull");
        Until(() => Info(w) == Loc.T("Git.Pulled"), () => Info(w) + w.GitConsole?.Text);
        Assert.True(File.Exists(Path.Combine(mine, "b.txt")));
        var head = (await GitService.LogAsync(mine, max: 1))[0];
        Assert.Equal(parents, head.Parents.Count);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Pull_ThatStopsOnAConflict_CanBeAborted_OrLeftForTheMenu()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Push(theirs, "a.txt", "theirs\n");
        string path = Path.Combine(mine, "a.txt");
        File.WriteAllText(path, "mine\n");
        await Git(mine, "commit", "-q", "-am", "mine");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);
        using (new Answers("Rebase", "Abort"))
        {
            Click(w, "Pull");
            Until(() => Info(w) == Loc.T("Git.PullAborted"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.Equal(GitOperation.None, GitService.OperationInProgress(mine));
        Assert.Equal("mine\n", File.ReadAllText(path));

        using (var dialogs = new Answers("Merge", Loc.T("Git.PullResolve")))
        {
            Click(w, "Pull");
            Until(() => dialogs.Messages.Count == 2 && Panel(w).BranchText.Contains(Loc.T("Git.OperationInProgress", "merge")), () => Info(w) + Panel(w).BranchText);
        }
        Assert.Contains("<<<<<<<", File.ReadAllText(path));
        var headers = (await MoreMenu(w, mine)).Select(Text).ToList();
        Assert.Contains(Loc.T("Git.ContinueOperation", "merge"), headers);
        Assert.Contains(Loc.T("Git.AbortOperation", "merge"), headers);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Pull_ThatMovesASubmodule_OffersToUpdateIt()
    {
        if (!GitService.IsAvailable) return;
        string library = await Init(NewDir());
        await Git(library, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(library, "lib.txt"), "v1\n");
        await Git(library, "add", "lib.txt");
        await Git(library, "commit", "-q", "-m", "v1");
        var (mine, theirs) = await TwoClones();
        // git refuses to clone a submodule from a local path unless told to.
        await Git(theirs, "-c", "protocol.file.allow=always", "submodule", "add", "-q", library, "lib");
        await Git(theirs, "commit", "-q", "-m", "add lib");
        await Git(theirs, "push", "-q");
        await Git(mine, "pull", "-q");
        await Git(mine, "-c", "protocol.file.allow=always", "submodule", "update", "-q", "--init");

        File.WriteAllText(Path.Combine(library, "lib.txt"), "v2\n");
        await Git(library, "commit", "-q", "-am", "v2");
        await Git(Path.Combine(theirs, "lib"), "pull", "-q");
        await Git(theirs, "commit", "-q", "-am", "lib v2");
        await Git(theirs, "push", "-q");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        string file = Path.Combine(mine, "lib", "lib.txt");
        using var dialogs = new Answers(Loc.T("Git.SubmodulesUpdate"));
        Click(w, "Pull");
        // Read once git is done: while it replaces the file there is none for a moment.
        Until(() => w.GitConsole?.Text is { } text && text[Math.Max(0, text.IndexOf("$ git submodule update", StringComparison.Ordinal))..] is var last
            && last.StartsWith("$ git submodule update") && last.Contains(Loc.T("Git.ConsoleDone")), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal("v2", File.ReadAllText(file).Trim());
        Assert.Contains(Loc.T("Git.SubmodulesChanged", "lib"), Assert.Single(dialogs.Messages));
        Assert.Contains("$ git submodule update --init --recursive -- lib", w.GitConsole!.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheBranchMenu_SwitchesBranches()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Git(theirs, "switch", "-q", "-c", "their_work");
        await Git(theirs, "push", "-q", "-u", "origin", "their_work");
        await Git(mine, "fetch", "-q");
        await Git(mine, "branch", "side");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        var building = w.BuildBranchMenuAsync(mine);
        Until(() => building.IsCompleted);
        var menu = await building;
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["main", "side", Loc.T("Git.RemoteBranches"), Loc.T("Git.NewBranch")], items.Select(Text));
        Assert.False(items[0].IsEnabled);                               // the current one
        var remote = Assert.Single(items[2].Items.OfType<MenuItem>());  // origin/main has a local branch
        Assert.Equal("origin/their_work", Text(remote));

        items[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Until(() => Panel(w).BranchText.Contains("side"), () => Panel(w).BranchText);
        remote.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Until(() => Panel(w).BranchText.Contains("their_work"), () => Panel(w).BranchText);
        w.Close();
    }

    private static string? Text(MenuItem i) => (i.Header as TextBlock)?.Text ?? i.Header as string;

    private static async Task<List<MenuItem>> MoreMenu(MainWindow w, string root)
    {
        var building = w.BuildGitMoreMenuAsync(root);
        Until(() => building.IsCompleted);
        return (await building).Items.OfType<MenuItem>().ToList();
    }

    private static MenuItem Item(IEnumerable<MenuItem> items, string key) => items.Single(i => Text(i) == Loc.T(key));

    private static void Choose(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

    private static async Task<string> Out(string dir, params string[] args) =>
        System.Text.Encoding.UTF8.GetString((await GitService.Run(dir, args, CancellationToken.None)).Output).Trim();

    private static async Task Commit(string dir, string file, string content)
    {
        File.WriteAllText(Path.Combine(dir, file), content);
        await Git(dir, "add", file);
        await Git(dir, "commit", "-q", "-m", "change " + file);
    }

    [AvaloniaFact]
    public async Task Push_OfANewBranch_OffersToSetTheUpstream()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        await Git(mine, "switch", "-q", "-c", "feature");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using var dialogs = new Answers("Push");
        Click(w, "Push");
        Until(() => Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal(Loc.T("Git.PushSetUpstream", "feature", "origin"), Assert.Single(dialogs.Messages));
        Assert.Equal("origin/feature", await Out(mine, "rev-parse", "--abbrev-ref", "feature@{u}"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Amend_ReplacesTheLastCommit_AndPushOffersToOverwriteIt()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        string path = Path.Combine(mine, "a.txt");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);
        Panel(w).Amend = true;
        Until(() => Panel(w).CommitMessage == "init", () => Panel(w).CommitMessage);
        Panel(w).Amend = false;                       // unticked: the old message goes away
        Assert.Equal("", Panel(w).CommitMessage);
        Panel(w).Amend = true;
        Until(() => Panel(w).CommitMessage == "init");
        Panel(w).CommitMessage = "init, better";
        using (new Answers("Amend"))                  // it is on the server already
        {
            Click(w, "Commit");
            Until(() => Info(w).StartsWith(Loc.T("Git.Committed", "").Split(' ')[0]) && Info(w) != Loc.T("Git.Committing"),
                () => Info(w) + w.GitConsole?.Text);
        }
        Assert.False(Panel(w).Amend);
        Assert.Equal("init, better", await Out(mine, "log", "--format=%s"));
        // The new commit is named, and the console (opened by the commit) shows what git said.
        Assert.Equal(Loc.T("Git.Committed", (await Out(mine, "rev-parse", "HEAD"))[..8]), Info(w));
        Assert.NotNull(w.GitConsole);
        Assert.Contains("$ git commit --amend -m", w.GitConsole!.Text);

        using (var dialogs = new Answers("Force push"))
        {
            Click(w, "Push");
            Until(() => dialogs.Messages.Count == 1 && Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
            Assert.Contains("init", dialogs.Messages[0]);
        }
        await Git(theirs, "fetch", "-q");
        Assert.Equal("init, better", await Out(theirs, "log", "--format=%s", "origin/main"));
        Assert.Contains("$ git push --force-with-lease=main:", w.GitConsole!.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Push_OverSomebodyElsesCommits_OffersPullOnly()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Push(theirs, "b.txt", "theirs\n");
        await Commit(mine, "c.txt", "mine\n");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using var dialogs = new Answers(Loc.T("Button.Cancel"));
        Click(w, "Push");
        Until(() => dialogs.Messages.Count == 1, () => Info(w) + w.GitConsole?.Text);
        Assert.Contains("change b.txt", dialogs.Messages[0]);
        Assert.StartsWith(Loc.T("Git.PushBehind", "").Split('\n')[0], dialogs.Messages[0]);
        Assert.DoesNotContain("force", w.GitConsole!.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheMoreMenu_Stashes_Merges_AndDeletesBranches()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        string path = Path.Combine(mine, "a.txt");
        await Git(mine, "switch", "-q", "-c", "side");
        await Commit(mine, "s.txt", "side\n");
        await Git(mine, "switch", "-q", "main");
        File.WriteAllText(Path.Combine(mine, "new.txt"), "new\n");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);

        var items = await MoreMenu(w, mine);
        Assert.False(Item(items, "Git.StashPop").IsEnabled);
        using (new Answers(Loc.T("Button.Ok")))
        {
            Choose(Item(items, "Git.StashPush"));
            Until(() => !File.Exists(Path.Combine(mine, "new.txt")), () => w.GitConsole?.Text ?? "");
        }
        Until(() => w.GitConsole!.Text.Contains(Loc.T("Git.ConsoleDone")));
        items = await MoreMenu(w, mine);
        Assert.Single(Item(items, "Git.Stashes").Items);
        Choose(Item(items, "Git.StashPop"));
        Until(() => File.Exists(Path.Combine(mine, "new.txt")), () => w.GitConsole?.Text ?? "");

        var merge = Item(await MoreMenu(w, mine), "Git.MergeBranch").Items.OfType<MenuItem>().Single(i => Text(i) == "side");
        using (new Answers("Merge"))
        {
            Choose(merge);
            Until(() => Info(w) == Loc.T("Git.Merged"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.True(File.Exists(Path.Combine(mine, "s.txt")));

        var delete = Item(await MoreMenu(w, mine), "Git.DeleteBranch").Items.OfType<MenuItem>().Single(i => Text(i) == "side");
        using (new Answers(Loc.T("Git.Delete")))
        {
            Choose(delete);
            Until(() => Info(w) == Loc.T("Git.BranchDeleted"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.Equal("main", await Out(mine, "branch", "--format=%(refname:short)"));
        w.Close();
    }

    [Fact]
    public void PolishPullMessage_IsPolish()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("EelDitor.App.Lang.pl.json")!;
        Assert.DoesNotContain("izpolnjeny", new StreamReader(stream).ReadToEnd()); // it was Interslavic
    }
}
