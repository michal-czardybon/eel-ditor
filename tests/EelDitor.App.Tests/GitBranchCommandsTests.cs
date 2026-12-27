using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>Rebase onto a branch, renaming, remotes, tags on the server, a stopped cherry-pick, a new repository.</summary>
public partial class GitConsoleTests
{
    /// <summary>Fills the text boxes of the next dialogs in order and clicks a button of theirs.</summary>
    private sealed class Forms : IDisposable
    {
        private readonly Queue<(string Button, string?[] Texts, bool? Tick)> _answers = new();
        public int Opened { get; private set; }

        public Forms Then(string button, params string?[] texts) { _answers.Enqueue((button, texts, null)); return this; }
        public Forms ThenTicked(string button, params string?[] texts) { _answers.Enqueue((button, texts, true)); return this; }

        public Forms() => Dialogs.DialogOpened += Answer;

        private void Answer(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            Opened++;
            if (_answers.Count == 0) { dialog.Close(); return; }
            var (button, texts, tick) = _answers.Dequeue();
            var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
            for (int i = 0; i < texts.Length; i++) if (texts[i] is { } text) boxes[i].Text = text;
            if (tick is { } on) dialog.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = on;
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        public void Dispose() => Dialogs.DialogOpened -= Answer;
    }

    private static MenuItem Sub(MenuItem menu, string text) => menu.Items.OfType<MenuItem>().Single(i => Text(i) == text);

    [AvaloniaFact]
    public async Task Rebase_PutsTheBranchOnTopOfAnother_AndWarnsAboutCommitsOnTheServer()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        await Git(mine, "switch", "-q", "-c", "feature");
        await Commit(mine, "f.txt", "f\n");
        await Git(mine, "push", "-q", "-u", "origin", "feature");
        await Commit(mine, "g.txt", "g\n");
        await Git(mine, "switch", "-q", "main");
        await Commit(mine, "m.txt", "m\n");
        await Git(mine, "switch", "-q", "feature");

        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using (var dialogs = new Answers("Rebase"))
        {
            Choose(Sub(Item(await MoreMenu(w, mine), "Git.RebaseBranch"), "main"));
            Until(() => Info(w) == Loc.T("Git.Rebased"), () => Info(w) + w.GitConsole?.Text);
            Assert.Contains(Loc.T("Git.RebasePushed", 1), Assert.Single(dialogs.Messages));
        }
        Assert.Equal("0", await Out(mine, "rev-list", "--count", "HEAD..main"));
        Assert.Equal("2", await Out(mine, "rev-list", "--count", "main..HEAD"));
        // Again: nothing to do, and git is not run.
        using (var dialogs = new Answers(Loc.T("Button.Ok")))
        {
            Choose(Sub(Item(await MoreMenu(w, mine), "Git.RebaseBranch"), "main"));
            Until(() => dialogs.Messages.Count == 1);
            Assert.Equal(Loc.T("Git.RebaseNothing", "feature", "main"), dialogs.Messages[0]);
        }
        w.Close();
    }

    [AvaloniaFact]
    public async Task ACherryPickThatStops_IsContinuedInTheMenu_OrAbortedAtOnce()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        string path = Path.Combine(mine, "a.txt");
        await Git(mine, "switch", "-q", "-c", "side");
        await Commit(mine, "a.txt", "side\n");
        await Commit(mine, "s.txt", "s\n");
        var commits = (await GitService.LogAsync(mine, new GitLogQuery(), 2)).Reverse().ToList();
        await Git(mine, "switch", "-q", "main");
        await Commit(mine, "a.txt", "main\n");
        string head = await Out(mine, "rev-parse", "HEAD");

        var w = Open(path);
        Until(() => Panel(w).Root is not null);
        using (new Answers("Abort"))
        {
            var run = w.RunSequenceAsync(w, mine, "cherry-pick", () => GitService.CherryPickAsync(mine, commits));
            Until(() => run.IsCompleted);
        }
        Assert.Equal(GitOperation.None, GitService.OperationInProgress(mine));
        Assert.Equal("main\n", File.ReadAllText(path));

