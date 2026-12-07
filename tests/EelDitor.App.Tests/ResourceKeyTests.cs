using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;

namespace EelDitor.App.Tests;

/// <summary>
/// Every brush the code names is defined in both themes. A misspelt name ("TextDimBrush" for "DimTextBrush") drew the
/// commit in the git reset dialog in black on the dark background.
/// </summary>
public class ResourceKeyTests
{
    private static string SourceDirectory([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src", "EelDitor.App"));

    [AvaloniaFact]
    public void EveryBrushNamedInTheCode_IsDefined_InBothThemes()
    {
        string dir = SourceDirectory();
        var keys = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"([A-Z][A-Za-z]*Brush)\"").Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)))
            .Distinct()
            .ToList();
        Assert.Contains(keys, k => k.Key == "DimTextBrush");
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var missing = keys.Where(k => !Application.Current!.TryGetResource(k.Key, theme, out _)).Select(k => $"{k.File}: {k.Key}");
            Assert.Empty(missing);
        }
    }
}
