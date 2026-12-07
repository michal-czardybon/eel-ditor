using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using EelDitor.App.Editor;

namespace EelDitor.App.Tests;

public class ImageInsertTests
{
    [Theory]
    [InlineData(@"C:\docs", @"C:\docs\img\kot.png", "![kot](img/kot.png)")]
    [InlineData(@"C:\docs\notes", @"C:\docs\img\kot.png", "![kot](../img/kot.png)")]
    [InlineData(@"C:\docs", @"C:\docs\moje zdjęcia\kot (1).jpg", "![kot (1)](<moje zdjęcia/kot (1).jpg>)")]
    [InlineData(@"C:\docs", @"D:\obrazy\a.png", "![a](D:/obrazy/a.png)")]
    [InlineData(null, @"C:\obrazy\a.png", "![a](C:/obrazy/a.png)")]
    public void ImageMarkdown_UsesARelativePathWithForwardSlashes(string? dir, string image, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, MarkdownCommands.ImageMarkdown(dir, image));
    }

    [Theory]
    [InlineData(@"C:\site", @"C:\site\img\kot.png", "<img src=\"img/kot.png\" alt=\"kot\">")]
    [InlineData(@"C:\site", @"C:\site\moje zdjęcia\kot (1).jpg", "<img src=\"moje%20zdj%C4%99cia/kot%20%281%29.jpg\" alt=\"kot (1)\">")]
    [InlineData(@"C:\site", @"D:\obrazy\a.png", "<img src=\"file:///D:/obrazy/a.png\" alt=\"a\">")]
    public void ImageHtml_IsAnImgWithARelativeUrl(string dir, string image, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, MarkdownCommands.ImageHtml(dir, image));
    }

    [Theory]
    [InlineData(@"C:\src", @"C:\src\assets\logo.png", "assets/logo.png")]
    [InlineData(@"C:\src\app", @"C:\src\assets\logo.png", "../assets/logo.png")]
    [InlineData(@"C:\src", @"D:\obrazy\a.png", @"D:\obrazy\a.png")]
    [InlineData(null, @"C:\obrazy\a.png", @"C:\obrazy\a.png")]
    public void FilePath_IsRelativeToTheDocument(string? dir, string image, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, MarkdownCommands.FilePath(dir, image));
    }

    [AvaloniaTheory]
    [InlineData("notes.md", "![kot](kot.png)")]
    [InlineData("page.html", "<img src=\"kot.png\" alt=\"kot\">")]
    [InlineData("Program.cs", "kot.png")]
    public void AnImageDroppedOntoTheText_IsInserted_AsTheDocumentWritesIt(string name, string inserted)
    {
        // Dropped onto a Markdown document, an image was opened as a binary file (IsPointerOver is false while dragging).
        string dir = EelDitor.App.Tests.TestDirs.New();
        Directory.CreateDirectory(dir);
        string image = Path.Combine(dir, "kot.png"), other = Path.Combine(dir, "inny.txt");
        File.WriteAllBytes(image, Convert.FromBase64String(MarkdownWidgetTests.OnePixelPng));
        File.WriteAllText(other, "x");
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, "AB");
        EelDitor.App.Services.SettingsStore.UseDirectory(EelDitor.App.Tests.TestDirs.New());
        var w = new EelDitor.App.Views.MainWindow(new EelDitor.App.Services.AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        w.UpdateLayout();
        var tv = w.Editor.TextArea.TextView;
        var between = tv.GetVisualLine(1)!.GetVisualPosition(1, AvaloniaEdit.Rendering.VisualYPosition.LineMiddle) - tv.ScrollOffset;
        var at = tv.TranslatePoint(between, w.Editor)!.Value;

        var rest = w.DropImages([image, other], at);
        Assert.Equal([other], rest);                                       // other files are opened
        Assert.Equal("A" + inserted + "B", w.Editor.Document.Text);

        // Outside the text (on the toolbar) the image is opened.
        Assert.Equal([image], w.DropImages([image], new Avalonia.Point(5, -20)));
        w.Close();
    }

    [Fact]
    public void OnlyImageFilesCount()
    {
        Assert.True(MarkdownCommands.IsImageFile("a.PNG"));
        Assert.True(MarkdownCommands.IsImageFile("a.svg"));
        Assert.False(MarkdownCommands.IsImageFile("a.md"));
    }

    [AvaloniaFact]
    public void InsertImages_PutsOnePerLineAtTheOffset_AndTheCaretAfterThem()
    {
        if (!OperatingSystem.IsWindows()) return;
        var editor = new TextEditor { Document = new AvaloniaEdit.Document.TextDocument("Tekst.\r\nKoniec.") };
        MarkdownCommands.InsertImages(editor, @"C:\docs", [@"C:\docs\a.png", @"C:\docs\b.png"], 8);
        Assert.Equal("Tekst.\r\n![a](a.png)\r\n![b](b.png)Koniec.", editor.Document.Text);
        Assert.Equal(8 + "![a](a.png)\r\n![b](b.png)".Length, editor.CaretOffset);
    }
}
