using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>Task boxes and image previews in the real editor.</summary>
public class MarkdownWidgetTests
{
    internal const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private static (MainWindow W, EditorDocument Doc) Open(string name, string text, Action<string>? prepare = null)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        prepare?.Invoke(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        var doc = ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path);
        return (w, doc);
    }

    private static VisualLine Line(MainWindow w, int number) =>
        w.Editor.TextArea.TextView.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(number));

    [AvaloniaFact]
    public void TaskBox_IsDrawn_AndTheCommandTogglesIt()
    {
        var (w, doc) = Open("t.md", "- [ ] mleko\nzwykła linia\n");
        var box = Line(w, 1).Elements.OfType<TaskBoxElement>().Single();
        Assert.False(box.IsChecked);
        Assert.Equal(5, box.DocumentLength); // "- [ ]"

        w.Editor.CaretOffset = 3;
        w.RunCommand("md.task");
        Assert.StartsWith("- [x] mleko", doc.Document.Text);
        Assert.True(Line(w, 1).Elements.OfType<TaskBoxElement>().Single().IsChecked);

        // A click on the box unchecks it again.
        var tv = w.Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        var vl = Line(w, 1);
        var inBox = vl.GetVisualPosition(0, VisualYPosition.LineMiddle) + new Avalonia.Vector(tv.WideSpaceWidth * 2, 0) - tv.ScrollOffset;
        var inWindow = tv.TranslatePoint(inBox, w)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(w, inWindow, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(w, inWindow, Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("- [ ] mleko", doc.Document.Text);

        w.Editor.CaretOffset = doc.Document.GetLineByNumber(2).Offset;
        w.RunCommand("md.task");
        Assert.Contains("- [ ] zwykła linia", doc.Document.Text);
    }

    [AvaloniaFact]
    public void Image_ShowsAPreviewOfALocalFile_AndOnlyTheAltTextOtherwise()
    {
        var (w, _) = Open("i.md", "![kropka](img/k.png)\n![brak](nie-ma.png)\n![zdalny](https://example.com/a.png)\n", dir =>
        {
            Directory.CreateDirectory(Path.Combine(dir, "img"));
            File.WriteAllBytes(Path.Combine(dir, "img", "k.png"), Convert.FromBase64String(OnePixelPng));
        });
        Assert.IsType<Image>(Line(w, 1).Elements.OfType<InlineObjectElement>().Single().Element);
        Assert.Empty(Line(w, 2).Elements.OfType<InlineObjectElement>());
        Assert.Empty(Line(w, 3).Elements.OfType<InlineObjectElement>()); // never fetched from the network
        // Without a preview the alt text is shown.
        Assert.Equal(2, Line(w, 2).Elements.OfType<HiddenElement>().Single(e => e.RelativeTextOffset == 0).DocumentLength);
    }

    [AvaloniaFact]
    public void AnImage_IsShownAt100Percent_InsteadOfItsText_WhichIsInTheTooltip()
    {
        // It was shown as its alt text followed by a thumbnail of at most 480×200.
        const string source = "Przed ![Wykres sprzedaży](big.png) po";
        var (w, _) = Open("i.md", source + "\n", dir => File.WriteAllBytes(Path.Combine(dir, "big.png"), Convert.FromBase64String(OnePixelPng)));
        var line = Line(w, 1);
        var image = Assert.IsType<Image>(line.Elements.OfType<InlineObjectElement>().Single().Element);
        // (The headless platform does not decode sizes; WidgetGenerator.ImageSize is checked below.)
        var pixels = ((Avalonia.Media.Imaging.Bitmap)image.Source!).PixelSize;
        Assert.Equal(pixels.Width, image.Width);
        Assert.Equal(pixels.Height, image.Height);
        Assert.True(double.IsPositiveInfinity(image.MaxWidth) && double.IsPositiveInfinity(image.MaxHeight));
        Assert.Equal($"Wykres sprzedaży{Environment.NewLine}big.png ({pixels.Width}×{pixels.Height})", ToolTip.GetTip(image));
        // All of "![Wykres sprzedaży](big.png" is hidden; its ")" carries the image.
        int start = source.IndexOf('!');
        var hidden = line.Elements.OfType<HiddenElement>().Single(e => e.RelativeTextOffset == start);
        Assert.Equal(source.IndexOf(')') - start, hidden.DocumentLength);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AShownImage_IsOneCharacter_ForTheArrowsAndForBackspaceAndDelete(bool delete, bool ctrl)
    {
        // Its hidden alt text was edited instead: Backspace after it took the last letter of "sprzedaży".
        const string source = "Przed ![Wykres sprzedaży](big.png) po";
        var (w, doc) = Open("i.md", source + "\n", dir => File.WriteAllBytes(Path.Combine(dir, "big.png"), Convert.FromBase64String(OnePixelPng)));
        int start = source.IndexOf('!'), end = source.IndexOf(')') + 1;
        w.Editor.TextArea.Focus();
        void Press(Avalonia.Input.PhysicalKey key, Avalonia.Input.RawInputModifiers mods = Avalonia.Input.RawInputModifiers.None)
        {
            Avalonia.Headless.HeadlessWindowExtensions.KeyPressQwerty(w, key, mods);
            Dispatcher.UIThread.RunJobs();
        }

        w.Editor.CaretOffset = start;
        Press(Avalonia.Input.PhysicalKey.ArrowRight);
        Assert.Equal(end, w.Editor.CaretOffset);
        Press(Avalonia.Input.PhysicalKey.ArrowLeft);
        Press(Avalonia.Input.PhysicalKey.ArrowLeft);
        Assert.Equal(start - 1, w.Editor.CaretOffset);

        w.Editor.CaretOffset = delete ? start : end;
        Press(delete ? Avalonia.Input.PhysicalKey.Delete : Avalonia.Input.PhysicalKey.Backspace,
            ctrl ? Avalonia.Input.RawInputModifiers.Control : Avalonia.Input.RawInputModifiers.None);
        Assert.Equal("Przed  po\n", doc.Document.Text);
        Assert.Equal(start, w.Editor.CaretOffset);
        w.Close();
    }

    [Fact]
    public void AnImageWiderThanTheView_IsMadeSmallerToFit()
    {
        Assert.Equal(new Size(300, 260), WidgetGenerator.ImageSize(new PixelSize(300, 260), 1, 800));
        Assert.Equal(new Size(200, 100), WidgetGenerator.ImageSize(new PixelSize(300, 150), 1.5, 800));
        Assert.Equal(new Size(400, 200), WidgetGenerator.ImageSize(new PixelSize(1000, 500), 1, 400));
    }

    [Fact]
    public void ImageSizes_Are100_75_50Percent_OrAThumbnailOf64_KeepingProportions_AndFitTheView()
    {
        var px = new PixelSize(400, 200);
        Assert.Equal(new Size(400, 200), WidgetGenerator.ImageSize(px, 1, 800, ImageScale.Large));
        Assert.Equal(new Size(300, 150), WidgetGenerator.ImageSize(px, 1, 800, ImageScale.Medium));
        Assert.Equal(new Size(200, 100), WidgetGenerator.ImageSize(px, 1, 800, ImageScale.Small));
        Assert.Equal(new Size(64, 32), WidgetGenerator.ImageSize(px, 1, 800, ImageScale.Thumbnail));
        Assert.Equal(new Size(32, 64), WidgetGenerator.ImageSize(new PixelSize(100, 200), 1, 800, ImageScale.Thumbnail));
        Assert.Equal(new Size(20, 10), WidgetGenerator.ImageSize(new PixelSize(20, 10), 1, 800, ImageScale.Thumbnail));  // not enlarged
        Assert.Equal(new Size(250, 125), WidgetGenerator.ImageSize(px, 1, 250, ImageScale.Medium));                      // the view's width
    }

    [AvaloniaFact]
    public void ViewImages_ChangesTheSizeOfTheShownImages_AndIsKept()
    {
        var (w, _) = Open("i.md", "![kropka](k.png)\n", dir => File.WriteAllBytes(Path.Combine(dir, "k.png"), Convert.FromBase64String(OnePixelPng)));
        Image Shown() => (Image)Line(w, 1).Elements.OfType<InlineObjectElement>().Single().Element;
        double full = Shown().Width;
        try
        {
            w.RunCommand("view.imagesSmall");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(full / 2, Shown().Width);
            Assert.Equal(ImageScale.Small, w.Settings.ImageScale);
            Assert.True(w.IsCommandChecked("view.imagesSmall"));
            Assert.False(w.IsCommandChecked("view.imagesLarge"));
            w.RunCommand("view.imagesMedium");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(full * 0.75, Shown().Width);
        }
        finally { w.RunCommand("view.imagesLarge"); }
        Assert.Equal(full, Shown().Width);
        w.Close();
    }
}
