using Path = Avalonia.Controls.Shapes.Path;

namespace EelDitor.App.Views;

/// <summary>
/// The small drawn signs of the chrome's buttons (close, back, forward, up, down, fold), all in a 12×12 box (Styles.axaml).
/// Not characters: ← → ✕ come from different fonts, each with its own size and height on the line.
/// </summary>
internal static class Glyph
{
    public static Path Of(string key)
    {
        var path = new Path { Classes = { "glyph" } };
        path.Res(Path.DataProperty, key);
        return path;
    }
}
