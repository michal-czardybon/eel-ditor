using EelDitor.Core.Text;

namespace EelDitor.Core.Tests;

public class IndentationTests
{
    [Theory]
    [InlineData("a\n  b\n    c\n  d\n", 2)]
    [InlineData("a\r\n    b\r\n        c\r\n\r\n    d\r\n", 4)]
    [InlineData("a\n   b\n      c\n", 3)]
    [InlineData("/**\n * doc\n * doc\n */\nclass A\n{\n    int x;\n    /**\n     * doc\n     */\n    int y;\n}\n", 4)] // " * " of comments
    [InlineData("a\n\tb\n\t\tc\nd\n  e\n", 2)] // lines with tabs say nothing about spaces
    [InlineData("a\n  b\n    c\n       \n  d\n", 2)] // a line of spaces only neither
    public void TheUnitIsFound(string text, int unit) => Assert.Equal(unit, Indentation.Analyze(text).Unit);

    [Fact]
    public void AFewAlignedLines_AreNoInconsistency()
    {
        string text = string.Concat(Enumerable.Repeat("f(\n    a;\n    b;\n    c;\n    d;\n", 10)) + "call(one,\n     two);\n";
        Assert.Equal(4, Indentation.Analyze(text).Unit);
    }

    [Fact]
    public void DifferentSteps_LeaveTheUnitOpen()
    {
        var found = Indentation.Analyze("a\n  b\nc\n  d\ne\n    f\ng\n    h\ni\n  j\n");
        Assert.Null(found.Unit);
        Assert.Equal([(2, 3), (4, 2)], found.Steps);
    }

    [Fact]
    public void WithoutSpaces_ThereIsNothingToFind()
    {
        var found = Indentation.Analyze("a\n\tb\n\nc");
        Assert.Equal((null, 0, 0), (found.Unit, found.SpaceLines, found.Steps.Count));
    }

    [Theory]
    [InlineData("  ", 2, "\t")]
    [InlineData("    ", 2, "\t\t")]
    [InlineData("     ", 4, "\t ")]
    [InlineData("\t  ", 2, "\t\t")]
    [InlineData("  \t", 2, "\t")]
    [InlineData("    \t", 2, "\t\t")]
    public void ToTabs_EachUnitIsATab(string indent, int unit, string expected) => Assert.Equal(expected, Indentation.ToTabs(indent, unit, 4));

    [Theory]
    [InlineData("\t", "    ")]
    [InlineData("  \t ", "     ")]
    public void ToSpaces_AsWideAsOnTheScreen(string indent, string expected) => Assert.Equal(expected, Indentation.ToSpaces(indent, 4));
}
