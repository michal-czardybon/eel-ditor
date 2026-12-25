using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace EelDitor.App.Editor;

/// <summary>
/// The match the user is at, in a colour of its own with a frame: the selection's blue beside the pale blue of the other
/// matches did not say which one it was. A layer over the selection (which would cover it) and under the text.
/// </summary>
internal sealed class CurrentMatchMark : Control
{
    /// <summary>A longer selection is not looked at: the user marks text, it is no match to point at.</summary>
    private const int MaxLength = 20_000;

    private readonly TextArea _area;
    private readonly Func<(int Start, int Length)> _selected;
    private readonly Func<TextView, int, IReadOnlyList<(int Start, int End)>, List<Rect>?> _gridRects;
    private Regex? _regex;
    private (ITextSourceVersion? Version, int Start, int Length, Regex Regex, bool IsMatch)? _known;

    /// <param name="selected">The selected match (or the user's selection, which may be one).</param>
    /// <param name="gridRects">Where ranges of a line are in a table drawn as a grid; null for another line.</param>
    public CurrentMatchMark(TextArea area, Func<(int Start, int Length)> selected,
        Func<TextView, int, IReadOnlyList<(int Start, int End)>, List<Rect>?> gridRects)
    {
        (_area, _selected, _gridRects) = (area, selected, gridRects);
        IsHitTestVisible = false;
        ClipToBounds = true;
        var view = area.TextView;
        view.InsertLayer(this, KnownLayer.Selection, LayerInsertionPosition.Above);
        view.ScrollOffsetChanged += Redraw;
        view.VisualLinesChanged += Redraw;
        area.SelectionChanged += Redraw;
    }

    public void Detach()
    {
        var view = _area.TextView;
        view.ScrollOffsetChanged -= Redraw;
        view.VisualLinesChanged -= Redraw;
        _area.SelectionChanged -= Redraw;
        view.Layers.Remove(this);
    }

    public IBrush Fill { get; set; } = Brushes.Orange;

    public IBrush Frame { get; set; } = Brushes.DarkOrange;

    /// <summary>What is searched for; null: nothing is marked.</summary>
    public Regex? Regex
    {
        get => _regex;
        set { _regex = value; InvalidateVisual(); }
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var pen = new Pen(Frame, 1.5);
        foreach (var rect in Rects()) context.DrawRectangle(Fill, pen, rect, 2, 2);
    }

    /// <summary>Where the current match is drawn (one box per line it is on); none when the selection is not a match.</summary>
    internal IReadOnlyList<Rect> Rects()
    {
        var view = _area.TextView;
        if (_regex is null || view.Document is not { } doc || !view.VisualLinesValid || view.VisualLines.Count == 0) return [];
        var (start, length) = _selected();
        int end = start + length;
        if (length == 0 || length > MaxLength || end > doc.TextLength || _area.Selection is RectangleSelection) return [];
        int firstShown = view.VisualLines[0].FirstDocumentLine.LineNumber, lastShown = view.VisualLines[^1].LastDocumentLine.LineNumber;
        var first = doc.GetLineByOffset(start);
        var last = doc.GetLineByOffset(end);
        if (first.LineNumber > lastShown || last.LineNumber < firstShown || !IsMatch(doc, first, last, start, length)) return [];

        var rects = new List<Rect>();
        for (int n = Math.Max(first.LineNumber, firstShown); n <= Math.Min(last.LineNumber, lastShown); n++)
        {
            var line = doc.GetLineByNumber(n);
            int from = Math.Max(start, line.Offset), to = Math.Min(end, line.EndOffset);
            if (to <= from) continue;
            if (_gridRects(view, n, [(from - line.Offset, to - line.Offset)]) is { } cells) rects.AddRange(cells);
            else rects.AddRange(BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = from, Length = to - from }));
        }
        return rects;
    }

    /// <summary>Asked once for a selection: the lines it is on are searched, not the whole text at every frame.</summary>
    private bool IsMatch(TextDocument doc, DocumentLine first, DocumentLine last, int start, int length)
    {
        if (_known is { } k && ReferenceEquals(k.Version, doc.Version) && k.Start == start && k.Length == length && ReferenceEquals(k.Regex, _regex))
            return k.IsMatch;
        bool found;
        try
        {
            string text = doc.GetText(first.Offset, last.EndOffset + last.DelimiterLength - first.Offset);
            var m = _regex!.Match(text, start - first.Offset);
            found = m.Success && m.Index == start - first.Offset && m.Length == length;
        }
        catch (RegexMatchTimeoutException) { found = false; }
        _known = (doc.Version, start, length, _regex!, found);
        return found;
    }
}
