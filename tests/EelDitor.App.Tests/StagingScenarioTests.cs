using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>
/// Staging and unstaging in the Git tab with other things happening to the same files: edits, deletions, and commands typed in
/// a console beside the editor.
/// </summary>
public class StagingScenarioTests
{
    private const string Old = "first = 1\nmiddle\nsecond = 1\n", New = "first = 2\nmiddle\nsecond = 2\n";

    /// <summary>A window on a throwaway repository, driven as the user drives it.</summary>
    private sealed class Session : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        public MainWindow Window { get; private set; } = null!;
        public List<string> Asked { get; } = [];

        /// <summary>The git commands of the editor that failed.</summary>
        public List<string> Failed { get; } = [];

        /// <summary>How many git commands of the editor (those the user starts) have ended.</summary>
        public int Ended;

        /// <summary>The button pressed in every question; null: the first one.</summary>
        public string? Answer { get; set; }

        public Session(string[] files)
        {
            Directory.CreateDirectory(Root);
            Git("init", "-q", "-b", "main");
            Git("config", "user.email", "t@example.invalid");
            Git("config", "user.name", "T");
            Git("config", "core.autocrlf", "false");
            foreach (string file in files) Write(file, Old);
            Git("add", ".");
            Git("commit", "-q", "-m", "init");
            Dialogs.DialogOpened += OnDialog;
            GitService.CommandFinished += OnCommand;
        }

        public void Open()
        {
            RecycleBin.DeleteForGoodForTests = true;
            SettingsStore.UseDirectory(TestDirs.New());
            Window = new MainWindow(new AppSettings(), [SingleInstance.GitArgumentPrefix + Root]) { Width = 1300, Height = 700 };
            Window.Show();
            Until(() => Window.StartupCompleted, "started");
            Window.SideTabs.SelectedItem = Window.GitTab;
            Until(() => Panel.Root is not null, "the repository is shown");
        }

        private void OnCommand(GitService.Command c)
        {
            if (c.Root == Root) Interlocked.Increment(ref Ended);
            if (c.Root == Root && c.Result is { ExitCode: not 0 } r) lock (Failed) Failed.Add(c.CommandLine + ": " + r.Error);
        }

