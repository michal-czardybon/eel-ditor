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
        w.RunCommand("git.log");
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
        Press(w.BottomPanel!, "Git.FileRepoLog");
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
}
