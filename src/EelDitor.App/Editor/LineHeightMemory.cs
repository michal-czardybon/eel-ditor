using System.Reflection;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace EelDitor.App.Editor;

/// <summary>
/// The line heights of a document that leaves the editor, for when it comes back. AvaloniaEdit forgets them when another
/// document is shown: every line counted as one row again, and the scrollbar moved while they were measured anew at each
/// return. They hold as long as nothing they depend on has changed (<see cref="Key"/>). The heights are in AvaloniaEdit's
/// private height tree (reached by reflection; without it nothing is remembered and the lines are measured as before).
/// </summary>
internal sealed class LineHeightMemory
{
    /// <summary>What line heights depend on: the text, the width, the font, and how the document is drawn.</summary>
    internal sealed record Key(object Version, double Width, double RowHeight, double CharWidth, string Font, double FontSize, bool Wrap, object? Drawing);

    /// <summary>Reading more lines than this would take longer than the switch itself.</summary>
    private const int MaxLines = 100_000;

    private static readonly FieldInfo? TreeField = typeof(TextView).GetField("_heightTree", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? GetMethod = TreeField?.FieldType.GetMethod("GetHeight", [typeof(DocumentLine)]);
    private static readonly MethodInfo? SetMethod = TreeField?.FieldType.GetMethod("SetHeight", [typeof(DocumentLine), typeof(double)]);

    private readonly Key _key;
    private readonly List<(int Line, double Height)> _heights; // only those that differ from one row

    /// <summary>Every line had been measured, so there is nothing left to measure.</summary>
    public bool Complete { get; }

    private LineHeightMemory(Key key, List<(int, double)> heights, bool complete) => (_key, _heights, Complete) = (key, heights, complete);

    public static Key KeyOf(TextEditor editor, object? drawing)
    {
        var tv = editor.TextArea.TextView;
        return new Key(editor.Document.Version, Math.Round(WrapWidth.Of(tv), 2), tv.DefaultLineHeight, tv.WideSpaceWidth, editor.FontFamily.ToString(),
            editor.FontSize, editor.WordWrap, drawing);
    }

    /// <summary>The heights in the editor now; <paramref name="before"/> itself when it still says all of them.</summary>
    public static LineHeightMemory? Take(TextEditor editor, object? drawing, bool complete, LineHeightMemory? before)
    {
        var doc = editor.Document;
        if (doc.LineCount > MaxLines || editor.TextArea.TextView.Bounds.Width <= 0) return null;
        var key = KeyOf(editor, drawing);
        if (before is { Complete: true } && before._key == key) return before;
        if (Tree(editor) is not { } tree || GetMethod is null || SetMethod is null) return null;
        var height = GetMethod.CreateDelegate<Func<DocumentLine, double>>(tree);
        var heights = new List<(int, double)>();
        int n = 0;
        foreach (var line in doc.Lines)
        {
            n++;
            double h = height(line);
            if (Math.Abs(h - key.RowHeight) > 0.001) heights.Add((n, h));
        }
        return new LineHeightMemory(key, heights, complete);
    }

    /// <summary>
    /// The same document, drawn the same way; the width is compared after the layout only (<see cref="Holds"/>): until then
    /// the editor has the width it had for the document before (the line numbers can be wider or narrower).
    /// </summary>
    public bool MayHold(TextEditor editor, object? drawing) => KeyOf(editor, drawing) with { Width = _key.Width } == _key;

    public bool Holds(TextEditor editor, object? drawing) => editor.TextArea.TextView.VisualLinesValid && KeyOf(editor, drawing) == _key;

    public void Apply(TextEditor editor) => Set(editor, h => h);

    /// <summary>Back to one row each: the heights turned out to be for another width.</summary>
    public void TakeBack(TextEditor editor)
    {
        Set(editor, _ => editor.TextArea.TextView.DefaultLineHeight);
        editor.TextArea.TextView.Redraw();
    }

    private void Set(TextEditor editor, Func<double, double> height)
    {
        if (Tree(editor) is not { } tree || SetMethod is null) return;
        var set = SetMethod.CreateDelegate<Action<DocumentLine, double>>(tree);
        foreach (var (line, h) in _heights) set(editor.Document.GetLineByNumber(line), height(h));
        editor.TextArea.TextView.InvalidateMeasure();
    }

    private static object? Tree(TextEditor editor) => TreeField?.GetValue(editor.TextArea.TextView);
}
