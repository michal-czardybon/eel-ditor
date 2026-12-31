using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>
/// Draws the marks of "Show all characters" — · for spaces, → for tabs, ␍␊ / ␊ / ␍ at line ends — beside the
/// text, outside its layout, instead of AvaloniaEdit's ShowSpaces / ShowTabs / ShowEndOfLine. Those are elements in
/// the line, and they changed it: ␍ ␊ are missing from the editor fonts (Consolas…), so a fallback font with a taller
/// line made line endings taller; a space mark has the width of a space in the normal size, so a heading (drawn larger)
/// got narrower. Drawn here, the marks change no line height, width or wrapping.
/// </summary>
public sealed class WhitespaceMarks : Control
{
    private readonly TextEditor _editor;
    private bool _spaces, _lineEnds;

    public WhitespaceMarks(TextEditor editor)
    {
        _editor = editor;
        var o = editor.Options;
        o.ShowSpaces = o.ShowTabs = o.ShowEndOfLine = false;
        IsHitTestVisible = false;
        ClipToBounds = true;
        var view = editor.TextArea.TextView;
        view.InsertLayer(this, KnownLayer.Text, LayerInsertionPosition.Above);
        view.ScrollOffsetChanged += Redraw;
        view.VisualLinesChanged += Redraw;
    }

    /// <summary>The brush of the marks (the whitespace colour).</summary>
    public IBrush Brush { get; set; } = Brushes.Gray;

    /// <summary>Marks for spaces and tabs.</summary>
    public bool Spaces
    {
        get => _spaces;
        set { if (_spaces != value) { _spaces = value; InvalidateVisual(); } }
    }

    /// <summary>Marks for line endings.</summary>
    public bool LineEnds
    {
        get => _lineEnds;
        set { if (_lineEnds != value) { _lineEnds = value; InvalidateVisual(); } }
    }

    private void Redraw(object? sender, EventArgs e)
    {
        if (_spaces || _lineEnds) InvalidateVisual();
    }

    /// <summary>Marks of spaces and tabs in the last frame (tests).</summary>
    internal int SpacesDrawn { get; private set; }

    private readonly Dictionary<string, ShapedLine> _glyphs = [];
    private (Typeface Face, double Size, IBrush? Brush) _look;

