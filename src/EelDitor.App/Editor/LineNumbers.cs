using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace EelDitor.App.Editor;

/// <summary>
/// AvaloniaEdit's line numbers, each laid out once (<see cref="ShapedLine"/>). AvaloniaEdit's margin laid out every number in
/// view twice at every drawing, 7 ms for a full window at each key.
/// </summary>
internal sealed class LineNumbers : LineNumberMargin
{
    /// <summary>More numbers than these are not kept: a long way through a large file.</summary>
    private const int MostKept = 5000;

    private readonly Dictionary<int, ShapedLine> _shaped = [];
    private (Typeface Face, double Size, IBrush? Brush) _look;
    private (int Digits, Typeface Face, double Size, double Width)? _width;

    protected override Type StyleKeyOverride => typeof(LineNumberMargin);

    /// <summary>
    /// Puts this margin in the place of AvaloniaEdit's own, now and whenever the line numbers are turned on. The editor finds and
    /// removes it, and sets its colour, as it does with its own.
    /// </summary>
    public static void Use(TextEditor editor)
    {
        Replace(editor);
        editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextEditor.ShowLineNumbersProperty) Replace(editor);
        };
    }

    private static void Replace(TextEditor editor)
    {
        var margins = editor.TextArea.LeftMargins;
        for (int i = 0; i < margins.Count; i++)
        {
            if (margins[i] is not LineNumberMargin old || old is LineNumbers) continue;
            var mine = new LineNumbers { MinWidthInDigits = old.MinWidthInDigits };
            mine.Bind(TemplatedControl.ForegroundProperty, editor.GetObservable(TextEditor.LineNumbersForegroundProperty));
            margins[i] = mine;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Typeface = new Typeface(GetValue(TextBlock.FontFamilyProperty), GetValue(TextBlock.FontStyleProperty),
            GetValue(TextBlock.FontWeightProperty), GetValue(TextBlock.FontStretchProperty));
        EmSize = GetValue(TextBlock.FontSizeProperty);
        if (_width is not { } known || known.Digits != MaxLineNumberLength || known.Face != Typeface || known.Size != EmSize)
            _width = known = (MaxLineNumberLength, Typeface, EmSize,
                new ShapedLine(new string('9', MaxLineNumberLength), Typeface, EmSize, null, CultureInfo.CurrentCulture).Width);
        return new Size(known.Width, 0);
    }

    public override void Render(DrawingContext drawingContext)
    {
        if (TextView is not { VisualLinesValid: true } view) return;
        var look = (Typeface, EmSize, GetValue(TextBlock.ForegroundProperty));
        if (look != _look || _shaped.Count > MostKept)
        {
            _shaped.Clear();
            _look = look;
        }
        foreach (var line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            if (!_shaped.TryGetValue(number, out var text))
                _shaped[number] = text = new ShapedLine(number.ToString(CultureInfo.CurrentCulture), look.Item1, look.Item2, look.Item3, CultureInfo.CurrentCulture);
            double y = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextTop) - view.VerticalOffset;
            text.Draw(drawingContext, new Point(Bounds.Width - text.Width, y));
        }
    }
}
