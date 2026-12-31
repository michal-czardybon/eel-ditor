using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using EelDitor.Core.Git;

namespace EelDitor.App.Editor;

/// <summary>
/// Blame next to the line numbers: for each line the commit that last changed it (short hash, date, author), drawn
/// at the first row of the line. Lines of one commit share a shade, so blocks stand out; a line not committed yet
/// says so. A click on a line raises <see cref="CommitClicked"/> (the log opens at that commit); the tooltip has the
/// commit's subject.
/// </summary>
public sealed class BlameMargin : AbstractMargin
{
    private const int Characters = 34;
    private IReadOnlyList<BlameLine> _lines = [];
    /// <summary>For each line, whether its block of one commit is shaded (blocks alternate).</summary>
    private bool[] _shaded = [];

    public event Action<BlameLine>? CommitClicked;

    /// <summary>The text an uncommitted line shows.</summary>
    public string UncommittedText { get; init; } = "—";

    public IReadOnlyList<BlameLine> Lines
    {
        get => _lines;
        set
        {
            _lines = value;
            _shaded = new bool[value.Count];
            for (int i = 1; i < value.Count; i++) _shaded[i] = value[i].Hash == value[i - 1].Hash ? _shaded[i - 1] : !_shaded[i - 1];
            InvalidateVisual();
        }
    }

    public IBrush Foreground { get; set; } = Brushes.Gray;
    public IBrush Shade { get; set; } = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128));

    private double FontSize => TextView is { } tv ? Math.Max(8, tv.DefaultLineHeight * 0.62) : 11;

    private Typeface Typeface => new(GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty) ?? FontFamily.Default);

    protected override Size MeasureOverride(Size availableSize)
    {
        var sample = new FormattedText(new string('0', Characters), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, FontSize, Foreground);
        return new Size(sample.Width + 12, 0);
    }

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= Redraw;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += Redraw;
        InvalidateMeasure();
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>The blame of a document line (1-based), or null.</summary>
    public BlameLine? At(int lineNumber) => lineNumber >= 1 && lineNumber <= _lines.Count ? _lines[lineNumber - 1] : null;

    public static string Label(BlameLine line, string uncommitted) => line.Uncommitted ? uncommitted
        : $"{(line.ShortHash.Length > 7 ? line.ShortHash[..7] : line.ShortHash)} {line.Date.LocalDateTime:yyyy-MM-dd} {line.Author}";

    // Laid out once, not at each drawing (see ShapedLine).
    private readonly Dictionary<string, TextLayout> _shaped = [];
    private (Typeface Typeface, double FontSize, IBrush Foreground, double Width) _look;

    public override void Render(DrawingContext context)
    {
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid || _lines.Count == 0) return;
        double width = Bounds.Width;
        var look = (Typeface, FontSize, Foreground, width);
        if (look != _look || _shaped.Count > 1000)
        {
            _shaped.Clear();
            _look = look;
        }
        string? previous = null;
        foreach (var visual in tv.VisualLines)
        {
            int number = visual.FirstDocumentLine.LineNumber;
            if (At(number) is not { } blame) continue;
            double top = visual.VisualTop - tv.VerticalOffset;
            double height = visual.Height;
            if (_shaded[number - 1]) context.FillRectangle(Shade, new Rect(0, top, width, height));
            // The first line in view of a block of one commit carries the label; the others are left blank.
            if (At(number - 1)?.Hash == blame.Hash && previous == blame.Hash) continue;
            previous = blame.Hash;
            string label = Label(blame, UncommittedText);
            if (!_shaped.TryGetValue(label, out var text))
                _shaped[label] = text = new TextLayout(label, look.Typeface, look.FontSize, look.Foreground, textTrimming: TextTrimming.CharacterEllipsis,
                    maxWidth: Math.Max(1, width - 8), maxLines: 1);
            double y = top + Math.Max(0, (tv.DefaultLineHeight - text.Height) / 2);
            text.Draw(context, new Point(4, y));
        }
    }

    private BlameLine? LineAt(Point point)
    {
        if (TextView is not { } tv) return null;
        var visual = tv.GetVisualLineFromVisualTop(point.Y + tv.VerticalOffset);
        return visual is null ? null : At(visual.FirstDocumentLine.LineNumber);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var line = LineAt(e.GetPosition(this));
        ToolTip.SetTip(this, line is null || line.Uncommitted ? null
            : $"{line.ShortHash}  {line.Date.LocalDateTime:yyyy-MM-dd HH:mm}  {line.Author}\n{line.Summary}");
        Cursor = line is { Uncommitted: false } ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && LineAt(e.GetPosition(this)) is { Uncommitted: false } line)
        {
            CommitClicked?.Invoke(line);
            e.Handled = true;
        }
    }
}