    public override void Render(DrawingContext drawingContext)
    {
        SpacesDrawn = 0;
        var textView = _editor.TextArea.TextView;
        if (!_spaces && !_lineEnds || textView.Document is not { } doc || !textView.VisualLinesValid) return;
        var typeface = new Typeface(_editor.FontFamily);
        double size = _editor.FontSize;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var look = (typeface, size, Brush);
        if (look != _look) { _glyphs.Clear(); _look = look; }
        ShapedLine Glyph(string text) => _glyphs.TryGetValue(text, out var known) ? known : _glyphs[text] = new(text, typeface, size, Brush, culture);
        ShapedLine? dot = null, arrow = null, cellBreak = null;
        double viewTop = textView.ScrollOffset.Y, viewBottom = viewTop + textView.Bounds.Height;

        foreach (var visual in textView.VisualLines)
        {
            if (visual.Elements.Count > 0 && visual.Elements[0] is TableRowElement row)
            {
                var origin = visual.GetVisualPosition(0, VisualYPosition.LineTop) - textView.ScrollOffset;
                double width = textView.WideSpaceWidth, height = textView.DefaultLineHeight;
                foreach (var (column, line, character) in GridMarks(row, _spaces, _lineEnds))
                {
                    double top = origin.Y + line * height;
                    if (top + height < 0 || top > textView.Bounds.Height) continue;
                    var glyph = character switch
                    {
                        ' ' => dot ??= Glyph("·"),
                        '\t' => arrow ??= Glyph("→"),
                        _ => cellBreak ??= Glyph("␊"),
                    };
                    glyph.Draw(drawingContext, new Point(origin.X + column * width + (width - glyph.Width) / 2,
                        top + (height - glyph.Height) / 2));
                }
                continue;
            }
            var first = visual.FirstDocumentLine;

            if (_spaces)
            {
                foreach (var textLine in visual.TextLines)
                {
                    double top = visual.GetTextLineVisualYPosition(textLine, VisualYPosition.LineTop); // from the document's top
                    if (top > viewBottom || top + textLine.Height < viewTop) continue;
                    int startColumn = visual.GetTextLineVisualStartColumn(textLine);
                    int endColumn = startColumn + textLine.Length;
                    for (int column = startColumn; column < endColumn; column++)
                    {
                        int relative = visual.GetRelativeOffset(column);
                        int offset = first.Offset + relative;
                        if (offset >= doc.TextLength) break;
                        char c = doc.GetCharAt(offset);
                        if (c is not (' ' or '\t')) continue;
                        // Only characters shown as text (not hidden markup, padding or widgets).
                        if (ElementAt(visual, relative) is not VisualLineText) continue;
                        var left = visual.GetVisualPosition(column, VisualYPosition.TextTop) - textView.ScrollOffset;
                        var right = visual.GetVisualPosition(column + 1, VisualYPosition.TextTop) - textView.ScrollOffset;
                        var bottom = visual.GetVisualPosition(column, VisualYPosition.TextBottom) - textView.ScrollOffset;
                        double width = Math.Abs(right.Y - left.Y) < 0.5 ? right.X - left.X : textView.WideSpaceWidth;
                        var glyph = c == ' ' ? dot ??= Glyph("·") : arrow ??= Glyph("→");
                        double x = c == ' ' ? left.X + (width - glyph.Width) / 2 : left.X + Math.Max(0, Math.Min(width, textView.WideSpaceWidth * 2) - glyph.Width) / 2;
                        SpacesDrawn++;
                        glyph.Draw(drawingContext, new Point(x, (left.Y + bottom.Y - glyph.Height) / 2));
                    }
                }
            }

            if (_lineEnds)
            {
                var line = visual.LastDocumentLine;
                if (line.DelimiterLength == 0) continue;
                string delimiter = doc.GetText(line.EndOffset, line.DelimiterLength);
                var mark = Glyph(delimiter switch { "\r\n" => "␍␊", "\n" => "␊", _ => "␍" });
                var end = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.TextTop) - textView.ScrollOffset;
                var bottom = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.TextBottom) - textView.ScrollOffset;
                // Centred on the text row, whatever the height of the font the glyphs come from.
                mark.Draw(drawingContext, new Point(end.X + 1, (end.Y + bottom.Y - mark.Height) / 2));
            }
        }
    }

    internal static IEnumerable<(int Column, int Line, char Character)> GridMarks(TableRowElement row, bool spaces, bool lineEnds)
    {
        int cellLine = 0;
        for (int line = 0; line < row.Lines.Count; line++)
        {
            if (row.Lines[line].Cells is not { } parts) continue;
            for (int cell = 0; cell < parts.Count; cell++)
            {
                var (column, styled) = parts[cell];
                if (spaces && (styled.Text.Contains(' ') || styled.Text.Contains('\t')))
                {
                    int x = column;
                    foreach (var rune in styled.Text.EnumerateRunes())
                    {
                        if (rune.Value is ' ' or '\t') yield return (x, line, (char)rune.Value);
                        x += TextWidth.Of(rune);
                    }
                }
                var gridCell = row.Cells[cell];
                if (cellLine < gridCell.Ranges.Count)
                {
                    var (start, length) = gridCell.Ranges[cellLine];
                    int end = start + length;
                    if (end == gridCell.Text.Length) continue;
                    char boundary = gridCell.Text[end];
                    bool skippedSpace = spaces && boundary == ' ' && cellLine + 1 < gridCell.Ranges.Count
                        && gridCell.Ranges[cellLine + 1].Start > end;
                    if (lineEnds && boundary == '\n' || skippedSpace)
                        yield return (column + TextWidth.Of(styled.Text), line, boundary);
                }
            }
            cellLine++;
        }
    }

    private static VisualLineElement? ElementAt(VisualLine visual, int relativeOffset)
    {
        foreach (var e in visual.Elements)
            if (relativeOffset >= e.RelativeTextOffset && relativeOffset < e.RelativeTextOffset + e.DocumentLength) return e;
        return null;
    }
}
