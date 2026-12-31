using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace EelDitor.App.Editor;

/// <summary>
/// One line of text laid out once and drawn many times. Avalonia's <see cref="FormattedText"/> lays its text out again at
/// each drawing and at each question about its size: kept or not, the line numbers alone took more than the text at each key and
/// each step of scrolling, and the rows of tables most of a frame.
/// </summary>
internal sealed class ShapedLine
{
    private readonly TextLine? _line;

    public ShapedLine(string text, Typeface face, double size, IBrush? brush, CultureInfo culture, TextDecorationCollection? decorations = null)
    {
        var properties = new GenericTextRunProperties(face, size, decorations, brush, cultureInfo: culture);
        _line = TextFormatter.Current.FormatLine(new Source(text, properties), 0, double.PositiveInfinity, new GenericTextParagraphProperties(properties));
    }

    public double Width => _line?.Width ?? 0;
    public double WidthIncludingTrailingWhitespace => _line?.WidthIncludingTrailingWhitespace ?? 0;
    public double Height => _line?.Height ?? 0;
    public double Baseline => _line?.Baseline ?? 0;

    /// <summary>Draws the line with its top left corner at <paramref name="origin"/>.</summary>
    public void Draw(DrawingContext context, Point origin) => _line?.Draw(context, origin);

    private sealed class Source(string text, TextRunProperties properties) : ITextSource
    {
        public TextRun GetTextRun(int index) =>
            index < text.Length ? new TextCharacters(text.AsMemory(index), properties) : new TextEndOfParagraph();
    }
}
