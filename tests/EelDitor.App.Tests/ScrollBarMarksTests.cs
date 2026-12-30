using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using EelDitor.App.Editor;
using EelDitor.App.Views;
using EelDitor.Core.Diff;

namespace EelDitor.App.Tests;

/// <summary>The changes of a comparison marked on the editors' scrollbars (where they are, seen without the Map).</summary>
public class ScrollBarMarksTests
{
    private static string Lines(IEnumerable<string> lines) => string.Join((char)10, lines);

    private static (Window Window, DiffView View) Compare()
    {
        var old = Enumerable.Range(1, 600).Select(i => "line " + i).ToList();
        var now = old.ToList();
        now[499] = "changed 500";      // about 5/6 down
        now.RemoveAt(299);              // line 300 removed: halfway
        now.Insert(100, "new line");    // after line 100: about 1/6 down
        return Compare(old, now);
    }

    private static (Window Window, DiffView View) Compare(IReadOnlyList<string> old, IReadOnlyList<string> now)
    {
        var view = new DiffView("l", DiffView.ReadOnlyDocument(Lines(old)), false, "r", new TextDocument(Lines(now)), true, EditorPalette.Dark,
            new FontFamily("Consolas"), 13, ".txt", TextMateSharp.Grammars.ThemeName.DarkPlus);
        var w = new Window { Content = view, Width = 900, Height = 500 };
        w.Show();
        for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
        return (w, view);
    }

    /// <summary>Where a mark's middle is, as a part of the scrollbar's height.</summary>
    private static double Place((Avalonia.Rect Rect, DiffKind Kind) mark, ScrollBarMarks marks) => mark.Rect.Center.Y / marks.Bounds.Height;

    [AvaloniaFact]
    public void EachChange_IsMarkedOnTheScrollbar_WhereItIsInTheFile()
    {
        var (w, view) = Compare();
        var right = view.ScrollMarks[1];
        var marks = right.Marks();
        Assert.Equal([DiffKind.Inserted, DiffKind.Deleted, DiffKind.Modified], marks.Select(m => m.Kind));
        Assert.InRange(Place(marks[0], right), 0.12, 0.22);
        Assert.InRange(Place(marks[1], right), 0.45, 0.55);
        Assert.InRange(Place(marks[2], right), 0.78, 0.88);
        Assert.All(marks, m => Assert.True(m.Rect.Height >= 2, "a one-line change is still seen"));
        // The left side marks its own lines: the removed line there, the added one as a place.
        var left = view.ScrollMarks[0].Marks();
        Assert.Equal([DiffKind.Inserted, DiffKind.Deleted, DiffKind.Modified], left.Select(m => m.Kind));
        w.Close();
    }

    [AvaloniaFact]
    public void TheMarks_LieOverTheScrollbar_WithoutTakingItsClicks()
    {
        var (w, view) = Compare();
        var marks = view.ScrollMarks[1];
        var bar = view.RightEditor.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        Assert.Same(marks, AdornerLayer.GetAdorner(bar));
        Assert.False(marks.IsHitTestVisible);
        Assert.Equal(bar.Bounds.Height, marks.Bounds.Height, 1);
        w.Close();
    }

    [AvaloniaFact]
    public void WhereEverythingIsChanged_TheThumbIsStillSeen_BesideTheMarks()
    {
        var (w, view) = Compare(Enumerable.Range(1, 600).Select(i => "line " + i).ToList(), Enumerable.Range(1, 600).Select(i => "other " + i).ToList());
        var bar = view.RightEditor.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().First();
        var at = thumb.TranslatePoint(default, bar)!.Value;
        var marks = view.ScrollMarks[1].Marks();
        Assert.Contains(marks, m => m.Rect.Top <= at.Y + 1 && m.Rect.Bottom >= at.Y + thumb.Bounds.Height - 1); // the marks run along the whole thumb
        Assert.All(marks, m =>
        {
            Assert.True(m.Rect.Width >= 3, "the marks are wide enough to be seen");
            Assert.True(m.Rect.Right <= at.X + thumb.Bounds.Width / 2, "more than half of the thumb's width is free");
        });
        w.Close();
    }

    [AvaloniaFact]
    public void InTheWordView_ItsScrollbarHasTheMarks_AndTheHiddenSidesShowNone()
    {
        var (w, view) = Compare();
        view.WordMode = true;
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
        var words = view.ScrollMarks[2];
        Assert.True(words.IsVisible);
        Assert.Equal(3, words.Marks().Count);
        Assert.False(view.ScrollMarks[0].IsVisible);
        Assert.False(view.ScrollMarks[1].IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void AnEdit_MovesTheMarks_AfterTheComparisonIsMadeAgain()
    {
        var (w, view) = Compare();
        var right = view.ScrollMarks[1];
        Assert.Equal(3, right.Marks().Count);
        view.RightEditor.Document.Insert(view.RightEditor.Document.GetLineByNumber(550).Offset, "another new line\n");
        var recompute = view.RecomputeNowAsync();
        for (var until = DateTime.UtcNow.AddSeconds(10); !recompute.IsCompleted && DateTime.UtcNow < until;) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, right.Marks().Count);
        w.Close();
    }
}
