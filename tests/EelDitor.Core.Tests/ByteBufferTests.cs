using EelDitor.Core.Files;
using EelDitor.Core.Text;
using Xunit;

namespace EelDitor.Core.Tests;

public class ByteBufferTests
{
    private static ByteBuffer Buffer(params byte[] data) => new(data);

    [Fact]
    public void Replace_OverwritesInsertsAndDeletes_AndUndoBringsEveryStepBack()
    {
        var b = Buffer(1, 2, 3, 4);
        b.Replace(1, 1, [9]);        // overwrite
        b.Replace(2, 0, [7, 8]);     // insert
        b.Replace(0, 2, []);         // delete
        Assert.Equal([7, 8, 3, 4], b.ToArray());
        Assert.True(b.IsModified);
        while (b.CanUndo) b.Undo();
        Assert.Equal([1, 2, 3, 4], b.ToArray());
        Assert.False(b.IsModified);
        while (b.CanRedo) b.Redo();
        Assert.Equal([7, 8, 3, 4], b.ToArray());
    }

    [Fact]
    public void TheSecondDigitOfAByte_IsPartOfTheSameUndoStep_UnlessSavedBetween()
    {
        var b = Buffer(0x11, 0x22);
        b.Replace(0, 1, [0xA1]);
        b.Replace(0, 1, [0xAB], merge: true);
        b.Undo();
        Assert.Equal([0x11, 0x22], b.ToArray());
        Assert.False(b.CanUndo);

        b.Replace(0, 1, [0xA1]);
        b.MarkSaved();
        b.Replace(0, 1, [0xAB], merge: true);
        Assert.True(b.IsModified);
        b.Undo();
        Assert.False(b.IsModified);
        Assert.Equal(0xA1, b[0]);
    }

    [Fact]
    public void Reload_IsUndoable_AndNotAModification()
    {
        var b = Buffer(1, 2);
        b.Reload([3, 4, 5]);
        Assert.False(b.IsModified);
        Assert.Equal([3, 4, 5], b.ToArray());
        b.Undo();
        Assert.True(b.IsModified);
        Assert.Equal([1, 2], b.ToArray());
    }

    [Fact]
    public void Find_BothWays_AndTextWithoutCase()
    {
        var b = Buffer("abcABCabc"u8.ToArray());
        Assert.Equal(0, b.Find("abc"u8, 0, forward: true));
        Assert.Equal(6, b.Find("abc"u8, 1, forward: true));
        Assert.Equal(3, b.Find("abc"u8, 1, forward: true, ignoreAsciiCase: true));
        Assert.Equal(6, b.Find("abc"u8, b.Length, forward: false));
        Assert.Equal(0, b.Find("abc"u8, 5, forward: false));
        Assert.Equal(-1, b.Find("abd"u8, 0, forward: true));
        Assert.Equal(-1, b.Find("abc"u8, -1, forward: false));
    }

    [Theory]
    [InlineData("DE AD be ef", new byte[] { 0xDE, 0xAD, 0xBE, 0xEF })]
    [InlineData("DEADBEEF", new byte[] { 0xDE, 0xAD, 0xBE, 0xEF })]
    [InlineData("0x01, 0x2 3", new byte[] { 1, 2, 3 })]
    public void TryParseHex_ReadsTheUsualForms(string text, byte[] expected)
    {
        Assert.True(ByteBuffer.TryParseHex(text, out var bytes));
        Assert.Equal(expected, bytes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("ABC")]
    [InlineData("0x")]
    public void TryParseHex_RefusesOtherText(string text) => Assert.False(ByteBuffer.TryParseHex(text, out _));

    [Fact]
    public void LooksBinary_AgreesWithDecode()
    {
        byte[][] samples =
        [
            [], "plain text"u8.ToArray(), [0x4D, 0x5A, 0, 0, 1, 2, 3], [0xEF, 0xBB, 0xBF, (byte)'a', 0],
            [0xFF, 0xFE, (byte)'a', 0, (byte)'b', 0], System.Text.Encoding.Unicode.GetBytes("no byte order mark here"),
        ];
        foreach (var bytes in samples) Assert.Equal(TextFile.Decode(bytes).LooksBinary, TextFile.LooksBinary(bytes));
    }
}
