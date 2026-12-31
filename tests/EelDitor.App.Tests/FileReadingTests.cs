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
    public void AFileChangedSince_IsReadAgain()
    {
        string path = NewFile("old\n");
        FileReading.ReadAhead(path, null, true, Limit);
        File.WriteAllText(path, "newer text\n");
        Assert.Null(FileReading.TakeAhead(path, null));

        // The same length, another time.
        FileReading.ReadAhead(path, null, true, Limit);
        File.WriteAllText(path, "other text\n");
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
        File.Delete(path);
        Assert.Null(FileReading.TakeAhead(path, null));
        FileReading.ForgetAhead();
    }
}
