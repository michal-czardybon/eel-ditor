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
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>Staging a part of a file in the comparison of the Git tab, and "Clone".</summary>
public class PartialStagingUiTests
{
    private const string Old = "first = 1\nmiddle\nsecond = 1\nthird = 1\nend\n", New = "first = 2\nmiddle\nsecond = 2\nthird = 2\nend\n";

    private static async Task<string> Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
        return System.Text.Encoding.UTF8.GetString(r.Output);
    }

    private static void Until(Func<bool> done, string what = "")
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.True(done(), "timed out: " + what);
    }

    private static T Wait<T>(Task<T> task)
    {
        Until(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static async Task<string> Repository(string old, string now)
    {
        string root = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "user.email", "t@example.invalid");
        await Git(root, "config", "user.name", "T");
        await Git(root, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(root, "a.txt"), old);
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(root, "a.txt"), now);
        return root;
    }

    private static GitPanel Panel(MainWindow w) => w.GetVisualDescendants().OfType<GitPanel>().Single();
    private static ComboBox Picker(MainWindow w) => Panel(w).GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "GitRepositories");
    private static ListBox[] Lists(MainWindow w) => [.. Panel(w).GetVisualDescendants().OfType<ListBox>()];

    private static (MainWindow Window, DiffView View) Compare(string root, bool words = false, bool staged = false)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { DiffWordMode = words }, [Path.Combine(root, "a.txt")]) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        w.SideTabs.SelectedItem = w.GitTab;
        return (w, Show(w, staged));
    }

    private static DiffView Show(MainWindow w, bool staged)
    {
        var before = w.CurrentDiffView;
        Until(() => Lists(w) is { Length: 2 } lists && GitPanel.AllRows(lists[staged ? 1 : 0]).Any(), "listed");
        Panel(w).SelectRows(staged, _ => true);
        Until(() => w.CurrentDiffView is { } v && !ReferenceEquals(v, before) && v.Staging != DiffStaging.None, "compared");
        Until(() => w.CurrentDiffView!.HasCurrentChange, "at a change");
        for (int i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        // It opened at the second change when the first one was on the first line, and always in the word view.
        Assert.False(w.CurrentDiffView!.GoToChange(-1));
        return w.CurrentDiffView!;
    }

    private static void Click(MainWindow w, DiffView view)
    {
        var button = view.PartButtonShown;
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w)!.Value;
        w.MouseDown(at, MouseButton.Left);
        w.MouseUp(at, MouseButton.Left);
    }

    private static string Index(string root) => Wait(Git(root, "show", ":a.txt"));

    /// <summary>The index is watched: its change refreshes the comparison while the button's own refresh is under way.</summary>
    [AvaloniaFact]
    public async Task TheNextChangeIsCurrent_AlsoWhenAnotherRefreshOvertakesTheButtons()
    {
        if (!GitService.IsAvailable) return;
        const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        string root = await Repository(Old, New);
        var (w, view) = Compare(root);
        var (taking, version) = (typeof(MainWindow).GetField("_takingPart", own)!, typeof(MainWindow).GetField("_headRefreshVersion", own)!);
        var refresh = typeof(MainWindow).GetMethod("RefreshHeadDiffAsync", own)!;
        int before = (int)version.GetValue(w)!, more = 0;
        Click(w, view);
        Until(() =>
        {
            if ((bool)taking.GetValue(w)! && (int)version.GetValue(w)! > before && more < 15)
            {
                more++;
                _ = refresh.Invoke(w, [root]);
            }
            return !(bool)taking.GetValue(w)!;
        }, "staged");
        Assert.True(more > 0);
        for (int i = 0; i < 60; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.Equal(1, view.ChangeCount);
        Assert.True(view.HasCurrentChange, "the next change is current");
        Assert.True(view.PartButtonShown.IsEffectivelyEnabled);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheButton_StagesTheOutlinedChange_ThenTheNext_AndUnstagesInTheOtherList()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository(Old, New);
        var (w, view) = Compare(root);
        Assert.Equal(Loc.T("Diff.StageChange"), view.PartButtonShown.Content);
        Click(w, view);
        Until(() => view.ChangeCount == 1 && view.HasCurrentChange, "the change went, the next one is current");
        Assert.Equal(Old.Replace("first = 1", "first = 2"), Index(root));
        Assert.Equal(3, view.RightEditor.TextArea.Caret.Line);
        Assert.Same(view, w.CurrentDiffView);
        // The file is in both lists, and both say it is there in part.
        Until(() => Lists(w).All(l => GitPanel.AllRows(l).Count() == 1), "in both lists");
        Assert.All(Lists(w), l => Assert.True(GitPanel.AllRows(l).Single().InPart));

        // By the keyboard: the rest.
        view.RightEditor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
        Until(() => view.ChangeCount == 0 && !GitPanel.AllRows(Lists(w)[0]).Any(), "all staged");
        Assert.Equal(New, Index(root));
        Assert.False(view.PartButtonShown.IsEnabled);

        view = Show(w, staged: true);
        Assert.Equal(Loc.T("Diff.UnstageChange"), view.PartButtonShown.Content);
        Click(w, view);
        Until(() => view.ChangeCount == 1, "unstaged");
        Assert.Equal(New.Replace("first = 2", "first = 1"), Index(root));
        Assert.Equal(New, File.ReadAllText(Path.Combine(root, "a.txt")));
        w.Close();
    }

    [AvaloniaFact]
    public async Task SelectedLines_AreStagedAlone_AndTheButtonSaysHowMany()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository(Old, New);
        var (w, view) = Compare(root);
        var doc = view.RightEditor.Document;
        view.RightEditor.TextArea.Focus();
        // An unchanged line: nothing to stage, although the caret was in a change before.
        view.RightEditor.Select(doc.GetLineByNumber(2).Offset, 3);
        Assert.Equal(Loc.T("Diff.StageLines", 0), view.PartButtonShown.Content);
        Assert.False(view.PartButtonShown.IsEnabled);
        // The whole third line, with its line break: the fourth, where the selection ends, is not in it.
        view.RightEditor.Select(doc.GetLineByNumber(3).Offset, doc.GetLineByNumber(3).TotalLength);
        Assert.Equal(Loc.T("Diff.StageLines", 1), view.PartButtonShown.Content);
        Assert.Equal([(2, 1)], view.SelectedPart(onLeft: false)!); // outlined: only that line, on both sides
        Assert.Equal([(2, 1)], view.SelectedPart(onLeft: true)!);
        Click(w, view);
        Until(() => Index(root) != Old && view.RightEditor.SelectionLength == 0, "staged");
        Assert.Equal(Old.Replace("second = 1", "second = 2"), Index(root));
        w.Close();
    }

    [AvaloniaFact]
    public async Task InTheWordView_OneChangeOfAParagraph_IsStaged()
    {
        if (!GitService.IsAvailable) return;
        const string old = "Ala ma kota i psa, a Ola ma rybki.\n", now = "Ala ma chomika i psa, a Ola ma papugi.\n";
        string root = await Repository(old, now);
        var (w, view) = Compare(root, words: true);
        Assert.Equal(2, view.ChangeCount);
        Click(w, view);
        Until(() => view.ChangeCount == 1, "one left");
        Assert.Equal("Ala ma chomika i psa, a Ola ma rybki.\n", Index(root));
        w.Close();
    }

    [AvaloniaFact]
    public async Task UnsavedText_IsSavedFirst_OrNothingIsStaged()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository(Old, New);
        var (w, view) = Compare(root);
        view.RightEditor.Document.Insert(0, "typed ");
        int asked = 0, answer = 1;
        void Answer(Window dialog)
        {
            asked++;
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
            Dispatcher.UIThread.Post(() => buttons.First(b => Equals(b.Content, Loc.T(answer == 0 ? "Git.PartSave" : "Button.Cancel"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        }
        Dialogs.DialogOpened += Answer;
        try
        {
            Click(w, view);
            Until(() => asked == 1 && w.OwnedWindows.Count == 0, "asked");
            Assert.Equal(Old, Index(root));
            Assert.Equal(New, File.ReadAllText(Path.Combine(root, "a.txt")));
            answer = 0;
            Click(w, view);
            Until(() => asked == 2 && view.ChangeCount == 1, "staged");
        }
        finally { Dialogs.DialogOpened -= Answer; }
        Assert.Equal("typed " + New, File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.Equal("typed " + Old.Replace("first = 1", "first = 2"), Index(root));
        w.Close();
    }

    [AvaloniaFact]
    public async Task AComparisonWithHead_HasNoSuchButton()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository(Old, New);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [Path.Combine(root, "a.txt")]) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        await w.CompareWithHeadAsync(((OpenFilesModel)w.DataContext!).Active!);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(DiffStaging.None, w.CurrentDiffView!.Staging);
        Assert.False(w.CurrentDiffView.PartButtonShown.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Clone_IntoAFolderOfAnotherName_AtAChosenBranch()
    {
        if (!GitService.IsAvailable) return;
        string source = await Repository(Old, New), parent = TestDirs.New();
        await Git(source, "stash", "-q");
        await Git(source, "checkout", "-q", "-b", "feature/x");
        File.WriteAllText(Path.Combine(source, "b.txt"), "b\n");
        await Git(source, "add", ".");
        await Git(source, "commit", "-q", "-m", "b");
        await Git(source, "checkout", "-q", "main");
        SettingsStore.UseDirectory(TestDirs.New());
        Directory.CreateDirectory(parent);
        var w = new MainWindow(new AppSettings { CloneDirectory = parent }, []) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        string? opened = null;
        var start = MainWindow.StartSolutionWindow;
        MainWindow.StartSolutionWindow = path => opened = path;
        Window? form = null;
        void Opened(Window dialog) => form = dialog;
        Dialogs.DialogOpened += Opened;
        try
        {
            w.RunCommand("file.clone");
            Until(() => form is not null, "asked");
            TextBox Box(string name) => form!.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == name);
            Box("CloneAddress").Text = "https://example.invalid/other.git";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("other", Box("CloneName").Text); // the name goes with the address…
            Box("CloneAddress").Text = source;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Path.GetFileName(source), Box("CloneName").Text);
            Box("CloneName").Text = "my copy";
            Box("CloneAddress").Text = source + "/";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("my copy", Box("CloneName").Text); // …until it is the user's own
            var branches = form!.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "CloneBranch");
            branches.IsDropDownOpen = true;
            Until(() => branches.Items.Contains("feature/x"), "the branches read");
            Assert.Equal([Loc.T("Git.CloneDefaultBranchNamed", "main"), "feature/x"], branches.Items);
            Assert.Equal(0, branches.SelectedIndex);
            branches.SelectedItem = "feature/x";
            // Another repository: the choice does not go with it.
            Box("CloneAddress").Text = "https://example.invalid/other.git";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, branches.SelectedIndex);
            Assert.Single(branches.Items);
            branches.IsDropDownOpen = false;
            Box("CloneAddress").Text = source;
            branches.IsDropDownOpen = true;
            Until(() => branches.Items.Contains("feature/x"), "read again");
            branches.SelectedItem = "feature/x";
            branches.IsDropDownOpen = false;
            form!.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "Clone")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => opened is not null, "cloned");
        }
        finally
        {
            Dialogs.DialogOpened -= Opened;
            MainWindow.StartSolutionWindow = start;
        }
        Assert.Equal(Path.Combine(parent, "my copy"), opened);
        Assert.True(File.Exists(Path.Combine(opened!, "b.txt")));
        Assert.Equal("feature/x", Wait(Git(opened!, "branch", "--show-current")).Trim());
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]  // git reads no submodule from a folder unless allowed: as one without the rights to it
    [InlineData(false, true)]
    public async Task Clone_ReadsTheSubmodules_WhenTicked_AndOpensTheRepositoryAlsoWithoutThem(bool ticked, bool allowed)
    {
        if (!GitService.IsAvailable) return;
        string part = await Repository(Old, Old), source = await Repository(Old, Old), parent = TestDirs.New();
        await Git(source, "-c", "protocol.file.allow=always", "submodule", "add", "-q", part, "lib");
        await Git(source, "commit", "-q", "-m", "lib");
        SettingsStore.UseDirectory(TestDirs.New());
        Directory.CreateDirectory(parent);
        var w = new MainWindow(new AppSettings { CloneDirectory = parent }, []) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        string? opened = null;
        int told = 0;
        var start = MainWindow.StartSolutionWindow;
        MainWindow.StartSolutionWindow = path => opened = path;
        void Answer(Window dialog)
        {
            if (dialog.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(c => c.Name == "CloneSubmodules") is not { } box)
            {
                told++;
                Dispatcher.UIThread.Post(dialog.Close);
                return;
            }
            Assert.True(box.IsChecked);
            box.IsChecked = ticked;
            dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "CloneAddress").Text = source;
            Dispatcher.UIThread.Post(() => dialog.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "Clone")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        }
        string? before = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");
        Dialogs.DialogOpened += Answer;
        try
        {
            if (allowed) Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
            w.RunCommand("file.clone");
            Until(() => opened is not null && (allowed || told > 0), "cloned");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", before);
            Dialogs.DialogOpened -= Answer;
            MainWindow.StartSolutionWindow = start;
        }
        Assert.True(File.Exists(Path.Combine(opened!, "a.txt")));
        Assert.Equal(ticked && allowed, File.Exists(Path.Combine(opened!, "lib", "a.txt")));
        Assert.Equal(allowed ? 0 : 1, told);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Clone_MakesTheFolder_OpensItsWindow_AndListsTheRepository()
    {
        if (!GitService.IsAvailable) return;
        string source = await Repository(Old, New), parent = TestDirs.New();
        Directory.CreateDirectory(parent);
        SettingsStore.UseDirectory(TestDirs.New());
        var settings = new AppSettings { CloneDirectory = parent };
        var w = new MainWindow(settings, []) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        w.SideTabs.SelectedItem = w.GitTab;
        Dispatcher.UIThread.RunJobs();
        string? opened = null;
        var start = MainWindow.StartSolutionWindow;
        MainWindow.StartSolutionWindow = path => opened = path;
        void Fill(Window dialog)
        {
            var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
            if (boxes.Count == 0) return;
            Assert.Equal(parent, boxes.Single(b => b.Name == "CloneFolder").Text);
            boxes.Single(b => b.Name == "CloneAddress").Text = "git clone " + source;
            Dispatcher.UIThread.Post(() => dialog.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "Clone")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        }
        Dialogs.DialogOpened += Fill;
        try
        {
            // The last item of the list, there also while no repository is.
            var list = Picker(w);
            Assert.True(list.IsEffectivelyEnabled);
            list.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var item = (ComboBoxItem)list.ContainerFromItem(GitPanel.CloneItem)!;
            var top = TopLevel.GetTopLevel(item)!;
            var at = item.TranslatePoint(new Point(20, item.Bounds.Height / 2), top)!.Value;
            top.MouseDown(at, MouseButton.Left);
            top.MouseUp(at, MouseButton.Left);
            Until(() => opened is not null, "cloned");
        }
        finally
        {
            Dialogs.DialogOpened -= Fill;
            MainWindow.StartSolutionWindow = start;
        }
        string target = Path.Combine(parent, Path.GetFileName(source));
        Assert.Equal(target, opened);
        Assert.Equal(Old, File.ReadAllText(Path.Combine(target, "a.txt")).Replace("\r\n", "\n"));
        Assert.Contains("git clone", w.GitConsole!.Text);
        Until(() => Panel(w).Root == target, "listed");
        w.Close();

        // The folder's own window has the repository in its Git tab before any file is open.
        var folder = new MainWindow(settings, [SingleInstance.SolutionArgumentPrefix + target]);
        folder.Show();
        Until(() => folder.StartupCompleted, "started");
        folder.SideTabs.SelectedItem = folder.GitTab;
        Until(() => Panel(folder).Root == target, "the folder's repository");

        // The arrow keys on the closed list pass by the command: no dialog, and the repository stays chosen.
        int dialogs = 0;
        void Count(Window _) => dialogs++;
        Dialogs.DialogOpened += Count;
        try
        {
            Picker(folder).Focus();
            folder.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        }
        finally { Dialogs.DialogOpened -= Count; }
        Assert.Equal(0, dialogs);
        Assert.Equal(target, Picker(folder).SelectedItem);
        folder.Close();
    }

    // User's report: a click in the Git tab on the file whose comparison was on screen made the same comparison again, for seconds.
    [AvaloniaFact]
    public async Task AFileCompared_KeepsItsComparison_WhenItIsChosenInTheGitTab()
    {
        if (!GitService.IsAvailable) return;
        string root = await Repository(Old, New);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [Path.Combine(root, "a.txt")]) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        w.RunCommand("diff.head");
        Until(() => w.CurrentDiffView is { HasChanges: true }, "compared with HEAD");
        var view = w.CurrentDiffView!;
        view.GoToChange(1);
        int line = view.RightEditor.TextArea.Caret.Line;
        w.SideTabs.SelectedItem = w.GitTab;
        void Choose(bool staged)
        {
            Until(() => Lists(w) is { Length: 2 } lists && GitPanel.AllRows(lists[staged ? 1 : 0]).Any(), "listed");
            Panel(w).SelectRows(staged, _ => false);
            Panel(w).SelectRows(staged, _ => true);
            for (int i = 0; i < 60; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        }
        Choose(staged: false);
        Assert.Same(view, w.CurrentDiffView);
        Assert.Equal(line, view.RightEditor.TextArea.Caret.Line);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith(Loc.T("Git.Index") + ": a.txt") == true);

        // It is the Git tab's comparison now: a part can be staged from it, once.
        Assert.Equal(DiffStaging.Stage, view.Staging);
        Choose(staged: false);
        Assert.Same(view, w.CurrentDiffView);
        Click(w, view);
        Until(() => view.ChangeCount == 1, "one part staged");
        Assert.NotEqual(Old, Index(root));
        Assert.NotEqual(New, Index(root));

        // The staged part of the file is another comparison; so is that with HEAD now.
        Choose(staged: true);
        Until(() => w.CurrentDiffView is { Staging: DiffStaging.Unstage }, "the staged part");
        Assert.NotSame(view, w.CurrentDiffView);
        view = w.CurrentDiffView!;
        Choose(staged: true);
        Assert.Same(view, w.CurrentDiffView);
        w.CloseDiff();
        w.RunCommand("diff.head");
        Until(() => w.CurrentDiffView is { HasChanges: true }, "with HEAD again");
        view = w.CurrentDiffView!;
        Choose(staged: false);
        Until(() => w.CurrentDiffView is { Staging: DiffStaging.Stage } now && !ReferenceEquals(now, view), "with the index");
        Assert.Equal(Index(root), w.CurrentDiffView!.LeftEditor.Text);
        w.Close();
    }

    /// <summary>Answers each question of the window with the button of this name.</summary>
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
            Messages.Add(string.Join("\n", dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text)));
            string wanted = _buttons.Count > 0 ? _buttons.Dequeue() : "";
            var button = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == wanted);
            if (button is null) dialog.Close();
            else button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        public void Dispose() => Dialogs.DialogOpened -= Opened;
    }

    // User's report: a file deleted in the Git tab stayed in the list for a while.
    [AvaloniaFact]
    public async Task ADeletedFile_LeavesTheListAtOnce()
    {
        if (!GitService.IsAvailable) return;
        RecycleBin.DeleteForGoodForTests = true;
        string root = await Repository(Old, New);
        string added = Path.Combine(root, "new.txt"), tracked = Path.Combine(root, "a.txt");
        string kept = Path.Combine(root, "kept.txt"); // open too: the tab shows the repositories of the open files
        File.WriteAllText(kept, "k");
        await Git(root, "add", "kept.txt");
        await Git(root, "commit", "-q", "-m", "kept");
        File.WriteAllText(added, "x");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [tracked, kept]) { Width = 1300, Height = 700 };
        w.Show();
        Until(() => w.StartupCompleted, "started");
        w.SideTabs.SelectedItem = w.GitTab;
        string[] Listed() => [.. Lists(w).SelectMany(GitPanel.AllRows).Select(r => r.Entry.RelativePath + ":" + r.Entry.WorkTree).Order()];
        Until(() => Listed().SequenceEqual(["a.txt:M", "new.txt:?"]), "listed");
        for (int i = 0; i < 60; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }

        async Task Delete(string path, string[] left)
        {
            Task<bool> deleting;
            using (new Answers(Loc.T("Panel.Delete")))
            {
                deleting = w.DeleteFilesAsync([path]);
                bool shown = false;
                // Listed so before the whole command, git's part with it, has ended.
                while (!deleting.IsCompleted)
                {
                    shown |= Listed().SequenceEqual(left);
                    Dispatcher.UIThread.RunJobs();
                    if (shown) Assert.Equal(left, Listed()); // and it does not come back
                    await Task.Delay(1);
                }
                Assert.True(shown);
            }
            Assert.True(await deleting);
            Assert.False(File.Exists(path));
            Assert.Equal(left, Listed());
        }
        await Delete(added, ["a.txt:M"]);
        await Delete(tracked, ["a.txt:D"]);
        w.Close();
    }
}
