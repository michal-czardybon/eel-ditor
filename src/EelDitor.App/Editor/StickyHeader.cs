using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>
/// The header row of a CSV file kept at the top of the view (as a spreadsheet freezes its first row): once the
/// header has scrolled out of sight, it is drawn over the first lines, so the columns keep their names. A CSV file is
/// one table, so there is one header. It is drawn exactly as the grid draws the header row (and follows the view
/// sideways); a click on it is not passed to the lines under it.
/// </summary>
internal sealed class StickyHeader(MarkdownView view, TableGridGenerator grid) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Caret;

    /// <summary>The height of the header as last drawn; 0 when it is not drawn (the header is in view).</summary>
    public double Height { get; private set; }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        Height = 0;
        if (!view.IsCsv || view.Csv is null || !view.TablesAsGrid || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
        if (view.Model.Tables is not [{ HasHeader: true } table]) return;
        var top = textView.VisualLines[0];
        // The header in view (the first line, not scrolled up into): nothing to keep.
        if (top.FirstDocumentLine.LineNumber <= table.FirstLine + 1 && top.VisualTop >= textView.ScrollOffset.Y - 0.5) return;
        // The font of the rows: from a row drawn now.
        if (textView.VisualLines.Select(v => v.Elements.Count > 0 ? v.Elements[0] as TableRowElement : null).FirstOrDefault(e => e is not null)
            is not { TextRunProperties: { } properties }) return;
        var line = view.Document.GetLineByNumber(table.FirstLine + 1);
        var header = grid.Row(table, table.Rows[0], line, currentCell: null);
        double lineHeight = textView.DefaultLineHeight;
        double x0 = top.GetVisualPosition(0, VisualYPosition.LineTop).X - textView.ScrollOffset.X;
        Height = header.Lines.Count * lineHeight;
        drawingContext.FillRectangle(view.Palette.Background, new Rect(0, 0, textView.Bounds.Width, Height));
        var run = new TableRowRun(properties, textView.WideSpaceWidth, lineHeight, header.Lines, MdLineKind.TableHeader, view.Palette,
            header.Layout.Widths, flagged: header.Flagged);
        run.Draw(drawingContext, new Point(x0, 0));
    }
}
