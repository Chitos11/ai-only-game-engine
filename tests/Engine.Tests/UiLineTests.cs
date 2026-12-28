using Engine.Cli;
using System.Drawing;

namespace Engine.Tests;

public sealed class UiLineTests
{
    // Count scalars, with no overhang or tracking, to make each boundary independent of a font.
    [Theory]
    [InlineData("red  blue   ", 5, "red\nblue")]
    [InlineData("aa bb\u00a0cc", 6, "aa\nbb\u00a0cc")]
    [InlineData("aa bb\u202fcc", 6, "aa\nbb\u202fcc")]
    [InlineData("a\u00a0b", 1, "a\u00a0b", 2)]
    [InlineData("あ\u202fい", 2, "あ\u202fい", 1)]
    [InlineData("\u00a0x\u202f", 0, "\u00a0x\u202f", 3)]
    [InlineData("a bbb c", 3, "a\nbbb\nc")]
    [InlineData("가 나다라", 4, "가\n나다라")]
    [InlineData("세종대왕이", 3, "세종대\n왕이")]
    [InlineData("日本語のカナ", 2, "日本\n語の\nカナ")]
    [InlineData("一二三。四", 3, "一二\n三。四")]
    [InlineData("甲乙「丙」丁", 3, "甲乙\n「丙」\n丁")]
    [InlineData("あ（いう）え", 2, "あ\n（い\nう）\nえ")]
    [InlineData("ab,cd!?e", 3, "ab,\nc\nd!?\ne")]
    [InlineData("abcdefgh", 2, "ab\ncd\nef\ngh")]
    [InlineData("a\r\nb\n\nc\n", 4, "a\nb\n\nc\n")]
    [InlineData("😀😃", 1, "😀\n😃")]
    [InlineData("x\u0301y", 1, "x\u0301\ny", 1)]
    [InlineData("👩‍💻x", 1, "👩‍💻\nx", 2)]
    [InlineData("가。", 1, "가。", 1)]
    [InlineData("ab", 0, "a\nb", 1)]
    [InlineData("", 0, "")]
    [InlineData("     ", 0, "")]
    public void ManualLines(string text, int width, string expected, int overflow = 0)
    {
        var measured = TextBreaker.Measure(text, new Size(width, 100), true, 0, 10, _ => 1);
        Assert.Equal(expected, string.Join('\n', measured.Lines));
        Assert.Equal(overflow, measured.OverflowX);
    }

    [Fact]
    public void InvalidUtf16ConsumesAReplacementScalar()
    {
        var measured = TextBreaker.Measure("\ud800A\udc00", new Size(1, 100), true, 0, 10, _ => 1);
        Assert.Equal(["\ufffd", "A", "\ufffd"], measured.Lines);
    }

    [Theory]
    [InlineData(4, 16, 0, 0)]
    [InlineData(3, 16, 1, 0)]
    [InlineData(4, 15, 0, 1)]
    [InlineData(3, 15, 1, 1)]
    public void OverflowIsPerAxis(int width, int height, int dx, int dy)
    {
        var measured = TextBreaker.Measure("AB\nC", new Size(width, height), false, 0, 8, _ => 2);
        Assert.Equal((dx, dy), (measured.OverflowX, measured.OverflowY));
        Assert.Equal(dx + dy == 0, measured.Fits);
    }
}
