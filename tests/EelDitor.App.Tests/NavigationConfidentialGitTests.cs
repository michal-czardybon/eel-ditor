using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>Back/Forward between documents, confidential documents, and the repository log with blame.</summary>
public class NavigationConfidentialGitTests
{
    private static (MainWindow W, List<EditorDocument> Docs) Open(string dir, params (string Name, string Text)[] files)
    {
        Directory.CreateDirectory(dir);
        var paths = files.Select(f => { string p = Path.Combine(dir, f.Name); File.WriteAllText(p, f.Text); return p; }).ToArray();
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = false, WindowWidth = 900, WindowHeight = 600 }, paths);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle();
        var all = ((OpenFilesModel)w.DataContext!).Documents;
        return (w, paths.Select(p => all.Single(d => d.FilePath == p)).ToList());
    }

    private static (MainWindow W, List<EditorDocument> Docs) Open(params (string Name, string Text)[] files) => Open(TestDirs.New(), files);

    private static void Settle()
    {
        for (int i = 0; i < 6; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static bool Until(Func<bool> done, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        return done();
    }

    // ---------------------------------------------------------------- Back / Forward

    [Fact]
    public void History_GoesBackAndForward_LikeUndoAndRedo()
    {
        EditorDocument D() => new(new AvaloniaEdit.Document.TextDocument(""), null);
        var (a, b, c) = (D(), D(), D());
        var h = new NavigationHistory();
        h.Visit(a, b);
        h.Visit(b, c);
        Assert.Same(b, h.Back());
        Assert.Same(a, h.Back());
        Assert.Null(h.Back());
        Assert.Same(b, h.Forward());
        Assert.Same(c, h.Forward());
        Assert.Null(h.Forward());
        // A document shown anew is the last one, right after the one it was opened from; a closed document drops out.
        h.Back();
        h.Visit(b, a);
        Assert.Equal([c, b, a], h.Items);
        Assert.Null(h.ForwardTarget);
        Assert.Same(b, h.BackTarget);
        h.Remove(b);
        Assert.Same(c, h.BackTarget);
    }

    [AvaloniaFact]
    public void AltLeftAndRight_AndTheHeaderButtons_GoBetweenTheDocumentsShown()
    {
        var (w, docs) = Open(("a.md", "a"), ("b.md", "b"), ("c.md", "c"));
        w.Activate(docs[0]);
        w.Activate(docs[1]);
        w.Activate(docs[2]);
        Settle();
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Settle();
        Assert.Same(docs[1], ((OpenFilesModel)w.DataContext!).Active);
        w.DocHeader.BackButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.Same(docs[0], ((OpenFilesModel)w.DataContext!).Active);
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Settle();
        Assert.Same(docs[1], ((OpenFilesModel)w.DataContext!).Active);
        Assert.Contains("c.md", ToolTip.GetTip(w.DocHeader.ForwardButton)?.ToString());
        w.Close();
    }

    [AvaloniaFact]
    public void AltLeftInATable_StillMovesTheColumn()
    {
        var (w, docs) = Open(("a.md", "x"), ("t.md", "| a | b |\n|---|---|\n| c | d |\n"));
        w.Activate(docs[0]);
        w.Activate(docs[1]);
        Settle();
        w.Editor.CaretOffset = docs[1].Document.Text.IndexOf("d |", StringComparison.Ordinal);
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Settle();
        Assert.Same(docs[1], ((OpenFilesModel)w.DataContext!).Active);
        Assert.StartsWith("| b | a |", docs[1].Document.Text);
        w.Close();
    }

    // ---------------------------------------------------------------- confidential

    [Fact]
    public void TheGuard_HidesOnTheMomentOfIdleAndOfACallStarting()
    {
        var idle = TimeSpan.Zero;
        bool call = false;
        var guard = new ConfidentialGuard(() => idle, () => call);
        int hides = 0;
        guard.HideRequested += () => hides++;
        guard.Check();
        Assert.Equal(0, hides);
        idle = TimeSpan.FromSeconds(61);
        guard.Check();
        guard.Check();                        // still idle: once
        Assert.Equal(1, hides);
        idle = TimeSpan.Zero;
        guard.Check();
        call = true;
        guard.Check();
        guard.Check();                        // still in the call: once (shown again during the call, it stays)
        Assert.Equal(2, hides);
    }

    [AvaloniaFact]
    public void MarkingAConfidentialDocument_WhereBackupsAreNotEncrypted_SaysSo()
    {
        // After a macOS user's report: on macOS and Linux backups are plain text, so hidden on screen is not hidden on
        // disk; marking a document confidential says so. On Windows (encrypted backups) nothing is asked.
        var (w, docs) = Open(("secret.md", "PIN 1234"), ("other.md", "x"));
        var shown = new List<string>();
        void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            shown.Add(string.Join("\n", dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)));
            dialog.Close();
        });
        Dialogs.DialogOpened += Opened;
        try
        {
            MainWindow.BackupsEncryptedForTests = true;
            w.SetConfidential(docs[0], true);
            Settle();
            Assert.Empty(shown);
            MainWindow.BackupsEncryptedForTests = false;
            w.SetConfidential(docs[1], true);
            Settle();
            Assert.Contains(Loc.T("Panel.ConfidentialNotEncrypted"), Assert.Single(shown));
            w.SetConfidential(docs[1], false); // unmarking asks nothing
            Settle();
            Assert.Single(shown);
        }
        finally
        {
            Dialogs.DialogOpened -= Opened;
            MainWindow.BackupsEncryptedForTests = null;
        }
        w.Close();
    }

    [AvaloniaFact]
    public void AConfidentialDocument_IsCovered_AndShownAgainByTheLinkOrByOpenFiles()
    {
        var (w, docs) = Open(("secret.md", "PIN 1234"), ("other.md", "x"));
        w.Activate(docs[0]);
        w.SetConfidential(docs[0], true);
        Settle();
        Assert.False(w.ConfidentialCover.IsVisible);           // marked, not hidden yet
        w.HideConfidential();
        Settle();
        Assert.True(w.ConfidentialCover.IsVisible);
        Assert.False(w.Editor.IsHitTestVisible);
        w.ConfidentialShow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.False(w.ConfidentialCover.IsVisible);

        // Hidden again, another document shown and back through Open files: shown.
        w.HideConfidential();
        w.Activate(docs[1]);
        Settle();
        Assert.False(w.ConfidentialCover.IsVisible);           // the other document is not confidential
        w.Activate(docs[0]);
        Settle();
        Assert.True(w.ConfidentialCover.IsVisible);            // switching back is not choosing it in Open files
        w.FilesTree.SelectedItem = docs[1];
        Settle();
        w.FilesTree.SelectedItem = docs[0];
        Settle();
        Assert.False(w.ConfidentialCover.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void TheSecondaryPane_OfAConfidentialDocument_IsCoveredToo()
    {
        var (w, docs) = Open(("main.md", "x"), ("secret.md", "PIN 1234"));
        w.Activate(docs[0]);
        w.OpenSecondaryPane(docs[1]);
        w.SetConfidential(docs[1], true);
        w.HideConfidential();
        Settle();
        Assert.False(w.ConfidentialCover.IsVisible);
        Assert.True(w.PreviewConfidentialCover.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void AConfidentialDocument_ComesBackHiddenAfterARestart()
    {
        string dir = TestDirs.New();
        string settings = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "secret.md");
        File.WriteAllText(path, "PIN 1234");
        SettingsStore.UseDirectory(settings);
        var w = new MainWindow(new AppSettings { WindowWidth = 900 }, [path]);
        w.Show();
        Until(() => w.StartupCompleted);
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        w.SetConfidential(doc, true);
        w.Close();
        Settle();

        SettingsStore.UseDirectory(settings);
        var again = new MainWindow(new AppSettings { WindowWidth = 900 }, []);
        again.Show();
        Assert.True(Until(() => again.StartupCompleted && ((OpenFilesModel)again.DataContext!).Documents.Any(d => d.FilePath == path)));
        Settle();
        var restored = ((OpenFilesModel)again.DataContext!).Documents.Single(d => d.FilePath == path);
        Assert.True(restored.Confidential);
        Assert.True(restored.ConfidentialHidden);
        again.Close();
    }

    // ---------------------------------------------------------------- git log and blame

    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    private static async Task<string> RepoAsync()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        await Git(dir, "init", "-q", "-b", "main");
        await Git(dir, "config", "user.email", "test@example.invalid");
        await Git(dir, "config", "user.name", "Test");
        await Git(dir, "config", "commit.gpgsign", "false");
        await Git(dir, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(dir, "a.md"), "one\n");
        await Git(dir, "add", "a.md");
        await Git(dir, "commit", "-q", "-m", "first");
        File.WriteAllText(Path.Combine(dir, "a.md"), "one\ntwo\n");
        File.WriteAllText(Path.Combine(dir, "b.md"), "b\n");
        await Git(dir, "add", ".");
        await Git(dir, "commit", "-q", "-m", "second\n\nThe body of the second commit.");
        return dir;
    }

    [AvaloniaFact]
    public async Task TheLog_ShowsTheWholeMessage_ComparesTwoCommits_AndShowsAFilesChanges()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var (w, docs) = Open(repo, ("a.md", "one\ntwo\n"));
        var log = w.ShowGitLog(repo);
        Assert.True(Until(() => log.Commits.Count == 2 && log.ShownDetails?.Contains("The body of the second commit.") == true));
        Assert.True(Until(() => log.FileList.ItemCount == 2));
        // The details as separate fields, the message after them; the commit's size in the list and the details.
        Assert.Equal(new GitStat(2, 2, 0), log.Commits[0].Stat);
        Assert.StartsWith(Loc.T("Git.LogHash") + ": " + log.Commits[0].Hash + "\n", log.ShownDetails);
        Assert.Contains(Loc.T("Git.LogRefs") + ": HEAD, main\n", log.ShownDetails);
        Assert.Contains(Loc.T("Git.LogChanges") + ": +2 -0", log.ShownDetails);
        Assert.EndsWith("\n\nsecond\n\nThe body of the second commit.", log.ShownDetails);

        // Two commits: the files that differ between them.
        log.CommitList.SelectedItems!.Add(log.Commits[1]);
        Assert.True(Until(() => log.ShownDetails?.Contains(log.Commits[1].ShortHash) == true && log.FileList.ItemCount == 2));

        // One commit, one file: its changes in the main window.
        log.CommitList.SelectedItems!.Clear();
        log.CommitList.SelectedItem = log.Commits[0];
        Assert.True(Until(() => log.FileList.ItemCount == 2));
        var file = log.FileList.Items.OfType<GitCommitFile>().Single(f => f.Path == "a.md");
        await w.ShowCommitFileChangesAsync(repo, null, log.Commits[0], file);
        Settle();
        Assert.NotNull(w.CurrentDiffView);
        log.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task TwoFilesOfACommitClickedQuickly_TheLaterOneIsShown()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var (w, _) = Open(repo, ("a.md", "one\ntwo\n"));
        string hash = (await GitService.ResolveCommitAsync(repo, "HEAD"))!;
        var commit = new GitCommit(hash, "Test", DateTimeOffset.Now, "second", "");
        // Both are read at once; whichever git answers last, the comparison is of the file clicked last.
        var first = w.ShowCommitFileChangesAsync(repo, null, commit, new GitCommitFile("M", "a.md"));
        var second = w.ShowCommitFileChangesAsync(repo, null, commit, new GitCommitFile("A", "b.md"));
        Assert.True(Until(() => first.IsCompleted && second.IsCompleted));
        Settle();
        Assert.Equal("b\n", w.CurrentDiffView?.RightEditor.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheLog_ShowsAFilesHistory_WithItsLineCounts_AndAllCommitsAgainWhenTheFilterIsCleared()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();                        // "first": a.md; "second": a.md and b.md
        var (w, docs) = Open(repo, ("b.md", "b\n"));
        w.Activate(docs[0]);
        w.RunCommand("git.fileRepoLog");
        var log = Assert.Single(w.OwnedWindows.OfType<GitLogWindow>());
        Assert.Equal("b.md", log.Query.Path);
        Assert.True(Until(() => log.Commits.Count == 1 && log.FileList.SelectedItem is GitCommitFile { Path: "b.md" }));
        var b = (GitCommitFile)log.FileList.SelectedItem!;
        Assert.Equal((1, 0), (b.Insertions, b.Deletions));

        await log.ShowPathAsync(null);
        Assert.True(Until(() => log.Commits.Count == 2));
        Assert.Null(log.Query.Path);
        log.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsFilters_AreOneEvenRow_WithTheirTextCentred()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var log = new GitLogWindow(repo) { Width = 1600, Height = 600 };
        log.Show();
        Assert.True(Until(() => log.BranchBox.SelectedItem is not null));   // the branches are listed
        log.UpdateLayout();
        foreach (var control in log.FilterControls)
        {
            Assert.Equal(GitLogWindow.FilterHeight, control.Bounds.Height, 0.5);
            Assert.Equal(log.FilterControls.First().Bounds.Top, control.Bounds.Top, 0.5);
            // The shown text (a watermark in an empty box) sits in the middle, as in the combo boxes and the button.
            var text = control.GetVisualDescendants().OfType<Control>()
                .First(c => c is TextPresenter || c is TextBlock { Text.Length: > 0 } && c.IsEffectivelyVisible);
            var middle = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), control)!.Value.Y;
            Assert.True(Math.Abs(middle - control.Bounds.Height / 2) <= 1.5, $"{control.GetType().Name}: text middle at {middle}");
        }
        log.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsDates_WrapToTheSecondRowTogether()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var log = new GitLogWindow(repo) { Width = 1600, Height = 600 };
        log.Show();
        Assert.True(Until(() => log.BranchBox.SelectedItem is not null));
        var dates = log.FilterControls.OfType<CalendarDatePicker>().ToList();
        double Top(Control c) => c.TranslatePoint(default, log)!.Value.Y;
        bool wrapped = false;
        for (int width = 1600; width >= log.MinWidth; width -= 20)
        {
            log.Width = width;
            Settle();
            log.UpdateLayout();
            Assert.Equal(Top(dates[0]), Top(dates[1]), 0.5);
            // Once anything is on a second row, the dates are.
            bool twoRows = log.FilterControls.Any(c => Top(c) > Top(log.BranchBox) + 1);
            if (twoRows) Assert.True(Top(dates[0]) > Top(log.BranchBox) + 1, $"width {width}: the dates stayed on the first row");
            wrapped |= twoRows;
        }
        Assert.True(wrapped);
        log.Close();
    }

    [AvaloniaFact]
    public async Task TheCommitMenu_CopiesAHash_CreatesABranch_Reverts_AndResets_ReloadingTheOpenFile()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();                        // "first": a.md; "second": a.md and b.md
        var (w, docs) = Open(repo, ("a.md", "one\ntwo\n"));
        w.RunCommand("git.repoLog");
        var log = Assert.Single(w.OwnedWindows.OfType<GitLogWindow>());
        Assert.True(Until(() => log.Commits.Count == 2));
        var (second, first) = (log.Commits[0], log.Commits[1]);
        int done = 0;
        log.CommandsDone += () => done++;

        void Click(GitCommit commit, string header)
        {
            log.CommitList.SelectedItems!.Clear();
            log.CommitList.SelectedItem = log.Commits.Single(c => c.Hash == commit.Hash);
            var item = log.CommitMenuItems([commit]).OfType<MenuItem>().Single(i => (string?)i.Header == header);
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        }
        static void Press(Window dialog, string button) =>
            dialog.GetLogicalDescendants().OfType<Button>().Single(b => (b.Content as string) == button)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Action<Window>? answer = null;
        void Opened(Window dialog) => Dispatcher.UIThread.Post(() => answer?.Invoke(dialog));
        Dialogs.DialogOpened += Opened;
        try
        {
            // Ctrl+C in the list copies the full hash.
            log.CommitList.SelectedItem = second;
            log.CommitList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Control });
            Settle();
            string? copied = await log.Clipboard!.TryGetTextAsync();
            Assert.Equal(second.Hash, copied);

            // A branch at the first commit, without switching to it: the files stay.
            answer = d =>
            {
                d.GetLogicalDescendants().OfType<TextBox>().First().Text = "old";
                d.GetLogicalDescendants().OfType<CheckBox>().Single().IsChecked = false;
                Press(d, Loc.T("Git.LogCreate"));
            };
            Click(first, Loc.T("Git.LogCreateBranch"));
            Assert.True(Until(() => done == 1));
            Assert.Contains(new GitRef("old", GitRefKind.Branch), await GitService.RefsAsync(repo));
            Assert.Equal("main", await GitService.CurrentBranchAsync(repo));

            // Revert of the second commit: a new commit, and the open file shows the reverted text.
            answer = d => Press(d, "Revert");
            Click(second, Loc.T("Git.LogRevert"));
            Assert.True(Until(() => done == 2 && log.Commits.Count == 3));
            Assert.Equal("Revert \"second\"", log.Commits[0].Subject);
            Assert.False(File.Exists(Path.Combine(repo, "b.md")));
            Assert.True(Until(() => docs[0].Document.Text == "one\n"));

            // Hard reset back to the second commit: the revert is gone from the branch and from the file.
            answer = d =>
            {
                d.GetLogicalDescendants().OfType<RadioButton>().Last().IsChecked = true;   // Hard
                Press(d, "Reset");
            };
            Click(second, Loc.T("Git.LogReset"));
            Assert.True(Until(() => done == 3 && log.Commits.Count == 2));
            Assert.Equal(second.Hash, log.Commits[0].Hash);
            Assert.Equal(second.Hash, Assert.Single(log.CommitList.SelectedItems!.OfType<GitCommit>()).Hash);  // still selected
            Assert.True(Until(() => docs[0].Document.Text == "one\ntwo\n"));
        }
        finally { Dialogs.DialogOpened -= Opened; }
        log.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsBranchList_ShowsTheCurrentBranchByItsName_MarkedHead_AndInTheTitle()
    {
        // It began with "Current branch", and the same branch came again under its name; then bold did not stand out.
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        await Git(repo, "branch", "works");
        var log = new GitLogWindow(repo);
        log.Show();
        var box = log.BranchBox;
        Assert.True(Until(() => box.Items.Count == 3 && box.SelectedItem is not null));
        var items = box.Items.OfType<GitLogWindow.BranchChoice>().ToList();
        Assert.Equal([Loc.T("Git.LogBranchAll"), "main", "works"], items.Select(i => i.Text));
        Assert.Equal([false, true, false], items.Select(i => i.Current));
        Assert.Same(items[1], box.SelectedItem);
        log.UpdateLayout();
        Assert.Contains(box.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "HEAD");    // shown in the box
        Assert.Equal(Loc.T("Git.LogTitleBranch", repo, "main"), log.Title);                        // the branch after the folder
        Assert.Null(log.Query.Revision);                // HEAD: a checkout is followed
        Assert.False(log.Query.AllBranches);

        box.SelectedIndex = 0;
        Assert.True(Until(() => log.Query.AllBranches));
        box.SelectedIndex = 2;
        Assert.True(Until(() => log.Query.Revision == "refs/heads/works"));
        log.UpdateLayout();
        Assert.DoesNotContain(box.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "HEAD");
        log.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsSearch_ComesBeforeWhereToSearch_AfterAGapFromTheBranch()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var log = new GitLogWindow(repo) { Width = 1600, Height = 600 };
        log.Show();
        log.UpdateLayout();
        var controls = log.FilterControls.ToList();
        Assert.Same(log.BranchBox, controls[0]);
        Assert.IsType<TextBox>(controls[1]);
        var field = Assert.IsType<ComboBox>(controls[2]);
        Assert.Equal([Loc.T("Git.LogInMessage"), Loc.T("Git.LogInAuthor"), Loc.T("Git.LogInHash")], field.Items.OfType<string>());
        double gap = controls[1].Bounds.Left - controls[0].Bounds.Right, next = controls[2].Bounds.Left - controls[1].Bounds.Right;
        Assert.True(gap >= 3 * next, $"{gap} vs {next}");
        // Refresh, then A− / A+ (how the log is shown) at the right edge, after the filters ("Clear" last of them).
        var larger = controls[^1];
        var bar = (Control)larger.GetVisualParent()!.GetVisualParent()!;
        double X(Control c, double x) => c.TranslatePoint(new Point(x, 0), bar)!.Value.X;
        Assert.Equal(bar.Bounds.Width, X(larger, larger.Bounds.Width), 1);
        int clear = controls.FindIndex(c => c is Button { Content: string text } && text == Loc.T("Git.LogClear"));
        Assert.Equal(Loc.T("Git.LogRefresh"), ((Button)controls[clear + 1]).Content);
        Assert.True(X(controls[clear + 1], 0) - X(controls[clear], controls[clear].Bounds.Width) > 200);
        log.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsFontSize_ChangesWithTheKeys_ForTheListsOnly_AndIsKept()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var (w, _) = Open(repo, ("a.md", "one\ntwo\n"));
        w.RunCommand("git.repoLog");
        var log = Assert.Single(w.OwnedWindows.OfType<GitLogWindow>());
        Assert.True(Until(() => log.Commits.Count == 2 && log.CommitList.SelectedItem is not null));
        double size = log.TextSize;
        Assert.Equal(GitLogWindow.DefaultTextSize, size);
        void Ctrl(Key key) => log.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control });
        TextBlock Hash() => log.CommitList.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == log.Commits[0].ShortHash);

        Ctrl(Key.OemPlus);
        Ctrl(Key.OemPlus);
        Settle();
        Assert.Equal(size + 2, log.TextSize);
        Assert.Equal(size + 2, Hash().FontSize);
        Assert.Equal(log.Commits[0].Hash, Assert.Single(log.CommitList.SelectedItems!.OfType<GitCommit>()).Hash);  // still selected
        Assert.Equal(log.FontSize, log.FilterControls.OfType<TextBox>().First().FontSize);         // the filters keep theirs
        Assert.Equal(size + 2, w.Settings.GitLogFontSize);
        // The editor's font for the lists; the filters, buttons and menus in the interface's.
        Assert.Equal(w.Editor.FontFamily, Hash().FontFamily);
        Assert.NotEqual(w.Editor.FontFamily, log.FontFamily);
        Assert.All(log.FilterControls.OfType<Avalonia.Controls.Primitives.TemplatedControl>(), c => Assert.Equal(log.FontFamily, c.FontFamily));
        Assert.Equal(log.FontFamily, log.CommitList.ContextMenu!.FontFamily);

        Ctrl(Key.OemMinus);
        Settle();
        Assert.Equal(size + 1, Hash().FontSize);
        Ctrl(Key.D0);
        Assert.Equal(size, log.TextSize);
        log.Close();
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheLogsDateColumn_SwitchesBetweenTheAuthorsDate_AndTheCommitsDate()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        await Git(repo, "commit", "--amend", "-q", "--no-edit", "--date=2020-01-02T03:04:05");   // the author's date only
        var log = new GitLogWindow(repo);
        log.Show();
        Assert.True(Until(() => log.Commits.Count == 2));
        Settle();
        string Shown() => ((Control)log.CommitList.ContainerFromIndex(0)!).GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text ?? "").First(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d{4}-\d\d-\d\d \d\d:\d\d$"));
        Assert.StartsWith("2020-01-02", Shown());
        Assert.False(log.ShowCommitDate);

        log.ShowCommitDate = true;
        Settle();
        Assert.StartsWith(log.Commits[0].CommitDate!.Value.LocalDateTime.ToString("yyyy-MM-dd"), Shown());
        Assert.NotEqual(2020, log.Commits[0].CommitDate!.Value.Year);
        Assert.Contains(log.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith(Loc.T("Git.LogCommitDate")) == true);
        log.Close();
    }

    [AvaloniaFact]
    public async Task CommandsOnCommits_NameBranchesInQuotes_AndShowTheCommitInColour()
    {
        // "Checkout works" read as if "works" were part of the command.
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        await Git(repo, "branch", "works");
        var log = new GitLogWindow(repo);
        log.Show();
        Assert.True(Until(() => log.Commits.Count == 2 && log.Commits[0].Refs.Count > 0));
        var commit = log.Commits[0];
        var headers = log.CommitMenuItems([commit]).OfType<MenuItem>().Select(i => i.Header as string ?? "").ToList();
        Assert.Contains(headers, h => System.Text.RegularExpressions.Regex.IsMatch(h, "[„“]works”$"));
        Assert.Contains(headers, h => System.Text.RegularExpressions.Regex.IsMatch(h, "[„“]main”$"));
        var caption = log.Caption(commit);
        Assert.Equal($"{commit.ShortHash} second", caption.Inlines!.Text);
        log.Close();
    }

    [AvaloniaFact]
    public async Task Blame_ShowsTheCommitOfEachLine_AndFollowsTheEditor()
    {
        if (!GitService.IsAvailable) return;
        string repo = await RepoAsync();
        var (w, docs) = Open(repo, ("a.md", "one\ntwo\n"));
        w.Activate(docs[0]);
        w.RunCommand("git.blame");
        Assert.True(Until(() => w.BlameMarginForTests?.Lines.Count == 2));   // two lines with text; the empty last one has none
        var lines = w.BlameMarginForTests!.Lines;
        Assert.Equal(["first", "second"], lines.Take(2).Select(l => l.Summary));
        docs[0].Document.Insert(0, "new\n");
        await w.RefreshBlameAsync();
        Assert.Equal(3, w.BlameMarginForTests!.Lines.Count);
        Assert.True(w.BlameMarginForTests.Lines[0].Uncommitted);
        Assert.Equal("first", w.BlameMarginForTests.Lines[1].Summary);
        w.RunCommand("git.blame");
        Assert.Null(w.BlameMarginForTests);
        w.Close();
    }
}
