using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

public class SplitPaneTests
{
    private static void Layout(MainWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public void SidebarAndPreviewsUseTheSameReadOnlyBackgroundInBothThemes()
    {
        static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

        App.ApplyTheme(AppTheme.Dark);
        var (window, doc) = HtmlPreviewTests.Open("colors.md", "# Notes\n");
        try
        {
            window.OpenSecondaryPane(doc);
            Assert.Equal(ColorOf(EditorPalette.Dark.Background), ColorOf(window.Editor.Background));
            Assert.Equal(ColorOf(EditorPalette.Dark.ReadOnlyBackground), ColorOf(window.SecondaryEditor!.TextArea.Background));
            Assert.Equal(ColorOf(window.SecondaryEditor.Background), ColorOf(window.SideTabs.Background));
            App.ApplyTheme(AppTheme.Light);
            Layout(window);
            Assert.Equal(ColorOf(EditorPalette.Light.Background), ColorOf(window.Editor.Background));
            Assert.Equal(ColorOf(EditorPalette.Light.ReadOnlyBackground), ColorOf(window.SecondaryEditor!.Background));
            window.RunCommand("view.preview");
            Assert.Equal(ColorOf(EditorPalette.Light.ReadOnlyBackground), ColorOf(window.Preview!.Background));
            Assert.Equal(ColorOf(window.Preview.Background), ColorOf(window.SideTabs.Background));
            App.ApplyTheme(AppTheme.Dark);
            Layout(window);
            Assert.Equal(ColorOf(EditorPalette.Dark.ReadOnlyBackground), ColorOf(window.Preview.Background));
        }
        finally
        {
            window.Close();
            App.ApplyTheme(AppTheme.Dark);
        }
    }

    [AvaloniaFact]
    public void SameFileUpdatesInBothPanesAndSharesUndo()
    {
        var (window, doc) = HtmlPreviewTests.Open("notes.md", "# Notes\n\nFirst draft\n");
        window.RunCommand("view.secondary");
        var passive = window.SecondaryEditor!;
        Assert.True(passive.IsReadOnly);
        Assert.Same(window.Editor.Document, passive.Document);
        Assert.Single(((OpenFilesModel)window.DataContext!).Documents);

        window.Editor.CaretOffset = doc.Document.TextLength;
        window.Editor.TextArea.PerformTextInput("New paragraph");
        Assert.EndsWith("New paragraph", passive.Text);
        window.Editor.Undo();
        Assert.Equal("# Notes\n\nFirst draft\n", passive.Text);
        window.Editor.Redo();
        Assert.EndsWith("New paragraph", passive.Text);

        passive.CaretOffset = passive.Document.TextLength;
        passive.TextArea.PerformTextInput("blocked");
        Assert.EndsWith("New paragraph", window.Editor.Text);
        Assert.DoesNotContain("blocked", passive.Text);
    }

    [AvaloniaTheory]
    [InlineData("long.txt")]
    [InlineData("long.md")]
    public void SameFileKeepsIndependentScrollAndSwapsViewPositions(string name)
    {
        string source = string.Concat(Enumerable.Range(1, 200).Select(i => $"Line {i}\n\n"));
        var (window, doc) = HtmlPreviewTests.Open(name, source);
        window.RunCommand("view.secondary");
        Layout(window);
        var passive = window.SecondaryEditor!;
        window.Editor.CaretOffset = doc.Document.GetLineByNumber(25).Offset;
        passive.CaretOffset = doc.Document.GetLineByNumber(85).Offset;
        window.Editor.SetVerticalOffset(250);
        passive.SetVerticalOffset(600);
        Layout(window);
        double top = window.Editor.VerticalOffset, bottom = passive.VerticalOffset;
        Assert.True(bottom > top + 100);
        window.Editor.SetVerticalOffset(top + 30);
        Layout(window);
        Assert.Equal(bottom, passive.VerticalOffset);
        top = window.Editor.VerticalOffset;

        window.RunCommand("view.swapPanes");
        Layout(window);
        Assert.Same(doc.Document, window.Editor.Document);
        Assert.Same(doc.Document, passive.Document);
        Assert.Equal(doc.Document.GetLineByNumber(85).Offset, window.Editor.CaretOffset);
        Assert.Equal(doc.Document.GetLineByNumber(25).Offset, passive.CaretOffset);
        Assert.InRange(window.Editor.VerticalOffset, bottom - 2, bottom + 2);
        Assert.InRange(passive.VerticalOffset, top - 2, top + 2);
    }

    [AvaloniaFact]
    public void OpeningAnotherFileInSecondaryPaneKeepsMainActiveUntilSwap()
    {
        var (window, first) = HtmlPreviewTests.Open("first.txt", "First document");
        window.NewDocument();
        var second = ((OpenFilesModel)window.DataContext!).Documents.Single(doc => doc != first);
        second.Document.Text = "Second document";
        window.OpenSecondaryPane(first);
        Assert.Same(second.Document, window.Editor.Document);
        Assert.Same(first.Document, window.SecondaryEditor!.Document);
        window.RunCommand("view.swapPanes");
        Layout(window);
        Assert.Same(first.Document, window.Editor.Document);
        Assert.Same(second.Document, window.SecondaryEditor!.Document);
        window.Editor.Document.Insert(0, "Changed ");
        Assert.Equal("Second document", window.SecondaryEditor.Text);
        window.OpenSecondaryPane(first);
        Assert.Same(window.Editor.Document, window.SecondaryEditor.Document);
    }

    [AvaloniaFact]
    public void OpenFilesContextMenuDoesNotActivateTheFileInTheMainPane()
    {
        var (window, first) = HtmlPreviewTests.Open("first.txt", "First document");
        window.NewDocument();
        var active = ((OpenFilesModel)window.DataContext!).Active!;
        Layout(window);
        var row = window.GetVisualDescendants().OfType<TreeViewItem>().Single(item => ReferenceEquals(item.DataContext, first));
        var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Layout(window);
        var menu = row.ContextMenu!;
        Assert.True(menu.IsOpen);
        var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => (string?)item.Header == Loc.T("Panel.OpenSecondary"));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Assert.Same(active.Document, window.Editor.Document);
        Assert.Same(first.Document, window.SecondaryEditor!.Document);
    }

