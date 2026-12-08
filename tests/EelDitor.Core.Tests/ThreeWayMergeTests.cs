using EelDitor.Core.Diff;
using EelDitor.Core.Git;
using Xunit;

namespace EelDitor.Core.Tests;

public class ThreeWayMergeTests
{
    private static MergeResult Merge(string b, string mine, string theirs) => ThreeWayMerge.Merge(b, mine, theirs, "mine", "disk");

    private const string Base = "one\ntwo\nthree\nfour\nfive\n";

    [Fact]
    public void ChangesInDifferentPlaces_AreBothTaken()
    {
        var r = Merge(Base, "ONE\ntwo\nthree\nfour\nfive\n", "one\ntwo\nthree\nfour\nFIVE\nsix\n");
        Assert.Equal(0, r.Conflicts);
        Assert.Equal("ONE\ntwo\nthree\nfour\nFIVE\nsix\n", r.Text);
    }

    [Theory]
    [InlineData("one\ntwo\nmine\nthree\nfour\nfive\n", Base, "one\ntwo\nmine\nthree\nfour\nfive\n")]   // I added a line
    [InlineData(Base, "one\nthree\nfour\nfive\n", "one\nthree\nfour\nfive\n")]                        // they deleted one
    [InlineData("one\n2\nthree\nfour\nfive\n", "one\n2\nthree\nfour\nfive\n", "one\n2\nthree\nfour\nfive\n")] // the same change
    public void OneSidedAndEqualChanges_NeedNoConflict(string mine, string theirs, string expected)
    {
        var r = Merge(Base, mine, theirs);
        Assert.Equal(0, r.Conflicts);
        Assert.Equal(expected, r.Text);
    }

    [Fact]
    public void TheSamePlaceChangedDifferently_IsAConflict_TheRestIsMerged()
    {
        var r = Merge(Base, "one\nMINE\nthree\nfour\nfive\n", "one\nDISK\nthree\nfour\nFIVE\n");
        Assert.Equal(1, r.Conflicts);
        Assert.Equal("one\n<<<<<<< mine\nMINE\n=======\nDISK\n>>>>>>> disk\nthree\nfour\nFIVE\n", r.Text);
        Assert.Single(Conflicts.Find(r.Text.Split('\n')));
    }

    [Theory]
    [InlineData("a", "a\nmine", "a\ndisk")]
    [InlineData("a\n", "mine\n", "disk\n")]
    [InlineData("", "mine", "disk")]
    [InlineData("a\nb\n", "a\n", "a\nB\n")]
    public void ConflictsAtTheEnd_KeepTheMarkersOnLinesOfTheirOwn(string b, string mine, string theirs)
    {
        var r = Merge(b, mine, theirs);
        Assert.Equal(1, r.Conflicts);
        Assert.Single(Conflicts.Find(r.Text.Replace("\r", "").Split('\n')));
    }

    [Fact]
    public void ALineAddedAfterALastLineWithoutAnEnding_IsNotGluedToIt()
    {
        var r = Merge("a\nb", "A\nb", "a\nb\nc");
        Assert.Equal(0, r.Conflicts);
        Assert.Equal("A\nb\nc", r.Text);
    }

    [Fact]
    public void LineEndings_AreKept_AndAConversionOnDiskIsTaken()
    {
        Assert.Equal("ONE\r\ntwo\r\n", Merge("one\r\ntwo\r\n", "ONE\r\ntwo\r\n", "one\r\ntwo\r\n").Text);
        Assert.Equal("ONE\ntwo\n", Merge("one\r\ntwo\r\n", "ONE\r\ntwo\r\n", "one\ntwo\n").Text);
    }
}
