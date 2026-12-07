using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Markdown;

namespace EelDitor.App.Tests;

/// <summary>Character references, setext headings and math in the editor.</summary>
public class GfmEditorTests
{
    private static (MainWindow W, EditorDocument Doc) Open(string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "g.md");
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        w.Editor.TextArea.Focus();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    private static void Press(MainWindow w, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPressQwerty(key, mods);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACharacterReference_IsShownAsItsCharacter_AndEditedAsOne(bool delete)
    {
        // "&copy;" was shown as written, and the preview showed "&amp;copy;".
        const string text = "Copyright &copy; 2026";
        var (w, doc) = Open(text + "\n");
        int start = text.IndexOf('&'), end = text.IndexOf(';') + 1;
        var line = w.Editor.TextArea.TextView.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(1));
        Assert.Contains(line.Elements, e => e is FormattedTextElement && e.RelativeTextOffset == end - 1);
        Assert.Contains(line.Elements, e => e.RelativeTextOffset == start && e.DocumentLength == end - 1 - start);   // hidden

        w.Editor.CaretOffset = start;
        Press(w, PhysicalKey.ArrowRight);
        Assert.Equal(end, w.Editor.CaretOffset);

        w.Editor.CaretOffset = delete ? start : end;
        Press(w, delete ? PhysicalKey.Delete : PhysicalKey.Backspace);
        Assert.Equal("Copyright  2026\n", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ACharacterReferenceInATable_IsShownAsWritten()
    {
        var (w, _) = Open("| a | b |\n|---|---|\n| &amp; | x |\n");
        var render = w.MarkdownViewForTests!.RenderFor(w.Editor.Document.GetLineByNumber(3));
        Assert.DoesNotContain(render.Hidden, h => h.Length > 1 && w.Editor.Document.GetText(w.Editor.Document.GetLineByNumber(3).Offset + h.Start, 1) == "&");
        w.Close();
    }

    [AvaloniaFact]
    public void ASetextHeading_IsAHeading_AndAHeadingLevelReplacesItsUnderline()
    {
        var (w, doc) = Open("Title\n=====\n\ntext\n");
        var view = w.MarkdownViewForTests!;
        Assert.Equal(MdLineKind.Heading, view.RenderFor(w.Editor.Document.GetLineByNumber(1)).Kind);
        Assert.Equal(MdLineKind.Rule, view.RenderFor(w.Editor.Document.GetLineByNumber(2)).Kind);   // drawn as a line
        w.Editor.CaretOffset = 2;
        Assert.True(w.IsCommandChecked("md.h1"));
        w.RunCommand("md.h3");
        Assert.Equal("### Title\n\ntext\n", doc.Document.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void Math_HidesItsDollars_InTheText()
    {
        const string text = "Wzór $x^2$ tu";
        var (w, _) = Open(text + "\n");
        var render = w.MarkdownViewForTests!.RenderFor(w.Editor.Document.GetLineByNumber(1));
        Assert.Equal("Wzór x^2 tu", render.Display(text));
        Assert.Contains(render.Styles, s => s.Style.HasFlag(MdStyle.Math));
        w.Close();
    }
}
