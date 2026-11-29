using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Files;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>Unsaved work survives closing the window and crashes (Notepad++ style backups).</summary>
public class BackupTests
{
    private static string TempFile(string name, string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Dispatcher.UIThread.RunJobs();
    }

    private static MainWindow Start(params string[] args)
    {
        var w = new MainWindow(new AppSettings(), args);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump(100);
        return w;
    }

    private static List<EditorDocument> Docs(MainWindow w) => ((OpenFilesModel)w.DataContext!).Documents.ToList();

    private static string[] BackupFiles() =>
        Directory.Exists(SettingsStore.BackupDirectory) ? Directory.GetFiles(SettingsStore.BackupDirectory, "*" + BackupFile.Extension) : [];

    /// <summary>A file with changes and an untitled note; written to the backups, the session saved.</summary>
    private static (MainWindow W, string File) WindowWithUnsavedWork()
    {
        string file = TempFile("notes.txt", "from disk");
        var w = Start(file);
        var doc = Docs(w).Single(d => d.FilePath == file);
        w.Activate(doc);
        doc.Document.Replace(0, doc.Document.TextLength, "changed, not saved");
        w.NewDocument();
        var untitled = Docs(w).Single(d => d.IsUntitled);
        untitled.Document.Insert(0, "a note never saved\r\nsecond line");
        Assert.Empty(w.BackupsForTests!.WriteAllNow(Docs(w)));
        Pump(1500); // the session's 1 s autosave
        return (w, file);
    }

    [AvaloniaFact]
    public void AfterACrash_UnsavedChangesAndUntitledDocumentsComeBack_Unsaved()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var (w1, file) = WindowWithUnsavedWork();
        int number = Docs(w1).Single(d => d.IsUntitled).UntitledNumber;
        w1.SimulateCrashForTests();
        w1.Close();

        var w2 = Start();
        var doc = Docs(w2).Single(d => d.FilePath == file);
        Assert.Equal("changed, not saved", doc.Document.Text);
        Assert.True(doc.IsDirty);
        Assert.Equal("from disk", File.ReadAllText(file)); // nothing was written to the file
        var untitled = Docs(w2).Single(d => d.IsUntitled);
        Assert.Equal("a note never saved\r\nsecond line", untitled.Document.Text);
        Assert.Equal(number, untitled.UntitledNumber);
        Assert.True(untitled.IsDirty);

        // Ctrl+Z shows the file as it is on disk, and then there is nothing unsaved: the backup goes.
        doc.Document.UndoStack.Undo();
        Assert.Equal("from disk", doc.Document.Text);
        Assert.False(doc.IsDirty);
        Assert.True(w2.BackupsForTests!.WaitForQueue(TimeSpan.FromSeconds(10)));
        Assert.Single(BackupFiles()); // only the untitled note's
        w2.SimulateCrashForTests();
        w2.Close();
    }

    [AvaloniaFact]
    public void ClosingTheWindow_DoesNotAsk_AndTheNextStartRestores()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var (w1, file) = WindowWithUnsavedWork();
        bool closed = false;
        w1.Closed += (_, _) => closed = true;
        w1.Close(); // a save prompt would never answer here
        Pump(100);
        Assert.True(closed);
        Assert.Equal(2, BackupFiles().Length);

        var w2 = Start();
        Assert.Equal("changed, not saved", Docs(w2).Single(d => d.FilePath == file).Document.Text);
        Assert.Contains(Docs(w2), d => d.IsUntitled && d.Document.Text.StartsWith("a note"));
        w2.SimulateCrashForTests();
        w2.Close();
    }

    [AvaloniaFact]
    public void BackupsOfAWindowThatIsStillOpen_AreNotTaken()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var (w1, file) = WindowWithUnsavedWork();
        var w2 = Start();
        Assert.DoesNotContain(Docs(w2), d => d.IsUntitled && d.Document.Text.Length > 0);
        Assert.False(Docs(w2).Single(d => d.FilePath == file).IsDirty);
        w1.SimulateCrashForTests();
        w1.Close();
        w2.Close();
    }

    [AvaloniaFact]
    public void FileChangedOnDiskSinceTheBackup_ShowsTheChangedOnDiskBar()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var (w1, file) = WindowWithUnsavedWork();
        w1.SimulateCrashForTests();
        w1.Close();
        File.WriteAllText(file, "someone else changed it");

        var w2 = Start();
        var doc = Docs(w2).Single(d => d.FilePath == file);
        Assert.Equal("changed, not saved", doc.Document.Text);
        Assert.Equal(DiskState.ChangedOnDisk, doc.DiskState);
        w2.SimulateCrashForTests();
        w2.Close();
    }

    [AvaloniaFact]
    public void FileDeletedSinceTheBackup_ComesBackWithItsText()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var (w1, file) = WindowWithUnsavedWork();
        w1.SimulateCrashForTests();
        w1.Close();
        File.Delete(file);

        var w2 = Start();
        var doc = Docs(w2).Single(d => d.FilePath == file);
        Assert.Equal("changed, not saved", doc.Document.Text);
        Assert.Equal(DiskState.Deleted, doc.DiskState);
        Assert.True(doc.IsDirty);
        w2.SimulateCrashForTests();
        w2.Close();
    }

    [AvaloniaFact]
    public void AWindowsSession_StaysInTheSettingsFolderItStartedWith()
    {
        string own = TestDirs.New(), other = TestDirs.New();
        SettingsStore.UseDirectory(own);
        string file = TempFile("kept.txt", "x");
        var w = Start(file);
        SettingsStore.UseDirectory(other); // another configuration (in the tests: another test)
        w.NewDocument();
        Pump(1500);
        Assert.Contains("kept.txt", File.ReadAllText(Path.Combine(own, "session.json")));
        Assert.False(File.Exists(Path.Combine(other, "session.json")));
        w.Close();
    }

    [AvaloniaFact]
    public void Backup_IsWrittenAfterAPauseInTyping_AndDeletedWhenTheDocumentIsClosed()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = Start();
        w.BackupsForTests!.IdleDelay = TimeSpan.FromMilliseconds(200);
        var doc = Docs(w).Single();
        doc.Document.Insert(0, "typed");
        Assert.Empty(BackupFiles());
        Pump(600);
        w.BackupsForTests.WaitForQueue(TimeSpan.FromSeconds(10));
        Assert.Single(BackupFiles());

        w.BackupsForTests.Forget(doc); // what closing the file (saved or "Don't save") does
        w.BackupsForTests.WaitForQueue(TimeSpan.FromSeconds(10));
        Assert.Empty(BackupFiles());
        w.SimulateCrashForTests();
        w.Close();
    }
}
