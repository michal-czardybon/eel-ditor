using EelDitor.Markdown;

namespace EelDitor.Markdown.Tests;

/// <summary>Emphasis nested inside a word, as pasting or Ctrl+I on part of a styled word writes it.</summary>
public class EmphasisNestingTests
{
    /// <summary>The runs of a line as "[style:text]", the style left out for plain text.</summary>
    private static string Runs(string line)
    {
        var (text, styles) = InlineStyleEdit.Visible(line, InlineStyleEdit.LineParser(line)!);
        var sb = new System.Text.StringBuilder();
        for (int k = 0; k < text.Length;)
        {
            int e = k;
            while (e < text.Length && styles[e] == styles[k]) e++;
            sb.Append('[').Append(styles[k] == MdStyle.None ? "" : styles[k] + ":").Append(text[k..e]).Append(']');
            k = e;
        }
        return sb.ToString();
    }

    [Theory]
    // A lone "*" between two letters does not half close a "**" (CommonMark's rule of 3): it opens the italic.
    // Before, "**ab*x*cd**" showed "abx" in italic and "cd**".
    [InlineData("**ab*x*cd**", "[Bold:ab][Bold, Italic:x][Bold:cd]")]
    [InlineData("***ab**cd**ef***", "[Bold, Italic:ab][Italic:cd][Bold, Italic:ef]")]
    [InlineData("***ab*cd*ef***", "[Bold, Italic:ab][Bold:cd][Bold, Italic:ef]")]
    // Longer runs as before: two bold spans side by side, italic then bold.
    [InlineData("**a****b**", "[Bold:ab]")]
    [InlineData("*a***b**", "[Italic:a][Bold:b]")]
    [InlineData("**a *b* c**", "[Bold:a ][Bold, Italic:b][Bold: c]")]
    public void NestedEmphasis(string line, string runs) => Assert.Equal(runs, Runs(line));
}
