using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
        Assert.Same(b, h.Back(c));
        Assert.Same(a, h.Back(b));
        Assert.Null(h.Back(a));
        Assert.Same(b, h.Forward(a));
        Assert.Same(c, h.Forward(b));
        Assert.Null(h.Forward(c));
        // A new visit clears Forward; a closed document drops out.
        h.Back(c);
        h.Visit(b, a);
        Assert.Null(h.ForwardTarget);
        h.Remove(b);
        Assert.Same(a, h.BackTarget);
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