        private void OnDialog(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            if (dialog is GitConsoleWindow) return;
            var buttons = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string).ToList();
            Asked.Add(string.Join(" ", dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text)));
            if (buttons.FirstOrDefault(b => Answer is null || b.Content as string == Answer) is { } button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else dialog.Close();
        });

        public string Full(string file) => Path.Combine(Root, file);
        public void Write(string file, string text) => File.WriteAllText(Full(file), text);
        public string Read(string file) => File.ReadAllText(Full(file));

        /// <summary>A command typed in a console.</summary>
        public string Git(params string[] args) => TryGit(args) is var (code, output, error) && code == 0 ? output : throw new Xunit.Sdk.XunitException($"git {string.Join(' ', args)}: {error}");

        public (int Code, string Output, string Error) TryGit(params string[] args)
        {
            var r = Task.Run(() => GitService.Run(Root, args, CancellationToken.None)).GetAwaiter().GetResult();
            return (r.ExitCode, Encoding.UTF8.GetString(r.Output), r.Error);
        }

        public GitPanel Panel => Window.GetVisualDescendants().OfType<GitPanel>().Single();
        public ListBox List(bool staged) => Panel.GetVisualDescendants().OfType<ListBox>().ElementAt(staged ? 1 : 0);
        public OpenFilesModel Files => (OpenFilesModel)Window.DataContext!;
        public EditorDocument? Doc(string file) => Files.FindByPath(Full(file));

        /// <summary>What a list shows: "a.txt M" …</summary>
        public string Shown(bool staged) => string.Join(", ", GitPanel.AllRows(List(staged)).Select(r => $"{r.Entry.RelativePath} {r.State}").Order(StringComparer.Ordinal));

        public void Lists(string unstaged, string staged) =>
            Until(() => Shown(false) == unstaged && Shown(true) == staged, () => $"expected [{unstaged}] [{staged}], shown [{Shown(false)}] [{Shown(true)}]");

        public void Select(bool staged, string file) => Panel.SelectRows(staged, r => r.Entry.RelativePath == file);

        /// <summary>What is on the left of the comparison shown: "HEAD: a.txt", "Index: a.txt"; "" without one.</summary>
        public string LeftTitle => Window.CurrentDiffView?.LeftTitle.Replace("  " + Loc.T("Diff.ReadOnly"), "") ?? "";

        public DiffView Compare(bool staged, string file)
        {
            Select(staged, file);
            Until(() => LeftTitle == (staged ? "HEAD" : Loc.T("Git.Index")) + ": " + file, () => "compared: " + LeftTitle);
            Pump();
            return Window.CurrentDiffView!;
        }

        public void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        public void Stage(string file) { Select(false, file); Press(Panel.StageButton); }
        public void Unstage(string file) { Select(true, file); Press(Panel.UnstageButton); }

        /// <summary>The items of the menu of the rows selected in a list.</summary>
        public List<MenuItem> Menu(bool staged)
        {
            var list = List(staged);
            var menu = list.ContextMenu!;
            Window.UpdateLayout();
            ((Control)list.ContainerFromItem(list.SelectedItems!.OfType<GitRow>().First())!).RaiseEvent(new ContextRequestedEventArgs()); // the menu key
            Pump(3);
            var items = menu.Items.OfType<MenuItem>().ToList();
            menu.Close();
            return items;
        }

        /// <summary>Clicks an item of the menu of the rows selected in a list.</summary>
        public void Click(bool staged, string key)
        {
            var items = Menu(staged);
            Click(items.SingleOrDefault(i => i.Header as string == Loc.T(key))
                ?? throw new Xunit.Sdk.XunitException($"no \"{Loc.T(key)}\" in the menu: {string.Join(", ", items.Select(i => i.Header))}; selected {List(staged).SelectedItems!.Count}, lists [{Shown(false)}] [{Shown(true)}]"));
        }

        public static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        /// <summary>The user comes back to the window from a console.</summary>
        public void Activate() =>
            typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Window, null);

        public static void Pump(int times = 10)
        {
            for (int i = 0; i < times; i++) Turn(5);
        }

        /// <summary>The dispatcher's own loop for a moment: RunJobs alone leaves timers waiting (the refresh of git's status is on one).</summary>
        private static void Turn(int milliseconds)
        {
            var frame = new DispatcherFrame();
            _ = Task.Delay(milliseconds).ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }

        public static void Until(Func<bool> done, string what) => Until(done, () => what);

        public static void Until(Func<bool> done, Func<string> what, int seconds = 15)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!done() && DateTime.UtcNow < until) Turn(10);
            Assert.True(done(), "timed out: " + what());
        }

        public void Dispose()
        {
            Dialogs.DialogOpened -= OnDialog;
            GitService.CommandFinished -= OnCommand;
            if (Window is null) return;
            foreach (var d in Files.Documents) d.Document.UndoStack.MarkAsOriginalFile();
            Window.Close();
        }
    }

    // The comparison kept the index of before: the change just staged still stood there as one to be staged.
    [AvaloniaFact]
    public void AComparisonShown_FollowsWhatIsStagedAndUnstagedInTheLists()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt"]);
        s.Write("a.txt", New);
        s.Open();
        s.Lists("a.txt M", "");
        var view = s.Compare(staged: false, "a.txt");
        Assert.Equal(Old, view.LeftEditor.Text);
        s.Stage("a.txt");
        s.Lists("", "a.txt M");
        Session.Until(() => view.LeftEditor.Text == New, "the index is shown as it is now");

        view = s.Compare(staged: true, "a.txt");
        Assert.Equal(New, view.RightEditor.Text);
        s.Unstage("a.txt");
        s.Lists("a.txt M", "");
        Session.Until(() => view.RightEditor.Text == Old, "nothing of it is staged now");
        Assert.Empty(s.Failed);
    }

    [AvaloniaFact]
    public void ANewFileCompared_IsComparedWithTheIndex_OnceItIsStaged()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt"]);
        s.Write("new.txt", New);
        s.Open();
        s.Lists("new.txt ?", "");
        var view = s.Compare(staged: false, "new.txt");
        Assert.Equal("", view.LeftEditor.Text);
        s.Stage("new.txt");
        s.Lists("", "new.txt A");
        Session.Until(() => view.LeftEditor.Text == New, "all of it is staged");
        Assert.Equal(0, view.ChangeCount);
    }

    // Git takes the text from the disk: what was typed and not saved stayed out of the commit without a word.
    [AvaloniaFact]
    public void StagingAFileWithUnsavedChanges_SavesItFirst_OrStagesNothing()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt"]);
        s.Write("a.txt", New);
        s.Open();
        s.Lists("a.txt M", "");
        s.Compare(staged: false, "a.txt");
        s.Doc("a.txt")!.Document.Insert(0, "typed ");
        s.Answer = Loc.T("Button.Cancel");
        s.Stage("a.txt");
        Session.Until(() => s.Asked.Count == 1, "asked");
        Session.Pump(40);
        Assert.Equal(Old, s.Git("show", ":a.txt"));
        Assert.Equal(New, s.Read("a.txt"));

        s.Answer = Loc.T("Git.PartSave");
        s.Stage("a.txt");
        s.Lists("", "a.txt M");
        Assert.Equal("typed " + New, s.Git("show", ":a.txt"));
        Assert.Equal("typed " + New, s.Read("a.txt"));
    }

    [AvaloniaFact]
    public void AStagedFile_EditedReloadedAndDeleted_IsListedAsGitHasIt()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt", "b.txt"]);
        s.Write("a.txt", New);
        s.Open();
        s.Lists("a.txt M", "");
        s.Compare(staged: false, "a.txt");
        s.Stage("a.txt");
        s.Lists("", "a.txt M");

        // Changed by another program, reloaded: the staged change stays, the new one is beside it.
        s.Write("a.txt", New + "more\n");
        s.Activate();
        s.Lists("a.txt M", "a.txt M");
        Session.Until(() => s.Doc("a.txt")!.Document.Text == New + "more\n", "reloaded");

        // Deleted by another program: still open here; then staged as deleted, and brought back.
        File.Delete(s.Full("a.txt"));
        s.Activate();
        s.Lists("a.txt D", "a.txt M");
        s.Stage("a.txt");
        s.Lists("", "a.txt D");
        s.Unstage("a.txt");
        s.Lists("a.txt D", "");
        s.Select(false, "a.txt");
        s.Click(false, "Git.Discard");
        s.Lists("", "");
        Assert.Equal(Old, s.Read("a.txt"));
        Session.Until(() => s.Doc("a.txt") is null or { DiskState: DiskState.Normal }, "back on the disk");
        Assert.Empty(s.Failed);
    }

    // The user's report: deleted by the staged list's menu, then reverted.
    [AvaloniaFact]
    public void AStagedFile_DeletedByItsMenu_ThenReverted_LeavesBothLists()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt"]);
        s.Write("a.txt", New);
        s.Write("new.txt", "new\n");
        s.Git("add", ".");
        s.Open();
        s.Lists("", "a.txt M, new.txt A");
        foreach (string file in new[] { "a.txt", "new.txt" })
        {
            s.Select(true, file);
            s.Click(true, "Panel.DeleteFile");
            Session.Until(() => !File.Exists(s.Full(file)), "deleted");
        }
        s.Lists("a.txt D, new.txt D", "a.txt M, new.txt A");
        s.Panel.SelectRows(true, _ => true);
        s.Press(s.Panel.UnstageButton);
        s.Lists("a.txt D", "");
        s.Select(false, "a.txt");
        s.Click(false, "Git.Discard");
        s.Lists("", "");
        Assert.Equal(Old, s.Read("a.txt"));
        Assert.Empty(s.Failed);
    }

    // The window beside a console, not activated: the lists showed what was staged before, and acted on it.
    [AvaloniaFact]
    public void CommandsInAConsole_ShowInTheListsAndTheComparison_WhileTheWindowIsOnlyLookedAt()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt", "b.txt"]);
        s.Write("a.txt", New);
        s.Write("b.txt", New);
        s.Open();
        s.Lists("a.txt M, b.txt M", "");
        var view = s.Compare(staged: false, "a.txt");
        Session.Pump(60);
        s.Git("add", "a.txt");
        s.Lists("b.txt M", "a.txt M");
        Session.Until(() => view.LeftEditor.Text == New, "the comparison follows");
        s.Git("restore", "--staged", "a.txt");
        s.Lists("a.txt M, b.txt M", "");
        s.Git("commit", "-q", "-a", "-m", "all");
        s.Lists("", "");
        s.Git("reset", "-q", "--soft", "HEAD~1");
        s.Lists("", "a.txt M, b.txt M");
    }

    // The document shown before stayed the active one under a comparison of a file that is not there any more.
    [AvaloniaFact]
    public void AStagedDeletion_IsCompared_WithNoOtherFileActiveUnderIt()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt", "b.txt"]);
        s.Write("b.txt", New);
        s.Git("rm", "-q", "a.txt");
        s.Open();
        s.Lists("b.txt M", "a.txt D");
        s.Compare(staged: false, "b.txt");
        Assert.Equal(s.Doc("b.txt"), s.Files.Active);
        var view = s.Compare(staged: true, "a.txt");
        Assert.Equal(Old, view.LeftEditor.Text);
        Assert.Equal("", view.RightEditor.Text);
        Assert.Null(s.Files.Active);
    }

    [AvaloniaFact]
    public void Discard_IsOnlyForWhatItCanBringBack()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt", "b.txt", "c.txt"]);
        s.Git("checkout", "-q", "-b", "other");
        s.Write("c.txt", "theirs\n");
        s.Git("commit", "-q", "-a", "-m", "theirs");
        s.Git("checkout", "-q", "main");
        s.Write("c.txt", "ours\n");
        s.Git("commit", "-q", "-a", "-m", "ours");
        Assert.NotEqual(0, s.TryGit("merge", "other").Code);
        s.Write("a.txt", New);
        s.Write("new.txt", "hours of work\n");
        s.Git("add", "-N", "new.txt");
        s.Open();
        s.Lists("a.txt M, c.txt U, new.txt A", "");
        bool Offered() => s.Menu(false).Any(i => (string)i.Header! == Loc.T("Git.Discard"));
        s.Select(false, "new.txt");
        Assert.False(Offered());
        s.Select(false, "c.txt");
        Assert.False(Offered());
        // All selected: the one that can be, and the others are left alone.
        s.Panel.SelectRows(false, _ => true);
        s.Click(false, "Git.Discard");
        s.Lists("c.txt U, new.txt A", "");
        Assert.Equal(Old, s.Read("a.txt"));
        Assert.Equal("hours of work\n", s.Read("new.txt"));
        Assert.Contains("<<<<<<<", s.Read("c.txt"));
        Assert.Empty(s.Failed);
    }

    // "git rm --cached": the file is staged as deleted and new at once. Deleting it showed a conflict for a moment.
    [AvaloniaFact]
    public void AFileTakenOutOfGitButKept_ThenDeleted_IsNeverAConflict()
    {
        if (!GitService.IsAvailable) return;
        using var s = new Session(["a.txt"]);
        s.Git("rm", "-q", "--cached", "a.txt");
        s.Open();
        s.Lists("a.txt ?", "a.txt D");
        var deleting = s.Window.DeleteFilesAsync([s.Full("a.txt")]);
        Session.Until(() => { Assert.DoesNotContain("U", s.Shown(false)); return deleting.IsCompleted; }, "deleted");
        s.Lists("", "a.txt D");
        s.Unstage("a.txt");
        s.Lists("a.txt D", "");
    }

    /// <summary>
    /// Random steps in the editor and in a console, on the same files. After each one the lists must be what git says (asked in
    /// another way than the editor does), the comparison must show git's own versions, no command of the editor may fail, and
    /// staging may not touch the files. Slow: with EELDITOR_EXPLORE=1 (EELDITOR_EXPLORE_SEED, EELDITOR_EXPLORE_COUNT steps).
    /// </summary>
    [AvaloniaFact]
    public void RandomSteps_InTheEditorAndInAConsole_KeepTheListsTrue()
    {
        if (!GitService.IsAvailable || Environment.GetEnvironmentVariable("EELDITOR_EXPLORE") != "1") return;
        int Setting(string name, int usual) => int.TryParse(Environment.GetEnvironmentVariable("EELDITOR_EXPLORE_" + name), out int n) ? n : usual;
        int seed = Setting("SEED", 1), steps = Setting("COUNT", 60);
        var random = new Random(seed);
        string[] names = ["a.txt", "b.txt", "c.txt", "dir/d.txt", "new 1.txt", "dir/new2.txt"];
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "EelDitor.Tests"));
        using var s = new Session(["a.txt", "b.txt", "c.txt"]);
        Directory.CreateDirectory(s.Full("dir"));
        s.Write("dir/d.txt", Old);
        s.Git("add", ".");
        s.Git("commit", "-q", "-m", "more");
        s.Open();
        var log = new List<string>();
        int number = 0;
        string Text() => $"first = {random.Next(3)}\nmiddle\nsecond = {random.Next(3)}\nstep {++number}\n";
        string Fields(params string[] args) => s.Git(args);
        (string Unstaged, string Staged) Truth()
        {
            string Status(string output)
            {
                var f = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var rows = new List<string>();
                for (int i = 0; i + 1 < f.Length; i += 2)
                    if (f[i][0] is 'R') { rows.Add($"{f[i + 2]} R"); i++; }
                    else rows.Add($"{f[i + 1]} {f[i][0]}");
                return string.Join(", ", rows.Order(StringComparer.Ordinal));
            }
            string changed = Status(Fields("diff", "--name-status", "--no-renames", "-z"));
            var created = Fields("ls-files", "-o", "--exclude-standard", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p + " ?");
            string unstaged = string.Join(", ", changed.Split(", ", StringSplitOptions.RemoveEmptyEntries).Concat(created).Order(StringComparer.Ordinal));
            return (unstaged, Status(Fields("diff", "--cached", "--name-status", "-M", "-z")));
        }
        string Disk() => string.Join("|", names.Select(n => File.Exists(s.Full(n)) ? n + "=" + s.Read(n) : n + " -"));
        string? Version(string spec) => s.TryGit("show", spec) is (0, var text, _) ? text : null;

        for (int step = 0; step < steps; step++)
        {
            string file = names[random.Next(names.Length)];
            int ended = s.Ended, commands = 0; // the editor's git commands the step starts
            Task? work = null;
            string? untouched = null; // the files on the disk, when the step may not change them
            var unstaged = GitPanel.AllRows(s.List(false)).ToList();
            var staged = GitPanel.AllRows(s.List(true)).ToList();
            bool console = random.Next(2) == 0;
            s.Failed.Clear();
            if (console)
            {
                bool there = File.Exists(s.Full(file));
                string[]? command = random.Next(16) switch
                {
                    0 or 1 or 2 => null,
                    3 or 4 => ["add", "--", file],
                    5 => ["add", "-A"],
                    6 => ["add", "-N", "--", file],
                    7 or 8 => ["restore", "--staged", "--", file],
                    9 => ["rm", "-q", "--cached", "--", file],
                    10 => ["checkout", "-q", "--", file],
                    11 => ["mv", file, names[random.Next(names.Length)]],
                    12 => ["commit", "-q", "-m", "step " + step],
                    13 => ["reset", "-q"],
                    14 => ["stash", "push", "-q", "--include-untracked"],
                    _ => ["stash", "pop", "-q"],
                };
                if (command is null)
                {
                    log.Add($"{step}: disk: {(there && random.Next(2) == 0 ? "delete" : "write")} {file}");
                    if (log[^1].Contains("delete")) File.Delete(s.Full(file));
                    else { Directory.CreateDirectory(Path.GetDirectoryName(s.Full(file))!); s.Write(file, Text()); }
                }
                else log.Add($"{step}: git {string.Join(' ', command)} -> {s.TryGit(command).Code}");
                if (Fields("ls-files", "-u").Length > 0) { log.Add("   conflict: reset --hard"); s.Git("reset", "-q", "--hard"); }
                if (random.Next(2) == 0) { log.Add("   activated"); s.Activate(); }
                else if (command is null) s.Activate(); // no command: only coming back tells about an unopened file
            }
            else
            {
                int action = random.Next(12);
                var row = unstaged.Count > 0 ? unstaged[random.Next(unstaged.Count)] : null;
                var done = staged.Count > 0 ? staged[random.Next(staged.Count)] : null;
                // A click shows a comparison, which reads git; a step begins when that is over.
                if (action is 0 or 1 or 2 && row is not null)
                {
                    log.Add($"{step}: stage {row.Entry.RelativePath} {row.Entry.Index}{row.Entry.WorkTree}");
                    s.Select(false, row.Entry.RelativePath); Session.Pump(20);
                    if (s.Files.Documents.All(d => !d.IsDirty)) untouched = Disk();
                    commands = 1;
                    s.Press(s.Panel.StageButton);
                }
                else if (action is 3 or 4 or 5 && done is not null)
                {
                    log.Add($"{step}: unstage {done.Entry.RelativePath} {done.Entry.Index}{done.Entry.WorkTree}");
                    s.Select(true, done.Entry.RelativePath); Session.Pump(20);
                    untouched = Disk();
                    commands = 1;
                    s.Press(s.Panel.UnstageButton);
                }
                else if (action == 6 && unstaged.Count > 0)
                {
                    log.Add($"{step}: stage all");
                    if (s.Files.Documents.All(d => !d.IsDirty)) untouched = Disk();
                    commands = 1;
                    s.Press(s.Panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == Loc.T("Git.StageAll")));
                }
                else if (action == 7 && staged.Count > 0)
                {
                    log.Add($"{step}: unstage all");
                    untouched = Disk();
                    commands = 1;
                    s.Press(s.Panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == Loc.T("Git.UnstageAll")));
                }
                else if (action == 8 && row is not null)
                {
                    s.Select(false, row.Entry.RelativePath); Session.Pump(20);
                    var item = s.Menu(false).SingleOrDefault(i => (string)i.Header! == Loc.T("Git.Discard"));
                    log.Add($"{step}: discard {row.Entry.RelativePath} {row.Entry.Index}{row.Entry.WorkTree} {(item is null ? "not offered" : "")}");
                    if (item is null) Assert.True(row.State is '?' or 'A', string.Join('\n', log)); else { commands = 1; Session.Click(item); }
                }
                else if (action == 9)
                {
                    log.Add($"{step}: delete {file}");
                    work = s.Window.DeleteFilesAsync([s.Full(file)]);
                }
                else if (s.Files.Active is { FilePath: not null, IsClosed: false } doc)
                {
                    log.Add($"{step}: type in {doc.FileName}");
                    doc.Document.Insert(0, $"typed {++number}\n");
                    if (random.Next(3) > 0) { log[^1] += " and save"; work = s.Window.SaveAsync(doc); }
                }
                else continue;
            }

            (string Unstaged, string Staged) truth = default;
            string Report() => $"seed {seed}\n{string.Join('\n', log)}\ngit:   [{truth.Unstaged}] [{truth.Staged}]\nshown: [{s.Shown(false)}] [{s.Shown(true)}]\nfailed: {string.Join("; ", s.Failed)}";
            string? wrong = null;
            Session.Until(() => s.Ended >= ended + commands && work is not { IsCompleted: false }, () => "the step does not end\n" + Report());
            Session.Until(() =>
            {
                truth = Truth();
                if (s.Shown(false) != truth.Unstaged || s.Shown(true) != truth.Staged) { wrong = "lists"; return false; }
                wrong = Comparison();
                return wrong is null;
            }, () => $"{wrong}\n{Report()}", 8);
            Assert.True(s.Failed.Count == 0, "a command of the editor failed\n" + Report());
            if (untouched is not null) Assert.True(untouched == Disk(), $"the files were changed\n{untouched}\n{Disk()}\n{Report()}");
            foreach (var d in s.Files.Documents.Where(d => d is { FilePath: { } p, IsDirty: false, DiskState: DiskState.Normal } && File.Exists(p)))
                Session.Until(() => d.IsClosed || d.IsDirty || d.Document.Text == File.ReadAllText(d.FilePath!), () => $"{d.FileName} is not as on the disk\n{Report()}");
        }

        // What the comparison shows against what git has; null when it is right.
        string? Comparison()
        {
            if (s.Window.CurrentDiffView is not { } view) return null;
            string title = s.LeftTitle;
            int colon = title.LastIndexOf(": ", StringComparison.Ordinal);
            if (colon < 0) return null;
            string path = title[(colon + 2)..];
            bool ofStaged = title.StartsWith("HEAD");
            // The index, or HEAD where the file is not in the index; nothing for a new file.
            string? index = Version(":" + path);
            string? head = Version("HEAD:" + path);
            string left = view.LeftEditor.Text, right = view.RightEditor.Text;
            if (ofStaged) return right == (index ?? "") ? null : $"comparison of staged {path}: right is not the index\n{right}";
            if (left != (index ?? head ?? "") && !(left == "" && index is null)) return $"comparison of {path}: left is not the index\n{left}";
            return null;
        }
    }
}
