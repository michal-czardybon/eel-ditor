using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Media;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>
/// Measures how many columns of the editor's monospace font a character above U+2000 really takes (one or two), for
/// <see cref="TextWidth.Measured"/>: a character the font lacks is drawn by a fallback font, often wider (✔ ✖ ◍ from
/// the emoji font). Tables count it as wide as it is drawn, so it keeps its full size and the columns stay aligned.
/// </summary>
internal static class SymbolWidths
{
    private static ConcurrentDictionary<int, int> _cache = new();
    private static Typeface _face;
    private static double _cell;

    /// <summary>Measures in this font from now on (at start and after a font change).</summary>
    public static void Use(FontFamily font)
    {
        _face = new Typeface(font);
        _cell = Width("M");
        _cache = new ConcurrentDictionary<int, int>();
        TextWidth.Measured = Columns;
        Generation++;
    }

    /// <summary>Grows with each change of the font: widths known from before do not hold.</summary>
    public static int Generation { get; private set; }

    private static double Width(string text) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, 40, null).WidthIncludingTrailingWhitespace;

    /// <summary>
    /// Measures the characters of a text about to be read beside the window's thread, all in one question to that thread:
    /// asked one at a time, each waited for its turn (50 ms for a document with 29 different ones).
    /// </summary>
    public static void Learn(string text)
    {
        if (_cell <= 0 || Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return;
        var cache = _cache;
        var unknown = new HashSet<int>();
        foreach (var rune in text.EnumerateRunes())
            if (rune.Value >= 0x2000 && !cache.ContainsKey(rune.Value) && unknown.Add(rune.Value) && unknown.Count == 200) break; // the window is not held for long
        if (unknown.Count > 0) Avalonia.Threading.Dispatcher.UIThread.Invoke(() => { foreach (int cp in unknown) Columns(cp); });
    }

    private static int? Columns(int codePoint)
    {
        if (_cell <= 0) return null;
        // Fonts are asked on the window's thread only; a file being opened is measured beside it.
        if (!_cache.ContainsKey(codePoint) && Avalonia.Application.Current is not null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            return Avalonia.Threading.Dispatcher.UIThread.Invoke(() => Columns(codePoint));
        return _cache.GetOrAdd(codePoint, cp =>
        {
            try
            {
                // Drawn more than a third wider than a column: two columns (a fallback font's glyph is rarely wider).
                return Width(char.ConvertFromUtf32(cp)) > _cell * 1.35 ? 2 : 1;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return 1; }
        });
    }
}
