using AvaloniaEdit.Document;

namespace EelDitor.App.Editor;

/// <summary>
/// Limits for long lines. AvaloniaEdit lays out all of a line at once, and Avalonia's text layout takes time by more than
/// the line's length and the number of its pieces: a one-line JSON file of 1.9 MB froze the window for a quarter of a
/// minute when its comparison was shown (user's report), a line of 600 000 letters (no place to break it) for minutes
/// with word wrap, and every key press in a line of a million characters took seconds.
/// <list type="bullet">
/// <item>Only the first <see cref="ShownLength"/> characters of a line are drawn (<see cref="LongLineCut"/>), as in
/// VS Code (<c>editor.stopRenderingLineAfter</c>): such lines are generated, not written by hand.</item>
/// <item>A line longer than <see cref="LineColouringLimit"/> is not coloured (<see cref="SyntaxColouring"/>):
/// colouring cuts a line into a piece per token, and a hundred coloured lines of 18 000 characters froze the window
/// for more than a minute without word wrap (and a comparison never wraps).</item>
/// <item>A text with a line longer than <see cref="ColouringLimit"/> (a line not drawn whole) is not given to the
/// tokenizer at all: it is shown as plain text, as a large file is, unless a syntax is chosen with "Display as". The
/// tokenizer works through the lines on screen, and all lines before them, on the window's thread; VS Code's
/// <c>editor.maxTokenizationLineLength</c> is 20 000.</item>
/// </list>
/// </summary>
internal static class LongLines
{
    public const int ColouringLimit = ShownLength;

    /// <summary>Longer lines are drawn without syntax colours (the rest of the file keeps them).</summary>
    public const int LineColouringLimit = 3000;

    /// <summary>The characters of a line that are drawn; the rest is one mark that says how many more there are.</summary>
    public const int ShownLength = 10_000;

    /// <summary>Whether a line of the text is longer than <see cref="ColouringLimit"/> (the lines' lengths are known: no text is read).</summary>
    public static bool TooLongToColour(TextDocument document)
    {
        if (document.TextLength <= ColouringLimit) return false;
        foreach (var line in document.Lines)
            if (line.Length > ColouringLimit) return true;
        return false;
    }
}
