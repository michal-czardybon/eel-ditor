using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>
/// A selection in an editor that is hidden (behind a comparison) must not crash the renderer: AvaloniaEdit draws it
/// from visual lines that a hidden editor never builds again.
/// </summary>
public class HiddenSelectionTests
{
    private static void Frames(int n = 5)
    {
        for (int i = 0; i < n; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) Frames(1);
        Assert.True(done(), "timed out");
    }

    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, r.Error);
    }

    /// <summary>Undo gives the selection back to the editor the text was typed in, even when that one is hidden now.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoInAComparison_DoesNotGiveAHiddenEditorASelection(bool typedInTheComparison)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 100).Select(i => $"line {i}\n")));
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        Until(() => w.StartupCompleted);
        Frames();
        if (!typedInTheComparison)
        {
            w.Editor.TextArea.Focus();
            w.Editor.Select(10, 300);
            w.KeyTextInput("x");
            Frames();
        }

        w.RunCommand("diff.disk");
        Until(() => w.CurrentDiffView is not null);
        Frames();
        var diff = w.CurrentDiffView!;
        if (typedInTheComparison)
        {
            diff.RightEditor.TextArea.Focus();
            diff.RightEditor.Select(10, 300);
            w.KeyTextInput("x");
            Frames();
            diff.WordMode = true;                  // now the right side is the hidden one
            Frames();
        }
        w.RunCommand("edit.undo");
        Frames();

        Assert.Equal(0, (typedInTheComparison ? diff.RightEditor : w.Editor).SelectionLength);
        w.SimulateCrashForTests();
        w.Close();
    }

    [AvaloniaFact]
    public async Task SwitchingGitComparisons_WithSelections_DoesNotCrash()
    {
        if (!GitService.IsAvailable) return;
        SettingsStore.UseDirectory(TestDirs.New());
        string root = TestDirs.New();
        Directory.CreateDirectory(root);
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "user.email", "t@example.invalid");
        await Git(root, "config", "user.name", "T");
        string a = Path.Combine(root, "a.txt"), b = Path.Combine(root, "b.txt");
        string text = string.Concat(Enumerable.Range(1, 200).Select(i => $"line {i}\n"));
        File.WriteAllText(a, text);
        File.WriteAllText(b, text);
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        File.WriteAllText(a, text.Replace("line 100\n", "changed\n"));
        File.WriteAllText(b, text.Replace("line 150\n", "changed\n"));

        var w = new MainWindow(new AppSettings(), [a, b]);
        w.Show();
        Until(() => w.StartupCompleted);
        var files = (OpenFilesModel)w.DataContext!;
        var docA = files.Documents.Single(d => d.FilePath == a);
        var docB = files.Documents.Single(d => d.FilePath == b);
        w.Activate(docA);
        Frames();
        w.Editor.Select(5, 40);
        w.Activate(docB);
        Frames();
        w.Editor.Select(10, 400);
        Frames();

        w.SideTabs.SelectedItem = w.GitTab;
        var panel = w.GetVisualDescendants().OfType<GitPanel>().Single();
        Until(() => panel.GetVisualDescendants().OfType<ListBox>().First().ItemCount == 2);
        for (int i = 0; i < 4; i++)
        {
            string name = i % 2 == 0 ? "a.txt" : "b.txt";
            var previous = w.CurrentDiffView;
            panel.SelectRows(staged: false, r => r.Name == name);
            Until(() => w.CurrentDiffView is not null && !ReferenceEquals(w.CurrentDiffView, previous));
            Frames();
            var diff = w.CurrentDiffView!;
            diff.RightEditor.Select(0, 30);
            diff.LeftEditor.Select(0, 30);
            Frames(2);
            diff.WordMode = true;                  // hides both sides
            Frames();
            diff.WordsEditor.Select(0, 30);
            diff.WordMode = false;                 // hides the word view
            Frames();
        }

        // Closing the comparison gives the file its selection back.
        w.CloseDiff();
        w.Activate(docA);
        Frames();
        w.Editor.Select(5, 40);
        w.RunCommand("diff.head");
        Until(() => w.CurrentDiffView is not null);
        Frames();
        w.CloseDiff();
        Frames();
        Assert.Equal(40, w.Editor.SelectionLength);
        w.SimulateCrashForTests();
        w.Close();
    }
}
