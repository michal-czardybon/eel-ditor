using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Tests;

/// <summary>
/// Edits around styled text in the Markdown view that used to leave a style marker showing as text ("**"):
/// deleting a word, joining lines, pasting next to or into a style, pasting into a table, moving text by drag and
/// drop, and inserting a table into a table.
/// </summary>
public class MarkersStayHiddenTests
{
    private static (MainWindow W, EditorDocument Doc) Open(string source, bool wrap = false)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "t.md");
        File.WriteAllText(path, source);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = wrap, WindowWidth = 900 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    private static void Settle()
    {
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    private static string Text(EditorDocument d) => d.Document.Text.Replace("\r\n", "\n");

    private static void Key(MainWindow w, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(key, modifiers);
        Settle();
    }

    private static async Task Paste(MainWindow w, string? html, string text)
    {
        await w.Clipboard!.SetTextAsync(text);
        Settle();
        await w.PasteContentAsync(html, text);
        Settle();
    }

    private const string Word = "<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><body>";

    [AvaloniaTheory]
    // AvaloniaEdit took the hidden "**" for a word: Ctrl+Backspace after "**bold**" deleted only the closing
    // marker ("a **bold z"); now the shown word goes, with its markers when it is the whole span.
    [InlineData("a **bold** z", "** z", 2, PhysicalKey.Backspace, RawInputModifiers.Control, "a  z")]
    [InlineData("a **bold** z", " z", 0, PhysicalKey.Backspace, RawInputModifiers.Control, "a  z")]
    [InlineData("a **bold word** z", "** z", 0, PhysicalKey.Backspace, RawInputModifiers.Control, "a **bold**  z")]
    [InlineData("a **bold** z", "**bold", 0, PhysicalKey.Delete, RawInputModifiers.Control, "a z")]
    [InlineData("a **bold** z", "bold", 0, PhysicalKey.Delete, RawInputModifiers.Control, "a z")]
    // Shift+Backspace is Backspace (it deleted the "**" too).
    [InlineData("a **bold** z", " z", 0, PhysicalKey.Backspace, RawInputModifiers.Shift, "a **bol** z")]
    // Joining lines: "**Uwaga:**tekst" and "słowo**(a)**" show their stars; the style goes, the text stays.
    [InlineData("**Uwaga:**\ntekst", "\n", 0, PhysicalKey.Delete, RawInputModifiers.None, "Uwaga:tekst")]
    [InlineData("słowo\n**(a)** b", "**(a)", 0, PhysicalKey.Backspace, RawInputModifiers.None, "słowo(a) b")]
    [InlineData("słowo\n**(a)** b", "(a)", 0, PhysicalKey.Backspace, RawInputModifiers.None, "słowo(a) b")]
    // A deletion that makes two spans touch joins them ("**a****b**" shows stars in other Markdown readers).
    [InlineData("**a** **b**", " ", 0, PhysicalKey.Delete, RawInputModifiers.None, "**ab**")]
    [InlineData("*a* *b*", " ", 0, PhysicalKey.Delete, RawInputModifiers.None, "*ab*")]
    public void Deleting_LeavesNoMarkerShowing(string source, string at, int delta, PhysicalKey key, RawInputModifiers modifiers, string expected)
    {
        var (w, d) = Open(source);
        w.Editor.CaretOffset = d.Document.Text.IndexOf(at, StringComparison.Ordinal) + delta;
        Key(w, key, modifiers);
        Assert.Equal(expected, Text(d));
        w.Close();
    }

    [AvaloniaTheory]
    // Characters that showed as text must not turn into markers when a space between them goes: the stars,
    // tildes or equals signs stay visible (escaped) instead of the text suddenly turning italic.
    [InlineData("a * b * c", "* b", 2, PhysicalKey.Backspace, "a *b * c")]
    [InlineData("a *b * c", " * c", 0, PhysicalKey.Delete, "a \\*b\\* c")]
    [InlineData("x ~a ~ y", " ~ y", 0, PhysicalKey.Delete, "x \\~a\\~ y")]
    [InlineData("x ==a == y", " == y", 0, PhysicalKey.Delete, "x \\=\\=a\\=\\= y")]
    // The same next to real markup on the line.
    [InlineData("**b** a *b * c", " * c", 0, PhysicalKey.Delete, "**b** a \\*b\\* c")]
    public void DeletingASpace_DoesNotTurnShownStarsIntoMarkers(string source, string at, int delta, PhysicalKey key, string expected)
    {
        var (w, d) = Open(source);
        w.Editor.CaretOffset = d.Document.Text.IndexOf(at, StringComparison.Ordinal) + delta;
        Key(w, key);
        Assert.Equal(expected, Text(d));
        d.Document.UndoStack.Undo();
        Assert.Equal(source, Text(d));             // one undo step
        w.Close();
    }

    [AvaloniaFact]
    public void DeletingASelection_DoesNotTurnShownStarsIntoMarkers()
    {
        var (w, d) = Open("a *b c *d");
        w.Editor.Select(4, 3);                      // " c "
        Key(w, PhysicalKey.Delete);
        Assert.Equal("a \\*b\\*d", Text(d));
        w.Close();
    }

    private static void TypeChars(MainWindow w, string text)
    {
        w.Editor.TextArea.Focus();
        foreach (char c in text)
        {
            w.Editor.TextArea.PerformTextInput(c.ToString());
            Settle();
        }
    }

    [AvaloniaFact]
    public void ALetterTypedBetweenStars_DoesNotMakeThemMarkers()
    {
        var (w, d) = Open("a ** b");
        w.Editor.CaretOffset = 3;
        TypeChars(w, "xy");
        Assert.Equal("a \\*xy\\* b", Text(d));      // was "a *xy* b", italic, the stars gone
        w.Close();
    }

    [AvaloniaTheory]
    // Typed markers make styles, as always; what is typed right after a marker typed by hand goes after it
    // ("2*3*" + "4" gave "2*34*": the 4 went into the italic, the star moved).
    [InlineData("2*3*4", "2*3*4")]
    [InlineData("**bold**x", "**bold**x")]
    [InlineData("x *b* y", "x *b* y")]
    public void TypingMarkdown_KeepsTheCharactersInTheirOrder(string typed, string expected)
    {
        var (w, d) = Open("");
        TypeChars(w, typed);
        Assert.Equal(expected, Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void TypingAfterAStyledWord_StillExtendsIt()
    {
        // The marker was there before: a letter typed after it goes into the style, as before.
        var (w, d) = Open("**bold** x");
        w.Editor.CaretOffset = 8;
        TypeChars(w, "s");
        Assert.Equal("**bolds** x", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public async Task AStarPastedNextToAStar_StaysAStar()
    {
        // Pasted text shows as pasted: "*" pasted after "*abc" does not make it italic.
        var (w, d) = Open("*abc");
        w.Editor.CaretOffset = 4;
        await Paste(w, null, "*");
        Assert.Equal("\\*abc\\*", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void EnterInALink_GivesTwoLinks()
    {
        var (w, d) = Open("x [abcd](https://x.org) y");
        w.Editor.CaretOffset = 5;
        w.Editor.TextArea.Focus();
        w.Editor.TextArea.PerformTextInput("\n");
        Settle();
        Assert.Equal("x [ab](https://x.org)\n[cd](https://x.org) y", Text(d));   // was "x [ab" / "cd](https://x.org) y"
        w.Close();
    }

    [AvaloniaTheory]
    // Enter in a table row shown as text split the row (and the table): in a cell it is a <br>, as in the cell editor.
    [InlineData("| **cd** | d |", "d** |", "| **c<br>d** | d |")]
    [InlineData("| cd | d |", "d | d", "| c<br>d | d |")]
    public void EnterInATableRow_IsALineBreakInTheCell(string row, string at, string expected)
    {
        var (w, d) = Open("| a | b |\n|---|---|\n" + row + "\n");
        w.Editor.CaretOffset = d.Document.Text.IndexOf(at, StringComparison.Ordinal);
        w.Editor.TextArea.Focus();
        w.Editor.TextArea.PerformTextInput("\n");
        Settle();
        Assert.Equal("| a | b |\n|---|---|\n" + expected + "\n", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void JoiningBoldBrokenOverTwoLines_MakesItBold()
    {
        // A file from another editor: the bold was broken over a line break, its stars showed; joined, it works.
        var (w, d) = Open("**one\ntwo**");
        w.Editor.CaretOffset = 5;
        Key(w, PhysicalKey.Delete);
        Assert.Equal("**onetwo**", Text(d));
        w.Close();
    }

    [AvaloniaTheory]
    // Next to hidden markers the text goes where the line shows it as pasted.
    [InlineData("**ab** c", 2, " x", " x**ab** c")]
    [InlineData("**ab** c", 4, "x ", "**ab**x  c")]
    [InlineData("**ab**c", 4, ":", "**ab**:c")]
    [InlineData("z**ab**", 3, "(x)", "z(x)**ab**")]
    // Markup pasted into a style: the fewest markers that show it (here inside the style), else the style is
    // closed around it (the pasted text keeps its own formatting).
    [InlineData("**abcd**", 4, "*x*", "**ab*x*cd**")]           // the same text showed "cd**" before the rule of 3
    [InlineData("**abcd**", 4, "==x==", "**ab**==x==**cd**")]
    [InlineData("**abcd**", 4, "**x**", "**abxcd**")]
    [InlineData("**ab** c", 4, "**x**", "**abx** c")]
    [InlineData("*ab* c", 3, "**x**", "*ab**x*** c")]           // was "*ab*x** c"
    [InlineData("**abcd**", 4, "**x**\n\n**y**", "**abx**\n\n**ycd**")]
    public async Task Pasting_ShowsThePastedTextWithoutMarkers(string source, int caret, string pasted, string expected)
    {
        var (w, d) = Open(source);
        w.Editor.CaretOffset = caret;
        await Paste(w, null, pasted);
        Assert.Equal(expected, Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public async Task WordTextPastedIntoBold_KeepsItsOwnFormatting()
    {
        var (w, d) = Open("**abcd**");
        w.Editor.CaretOffset = 4;
        await Paste(w, Word + "<p class=MsoNormal><b>X</b> y</p></body></html>", "X y");
        Assert.Equal("**abX** y**cd**", Text(d));   // was "**ab**X** ycd**"
        d.Document.UndoStack.Undo();
        Assert.Equal("**abcd**", Text(d));         // one undo step
        w.Close();
    }

    [AvaloniaFact]
    public async Task CutFromBeforeTheMarkers_AndPastedBack_IsAsBefore()
    {
        var (w, d) = Open("x **bold** y");
        w.Editor.Select(2, 4);                      // "**bo": the mouse easily takes in the hidden marker
        w.RunCommand("edit.cut");
        Settle();
        Assert.Equal("x **ld** y", Text(d));
        await w.PasteContentAsync(null, await w.Clipboard!.TryGetTextAsync());
        Settle();
        Assert.Equal("x **bold** y", Text(d));      // was "x ****bo**ld** y"
        w.Close();
    }

    [AvaloniaTheory]
    // A "|" in pasted text split the cell; Word's paragraphs became rows of their own without their bold.
    [InlineData(false, null, "p | q", "| cp \\| q | d |")]
    [InlineData(false, Word + "<p class=MsoNormal><b>X</b></p><p class=MsoNormal>Y</p></body></html>", "X\r\n\r\nY", "| c**X**<br>Y | d |")]
    [InlineData(false, Word + "<p class=MsoNormal><b>X</b> | y</p></body></html>", "X | y", "| c**X** \\| y | d |")]
    [InlineData(true, null, "p | q", "| p \\| qc | d |")]
    public async Task TextPastedIntoACell_StaysInTheCell(bool grid, string? html, string text, string row)
    {
        var (w, d) = Open("| a | b |\n|---|---|\n| c | d |\n", grid);
        w.Editor.CaretOffset = d.Document.Text.IndexOf("c |", StringComparison.Ordinal) + (grid ? 0 : 1);
        await Paste(w, html, text);
        Assert.Equal("| a | b |\n|---|---|\n" + row + "\n", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void InsertTable_InATable_GoesAfterIt()
    {
        // Inserted at the caret, the new table split the row it was in.
        var (w, d) = Open("| a | b |\n|---|---|\n| c | d |\n");
        w.Editor.CaretOffset = d.Document.Text.IndexOf("c |", StringComparison.Ordinal) + 1;
        MarkdownCommands.InsertTable(w.Editor, 2, 1, "Col", w.MarkdownViewForTests);
        Assert.Equal("| a | b |\n|---|---|\n| c | d |\n\n| Col 1 | Col 2 |\n| --- | --- |\n|   |   |\n", Text(d));
        Assert.Single(w.MarkdownViewForTests!.Model.Tables, t => t.FirstLine == 0);
        w.Close();
    }

    [AvaloniaFact]
    public void InsertTable_InTheMiddleOfAParagraph_IsOnLinesOfItsOwn()
    {
        var (w, d) = Open("abc def\nghi\n");
        w.Editor.CaretOffset = 3;
        MarkdownCommands.InsertTable(w.Editor, 2, 1, "Col", w.MarkdownViewForTests);
        Assert.Equal("abc\n\n| Col 1 | Col 2 |\n| --- | --- |\n|   |   |\n\n def\nghi\n", Text(d));
        w.Close();
    }

    [AvaloniaTheory]
    // Taking one style off part of "***…***" took it off the whole span.
    [InlineData("md.bold", "***ab**cd**ef***")]
    [InlineData("md.italic", "***ab*cd*ef***")]
    public void AStyleTakenOffPartOfBoldItalic_StaysOnTheRest(string command, string expected)
    {
        var (w, d) = Open("***abcdef***");
        w.Editor.Select(5, 2);
        w.RunCommand(command);
        Settle();
        Assert.Equal(expected, Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void ClearFormatting_OnPartOfNestedItalic()
    {
        var (w, d) = Open("**a *bcd* e**");
        w.Editor.Select(6, 1);
        w.RunCommand("md.clearFormat");
        Settle();
        Assert.Equal("**a *b*c*d* e**", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void TextMovedByDragAndDrop_KeepsItsMarkers()
    {
        // AvaloniaEdit moved the raw selection: "**bo" dragged away left "ld**" with its stars showing.
        var (w, d) = Open("x **bold** y");
        w.Editor.Select(2, 4);
        MarkdownCommands.MoveSelection(w.Editor, w.MarkdownViewForTests!, d.Document.TextLength, copy: false);
        Assert.Equal("x **ld** y**bo**", Text(d));
        Assert.Equal("**bo**", w.Editor.SelectedText);
        d.Document.UndoStack.Undo();
        Assert.Equal("x **bold** y", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void TextCopiedByDragAndDrop_IsBalanced()
    {
        var (w, d) = Open("x **bold** y");
        w.Editor.Select(4, 2);
        MarkdownCommands.MoveSelection(w.Editor, w.MarkdownViewForTests!, 0, copy: true);
        Assert.Equal("**bo**x **bold** y", Text(d));
        w.Close();
    }

    [AvaloniaFact]
    public void ACopiedTable_IsReadBackWithItsStyles()
    {
        string fragment = TableClipboard.HtmlTable([["<b>zażółć</b>", "x"]], header: true);
        var cells = HtmlToMarkdown.TableCells(TableClipboard.HtmlFromClipboard(TableClipboard.WindowsHtml(fragment)))!.Value;
        Assert.True(cells.Header);
        Assert.Equal([["**zażółć**", "x"]], cells.Rows);
    }

    [Theory]
    // Whatever Word writes, the Markdown made of it shows its text without markers.
    [InlineData("<p class=MsoNormal><b>Hello </b>world</p>", "Hello world")]
    [InlineData("<p class=MsoNormal><b>one<br>two</b> rest</p>", "one|two rest")]
    [InlineData("<p class=MsoNormal><b>super<i>man</i></b> x</p>", "superman x")]
    [InlineData("<p class=MsoNormal><b>(ważne)</b>tekst</p>", "(ważne)tekst")]
    [InlineData("<p class=MsoNormal>słowo<b>(a)</b></p>", "słowo(a)")]
    [InlineData("<p class=MsoNormal><b>e-mail:</b>a@b.pl</p>", "e-mail:a@b.pl")]
    [InlineData("<p class=MsoNormal>x<sub>a b</sub> y</p>", "xa b y")]
    [InlineData("<p class=MsoNormal><s>a</s><sub>b</sub></p>", "ab")]
    [InlineData("<p class=MsoNormal>x<mark>hl</mark>y</p>", "xhly")]
    [InlineData("<p class=MsoNormal>a==b==c ~x~ 2^3^</p>", "a==b==c ~x~ 2^3^")]
    [InlineData("<p class=MsoNormal>text &lt;br&gt; &lt;sub&gt;x&lt;/sub&gt;</p>", "text <br> <sub>x</sub>")]
    [InlineData("<p class=MsoNormal><code>a`b</code></p>", "a`b")]
    [InlineData("<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><span style='mso-list:Ignore'>·</span><b>item<br>more</b></p>", "- item|  more")]
    public void WordPaste_ShowsNoMarker(string body, string shown)
    {
        string md = HtmlToMarkdown.Convert("<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><body>" + body + "</body></html>");
        var model = MarkdownDocument.Parse(md);
        var lines = md.Split('\n');
        Assert.Equal(shown, string.Join("|", lines.Select((l, i) => InlineStyleEdit.Visible(l, model.GetLine(i)).Text)));
    }
}
