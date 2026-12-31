using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Markdown;

namespace EelDitor.App.Tests;

/// <summary>CSV files shown and edited as tables, with the source written only where it is changed.</summary>
public class CsvViewTests
{
    private const string People = "Name,City,Age\n\"Kowalski, Jan\",Kraków,42\nNowak,\"Gdańsk\",7\n";

    private static (MainWindow W, EditorDocument Doc) Open(string text, bool wrap, string name = "people.csv")
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings { WordWrap = wrap, WindowWidth = 900 }, [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Settle();
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    private static void Settle()
    {
        for (int i = 0; i < 6; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static string Text(EditorDocument d) => d.Document.Text.Replace("\r\n", "\n");

    private static int At(EditorDocument d, string s) => d.Document.Text.IndexOf(s, StringComparison.Ordinal);

    [AvaloniaFact]
    public void TheStatusBar_SaysHowACsvFileIsShown_AndItsColumnsAndRows()
    {
        var (w, doc) = Open(People, wrap: false);
        Assert.Equal(Loc.T("Status.CsvTable"), w.StatusMdView.Content);
        Assert.True(w.StatusCsvSize.IsVisible);
        Assert.Equal(Loc.T("Status.CsvSize", 3, 2), w.StatusCsvSize.Text);         // without the header

        doc.Document.Insert(doc.Document.TextLength, "Lis,Łódź,5\n\nWilk,Opole,6\n"); // an empty line is no row
        Settle();
        Assert.Equal(Loc.T("Status.CsvSize", 3, 4), w.StatusCsvSize.Text);
        w.RunCommand("csv.header");                                                // the first row is data now
        Settle();
        Assert.Equal(Loc.T("Status.CsvSize", 3, 5), w.StatusCsvSize.Text);

        w.RunCommand("md.raw");
        Settle();
        Assert.Equal(Loc.T("Status.CsvPlain"), w.StatusMdView.Content);
        Assert.False(w.StatusCsvSize.IsVisible);
        w.RunCommand("md.raw");
        Settle();
        Assert.True(w.StatusCsvSize.IsVisible);

        doc.Document.Insert(doc.Document.TextLength, "\"open,1,2\n");              // cannot be a table: shown as text
        Settle();
        Assert.Equal(Loc.T("Status.CsvPlain"), w.StatusMdView.Content);
        Assert.False(w.StatusCsvSize.IsVisible);

        w.RunCommand("file.new");
        Settle();
        Assert.False(w.StatusCsvSize.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void TheStatusBar_CountsTheColumnsTheGridHas()
    {
        var (w, _) = Open("a;b;\n1;2;\n3;4;\n", wrap: true); // each line ends with the delimiter
        var view = w.MarkdownViewForTests!;
        int drawn = view.GridLayout(view.Model.Tables[0])!.Widths.Length;
        Assert.Equal(Loc.T("Status.CsvSize", drawn, 2), w.StatusCsvSize.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ACsvFile_IsATable_WithItsQuotesHidden()
    {
        var (w, doc) = Open(People, wrap: false);
        var view = w.MarkdownViewForTests!;
        Assert.True(view.IsCsv);
        Assert.Equal("CSV (,)", doc.SyntaxName);
        var table = Assert.Single(view.Model.Tables);
        Assert.Equal(TableSyntax.Csv, table.Syntax);
        Assert.True(table.HasHeader);
        var line = doc.Document.GetLineByNumber(2);
        Assert.Equal("Kowalski, Jan,Kraków,42", InlineStyleEdit.Visible(doc.Document.GetText(line), view.RenderFor(line)).Text);
        Assert.Equal(People, Text(doc));                     // display only
        w.Close();
    }

    [AvaloniaFact]
    public void TheCellEditor_EditsTheValue_AndQuotesItOnlyWhenItMust()
    {
        var (w, doc) = Open(People, wrap: true);
        w.Editor.CaretOffset = At(doc, "Kraków");
        w.RunCommand("md.table.editCell");
        Settle();
        var cell = w.CellEditor!;
        Assert.Equal("Kraków", cell.Text);
        cell.SelectAll();
        cell.TextArea.PerformTextInput("Kraków, Old Town");
        Settle();
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);   // Enter ends a CSV cell's edit
        Settle();
        Assert.Null(w.CellEditor);
        Assert.Equal("Name,City,Age\n\"Kowalski, Jan\",\"Kraków, Old Town\",42\nNowak,\"Gdańsk\",7\n", Text(doc));

        // A quoted value is edited without its quotes; the quotes of the other fields stay as they were.
        w.Editor.CaretOffset = At(doc, "Kowalski");
        w.RunCommand("md.table.editCell");
        Settle();
        Assert.Equal("Kowalski, Jan", w.CellEditor!.Text);
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle();
        Assert.Equal("Name,City,Age\n\"Kowalski, Jan\",\"Kraków, Old Town\",42\nNowak,\"Gdańsk\",7\n", Text(doc));
        w.Close();
    }

    [AvaloniaFact]
    public void RowAndColumnCommands_WriteCsv()
    {
        var (w, doc) = Open(People, wrap: false);
        w.Editor.CaretOffset = At(doc, "Nowak");
        w.RunCommand("md.table.rowBelow");
        Settle();
        Assert.Contains("Nowak,\"Gdańsk\",7\n,,\n", Text(doc));
        w.Editor.CaretOffset = At(doc, "City");
        w.RunCommand("md.table.colRight");
        Settle();
        Assert.StartsWith("Name,City,,Age\n\"Kowalski, Jan\",Kraków,,42\n", Text(doc));
        w.Close();
    }

    [AvaloniaFact]
    public void TabInTheLastCell_AddsACsvRow()
    {
        var (w, doc) = Open("a,b\n1,2", wrap: false);
        w.Editor.CaretOffset = doc.Document.TextLength;
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Settle();
        Assert.Equal("a,b\n1,2\n,", Text(doc));
        w.Close();
    }

    [AvaloniaFact]
    public void DeleteOnSelectedGridCells_EmptiesTheFields()
    {
        var (w, doc) = Open(People, wrap: true);
        var view = w.MarkdownViewForTests!;
        view.GridSelection.Select(new(2, 0, 0), new(3, 1, 0));
        Settle();
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Settle();
        Assert.Equal("Name,City,Age\n,,42\n,,7\n", Text(doc));
        w.Close();
    }

    [AvaloniaFact]
    public async Task PastingCells_WritesQuotedValues()
    {
        var (w, doc) = Open(People, wrap: true);
        w.Editor.CaretOffset = At(doc, "Nowak");
        await w.Clipboard!.SetTextAsync("Wiśniewska, Anna\tŁódź\n");
        await w.PasteContentAsync(null, "Wiśniewska, Anna\tŁódź\n");
        Settle();
        Assert.EndsWith("\"Wiśniewska, Anna\",Łódź,7\n", Text(doc));
        w.Close();
    }

    [AvaloniaTheory]
    // Word: a cell of two paragraphs is two lines of the text, and bold must not come as stars.
    [InlineData("<table><tr><td><p><b>Anna</b></p><p>Maria</p></td><td>Gdynia</td></tr></table>", "Anna\r\nMaria\tGdynia\r\n")]
    // Excel: a line break in a cell, whose text is then in quotes.
    [InlineData(null, "\"Anna\nMaria\"\tGdynia\r\n")]
    public async Task PastingACellOfSeveralLines_IsOneValue(string? table, string text)
    {
        var (w, doc) = Open(People, wrap: true);
        int lines = doc.Document.LineCount;
        w.Editor.CaretOffset = At(doc, "Nowak");
        await w.PasteContentAsync(table is null ? null : "<html xmlns:w=\"urn:schemas-microsoft-com:office:word\"><body>" + table + "</body></html>", text);
        Settle();
        Assert.EndsWith("Anna Maria,Gdynia,7\n", Text(doc));
        Assert.Equal(lines, doc.Document.LineCount);
        w.Close();
    }

    [AvaloniaFact]
    public void MarkdownFormatting_DoesNotApply()
    {
        var (w, doc) = Open("a,b\n*x*,2", wrap: false);
        w.Editor.Select(At(doc, "*x*"), 3);
        w.RunCommand("md.bold");
        Settle();
        Assert.Equal("a,b\n*x*,2", Text(doc));
        var line = doc.Document.GetLineByNumber(2);
        Assert.Equal("*x*,2", InlineStyleEdit.Visible(doc.Document.GetText(line), w.MarkdownViewForTests!.RenderFor(line)).Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TheHeaderChoice_IsToggled()
    {
        var (w, doc) = Open("1,2\n3,4", wrap: false);
        Assert.False(w.MarkdownViewForTests!.Model.Tables[0].HasHeader);
        w.RunCommand("csv.header");
        Settle();
        Assert.True(doc.CsvHeader);
        Assert.True(w.MarkdownViewForTests!.Model.Tables[0].HasHeader);
        w.Close();
    }

    [AvaloniaFact]
    public void AFieldOverSeveralLines_ShowsTheFileAsText()
    {
        var (w, doc) = Open("a,b\n\"one\ntwo\",3\n", wrap: false);
        Assert.Empty(w.MarkdownViewForTests!.Model.Tables);
        Assert.True(w.InfoBar.IsVisible);
        Assert.Equal(Loc.T("Csv.MultiLine", 2), w.InfoBarText.Text);   // the line the quoted field starts on
        Button(w, "Csv.GoToLine").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal(2, w.Editor.TextArea.Caret.Line);
        w.Close();
    }

    private static Avalonia.Controls.Button Button(MainWindow w, string key) =>
        w.InfoBarButtons.Children.OfType<Avalonia.Controls.Button>().Single(b => (string?)b.Content == Loc.T(key));

    [AvaloniaFact]
    public void IrregularRows_AreToldInTheBar_VisitedAndRepairedAsOneUndo()
    {
        const string text = "a,b,c\n1,2\n\n3,4,5\n6,7,8,\n9,10,11,x\n12,13,14\n";
        var (w, doc) = Open(text, wrap: true);
        Assert.True(w.InfoBar.IsVisible);
        Assert.Equal(Loc.T("Csv.Irregular", 3, string.Join(", ", Loc.T("Csv.TooFew", 1), Loc.T("Csv.TooMany", 2), Loc.T("Csv.Blank", 1))),
            w.InfoBarText.Text);
        Assert.Equal(text, Text(doc));                        // nothing changes by itself

        // Next: the rows in turn, then from the top again.
        Button(w, "Csv.NextRow").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal(2, w.Editor.TextArea.Caret.Line);
        w.RunCommand("csv.nextRow");
        Assert.Equal(3, w.Editor.TextArea.Caret.Line);
        w.RunCommand("csv.nextRow");
        w.RunCommand("csv.nextRow");
        Assert.Equal(6, w.Editor.TextArea.Caret.Line);
        Assert.Equal(At(doc, "x"), w.Editor.CaretOffset);    // on the extra field
        w.RunCommand("csv.nextRow");
        Assert.Equal(2, w.Editor.TextArea.Caret.Line);

        w.RunCommand("csv.repair");
        Settle();
        Assert.Equal("a,b,c\n1,2,\n3,4,5\n6,7,8\n9,10,11,x\n12,13,14\n", Text(doc));
        // Left: the row with text in its extra field, which only its author can place.
        Assert.Equal(Loc.T("Csv.Irregular", 3, Loc.T("Csv.TooMany", 1)), w.InfoBarText.Text);
        Assert.DoesNotContain(w.InfoBarButtons.Children.OfType<Avalonia.Controls.Button>(), b => (string?)b.Content == Loc.T("Csv.Repair"));
        w.Editor.Undo();
        Settle();
        Assert.Equal(text, Text(doc));                        // one Ctrl+Z

        Button(w, "Info.Leave").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.False(w.InfoBar.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void TheMissingAndExtraFields_AreMarkedInTheGrid()
    {
        var (w, _) = Open("a,b,c\n1,2\n3,4,5\n6,7,8,9\n", wrap: true);
        var rows = w.Editor.TextArea.TextView.VisualLines
            .Select(v => v.Elements.Count > 0 ? v.Elements[0] as TableRowElement : null).OfType<TableRowElement>().ToList();
        Assert.Equal(4, rows.Count);
        Assert.Equal([null, (2, 3), null, (3, 4)], rows.Select(r => r.Flagged));
        w.Close();
    }

    [AvaloniaFact]
    public void ARegularFile_HasNoBar()
    {
        var (w, _) = Open(People, wrap: true);
        Assert.False(w.InfoBar.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void ATsvFile_IsTabSeparated()
    {
        var (w, doc) = Open("a\tb\n1\t2\n", wrap: false, name: "t.tsv");
        Assert.Equal("CSV (Tab)", doc.SyntaxName);
        Assert.Equal('\t', w.MarkdownViewForTests!.Model.Tables[0].Delimiter);
        w.Close();
    }

    [AvaloniaFact]
    public void ACsvFile_IsAlwaysAGrid_WhichScrollsSideways()
    {
        // Word wrap off: the columns have their full width and the view scrolls (it was cut off at the window's edge).
        string wide = string.Join(",", Enumerable.Range(1, 30).Select(i => "Column number " + i)) + "\n"
            + string.Join(",", Enumerable.Range(1, 30).Select(i => "value " + i)) + "\n";
        var (w, doc) = Open(wide, wrap: false);
        var view = w.MarkdownViewForTests!;
        Assert.True(view.TablesAsGrid);
        Assert.False(w.Editor.WordWrap);
        Assert.False(view.FitTablesToWindow);
        var layout = view.GridLayout(view.Model.Tables[0])!;
        Assert.Equal("Column number 30".Length, layout.Widths[29]);    // full width, not fitted
        // Word wrap on: the columns fit the window, the lines still do not wrap.
        w.RunCommand("view.wrap");
        Settle();
        Assert.False(w.Editor.WordWrap);
        Assert.True(view.FitTablesToWindow);
        w.Close();
    }

    [AvaloniaFact]
    public void AfterTheWindowIsResized_AllRowsHaveTheSameColumns()
    {
        // The rows in view kept the column widths of the old width; rows scrolled in later got the new ones.
        string text = "time,process,title,share\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i =>
            $"2019-03-23 06:{i:00}:00,C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe,Lenovo ThinkPad X270 i5 page {i} - Allegro.pl,{i},00")) + "\n";
        var (w, _) = Open(text, wrap: true);
        var tv = w.Editor.TextArea.TextView;
        w.UpdateLayout();
        Settle();
        w.Width = 1600;
        w.UpdateLayout();
        Settle();
        w.Width = 700;
        w.UpdateLayout();
        Settle();
        var widths = tv.VisualLines.Select(v => v.Elements.Count == 1 ? v.Elements[0] as EelDitor.App.Editor.TableRowElement : null)
            .OfType<EelDitor.App.Editor.TableRowElement>().Select(e => string.Join(",", e.Layout.Widths)).Distinct().ToList();
        Assert.Single(widths);
        Assert.Equal(string.Join(",", w.MarkdownViewForTests!.GridLayout(w.MarkdownViewForTests.Model.Tables[0])!.Widths), widths[0]);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(false, 1)]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    public void ADoubleClickOnACellOfAWideTable_KeepsItsEditorOpen(bool wrap, int cell)
    {
        string text = string.Join(",", Enumerable.Range(1, 12).Select(i => "Column number " + i)) + "\n"
            + string.Join("\n", Enumerable.Range(1, 30).Select(r => string.Join(",", Enumerable.Range(1, 12).Select(i => $"value {r}.{i} with some more words")))) + "\n";
        var (w, _) = Open(text, wrap);
        var view = w.MarkdownViewForTests!;
        var tv = w.Editor.TextArea.TextView;
        w.UpdateLayout();
        Settle();
        // A cell in view (scrolled to when it is to the right).
        var rect = view.CellRect(4, cell)!.Value;
        if (rect.Right > tv.Bounds.Width) { w.Editor.SetHorizontalOffset(tv.ScrollOffset.X + rect.X - 20); w.UpdateLayout(); Settle(); rect = view.CellRect(4, cell)!.Value; }
        var p = tv.TranslatePoint(new Point(rect.X + 10, rect.Center.Y), w)!.Value;
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); Thread.Sleep(10); }
        Assert.Equal($"value 3.{cell + 1} with some more words", w.CellEditor?.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ADelimiterAtTheEndOfEachLine_StillGivesOneElementPerRow_AndADoubleClickEdits()
    {
        // "a;b;" lines (as an activity tracker writes them): a padding after the last delimiter lay outside the grid
        // row, a double click selected the row's source as a word, and typing replaced the whole row.
        const string text = "time;title;share;\r\n2019-03-23;Lenovo X270;83,00;\r\n;lenovo x270 - Google Search;13,00;\r\n";
        var (w, doc) = Open(text, wrap: true);
        var view = w.MarkdownViewForTests!;
        var tv = w.Editor.TextArea.TextView;
        w.UpdateLayout();
        Settle();
        Assert.Single(tv.GetOrConstructVisualLine(doc.Document.GetLineByNumber(3)).Elements);
        var rect = view.CellRect(3, 1)!.Value;
        var p = tv.TranslatePoint(rect.Center, w)!.Value;
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        Settle();
        Assert.Equal("lenovo x270 - Google Search", w.CellEditor?.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TypingOverASelectionInsideAGridRow_DoesNothing()
    {
        var (w, doc) = Open(People, wrap: true);
        var line = doc.Document.GetLineByNumber(3);
        w.Editor.Select(line.Offset, line.Length);
        w.Editor.TextArea.Focus();
        w.Editor.TextArea.PerformTextInput("Q");
        Settle();
        Assert.Equal(People, Text(doc));
        w.Close();
    }

    [AvaloniaFact]
    public void TheHeader_IsUnderlinedWithEquals()
    {
        var (w, _) = Open(People, wrap: true);
        var tv = w.Editor.TextArea.TextView;
        var header = (EelDitor.App.Editor.TableRowElement)tv.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(1)).Elements[0];
        Assert.StartsWith("+=", header.Lines[^1].Text);
        var body = (EelDitor.App.Editor.TableRowElement)tv.GetOrConstructVisualLine(w.Editor.Document.GetLineByNumber(2)).Elements[0];
        Assert.StartsWith("+-", body.Lines[^1].Text);
        w.Close();
    }

    [AvaloniaFact]
    public void EnterRightAfterOpening_EditsTheFirstCell()
    {
        // The caret starts on the first row without moving: there was no current cell, and Enter did nothing.
        var (w, _) = Open(People, wrap: true);
        w.Editor.TextArea.Focus();
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle();
        Assert.Equal("Name", w.CellEditor?.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void ADoubleClickOnABodyCell_EditsIt()
    {
        var (w, _) = Open(People, wrap: false);
        var view = w.MarkdownViewForTests!;
        var rect = view.CellRect(3, 1)!.Value;
        var p = w.Editor.TextArea.TextView.TranslatePoint(rect.Center, w)!.Value;
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        Settle();
        Assert.Equal("Gdańsk", w.CellEditor?.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void TheHeader_StaysAtTheTop_WhenScrolledAway()
    {
        string many = "Name,Value\n" + string.Join("\n", Enumerable.Range(1, 200).Select(i => $"row {i},{i}")) + "\n";
        var (w, _) = Open(many, wrap: true);
        var view = w.MarkdownViewForTests!;
        var tv = w.Editor.TextArea.TextView;
        w.UpdateLayout();
        Settle();
        Assert.Equal(0, view.StickyHeaderHeight);
        EelDitor.App.Editor.EditorScroll.SetVerticalOffset(w.Editor, 2000);
        w.UpdateLayout();
        Settle();
        tv.InvalidateVisual();
        w.UpdateLayout();
        Settle();
        Assert.True(view.StickyHeaderHeight > 0);
        w.Close();
    }
}

