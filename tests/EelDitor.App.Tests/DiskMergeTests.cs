using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>"Merge" for a file changed on disk while it has unsaved changes.</summary>
public class DiskMergeTests
{
    private const string Text = "one\ntwo\nthree\nfour\nfive\n";

    private static void Until(Func<bool> done, Func<string>? what = null)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(done(), "timed out: " + what?.Invoke());
    }

    /// <summary>The file open with an unsaved change of line two, then rewritten by "another program".</summary>
    private static (MainWindow W, EditorDocument Doc, string Path) Open(string onDisk)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, Text);
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        Until(() => w.StartupCompleted);
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        doc.Document.Replace(doc.Document.Text.IndexOf("two", StringComparison.Ordinal), 3, "MINE");
        File.WriteAllText(path, onDisk);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        return (w, doc, path);
    }

    private static string BarText(MainWindow w) => w.InfoBar.IsVisible ? w.InfoBarText.Text ?? "" : "";

    private static Button BarButton(MainWindow w, string label) =>
        w.InfoBarButtons.Children.OfType<Button>().Single(b => (string?)b.Content == label);

    private static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void ChangesElsewhere_AreMergedAtOnce_AndUndoBringsTheBarBack()
    {
        var (w, doc, path) = Open("one\ntwo\nthree\nfour\nDISK\n");
        Until(() => BarText(w) == Loc.T("Info.ChangedMergeClean"), () => BarText(w));
        Click(BarButton(w, Loc.T("Info.Merge")));
        Until(() => doc.Document.Text == "one\nMINE\nthree\nfour\nDISK\n", () => doc.Document.Text);
        Assert.Equal(DiskState.Normal, doc.DiskState);
        Assert.True(doc.IsDirty);                                  // not saved
        Assert.Equal(Loc.T("Merge.Done"), BarText(w));

        doc.Document.UndoStack.Undo();
        Until(() => doc.DiskState == DiskState.ChangedOnDisk, () => BarText(w));
        Assert.Equal("one\nMINE\nthree\nfour\nfive\n", doc.Document.Text);
        w.SimulateCrashForTests();
        w.Close();
    }

    [AvaloniaFact]
    public void ChangesInTheSamePlace_AreAnnounced_AndAskedAbout()
    {
        var (w, doc, path) = Open("one\nDISK\nthree\nfour\nfive\n");
        Until(() => BarText(w) == "⚠ " + Loc.T("Info.ChangedMergeConflicts", 1), () => BarText(w));

        var messages = new List<string>();
        string answer = Loc.T("Button.Cancel");
        void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            messages.Add(dialog.GetVisualDescendants().OfType<SelectableTextBlock>().First().Text!);
            Click(dialog.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Content == answer));
        });
        Dialogs.DialogOpened += Opened;
        try
        {
            Click(BarButton(w, "⚠ " + Loc.T("Info.MergeConflicts")));
            Until(() => messages.Count == 1);
            Assert.Equal(Loc.T("Merge.ConflictsAsk", 1), messages[0]);
            Assert.Equal("one\nMINE\nthree\nfour\nfive\n", doc.Document.Text);

            answer = Loc.T("Merge.WithConflicts");
            Click(BarButton(w, "⚠ " + Loc.T("Info.MergeConflicts")));
            Until(() => w.CurrentConflicts.Count == 1, () => doc.Document.Text);   // outside a repository too
            Assert.Contains("<<<<<<< " + Loc.T("Merge.Mine"), doc.Document.Text);

            // Saving with the markers left is asked about.
            answer = Loc.T("Button.Cancel");
            w.RunCommand("file.save");
            Until(() => messages.Count == 3);
            Assert.Equal(Loc.T("Merge.SaveMarkers", "a.txt", 1), messages[2]);
            Assert.Equal("one\nDISK\nthree\nfour\nfive\n", File.ReadAllText(path));
        }
        finally { Dialogs.DialogOpened -= Opened; }
        w.SimulateCrashForTests();
        w.Close();
    }
}
