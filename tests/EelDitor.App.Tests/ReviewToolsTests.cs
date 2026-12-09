using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>The git console's font and links, deleting files, refreshing a comparison, the map's hint.</summary>
public class ReviewToolsTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static MainWindow Open(params string[] args)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), args);
        w.Show();
        Until(() => w.StartupCompleted);
        return w;
    }

    private static void Until(Func<bool> done, Func<string>? what = null, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(done(), "timed out: " + what?.Invoke());
    }

    private static IReadOnlyList<EditorDocument> Docs(MainWindow w) => ((OpenFilesModel)w.DataContext!).Documents;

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

    private static GitService.Command Finished(string line, string output)
    {
        var command = new GitService.Command("C:/repo", line);
        typeof(GitService.Command).GetProperty(nameof(GitService.Command.Result))!
            .SetValue(command, new GitService.Result(0, System.Text.Encoding.UTF8.GetBytes(output), ""));
        return command;
    }

    [AvaloniaFact]
    public void TheConsole_FindsWebAddresses_AndOpensThemWithCtrlClickOnly()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var opened = new List<string>();
        var commands = new List<GitService.Command>
        {
            Finished("git push", "remote: Create a pull request for 'feature' on GitHub by visiting:\nremote:      https://github.com/someone/project/pull/new/feature\nSee https://example.org/help."),
        };
        var console = new GitConsoleWindow(commands, _ => null, commands.Clear, new AppSettings(), opened.Add);
        console.Show();
        Dispatcher.UIThread.RunJobs();
        // The full stop after an address in a sentence is not part of it.
        Assert.Equal(["https://github.com/someone/project/pull/new/feature", "https://example.org/help"], console.Links);

        // Where the first address is drawn: a plain click selects text, Ctrl+click opens it.
        string text = console.Text;
        var block = console.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        var rect = block.TextLayout.HitTestTextRange(text.IndexOf("https://github", StringComparison.Ordinal), 10).First();
        var point = rect.Center;
        Assert.Equal("https://github.com/someone/project/pull/new/feature", console.LinkAt(point));
        Assert.False(console.OpenLinkAt(point, Avalonia.Input.KeyModifiers.None));
        Assert.Empty(opened);
        Assert.True(console.OpenLinkAt(point, Avalonia.Input.KeyModifiers.Control));
        Assert.Equal(["https://github.com/someone/project/pull/new/feature"], opened);
        console.Close();
    }

    [AvaloniaFact]
    public void TheConsolesFontSize_IsTheRepositoryLogs_AndIsKept()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var settings = new AppSettings { GitLogFontSize = 15 };
        var console = new GitConsoleWindow([], _ => null, () => { }, settings);
        console.Show();
        Assert.Equal(15, console.TextSize);
        console.SetTextSize(17);
        Assert.Equal(17, settings.GitLogFontSize);
        Assert.Equal(17, SettingsStore.Load().GitLogFontSize);
        console.Close();
        var log = new GitLogWindow(NewDir());
        Assert.Equal(GitLogWindow.DefaultTextSize, log.TextSize); // without the main window: no settings, the default
    }

    [AvaloniaFact]
    public async Task DeletingAnOpenFile_AsksClosesItAndRemovesItFromDisk()
    {
        RecycleBin.DeleteForGoodForTests = true;
        string dir = NewDir();
        string path = Path.Combine(dir, "a.txt");
        string other = Path.Combine(dir, "b.txt");
        File.WriteAllText(path, "one\n");
        File.WriteAllText(other, "two\n");
        var w = Open(path, other);
        Until(() => Docs(w).Count == 2);
        Docs(w).First(d => d.FilePath == path).Document.Insert(0, "unsaved ");

        using (var no = new Answers(Loc.T("Button.Cancel")))
        {
            var cancelled = w.DeleteFilesAsync([path]);
            Until(() => cancelled.IsCompleted);
            Assert.False(await cancelled);
            Assert.True(File.Exists(path));
            // The question names the file and warns about the unsaved changes.
            Assert.Contains("a.txt", no.Messages.Single());
            Assert.Contains(Loc.T("Panel.DeleteUnsaved"), no.Messages.Single());
        }

        using (new Answers(Loc.T("Panel.Delete")))
        {
            var deleting = w.DeleteFilesAsync([path]);
            Until(() => deleting.IsCompleted);
            Assert.True(await deleting);
        }
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(other));
        Assert.DoesNotContain(Docs(w), d => d.FilePath == path);
        w.Close();
    }

    [AvaloniaFact]
    public async Task RefreshingAComparisonWithDisk_ReadsTheFileAgain()
    {
        string dir = NewDir();
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, "one\ntwo\n");
        var w = Open(path);
        var doc = Docs(w).Single(d => d.FilePath == path);
        doc.Document.Insert(0, "zero\n");                   // unsaved: the file on disk is not reloaded into it
        await w.CompareWithDiskAsync(doc);
        var view = w.CurrentDiffView!;
        Assert.Equal("one\ntwo\n", view.LeftEditor.Document.Text);

        File.WriteAllText(path, "one\ntwo\nthree\n");       // changed by another program
        var refreshing = w.RefreshDiffAsync();
        Until(() => refreshing.IsCompleted);
        await refreshing;
        Assert.Same(view, w.CurrentDiffView);
        Assert.Equal("one\ntwo\nthree\n", view.LeftEditor.Document.Text);
        Assert.Equal("zero\none\ntwo\n", view.RightEditor.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task BrowsingAComparisonForAWhile_SuggestsTheMap_Once()
    {
        string dir = NewDir();
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, "one\n");
        var w = Open(path);
        var doc = Docs(w).Single();
        doc.Document.Insert(0, "zero\n");
        await w.CompareWithDiskAsync(doc);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        w.HintClock = () => now;

        w.NoteDiffBrowsing();
        now = now.AddSeconds(2); w.NoteDiffBrowsing();
        now = now.AddSeconds(4); w.NoteDiffBrowsing();      // a pause: counting starts again
        now = now.AddSeconds(2); w.NoteDiffBrowsing();
        Assert.Null(w.ShownHint);
        now = now.AddSeconds(2); w.NoteDiffBrowsing();
        now = now.AddSeconds(2); w.NoteDiffBrowsing();      // five seconds of browsing
        Assert.NotNull(w.ShownHint);
        Assert.Contains(MainWindow.MapHint, w.Settings.SeenHints);
        Assert.Contains(MainWindow.MapHint, SettingsStore.Load().SeenHints);

        // A bubble only: the tab's tooltip, nothing to click.
        Assert.Same(w.FindControl<TabItem>("MapTab"), w.ShownHint);
        Assert.True(ToolTip.GetIsOpen(w.ShownHint!));
        Assert.Equal(Loc.T("Hint.Map"), ToolTip.GetTip(w.ShownHint!));
        var tab = w.ShownHint!;
        w.HideHint();
        Assert.False(ToolTip.GetIsOpen(tab));
        Assert.Null(ToolTip.GetTip(tab));
        Assert.Null(w.ShownHint);
        for (int i = 0; i < 10; i++) { now = now.AddSeconds(1); w.NoteDiffBrowsing(); }
        Assert.Null(w.ShownHint);                           // once ever
        w.Close();
    }

    [AvaloniaFact]
    public async Task WhoOpensTheMapWhileComparing_GetsNoHint()
    {
        string dir = NewDir();
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, "one\n");
        var w = Open(path);
        var doc = Docs(w).Single();
        doc.Document.Insert(0, "zero\n");
        await w.CompareWithDiskAsync(doc);
        w.RunCommand("view.map");
        Assert.Contains(MainWindow.MapHint, w.Settings.SeenHints);
        w.Close();
    }
}
