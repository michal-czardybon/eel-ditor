using EelDitor.App.Services;
using EelDitor.Core.Text;

namespace EelDitor.App.Tests;

/// <summary>The first file read ahead, while the window is being made: used only when it is still what is on the disk.</summary>
public class FileReadingTests
{
    private const long Limit = 1 << 20;

    private static string NewFile(string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.md");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task ReadAhead_IsTakenOnce()
    {
        string path = NewFile("# żółw\n");
        FileReading.ReadAhead(path, null, true, Limit);
        var reading = FileReading.TakeAhead(path, null);
        Assert.NotNull(reading);
        var read = await reading;
        Assert.Equal("# żółw\n", read.Loaded.Text);
        read.Document.SetOwnerThread(Thread.CurrentThread);
        Assert.Equal("# żółw\n", read.Document.Text);
        Assert.Null(FileReading.TakeAhead(path, null)); // a second reading must have a document of its own
    }

    [Fact]
    public async Task AFileOpenInAnotherProgram_IsRead_AndOneHeldForAMomentIsWaitedFor()
    {
        // A log being written.
        string log = NewFile("");
        using (var writer = new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            writer.Write("line\n"u8);
            writer.Flush();
            Assert.Equal("line\n", FileReading.Read(log, null, true, Limit).Loaded.Text);
        }
        // Held by a virus scanner, which shares it with nobody.
        string held = NewFile("text\n");
        var scanner = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None);
        var reading = Task.Run(() => FileReading.Read(held, null, true, Limit));
        await Task.Delay(150);
        Assert.False(reading.IsCompleted);
        scanner.Dispose();
        Assert.Equal("text\n", (await reading).Loaded.Text);
    }

    /// <summary>The file may still be open for reading ahead: tried again until it is not.</summary>
    private static void WhenRead(Action change)
    {
        for (int i = 0; ; i++)
        {
            try { change(); return; }
            catch (IOException) when (i < 200) { Thread.Sleep(10); }
        }
    }

    [Fact]
    public void AFileChangedSince_IsReadAgain()
    {
        string path = NewFile("old\n");
        FileReading.ReadAhead(path, null, true, Limit);
        WhenRead(() => File.WriteAllText(path, "newer text\n"));
        Assert.Null(FileReading.TakeAhead(path, null));

        // The same length, another time.
        FileReading.ReadAhead(path, null, true, Limit);
        WhenRead(() => File.WriteAllText(path, "other text\n"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Null(FileReading.TakeAhead(path, null));
    }

    [Fact]
    public void AFileDeletedOrWantedInAnotherEncoding_OrAnotherFile_IsNotTaken()
    {
        string path = NewFile("text\n");
        FileReading.ReadAhead(path, null, true, Limit);
        Assert.Null(FileReading.TakeAhead(NewFile("text\n"), null));
        Assert.Null(FileReading.TakeAhead(path, new TextEncoding(1250, false)));
        FileReading.ReadAhead(path, null, true, Limit);
        WhenRead(() => File.Delete(path));
        Assert.Null(FileReading.TakeAhead(path, null));
        FileReading.ForgetAhead();
    }
}
