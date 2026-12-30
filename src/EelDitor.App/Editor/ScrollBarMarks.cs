using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using EelDitor.Core.Diff;

namespace EelDitor.App.Editor;

/// <summary>
/// The changed lines of a comparison marked on an editor's vertical scrollbar, as other comparison programs do: where
/// the changes are in the whole file is seen without the Map (which is often not shown, the Git tab being open).
/// Drawn over the scrollbar (an adorner that takes no clicks, so the scrollbar works as before), in the Map's colours,
/// at the place of the track the thumb has when the line is at the top of the view. The marks are a strip along the
/// left edge, as in Visual Studio: over the whole width they hid the thumb where much was changed.
/// </summary>
internal sealed class ScrollBarMarks : Control
{
    private readonly TextEditor _editor;
    private readonly Func<IEnumerable<(int Line, int Count, DiffKind Kind)>> _changes;
    private readonly Func<EditorPalette> _palette;
    private ScrollBar? _bar;

    /// <summary>The smallest mark: a change of one line in a long file is still seen.</summary>
    private const double MinHeight_ = 2;

    /// <summary>The marks' part of the track's width; the rest is left to the thumb.</summary>
    private const double WidthPart = 1.0 / 3;

    private ScrollBarMarks(TextEditor editor, Func<IEnumerable<(int Line, int Count, DiffKind Kind)>> changes, Func<EditorPalette> palette)
    {
        _editor = editor;
        _changes = changes;
        _palette = palette;
        IsHitTestVisible = false;
        ClipToBounds = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
    }

    /// <summary>Marks <paramref name="changes"/> (lines of <paramref name="editor"/>'s document) on its vertical scrollbar.</summary>
    public static ScrollBarMarks Attach(TextEditor editor, Func<IEnumerable<(int Line, int Count, DiffKind Kind)>> changes, Func<EditorPalette> palette)
    {
        var marks = new ScrollBarMarks(editor, changes, palette);
        // The scrollbar exists once the editor's template is applied and laid out.
        editor.LayoutUpdated += marks.FindScrollBar;
        editor.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) marks.IsVisible = editor.IsVisible; };
        editor.TextArea.TextView.DocumentChanged += (_, _) => marks.InvalidateVisual();
        marks.IsVisible = editor.IsVisible;
        return marks;
    }

    private void FindScrollBar(object? sender, EventArgs e)
    {
        if (_bar is not null) return;
        _bar = _editor.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Orientation.Vertical);
        if (_bar is null) return;
        _editor.LayoutUpdated -= FindScrollBar;
        AdornerLayer.SetAdorner(_bar, this);
        // A new extent (lines measured, text changed) or size moves the marks.
        _bar.PropertyChanged += (_, args) =>
        {
            if (args.Property == RangeBase.MaximumProperty || args.Property == ScrollBar.ViewportSizeProperty || args.Property == BoundsProperty)
                InvalidateVisual();
        };
    }

    /// <summary>Draws the marks again (the comparison was computed again, the colours changed).</summary>
    public void Refresh() => InvalidateVisual();

    /// <summary>The marks for the scrollbar's present size: their rectangles (in the scrollbar) and kinds.</summary>
    internal IReadOnlyList<(Rect Rect, DiffKind Kind)> Marks()
    {
        var result = new List<(Rect, DiffKind)>();
        if (_bar is null || _editor.Document is not { } doc || doc.LineCount == 0) return result;
        var textView = _editor.TextArea.TextView;
        // The track: the scrollbar without its arrow buttons.
        var track = _bar.GetVisualDescendants().OfType<Track>().FirstOrDefault();
        var area = track is not null && track.TranslatePoint(default, _bar) is { } at
            ? new Rect(at, track.Bounds.Size)
            : new Rect(_bar.Bounds.Size);
        double extent = Math.Max(_bar.Maximum + _bar.ViewportSize, textView.DocumentHeight);
        if (area.Height <= 0 || area.Width <= 0 || extent <= 0) return result;
        double Y(int line) => area.Top + area.Height * (line >= doc.LineCount ? textView.DocumentHeight : textView.GetVisualTopByDocumentLine(line + 1)) / extent;
        double left = area.Left, width = Math.Max(1, Math.Round(area.Width * WidthPart));
        foreach (var (line, count, kind) in _changes())
        {
            if (line < 0) continue;
            double top = Y(line), bottom = count > 0 ? Y(line + count) : top;
            // A place where lines were removed has no height: a thin line, as in the Map.
            if (bottom - top < MinHeight_) { top -= (MinHeight_ - (bottom - top)) / 2; bottom = top + MinHeight_; }
            result.Add((new Rect(left, top, width, bottom - top), kind));
        }
        return result;
    }

    public override void Render(DrawingContext context)
    {
        var p = _palette();
        IBrush added = Opaque(p.DiffAddedInline), removed = Opaque(p.DiffRemovedInline), changed = Opaque(p.DiffChanged);
        foreach (var (rect, kind) in Marks())
            context.FillRectangle(kind switch { DiffKind.Inserted => added, DiffKind.Deleted => removed, _ => changed }, rect);
    }

    // The palette's diff colours are see-through backgrounds of text; on the narrow scrollbar they must be seen at once.
    private static IBrush Opaque(IBrush brush) =>
        brush is ISolidColorBrush s ? new SolidColorBrush(Color.FromArgb(0xE0, s.Color.R, s.Color.G, s.Color.B)) : brush;
}