        using (new Answers(Loc.T("Git.PullResolve")))
        {
            var run = w.RunSequenceAsync(w, mine, "cherry-pick", () => GitService.CherryPickAsync(mine, commits));
            Until(() => run.IsCompleted);
        }
        Until(() => Panel(w).BranchText.Contains(Loc.T("Git.OperationInProgress", "cherry-pick")), () => Panel(w).BranchText);
        // Another command does not start over it (its "Abort" would abort this one).
        using (var dialogs = new Answers(Loc.T("Button.Ok")))
        {
            var run = w.RunSequenceAsync(w, mine, "revert", () => throw new InvalidOperationException());
            Until(() => run.IsCompleted);
            await run;
            Assert.Equal(Loc.T("Git.PullInProgress"), Assert.Single(dialogs.Messages));
        }
        File.WriteAllText(path, "both\n");
        await Git(mine, "add", "a.txt");
        var items = (await MoreMenu(w, mine)).Select(Text).ToList();
        Assert.Contains(Loc.T("Git.AbortOperation", "cherry-pick"), items);
        Assert.Contains(Loc.T("Git.SkipOperation", "cherry-pick"), items);
        Choose((await MoreMenu(w, mine)).Single(i => Text(i) == Loc.T("Git.ContinueOperation", "cherry-pick")));
        Until(() => Info(w) == Loc.T("Git.OperationDone", "cherry-pick"), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal("2", await Out(mine, "rev-list", "--count", head + "..HEAD"));
        Assert.True(File.Exists(Path.Combine(mine, "s.txt")));
        w.Close();
    }

