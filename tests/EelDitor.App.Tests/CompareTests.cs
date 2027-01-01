using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Files;

namespace EelDitor.App.Tests;

/// <summary>Comparing two files and two folders.</summary>
public class CompareTests
{
    private static string Write(string dir, string name, string text)
    {
        string path = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static (string Left, string Right) Folders()
    {
        string a = TestDirs.New(), b = TestDirs.New();
        Write(a, "a.txt", "one\ntwo\nthree\nfour\nfive\n"); Write(b, "a.txt", "one\n2\nthree\nfour\n5\n");
        Write(a, "same.txt", "s\n"); Write(b, "same.txt", "s\n");
        Write(a, "sub/b.txt", "x\n"); Write(b, "sub/b.txt", "y\n");
        Write(a, "sub/left.txt", "l\n"); Write(b, "sub/right.txt", "r\n");
        File.WriteAllBytes(Path.Combine(a, "z.bin"), [1, 0, 2, 0, 3]); File.WriteAllBytes(Path.Combine(b, "z.bin"), [1, 0, 2, 0, 4]);
        return (a, b);
    }

    private static void Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.True(done(), "timed out");
    }

    private static MainWindow Open(params string[] args)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), args) { Width = 1200, Height = 800 };
        w.Show();
        Until(() => w.StartupCompleted);
        return w;
    }

    private static MainWindow OpenFolders(string a, string b)
    {
        var w = Open(SingleInstance.CompareSwitch, a, b);
        Until(() => w.ComparePanel!.Result is not null);
        return w;
    }

    private static IReadOnlyList<EditorDocument> Docs(MainWindow w) => ((OpenFilesModel)w.DataContext!).Documents;

    private static void Choose(MainWindow w, string name)
    {
        IEnumerable<CompareItem> All(IEnumerable<CompareItem> items) => items.SelectMany(i => All(i.Children).Prepend(i));
        w.ComparePanel!.Tree.SelectedItem = All((IEnumerable<CompareItem>)w.ComparePanel.Tree.ItemsSource!).First(i => i.Path == name);
    }

    private static string Titles(MainWindow w) => w.CurrentDiffView is { } v
        ? string.Join("|", v.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)) : "";

    /// <summary>Answers the next dialog.</summary>
    private sealed class Answer : IDisposable
    {
        private readonly Action<Window> _act;
        public Answer(Action<Window> act) { _act = act; Dialogs.DialogOpened += Opened; }
        private void Opened(Window dialog) => Dispatcher.UIThread.Post(() => _act(dialog), DispatcherPriority.Background);
        public void Dispose() => Dialogs.DialogOpened -= Opened;
    }

    private static T Named<T>(Window dialog, string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static Button ButtonOf(Window dialog, string key) => dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == Loc.T(key));

    private static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void TwoFiles_AreBothEditable_AndSaveTakesTheSideOfTheCaret()
    {
        var (a, b) = Folders();
        string left = Path.Combine(a, "a.txt"), right = Path.Combine(b, "a.txt");
        var w = Open(SingleInstance.CompareSwitch, left, right);
        Until(() => w.CurrentDiffView is not null);
        var view = w.CurrentDiffView!;
        Assert.True(view.LeftEditable && view.RightEditable);
        Assert.Equal(2, view.Diff.Blocks.Count);

        view.LeftEditor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        view.LeftEditor.Document.Insert(0, "L");
        Until(() => view.UnsavedShown == (true, false));
        // Was: Ctrl+S saved the right file, whichever side was being edited.
        w.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        Until(() => view.UnsavedShown == (false, false)); // the file is not read before: that would get in the way of saving it
        Assert.StartsWith("Lone", File.ReadAllText(left));
        Assert.StartsWith("one", File.ReadAllText(right));

        view.RightEditor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        view.RightEditor.Document.Insert(0, "R");
        Until(() => view.UnsavedShown == (false, true));
        w.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        Until(() => view.UnsavedShown == (false, false));
        Assert.StartsWith("Rone", File.ReadAllText(right));
        w.Close();
    }

    [AvaloniaFact]
    public void LookedAtFiles_DoNotStayOpen_AfterTheComparison()
    {
        var (a, b) = Folders();
        string mine = Write(TestDirs.New(), "mine.txt", "m\n");
        var w = Open(mine);
        Until(() => Docs(w).Any(d => d.FilePath == mine));
        w.CompareFilesAsync(Path.Combine(a, "a.txt"), Path.Combine(b, "a.txt")).Watch();
        Until(() => w.CurrentDiffView is not null);
        w.Activate(Docs(w).First(d => d.FilePath == mine));
        Until(() => Docs(w).All(d => d.FilePath == mine));
        Assert.Null(w.CurrentDiffView);
        w.Close();
    }

    [AvaloniaFact]
    public void Whitespace_CanBeIgnored_AndOnlyLineEndingsAreNotCalledIdentical()
    {
        string dir = TestDirs.New();
        string one = Write(dir, "1.cs", "a\n\tb\n"), two = Write(dir, "2.cs", "a\n    b\n"), three = Write(dir, "3.cs", "a\r\n\tb\r\n");
        var w = Open(SingleInstance.CompareSwitch, one, two);
        Until(() => w.CurrentDiffView is not null);
        Assert.Single(w.CurrentDiffView!.Diff.Blocks);
        w.CurrentDiffView.IgnoreWhitespace = true;
        Assert.Empty(w.CurrentDiffView.Diff.Blocks);
        Assert.Contains(Loc.T("Diff.OnlyWhitespace"), Titles(w));

        w.CompareFilesAsync(one, three).Watch();
        Until(() => Titles(w).Contains("3.cs"));
        Assert.False(w.CurrentDiffView!.IgnoreWhitespace); // a choice for that comparison, not for all (git's too)
        Assert.Contains(Loc.T("Diff.OnlyLineEndings"), Titles(w));
        w.Close();
    }

    [AvaloniaFact]
    public void TwoFolders_ShowTheDifferencesInOneTree_AndTheChosenFileBeside()
    {
        var (a, b) = Folders();
        var w = OpenFolders(a, b);
        var panel = w.ComparePanel!;
        Assert.Equal(["sub/b.txt", "sub/left.txt", "sub/right.txt", "a.txt", "z.bin"], panel.Shown.Select(f => f.RelativePath)); // not the identical one
        Assert.Equal(Loc.T("Mode.CompareFolders"), w.ModeText);
        Assert.Contains(Path.GetFileName(a), w.Title!);
        Assert.Equal(Loc.T("Compare.ChooseFile"), w.CompareNote);
        Assert.Empty(Docs(w)); // and no untitled document

        Choose(w, "a.txt");
        Until(() => w.CurrentDiffView is not null);
        Assert.Null(w.CompareNote);
        Assert.Equal("one\ntwo\nthree\nfour\nfive\n", w.CurrentDiffView!.LeftEditor.Document.Text);
        Choose(w, "sub/left.txt");
        Until(() => Titles(w).Contains(Loc.T("Compare.NoSuchFile")));
        Assert.Equal("l\n", w.CurrentDiffView!.LeftEditor.Document.Text);
        Assert.Equal("", w.CurrentDiffView.RightEditor.Document.Text);
        Choose(w, "sub/right.txt");
        Until(() => w.CurrentDiffView?.RightEditor.Document.Text == "r\n");
        Choose(w, "z.bin");
        Until(() => w.CompareNote?.Contains('4') == true);
        Assert.Null(w.CurrentDiffView);
        Until(() => Docs(w).Count == 0); // those looked at are closed again

        panel.Toggle(ComparedState.Same).IsChecked = true;
        Click(panel.Toggle(ComparedState.Same));
        panel.Toggle(ComparedState.Same).IsChecked = true;
        panel.Filter.Text = "same";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("z.bin", panel.Shown.Select(f => f.RelativePath)); // the one in view stays
        w.Close();
    }

    [AvaloniaFact]
    public void F7_GoesOnToTheNextFile_AndBackToTheLastChangeOfThePreviousOne()
    {
        var (a, b) = Folders();
        var w = OpenFolders(a, b);
        void F7(RawInputModifiers mods = RawInputModifiers.None) { w.KeyPress(Key.F7, mods, PhysicalKey.F7, null); Dispatcher.UIThread.RunJobs(); }
        string? Shown() => w.ComparePanel!.Current?.RelativePath;
        F7();
        Until(() => Shown() == "sub/b.txt" && w.CurrentDiffView is not null);
        F7(); Until(() => Shown() == "sub/left.txt" && Titles(w).Contains("left.txt"));
        F7(); Until(() => Shown() == "sub/right.txt" && Titles(w).Contains("right.txt"));
        F7(); Until(() => Shown() == "a.txt" && w.CurrentDiffView?.Diff.Blocks.Count == 2);
        Assert.Equal(0, w.CurrentDiffView!.CurrentBlock);
        F7(); Assert.Equal(1, w.CurrentDiffView.CurrentBlock);
        F7(); Until(() => Shown() == "z.bin" && w.CompareNote is not null);
        F7(); Assert.Equal("z.bin", Shown()); // the last one: it stays
        F7(RawInputModifiers.Shift);
        Until(() => Shown() == "a.txt" && w.CurrentDiffView is not null);
        Until(() => w.CurrentDiffView!.CurrentBlock == 1);
        for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, w.CurrentDiffView!.CurrentBlock);
        w.Close();
    }

    [AvaloniaFact]
    public void ASavedFile_TakesItsNewStateInTheTree_AndStaysThereWhileShown()
    {
        var (a, b) = Folders();
        var w = OpenFolders(a, b);
        Choose(w, "sub/b.txt");
        Until(() => w.CurrentDiffView is not null);
        w.CurrentDiffView!.CopyAll(toRight: true);
        w.CurrentDiffView.RightEditor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        w.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
        Until(() => w.ComparePanel!.Current?.State == ComparedState.Same);
        Assert.Contains("sub/b.txt", w.ComparePanel!.Shown.Select(f => f.RelativePath));
        Assert.NotNull(w.CurrentDiffView);
        w.Close();
    }

    [AvaloniaFact]
    public void Swap_TurnsTheSides_OfTheTreeAndTheFileShown()
    {
        var (a, b) = Folders();
        var w = OpenFolders(a, b);
        Choose(w, "sub/b.txt");
        Until(() => w.CurrentDiffView is not null);
        Click(w.ComparePanel!.GetVisualDescendants().OfType<Button>().First(x => x.Content as string == Loc.T("Compare.Swap")));
        Until(() => w.CurrentDiffView?.LeftEditor.Document.Text == "y\n");
        Assert.Equal(ComparedState.OnlyRight, w.ComparePanel!.Result!.Files.Single(f => f.RelativePath == "sub/left.txt").State);
        Assert.Equal(b, w.ComparePanel.Result.Left);
        w.Close();
    }

    [AvaloniaFact]
    public void TheDialog_ShowsWhichFolderIsNewer_SwapsThem_AndKeepsTheOptions()
    {
        var (a, b) = Folders();
        foreach (string f in Directory.GetFiles(a, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2020, 1, 1));
        bool seen = false;
        using var answer = new Answer(d =>
        {
            Until(() => Named<TextBlock>(d, "CompareRightNewer").IsVisible);
            Assert.False(Named<TextBlock>(d, "CompareLeftNewer").IsVisible);
            Assert.Contains("2020", Named<TextBlock>(d, "CompareLeftDates").Text);
            Click(Named<Button>(d, "CompareSwap"));
            Until(() => Named<TextBlock>(d, "CompareLeftNewer").IsVisible);
            Assert.Equal(b, Named<TextBox>(d, "CompareLeft").Text);
            Named<TextBox>(d, "CompareRight").Text = b;
            Until(() => !ButtonOf(d, "Compare.Run").IsEnabled); // the same folder
            Named<TextBox>(d, "CompareRight").Text = $"\"{a}\"";  // as Explorer copies a path
            Until(() => ButtonOf(d, "Compare.Run").IsEnabled);
            Assert.True(Named<CheckBox>(d, "CompareSkipIgnored").IsChecked);
            Named<CheckBox>(d, "CompareSkipBinary").IsChecked = true;
            seen = true;
            Click(ButtonOf(d, "Compare.Run"));
        });
        // As Explorer starts it: two selected folders, and a question first.
        var w = Open(SingleInstance.CompareSwitch, SingleInstance.AskSwitch, a, b);
        Until(() => w.ComparePanel!.Result is not null);
        Assert.True(seen);
        Assert.Equal(b, w.ComparePanel!.Result!.Left);
        Assert.DoesNotContain(w.ComparePanel.Result.Files, f => f.IsBinary);
        Assert.True(w.Settings.CompareSkipBinary);
        Assert.Equal([b + "\n" + a], w.Settings.RecentFolderPairs);
        w.Close();
    }

    [AvaloniaFact]
    public void ACancelledQuestion_ClosesTheWindowStartedForIt()
    {
        var (a, _) = Folders();
        using var answer = new Answer(d => d.Close());
        bool closed = false;
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [SingleInstance.CompareSwitch, a]);
        w.Closed += (_, _) => closed = true;
        w.Show();
        Until(() => closed);
    }

    [AvaloniaFact]
    public void TheCompareMenu_ComparesFolders_InAWindowOfItsOwn()
    {
        var (a, b) = Folders();
        var w = Open(SingleInstance.SolutionArgumentPrefix + a);
        Until(() => w.SolutionPanel!.Root is not null);
        // First in the Compare menu (where the user looked for them), not in File.
        MenuItem Top(string key) => w.MainMenu.Items.OfType<MenuItem>().First(m => m.Header as string is { } h && h.Replace("_", "") == Loc.T(key));
        string?[] Headers(string key) => Top(key).Items.OfType<MenuItem>().Select(m => (m.Header as string)?.Replace("_", "")).ToArray();
        Assert.Equal([Loc.T("Menu.Compare.Files"), Loc.T("Menu.Compare.Folders")], Headers("Menu.Compare")[..2]);
        Assert.DoesNotContain(Loc.T("Menu.Compare.Folders"), Headers("Menu.File"));
        // A folder of the tree can be compared too.
        var sub = w.SolutionPanel!.Root!.Children.First(c => c.Name == "sub");
        Assert.Equal(Path.Combine(a, "sub"), w.SolutionPanel.FolderOf(sub));
        Assert.Null(w.SolutionPanel.FolderOf(sub.Children[0]));

        (string, string)? started = null;
        var before = MainWindow.StartCompareWindow;
        MainWindow.StartCompareWindow = (l, r) => started = (l, r);
        try
        {
            using var answer = new Answer(d =>
            {
                Assert.Equal(a, Named<TextBox>(d, "CompareLeft").Text); // the window's folder
                Named<TextBox>(d, "CompareRight").Text = b;
                Until(() => ButtonOf(d, "Compare.Run").IsEnabled);
                Click(ButtonOf(d, "Compare.Run"));
            });
            w.RunCommand("diff.folders");
            Until(() => started is not null);
            Assert.Equal((a, b), started);
            Assert.Null(w.CurrentDiffView);
        }
        finally { MainWindow.StartCompareWindow = before; }
        w.Close();
    }

    [Fact]
    public void AComparison_NeitherTakesNorHandsOverFiles()
    {
        Assert.False(SingleInstance.TakesFilesFromOtherStarts([SingleInstance.CompareSwitch, "a", "b"]));
    }
}