    [AvaloniaFact]
    public void SameFileWithLongLinesKeepsIndependentHorizontalScroll()
    {
        var (window, doc) = HtmlPreviewTests.Open("wide.txt", string.Concat(Enumerable.Repeat("Long line ", 250)));
        window.RunCommand("view.wrap");
        window.OpenSecondaryPane(doc);
        Layout(window);
        var passive = window.SecondaryEditor!;
        passive.SetHorizontalOffset(400);
        Layout(window);
        Assert.Equal(0, window.Editor.HorizontalOffset);
        Assert.True(passive.HorizontalOffset > 200);
        window.Editor.SetHorizontalOffset(100);
        Layout(window);
        Assert.True(passive.HorizontalOffset > window.Editor.HorizontalOffset + 100);
    }

    [AvaloniaFact]
    public void SecondaryPaneReleasesAFileWhenItIsClosed()
    {
        var (window, doc) = HtmlPreviewTests.Open("first.txt", "First document");
        window.OpenSecondaryPane(doc);
        window.RunCommand("file.close");
        Layout(window);
        Assert.Null(window.SecondaryEditor);
        window.RunCommand("view.secondary");
        Assert.Same(window.Editor.Document, window.SecondaryEditor!.Document);
        Assert.NotSame(doc.Document, window.Editor.Document);
    }

