using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>
/// Going back to an open document measured all its lines again, and the scrollbar moved each time (user's report). The
/// heights stay with the document until something they depend on changes.
/// </summary>
public class LineHeightMemoryTests
{
    private static async Task Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Frame(); await Task.Delay(5); }
        Assert.True(done(), what);
    }

    /// <summary>
    /// With "await" between frames: in a loop that only runs the jobs, the dispatcher's timers stop after a while, and the
    /// background measuring with them.
    /// </summary>
    private static void Frame()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static string Long(string word) => string.Join(' ', Enumerable.Repeat(word, 90));

    private static string Markdown() => string.Concat(Enumerable.Range(0, 14).Select(i =>
        $"# Heading {i}\n\n{Long("paragraph" + i)}\n\n| A | B |\n|---|---|\n| {i} | {Long("cell")} |\n\nshort\n\n"));

    private static string Csv() => "a,b\n" + string.Concat(Enumerable.Range(0, 60).Select(i => $"{i},{(i % 3 == 0 ? Long("cell") : "x")}\n"));

    /// <summary>The document in question, and another one with far more lines (its line numbers are wider).</summary>
    private static async Task<(MainWindow Window, EditorDocument Doc, EditorDocument Other)> Open(string name, string text)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name), other = Path.Combine(dir, "other.txt");
        File.WriteAllText(path, text);
        File.WriteAllText(other, string.Concat(Enumerable.Range(0, 12_000).Select(i => $"line {i}\n")));
        var w = new MainWindow(new AppSettings { WordWrap = true }, [path, other]) { Width = 1000, Height = 600 };
        w.Show();
        await Until(() => w.StartupCompleted, "started");
        var model = (OpenFilesModel)w.DataContext!;
        var doc = model.FindByPath(path)!;
        w.Activate(doc);
        await Settle(w);
        return (w, doc, model.FindByPath(other)!);
    }

    private static double Height(MainWindow w) => w.Editor.TextArea.TextView.DocumentHeight;

    /// <summary>Until the height has not changed for longer than the pause before measuring.</summary>
    private static async Task Settle(MainWindow w)
    {
        double last = -1;
        var still = Stopwatch.StartNew();
        await Until(() =>
        {
            if (Height(w) != last || !w.HeightsMeasured) { last = Height(w); still.Restart(); }
            return still.ElapsedMilliseconds > 600;
        }, "measured");
    }

    [AvaloniaTheory]
    [InlineData("a.md")]
    [InlineData("a.csv")]
    [InlineData("a.txt")]
    public async Task BackToADocument_ItsHeightAndPlaceAreThereAtOnce_AndStay(string name)
    {
        var (w, doc, other) = await Open(name, name == "a.csv" ? Csv() : Markdown());
        // Plain text is measured only as it is drawn: go through all of it.
        for (double y = 0; y < Height(w); y += 300) { w.Editor.SetVerticalOffset(y); Dispatcher.UIThread.RunJobs(); }
        w.Editor.SetVerticalOffset(Height(w) * 0.6);
        await Settle(w);
        double height = Height(w), offset = w.Editor.VerticalOffset;
        Assert.True(height > 1.2 * doc.Document.LineCount * w.Editor.TextArea.TextView.DefaultLineHeight, "lines of different heights");
        for (int round = 0; round < 3; round++)
        {
            w.Activate(other);
            if (round != 1) Dispatcher.UIThread.RunJobs(); // also so fast that the other one was never drawn
            w.Activate(doc);
            Assert.Equal(height, Height(w), 0.5);
            Assert.Equal(offset, w.Editor.VerticalOffset, 1.0);
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 500; await Task.Delay(5))
            {
                Frame();
                Assert.Equal(height, Height(w), 0.5);
                Assert.Equal(offset, w.Editor.VerticalOffset, 1.0);
            }
        }
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("text")]
    [InlineData("width")]
    [InlineData("font")]
    [InlineData("wrap")]
    public async Task WhatChangedMeanwhile_IsMeasuredAgain(string change)
    {
        var (w, doc, other) = await Open("a.md", Markdown());
        double before = Height(w);
        w.Activate(other);
        Dispatcher.UIThread.RunJobs();
        switch (change)
        {
            case "text": doc.Document.Insert(0, Long("new") + "\n\n" + Long("new") + "\n\n"); break;
            case "width": w.Width = 1400; break;
            case "font": w.Editor.FontSize += 4; break;
            case "wrap": w.RunCommand("view.wrap"); break;
        }
        Dispatcher.UIThread.RunJobs();
        w.Activate(doc);
        await Settle(w);
        double back = Height(w);
        Assert.True(Math.Abs(back - before) > 20, $"{back} vs {before}");
        // The same as measured from nothing.
        doc.LineHeights = null;
        w.Activate(other);
        doc.LineHeights = null;
        w.Activate(doc);
        await Settle(w);
        Assert.Equal(Height(w), back, 1.0);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheHeadersButton_ShowsAndHidesTheTabs()
    {
        var (w, _, _) = await Open("a.txt", "x");
        Assert.False(w.DocTabs.IsVisible);
        void Press() { w.DocHeader.TabsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(Loc.T("Nav.ShowTabs"), ToolTip.GetTip(w.DocHeader.TabsButton));
        Press();
        Assert.True(w.DocTabs.IsVisible);
        Assert.Equal(Loc.T("Nav.HideTabs"), ToolTip.GetTip(w.DocHeader.TabsButton));
        Assert.True(w.Editor.TextArea.IsKeyboardFocusWithin);
        Press();
        Assert.False(w.DocTabs.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheToolbarsButton_ChangesTheDirectionOfTheSplit_WhenThereIsOne()
    {
        var (w, doc, _) = await Open("a.md", "# x");
        var button = w.Toolbar.Children.OfType<Button>().Single(b => Equals(b.Tag, "view.splitDirection"));
        Assert.False(button.IsEnabled);
        w.OpenSecondaryPane(doc);
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.IsEnabled);
        Assert.True(w.EditorArea.ColumnDefinitions[2].ActualWidth > 100);
        void Press() { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
        Press();
        Assert.Contains(Loc.T("Menu.View.SplitStacked"), (string)ToolTip.GetTip(button)!);
        Assert.True(w.EditorArea.RowDefinitions[2].ActualHeight > 100);
        Assert.Equal(0, w.EditorArea.ColumnDefinitions[2].ActualWidth);
        Press();
        Assert.True(w.EditorArea.ColumnDefinitions[2].ActualWidth > 100);
        w.Close();
    }
}
