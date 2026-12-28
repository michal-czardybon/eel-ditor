using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>The history in the bottom panel is of the file shown; an old version of a file is a view for a look.</summary>
public class OldVersionTests
{
    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Error}");
    }

    /// <summary>a.md with two commits, b.txt with one of them.</summary>
    private static async Task<(string A, string B)> Repository()
    {
        string root = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "user.email", "t@example.invalid");
        await Git(root, "config", "user.name", "T");
        string a = Path.Combine(root, "a.md"), b = Path.Combine(root, "b.txt");
        File.WriteAllText(a, "one\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "first of a");
        File.WriteAllText(a, "two\n");
        File.WriteAllText(b, "b\n");
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "both");
        return (a, b);
    }

    private static MainWindow Open(params string[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { ShowDocumentTabs = true }, files);
        w.Show();
        Until(() => w.StartupCompleted, "started");
        return w;
    }

    private static void Until(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(done(), what);
    }

    private static void Settle() { for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); } }

    private static OpenFilesModel Files(MainWindow w) => (OpenFilesModel)w.DataContext!;

    private static ListBox? Commits(MainWindow w) => (w.BottomPanel as HistoryPanel)?.List;

    /// <summary>The commits listed, joined; "" when the panel says there are none, null while they are read or without the panel.</summary>
    private static string? Listed(MainWindow w) => w.BottomPanel is not HistoryPanel ? null
        : ((HistoryPanel)w.BottomPanel).GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.T("History.Empty")) ? ""
        : Commits(w) is not { ItemsSource: not null } list ? null : string.Join("|", list.Items.OfType<GitCommit>().Select(c => c.Subject));

    private static void Press(Visual within, string key) => within.GetVisualDescendants().OfType<Button>()
        .First(b => Equals(b.Content, Loc.T(key))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static EditorDocument ShowFirstVersion(MainWindow w)
    {
        if (!w.IsCommandChecked("git.log")) w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history of a.md");
        w.UpdateLayout();
        Commits(w)!.SelectedIndex = 1;
        Press(w.BottomPanel!, "Git.LogOpenVersion");
        Until(() => Files(w).Active?.Version is not null, "the version is shown");
        Settle();
        return Files(w).Active!;
    }

    // User's report: with another file shown, the history stayed that of the first.
    [AvaloniaFact]
    public async Task TheHistory_IsAlwaysOfTheFileShown()
    {
        if (!GitService.IsAvailable) return;
        var (a, b) = await Repository();
        string outside = Path.Combine(TestDirs.New(), "c.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "c");
        var w = Open(a, b, outside);
        w.Activate(Files(w).FindByPath(a));
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "a.md");
        w.Activate(Files(w).FindByPath(b));
        Until(() => Listed(w) == "both", "b.txt");
        w.Activate(Files(w).FindByPath(outside));
        Until(() => Listed(w) == "", "a file of no repository");
        w.NewDocument();
        Until(() => Listed(w) == "", "a new document");
        w.Activate(Files(w).FindByPath(a));
        Until(() => Listed(w) == "both|first of a", "a.md again");

        // Another file shown while the panel is hidden.
        w.RunCommand("view.results");
        w.Activate(Files(w).FindByPath(b));
        Settle();
        w.RunCommand("view.results");
        Until(() => Listed(w) == "both", "b.txt when the panel is back");
        w.Close();
    }

    // User's report: it was an unsaved document "Untitled 2" at the end of Open files.
    [AvaloniaFact]
    public async Task AnOldVersion_IsAReadOnlyView_NotAnOpenFile()
    {
        if (!GitService.IsAvailable) return;
        var (a, b) = await Repository();
        var w = Open(a, b);
        var file = Files(w).FindByPath(a)!;
        w.Activate(file);
        var version = ShowFirstVersion(w);
        Assert.Equal("one\n", version.Document.Text);
        Assert.Equal($"a.md ({version.Version!.Commit.ShortHash})", version.FileName);
        Assert.True(version.IsMarkdown);
        Assert.Equal(0, version.UntitledNumber);                  // takes no "Untitled" number
        Assert.Equal([a, b], Files(w).MostRecentlyUsed().Select(d => d.FilePath).Order());
        Assert.Same(file, w.FilesTree.SelectedItem);              // the file it is a version of
        Assert.Equal("both|first of a", Listed(w));               // and its history

        // Nothing changes it.
        Assert.True(w.Editor.IsReadOnly);
        w.Editor.SelectAll();
        foreach (string id in new[] { "edit.eolCrLf", "edit.eolCr", "edit.cut", "edit.paste", "edit.duplicate", "edit.deleteLine", "edit.trimTrailing",
                     "edit.moveDown", "edit.upper", "edit.comment", "edit.indentToTabs", "edit.toCyr.ru", "md.bold", "md.h1", "md.task", "md.table.insert",
                     "wrap.reflow", "wrap.joinLines", "wrap.split80" })
            if (w.CommandCanExecute(id)) { w.RunCommand(id); Settle(); Assert.True("one\n" == version.Document.Text, id); }
        w.KeyTextInput("x");
        Settle();
        Assert.Equal("one\n", version.Document.Text);
        Assert.False(version.IsDirty);

        // Closed, it gives way to its file, and leaves nothing behind.
        w.CloseByUser(version);
        Until(() => ReferenceEquals(Files(w).Active, file) && version.IsClosed, "back at the file");
        Assert.False(w.Editor.IsReadOnly);
        Assert.Equal(2, Files(w).Documents.Count);

        // Gone also when another document is shown.
        version = ShowFirstVersion(w);
        w.Activate(Files(w).FindByPath(b));
        Until(() => version.IsClosed, "released");
        w.Close();
    }

    [AvaloniaFact]
    public async Task AClickOnTheMarkedFile_GoesBackFromItsOldVersion()
    {
        if (!GitService.IsAvailable) return;
        var (a, b) = await Repository();
        var w = Open(a, b);
        var file = Files(w).FindByPath(a)!;
        w.Activate(file);
        ShowFirstVersion(w);
        w.UpdateLayout();
        var name = w.FilesTree.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "a.md" && t.IsEffectivelyVisible);
        var at = name.TranslatePoint(new Point(4, 4), w)!.Value;
        w.MouseDown(at, MouseButton.Left);
        w.MouseUp(at, MouseButton.Left);
        Until(() => ReferenceEquals(Files(w).Active, file), "the file is shown");
        w.Close();
    }

    [AvaloniaFact]
    public async Task AnOldVersion_IsComparedWithTheFile_AndSavedAsACopy()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        var w = Open(a);
        var version = ShowFirstVersion(w);
        string copy = Path.Combine(Path.GetDirectoryName(a)!, "copy.md");
        Assert.True(await w.SaveVersionAsAsync(version, copy));
        Assert.Equal("one\n", File.ReadAllText(copy));
        Assert.Equal("two\n", File.ReadAllText(a));
        Assert.Equal(copy, Files(w).Active!.FilePath);
        Assert.False(w.Editor.IsReadOnly);

        w.Activate(Files(w).FindByPath(a));
        ShowFirstVersion(w);
        Press(w.InfoBar, "Git.LogCompareWorking");
        Until(() => w.CurrentDiffView is { HasChanges: true }, "compared");
        Assert.Equal("one\n", w.CurrentDiffView!.LeftEditor.Text);
        Assert.Equal("two\n", w.CurrentDiffView.RightEditor.Text);
        w.Close();
    }

    // Bold, headings and moving rows changed a text shown read-only (in Cyrillic too).
    [AvaloniaFact]
    public void MarkdownCommands_DoNotRunInAReadOnlyView()
    {
        string path = Path.Combine(TestDirs.New(), "t.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "| a | b |\n|---|---|\n| c | d |\n| e | f |\n");
        var w = Open(path);
        w.Editor.CaretOffset = w.Editor.Text.IndexOf('e');
        string[] ids = ["md.bold", "md.italic", "md.strike", "md.code", "md.highlight", "md.sub", "md.sup", "md.task", "md.h0", "md.h1", "md.clearFormat",
            "md.table.insert", "md.table.rowUp", "md.table.rowBelow", "md.table.colMoveLeft", "md.table.colMoveRight", "md.table.split"];
        Assert.Empty(ids.Where(id => !w.CommandCanExecute(id)));
        w.RunCommand("view.cyr.sr");
        Settle();
        Assert.True(w.Editor.IsReadOnly);
        Assert.Empty(ids.Where(w.CommandCanExecute));
        w.Close();
    }

    // The history looked unlike the log: other fonts, colours and names of commands, and no numbers of lines.
    [AvaloniaFact]
    public async Task TheHistory_HasTheTableOfTheLog_AndLeadsToIt()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        var w = Open(a);
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history");
        w.UpdateLayout();
        string[] Texts(Visual within) => [.. within.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];
        ListBoxItem First(ListBox list) => list.GetVisualDescendants().OfType<ListBoxItem>().First();
        var history = Commits(w)!;
        history.SelectedIndex = 1;
        Assert.Contains("main", Texts(First(history)));            // the branch's label
        Press(w.BottomPanel!, "History.FullLog");
        Until(() => w.OwnedWindows.OfType<GitLogWindow>().SingleOrDefault() is { Commits.Count: 2 } l && l.CommitList.SelectedItem is GitCommit { Subject: "first of a" }, "the log at the commit");
        var log = w.OwnedWindows.OfType<GitLogWindow>().Single();
        log.UpdateLayout();
        Assert.Equal(Texts(First(log.CommitList)), Texts(First(history)));
        Assert.Contains("+1", Texts(First(history)));
        log.Close();

        // The choice of the date is common to both.
        var date = w.BottomPanel!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith(Loc.T("Git.LogAuthorDate")) == true);
        var at = date.TranslatePoint(new Point(5, 5), w)!.Value;
        w.MouseDown(at, MouseButton.Left);
        w.MouseUp(at, MouseButton.Left);
        Assert.True(w.Settings.GitLogCommitDate);
        Assert.StartsWith(Loc.T("Git.LogCommitDate"), date.Text);
        w.Close();
    }

    private static Button ButtonOf(Visual within, string key) => within.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T(key)));

    // User's report: "Show changes" and the others looked ready before any commit was chosen, and did nothing.
    [AvaloniaFact]
    public async Task TheHistorysCommands_NeedAChosenCommit_AndTheDefaultOneIsBold()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        var w = Open(a);
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history");
        w.UpdateLayout();
        string[] ofCommit = ["Git.LogShowChanges", "Git.LogOpenVersion", "Git.LogCompareWorking"];
        var menu = Commits(w)!.ContextMenu!.Items.OfType<MenuItem>().ToList();
        MenuItem Item(string key) => menu.Single(i => Equals(i.Header, Loc.T(key)));
        Assert.All(ofCommit, k => Assert.False(ButtonOf(w.BottomPanel!, k).IsEnabled || Item(k).IsEnabled, k));
        Assert.True(ButtonOf(w.BottomPanel!, "History.FullLog").IsEnabled);
        Commits(w)!.SelectedIndex = 0;
        Assert.All(ofCommit, k => Assert.True(ButtonOf(w.BottomPanel!, k).IsEnabled && Item(k).IsEnabled, k));
        Commits(w)!.SelectedIndex = -1;
        Assert.All(ofCommit, k => Assert.False(ButtonOf(w.BottomPanel!, k).IsEnabled, k));
        Assert.Equal([Item("Git.LogShowChanges")], menu.Where(i => i.FontWeight == Avalonia.Media.FontWeight.Bold));
        w.Close();
    }

    // User's report: the font size of the history could not be changed.
    [AvaloniaFact]
    public async Task TheHistory_IsZoomedAsTheLog_AndKeepsTheChosenCommit()
    {
        if (!GitService.IsAvailable) return;
        var (a, b) = await Repository();
        var w = Open(a, b);
        w.Activate(Files(w).FindByPath(a));
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history");
        w.UpdateLayout();
        var panel = (HistoryPanel)w.BottomPanel!;
        double text = w.Editor.FontSize, size = panel.TextSize;
        panel.List.SelectedIndex = 1;
        Press(panel, "A+");
        w.UpdateLayout();
        Assert.Equal(size + 1, panel.TextSize);
        Assert.Equal(1, panel.List.SelectedIndex);
        Assert.Contains(panel.List.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "both" && t.FontSize == size + 1);

        // The keys act where the keyboard is.
        panel.List.GetVisualDescendants().OfType<ListBoxItem>().First().Focus();
        w.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.Equal, "=");
        Assert.Equal(size + 2, panel.TextSize);
        Assert.Equal(text, w.Editor.FontSize);
        Assert.Equal(size + 2, w.Settings.GitLogFontSize);
        w.Editor.TextArea.Focus();
        w.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.Equal, "=");
        Assert.Equal(size + 2, panel.TextSize);
        Assert.Equal(text + 1, w.Editor.FontSize);

        // The history of the next file has the size too, and the last one stays until it is read.
        w.Activate(Files(w).FindByPath(b));
        Assert.Same(panel, w.BottomPanel);
        Until(() => Listed(w) == "both", "b.txt");
        Assert.Equal(size + 2, ((HistoryPanel)w.BottomPanel!).TextSize);
        w.Close();
    }

    [AvaloniaFact]
    public async Task AnOldVersion_ShowsTheChangesOfItsCommit()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        File.WriteAllText(a, "three\n");
        var w = Open(a);
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history of a.md");
        w.UpdateLayout();
        Commits(w)!.SelectedIndex = 0;
        Press(w.BottomPanel!, "Git.LogOpenVersion");
        Until(() => Files(w).Active?.Version is not null, "the version is shown");
        Settle();
        var version = Files(w).Active!;
        Press(w.InfoBar, "Git.LogShowChanges");
        Until(() => w.CurrentDiffView is { HasChanges: true }, "compared");
        Assert.Equal("one\n", w.CurrentDiffView!.LeftEditor.Text);
        Assert.Equal("two\n", w.CurrentDiffView.RightEditor.Text);
        Assert.True(w.CurrentDiffView.RightEditor.IsReadOnly);
        w.CloseDiff();
        Settle();
        Assert.Same(version, Files(w).Active);
        Assert.False(version.IsClosed);

        // The working copy against the version; the file by itself is not shown in between.
        Press(w.InfoBar, "Git.LogCompareWorking");
        Until(() =>
        {
            Assert.True(w.CurrentDiffView is not null || ReferenceEquals(Files(w).Active, version), "the file was shown before its comparison");
            return w.CurrentDiffView is not null;
        }, "compared with the working copy");
        Assert.Equal("two\n", w.CurrentDiffView!.LeftEditor.Text);
        Assert.Equal("three\n", w.CurrentDiffView.RightEditor.Text);
        w.Close();
    }

    // What is being read is said in the status bar, but only when it takes a while: a sign for less would only blink.
    [AvaloniaFact]
    public async Task TheStatusBar_SaysThatSomethingIsRead_WhenItTakesLong()
    {
        string path = Path.Combine(TestDirs.New(), "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "a");
        var w = Open(path);
        var sign = w.FindControl<TextBlock>("StatusBusy")!;
        using (w.Busy())
        {
            Assert.False(sign.IsVisible);
            for (int i = 0; i < 100 && !sign.IsVisible; i++) await Task.Delay(50);
            Assert.True(sign.IsVisible);
            using (w.Busy()) { }                       // a short one within does not end it
            Assert.True(sign.IsVisible);
        }
        Assert.False(sign.IsVisible);
        w.Busy().Dispose();
        await Task.Delay(500);
        Assert.False(sign.IsVisible);
        w.Close();
    }

    // User's request: the preferences had only the size of the text.
    [AvaloniaFact]
    public async Task TheLogsFontSize_IsInThePreferences_AndReachesWhatIsOpen()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        var w = Open(a);
        w.RunCommand("git.log");
        Until(() => Listed(w) == "both|first of a", "the history");
        w.UpdateLayout();
        Press(w.BottomPanel!, "History.FullLog");
        Until(() => w.OwnedWindows.OfType<GitLogWindow>().Any(), "the log");
        double text = w.Settings.FontSize;

        var dialog = new SettingsWindow(w.Settings);
        dialog.Show();
        Settle();
        dialog.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.Name == "LogFontSize").Value = 17;
        Press(dialog, "Button.Ok");
        Assert.Equal((17, text), (w.Settings.GitLogFontSize, w.Settings.FontSize));
        w.ApplyLogTextSize();
        Assert.Equal(17, ((HistoryPanel)w.BottomPanel!).TextSize);
        Assert.Equal(17, w.OwnedWindows.OfType<GitLogWindow>().Single().TextSize);
        w.OwnedWindows.OfType<GitLogWindow>().Single().Close();
        w.Close();
    }

    // User's request: the history follows the file, so its button is a state of the window, not an action.
    [AvaloniaFact]
    public async Task TheHistorysButton_TurnsItOnAndOff_AndShowsWhetherItIsThere()
    {
        if (!GitService.IsAvailable) return;
        var (a, _) = await Repository();
        string outside = Path.Combine(TestDirs.New(), "c.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "c");
        var w = Open(a, outside);
        w.Activate(Files(w).FindByPath(a));
        Settle();
        var button = w.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Tag, "git.log"));
        void Click()
        {
            button.IsChecked = !(button.IsChecked == true); // as a click does before it is handled
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Assert.False(button.IsChecked);
        Click();
        Assert.True(button.IsChecked);                       // at once, while the commits are read
        Until(() => Listed(w) == "both|first of a", "on");
        Settle();
        Assert.True(button.IsChecked);
        Click();
        Assert.Null(w.BottomPanel);
        Assert.False(button.IsChecked);

        // Turned off before it came.
        Click();
        Click();
        Settle();
        Settle();
        Assert.Null(w.BottomPanel);
        Assert.False(button.IsChecked);

        // The panel can be turned off over a file of no repository, and also by its own close button and Escape.
        Click();
        Until(() => Listed(w) == "both|first of a", "on again");
        w.Activate(Files(w).FindByPath(outside));
        Until(() => Listed(w) == "", "no repository");
        Assert.True(button.IsEnabled && button.IsChecked == true);
        Click();
        Assert.False(button.IsChecked);
        Assert.False(button.IsEnabled);

        // The search results in its place: it is not the history.
        w.Activate(Files(w).FindByPath(a));
        Click();
        Until(() => Listed(w) == "both|first of a", "on once more");
        w.RunCommand("view.results");
        Assert.False(button.IsChecked);
        w.Close();
    }
}
