using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>Typing over a selection of several lines in the (editable) word view of a comparison.</summary>
public class WordViewTypingTests
{
    private static void Frames()
    {
        for (int i = 0; i < 25; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }
    }

    [AvaloniaTheory]
    [InlineData("name,count\nx,1\ny,2\n", 0)]
    [InlineData("one\ntwo\nthree\n", 2)]
    [InlineData("one\ntwo", 0)]
    public void TypingOverSeveralLines_ReplacesThem(string onDisk, int from)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, onDisk);
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        w.RunCommand("diff.disk");
        Frames();
        var diff = w.CurrentDiffView!;
        diff.WordMode = true;
        Frames();

        diff.WordsEditor.TextArea.Focus();
        // Select to the end, caret at the end (the last line), and type: only the first line is left.
        diff.WordsEditor.Select(from, diff.WordsEditor.Document.TextLength - from);
        diff.WordsEditor.CaretOffset = diff.WordsEditor.Document.TextLength;
        diff.WordsEditor.Select(from, diff.WordsEditor.Document.TextLength - from);
        w.KeyTextInput("x");
        Frames();

        Assert.Equal(onDisk[..from] + "x", doc.Document.Text);
        diff.WordMode = false;
        Frames();
        w.SimulateCrashForTests();
        w.Close();
    }
}