    [AvaloniaFact]
    public void SecondaryHeaderMatchesMainAndClosesOnlyThePane()
    {
        var (window, doc) = HtmlPreviewTests.Open("notes.md", "# Notes\n");
        window.OpenSecondaryPane(doc);
        Layout(window);
        var primary = window.DocHeader;
        var secondary = window.GetVisualDescendants().OfType<DocumentPaneHeader>().Single(header => header != primary);
        Assert.Equal(primary.Bounds.Height, secondary.Bounds.Height);
        Assert.Equal(primary.TranslatePoint(default, window)!.Value.Y, secondary.TranslatePoint(default, window)!.Value.Y);
        Assert.Equal(doc.FileName, secondary.FileNameLabel.Text);
        Assert.Equal(primary.FolderLabel.FullPath, secondary.FolderLabel.FullPath);
        Assert.False(primary.ReadOnlyIndicator.IsVisible);
        Assert.True(secondary.ReadOnlyIndicator.IsVisible);
        // Said in words (a padlock was not clear).
        Assert.Equal(Loc.T("Pane.ReadOnly"), ((TextBlock)secondary.ReadOnlyIndicator.Child!).Text);

        doc.Document.Insert(0, "Changed\n");
        Assert.Equal(primary.FileNameLabel.Text, secondary.FileNameLabel.Text);
        Assert.StartsWith("● ", secondary.FileNameLabel.Text);
        secondary.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(window.SecondaryEditor);
        Assert.Same(doc.Document, window.Editor.Document);
        Assert.Single(((OpenFilesModel)window.DataContext!).Documents);
    }

    [AvaloniaFact]
    public void BothSplitModesUseOneDirectionAndDiffClosesSecondary()
    {
        var (window, doc) = HtmlPreviewTests.Open("notes.md", "# Notes\n");
        var host = window.FindControl<Border>("PreviewHost")!;
        var splitter = window.FindControl<GridSplitter>("PreviewSplitter")!;
        window.RunCommand("view.splitStacked");
        window.RunCommand("view.preview");
        Layout(window);
        Assert.True(window.PreviewVisible);
        Assert.Equal(2, Grid.GetRow(host));
        Assert.Equal(GridResizeDirection.Rows, splitter.ResizeDirection);
        Assert.True(splitter.Bounds.Width > splitter.Bounds.Height);
        var area = window.FindControl<Grid>("EditorArea")!;
        var rows = area.RowDefinitions;
        double Fraction() => rows[2].ActualHeight / (rows[0].ActualHeight + rows[2].ActualHeight);
        double before = Fraction();
        var point = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point + new Vector(0, 60), RawInputModifiers.LeftMouseButton);
        window.MouseUp(point + new Vector(0, 60), MouseButton.Left);
        Layout(window);
        double after = Fraction();
        Assert.True(Math.Abs(after - before) > 0.05);
        window.RunCommand("view.secondary");
        Layout(window);
        Assert.False(window.PreviewVisible);
        Assert.Equal(2, Grid.GetRow(host));
        Assert.NotNull(window.SecondaryEditor);
        Assert.InRange(Math.Abs(Fraction() - after), 0, 0.01);
        window.RunCommand("view.splitAcross");
        Assert.Equal(2, Grid.GetColumn(host));
        Assert.Equal(GridResizeDirection.Columns, splitter.ResizeDirection);
        window.RunCommand("view.preview");
        Assert.Null(window.SecondaryEditor);
        Assert.Equal(2, Grid.GetColumn(host));

        window.RunCommand("view.secondary");
        window.OpenDiff("Saved", "# Original\n", "Editor", doc.Document, true, doc.FilePath);
        Assert.Null(window.SecondaryEditor);
        Assert.False(window.PreviewVisible);
        window.RunCommand("diff.close");
        Assert.Null(window.SecondaryEditor);
    }

    [AvaloniaFact]
    public void DisplaySettingsApplyToBothViewsOfSameFile()
    {
        var (window, doc) = HtmlPreviewTests.Open("notes.md", "# Notes\n");
        window.OpenSecondaryPane(doc);
        var passive = window.SecondaryEditor!;
        window.RunCommand("view.lineNumbers");
        Assert.False(passive.ShowLineNumbers);
        window.RunCommand("view.wrap");
        Assert.Equal(window.Editor.WordWrap, passive.WordWrap);
        window.Editor.FontSize += 2;
        Assert.Equal(window.Editor.FontSize, passive.FontSize);
        window.RunCommand("md.raw");
        Assert.Null(window.MarkdownViewForTests);
        Assert.Same(doc.Document, passive.Document);
    }
}