    [AvaloniaFact]
    public async Task RenamingABranch_LeavesTheOneOnTheServer_AndPushOffersTheNewOne()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        await Git(mine, "switch", "-q", "-c", "old_name");
        await Git(mine, "push", "-q", "-u", "origin", "old_name");
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using (new Forms().Then(Loc.T("Button.Ok"), "new_name"))
        {
            Choose(Item(await MoreMenu(w, mine), "Git.RenameBranch").Items.OfType<MenuItem>().First()); // the current one is first
            Until(() => Info(w) == Loc.T("Git.BranchRenamed", "new_name"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.Equal("new_name", await Out(mine, "branch", "--show-current"));
        using (var dialogs = new Answers("Push"))
        {
            Click(w, "Push");
            Until(() => Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
            Assert.Equal(Loc.T("Git.PushSetUpstream", "new_name", "origin"), Assert.Single(dialogs.Messages));
        }
        string heads = await Out(mine, "ls-remote", "--heads", "origin");
        Assert.Contains("refs/heads/old_name", heads);
        Assert.Contains("refs/heads/new_name", heads);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheFirstPush_ToABranchThatIsOnTheServerAlready_TracksIt_AndOffersPullForItsCommits()
    {
        if (!GitService.IsAvailable) return;
        var (mine, theirs) = await TwoClones();
        await Git(theirs, "switch", "-q", "-c", "feature");
        await Commit(theirs, "t.txt", "theirs\n");
        await Git(theirs, "push", "-q", "-u", "origin", "feature");
        await Git(mine, "switch", "-q", "-c", "feature");
        await Commit(mine, "m.txt", "mine\n");
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        using var dialogs = new Answers("Push", Loc.T("Git.Pull"), "Rebase");
        Click(w, "Push");
        Until(() => Info(w) == Loc.T("Git.Pulled"), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal(Loc.T("Git.PushTrackExisting", "feature", "origin"), dialogs.Messages[0]);
        Assert.StartsWith(Loc.T("Git.PushBehind", "").Split('\n')[0], dialogs.Messages[1]);
        Assert.Equal("origin/feature", await Out(mine, "rev-parse", "--abbrev-ref", "feature@{u}"));
        Assert.True(File.Exists(Path.Combine(mine, "t.txt")));
        Click(w, "Push");
        Until(() => Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
        Assert.Equal(3, dialogs.Messages.Count);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheFirstPush_WithSeveralRemotes_AsksWhichOne()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        string other = NewDir();
        await Git(other, "init", "-q", "--bare", "-b", "main");
        await Git(mine, "remote", "add", "backup", other);
        await Git(mine, "switch", "-q", "-c", "feature");
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        int asked = 0;
        void Choose(Window dialog)
        {
            asked++;
            var list = dialog.GetVisualDescendants().OfType<ComboBox>().Single();
            Assert.Equal("origin", list.SelectedItem);
            list.SelectedItem = "backup";
            Dispatcher.UIThread.Post(() => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Push")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
        }
        Dialogs.DialogOpened += Choose;
        try
        {
            Click(w, "Push");
            Until(() => Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
        }
        finally { Dialogs.DialogOpened -= Choose; }
        Assert.Equal(1, asked);
        Assert.Equal("backup/feature", await Out(mine, "rev-parse", "--abbrev-ref", "feature@{u}"));
        Assert.Equal("", await Out(mine, "ls-remote", "--heads", "origin", "feature"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheUnstagedFiles_AreFiltered_AndStageAllTakesOnlyThoseListed()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        string path = Path.Combine(mine, "a.txt");
        await Commit(mine, "b.txt", "b\n");
        File.WriteAllText(path, "changed\n");
        var w = Open(path);
        Until(() => Rows(w, staged: false).Count() == 1);
        RadioButton Option(string name) => Panel(w).GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == name);
        void Pick(string name) => Option(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        string[] Listed() => [.. Rows(w, staged: false).Select(r => r.Name).Order()];
        Assert.False(Option("FilterNew").IsEnabled); // one kind only: nothing to choose

        File.WriteAllText(Path.Combine(mine, "n1.txt"), "n\n");
        Directory.CreateDirectory(Path.Combine(mine, "sub"));
        File.WriteAllText(Path.Combine(mine, "sub", "n2.txt"), "n\n");
        Click(w, "Rescan");
        Until(() => Listed().Length == 3);
        Assert.True(Option("FilterNew").IsEnabled);
        Assert.Equal(Loc.T("Git.FilterNew", 2), Option("FilterNew").Content);
        Pick("FilterChanged");
        Assert.Equal(["a.txt"], Listed());
        Pick("FilterNew");
        Assert.Equal(["n1.txt", "n2.txt"], Listed());

        Click(w, Loc.T("Git.StageAllNew"));
        Until(() => Rows(w, staged: true).Count() == 2);
        // Only the other kind is left: it is listed, not hidden behind the filter; nor is it when a new file comes.
        Assert.Equal(["a.txt"], Listed());
        File.WriteAllText(Path.Combine(mine, "n3.txt"), "n\n");
        Click(w, "Rescan");
        Until(() => Listed().Length == 2);
        Assert.True(Option("FilterAll").IsChecked);
        w.Close();
    }

    [AvaloniaFact]
    public async Task ANewRepository_IsCreated_AndItsFirstPushAsksWhereTo()
    {
        if (!GitService.IsAvailable) return;
        string dir = NewDir(), server = NewDir(), file = Path.Combine(dir, "a.txt");
        await Git(server, "init", "-q", "--bare", "-b", "main");
        File.WriteAllText(file, "one\n");
        var w = Open(file);
        using (var forms = new Forms().Then(Loc.T("Git.LogCreate"))) // the active file's folder is filled in
        {
            w.RunCommand("file.init");
            Until(() => Panel(w).Root == dir && Info(w) == Loc.T("Git.Initialized"), () => Info(w) + w.GitConsole?.Text);
            Assert.Equal(1, forms.Opened);
        }
        Until(() => Rows(w, staged: false).Any(r => r.Name == "a.txt"));
        await Git(dir, "config", "user.email", "t@example.invalid");
        await Git(dir, "config", "user.name", "T");
        await Git(dir, "add", ".");
        await Git(dir, "commit", "-q", "-m", "first");
        string branch = await Out(dir, "branch", "--show-current");
        using (new Forms().Then(Loc.T("Git.RemoteAddButton"), null, server).Then("Push"))
        {
            Click(w, "Push");
            Until(() => Info(w) == Loc.T("Git.Pushed"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.Contains("refs/heads/" + branch, await Out(dir, "ls-remote", "origin"));

        // The remote's address is changed, then the remote removed, in the menu.
        string other = NewDir();
        using (new Forms().Then(Loc.T("Button.Ok"), other).Then(Loc.T("Git.Delete")))
        {
            var remote = Item(await MoreMenu(w, dir), "Git.Remotes").Items.OfType<MenuItem>().First();
            Choose(Sub(remote, Loc.T("Git.RemoteChange")));
            Until(() => Info(w) == Loc.T("Git.RemoteSaved", "origin"), () => Info(w) + w.GitConsole?.Text);
            Assert.Equal([("origin", other)], await GitService.RemoteAddressesAsync(dir));
            Choose(Sub(remote, Loc.T("Git.RemoteRemove")));
            Until(() => Info(w) == Loc.T("Git.RemoteRemoved", "origin"), () => Info(w) + w.GitConsole?.Text);
        }
        Assert.Empty(await GitService.RemotesAsync(dir));
        w.Close();
    }

    [AvaloniaFact]
    public async Task ARepositoryInsideAnother_IsAskedAbout()
    {
        if (!GitService.IsAvailable) return;
        string outer = await Init(NewDir()), inner = Path.Combine(outer, "sub");
        Directory.CreateDirectory(inner);
        string file = Path.Combine(inner, "a.txt");
        File.WriteAllText(file, "one\n");
        var w = Open(file);
        using var forms = new Forms().Then(Loc.T("Git.LogCreate")).Then(Loc.T("Button.Cancel")).Then(Loc.T("Button.Cancel"));
        w.RunCommand("file.init");
        Until(() => forms.Opened == 3);
        Assert.False(Directory.Exists(Path.Combine(inner, ".git")));
        w.Close();
    }

    [AvaloniaFact]
    public async Task ATag_IsPushedWhenCreated_OrLater()
    {
        if (!GitService.IsAvailable) return;
        var (mine, _) = await TwoClones();
        await Git(mine, "tag", "v0");
        var w = Open(Path.Combine(mine, "a.txt"));
        Until(() => Panel(w).Root is not null);
        var log = w.ShowGitLog(mine);
        Until(() => log.Commits.Count == 1);
        int done = 0;
        log.CommandsDone += () => done++;
        MenuItem LogItem(string header) => log.CommitMenuItems([log.Commits[0]]).OfType<MenuItem>().Single(i => (string?)i.Header == header);
        // The remotes are read after the commits; without them the form has no "push" to tick.
        Until(() => log.CommitMenuItems([log.Commits[0]]).OfType<MenuItem>().Any(i => (string?)i.Header == Loc.T("Git.LogPushTag", "v0", "origin")));
        using (new Forms().ThenTicked(Loc.T("Git.LogCreate"), "v1"))
        {
            Choose(LogItem(Loc.T("Git.LogCreateTag")));
            Until(() => done == 1, () => w.GitConsole?.Text ?? "");
        }
        string tags = await Out(mine, "ls-remote", "--tags", "origin");
        Assert.Contains("refs/tags/v1", tags);
        Assert.DoesNotContain("refs/tags/v0", tags); // only the one asked for
        Choose(LogItem(Loc.T("Git.LogPushTag", "v0", "origin")));
        // Three commands: the tag, its push and this one.
        Until(() => w.GitConsole!.Text.Split(Loc.T("Git.ConsoleDone")).Length == 4, () => w.GitConsole!.Text);
        Assert.Contains("refs/tags/v0", await Out(mine, "ls-remote", "--tags", "origin"));
        w.Close();
    }
}
