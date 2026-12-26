using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>
/// <c>--wait</c> (git's core.editor) and a folder on the command line: a window that ends when its file is closed, and
/// a folder that opens its files instead of "file not found".
/// </summary>
public class WaitModeTests
{
    private static void Until(Func<bool> done, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static string NewFolder()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        return dir;
    }

    [AvaloniaFact]
    public void AWaitWindow_ShowsOnlyItsFile_AndClosesWhenTheFileIsClosed()
    {
        // Git waits for the editor's process to end: a start handing the file to the running window ended at once and
        // git found the message unchanged; a --new-window window ended only with the window, after restoring the session.
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = NewFolder();
        string sessionFile = Path.Combine(dir, "notes.md"), message = Path.Combine(dir, "COMMIT_EDITMSG");
        File.WriteAllText(sessionFile, "notes\n");
        File.WriteAllText(message, "\n# Please enter the commit message for your changes.\n");
        SettingsStore.SaveSession(new Session { ActivePath = sessionFile, Files = [new SessionFile { Path = sessionFile }] });
        string saved = File.ReadAllText(Path.Combine(SettingsStore.Directory, "session.json"));

        var settings = new AppSettings { WindowWidth = 900 };
        var w = new MainWindow(settings, [SingleInstance.WaitSwitch, message]);
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.Show();
        Until(() => w.StartupCompleted, 30);
        var docs = ((OpenFilesModel)w.DataContext!).Documents;
        var doc = Assert.Single(docs); // neither the session's files nor an untitled document
        Assert.Equal(message, doc.FilePath);
        Assert.Null(w.BackupsForTests); // the waiting program reads the file: unsaved work is asked about, not backed up
        Assert.DoesNotContain(message, settings.RecentFiles);

        w.Editor.CaretOffset = 0;
        w.Editor.TextArea.PerformTextInput("Fix the bar");
        w.RunCommand("file.save");
        Until(() => !doc.IsDirty);
        w.RunCommand("file.close");
        Until(() => closed, 5);
        Assert.True(closed);
        Assert.StartsWith("Fix the bar\n", File.ReadAllText(message).ReplaceLineEndings("\n"));
        Assert.Equal(saved, File.ReadAllText(Path.Combine(SettingsStore.Directory, "session.json")));
    }

    [Fact]
    public void OnlyTheMainWindow_TakesFilesFromOtherStarts()
    {
        Assert.True(SingleInstance.TakesFilesFromOtherStarts(["a.md"]));
        // A repository has a window of its own (user's decision); it was handed to the main one.
        Assert.False(SingleInstance.TakesFilesFromOtherStarts([SingleInstance.GitArgumentPrefix + "repo"]));
        // A --new-window window listened on the main window's pipe and took some of the files meant for it.
        Assert.False(SingleInstance.TakesFilesFromOtherStarts([SingleInstance.NewWindowSwitch, "a.md"]));
        Assert.False(SingleInstance.TakesFilesFromOtherStarts([SingleInstance.WaitSwitch, "COMMIT_EDITMSG"]));
        Assert.False(SingleInstance.TakesFilesFromOtherStarts([SingleInstance.SolutionArgumentPrefix + "a.sln"]));
    }

    [Fact]
    public void AWaitStart_DoesNotHandItsFileOver()
    {
        string pipe = "EelDitorTest-" + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource();
        int received = 0;
        SingleInstance.Listen(_ => Interlocked.Increment(ref received), stop.Token, pipe);
        Thread.Sleep(200);
        Assert.False(SingleInstance.TryHandOver([SingleInstance.WaitSwitch, Path.Combine(Path.GetTempPath(), "COMMIT_EDITMSG")], pipe, checkMutex: false));
        Assert.Equal(0, received);
        stop.Cancel();
    }
}
