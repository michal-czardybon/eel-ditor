using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>
/// The branch graph in one row of the repository log: the lanes passing by, the commit's dot and the lines to its
/// parents. Each lane keeps its colour from row to row. The lines reach into the list item's padding above and
/// below, so the rows join into one picture.
/// </summary>
internal sealed class GitGraphCell : Control
{
    public const double LaneWidth = 12;
    private const double Overhang = 3;   // the list item's vertical padding
    private static readonly string[] Colors =
        ["IconBlueBrush", "IconGreenBrush", "IconAmberBrush", "IconVioletBrush", "IconTealBrush", "IconRedBrush"];

    public GitGraphRow? Row { get; init; }

    public GitGraphCell() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    private static double X(int lane) => lane * LaneWidth + LaneWidth / 2 + 2;

    private IBrush Brush(int lane) =>
        this.TryFindResource(Colors[lane % Colors.Length], ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row) return;
        double top = -Overhang, bottom = Bounds.Height + Overhang, middle = Bounds.Height / 2;
        int max = (int)(Bounds.Width / LaneWidth);
        foreach (var (from, to) in row.Top)
            if (from < max && to < max) context.DrawLine(new Pen(Brush(from), 1.6), new Point(X(from), top), new Point(X(to), middle));
        foreach (var (from, to) in row.Bottom)
            if (from < max && to < max) context.DrawLine(new Pen(Brush(to), 1.6), new Point(X(from), middle), new Point(X(to), bottom));
        if (row.Node < max)
        {
            double radius = row.Merge ? 4.5 : 3.5;
            context.DrawEllipse(Brush(row.Node), null, new Point(X(row.Node), middle), radius, radius);
        }
    }
}
