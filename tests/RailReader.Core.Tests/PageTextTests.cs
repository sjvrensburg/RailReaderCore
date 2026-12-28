using RailReader.Core.Models;
using Xunit;

namespace RailReader.Core.Tests;

public class PageTextTests
{
    // A block covering the whole synthetic coordinate space used below.
    private static LayoutBlock FullBlock() => new()
    {
        Role = BlockRole.Text,
        BBox = new BBox(0, 0, 10_000, 10_000),
    };

    // Lays characters left-to-right on one row, one CharBox per char (index order).
    private static PageText MakeText(string text)
    {
        var chars = new List<CharBox>(text.Length);
        for (int i = 0; i < text.Length; i++)
            chars.Add(new CharBox(i, i * 10, 100, i * 10 + 8, 116));
        return new PageText(text, chars);
    }

    [Fact]
    public void ExtractBlockText_FewerThanMax_NotTruncated()
    {
        var pt = MakeText("Hello");
        var result = pt.ExtractBlockText(FullBlock(), maxChars: 100, out bool truncated);

        Assert.Equal("Hello", result);
        Assert.False(truncated);
    }

    [Fact]
    public void ExtractBlockText_ExactlyMax_NotTruncated()
    {
        var pt = MakeText(new string('A', 50));
        var result = pt.ExtractBlockText(FullBlock(), maxChars: 50, out bool truncated);

        Assert.Equal(50, result.Length);
        Assert.False(truncated);
    }

    [Fact]
    public void ExtractBlockText_MoreThanMax_TruncatedFlagSet()
    {
        var pt = MakeText(new string('A', 250));
        var result = pt.ExtractBlockText(FullBlock(), maxChars: 200, out bool truncated);

        Assert.Equal(200, result.Length);
        Assert.True(truncated);
    }

    [Fact]
    public void ExtractBlockText_TruncationReportedIndependentlyOfTrim()
    {
        // Leading whitespace would, after trimming, shrink the returned string below
        // maxChars — but the block genuinely contains more text, so truncated must
        // remain true (the previous length-based heuristic got this wrong).
        var pt = MakeText(new string(' ', 5) + new string('A', 300));
        var result = pt.ExtractBlockText(FullBlock(), maxChars: 200, out bool truncated);

        Assert.True(truncated);
        Assert.True(result.Length <= 200);
        Assert.DoesNotContain(" ", result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ExtractBlockText_NonPositiveMaxChars_ReturnsEmpty(int maxChars)
    {
        var pt = MakeText("Hello");
        var result = pt.ExtractBlockText(FullBlock(), maxChars, out bool truncated);

        Assert.Equal("", result);
        Assert.False(truncated);
    }

    [Fact]
    public void ExtractBlockText_NoMatchingChars_ReturnsEmpty()
    {
        var pt = MakeText("Hello");
        var offBlock = new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(100_000, 100_000, 10, 10) };
        var result = pt.ExtractBlockText(offBlock, maxChars: 50, out bool truncated);

        Assert.Equal("", result);
        Assert.False(truncated);
    }

    [Fact]
    public void BlockText_KeepsTheLineBreak_WhenTheTrailingSpaceIsPastTheBox()
    {
        // PDFium 162 keeps a line's trailing space and anchors the line break to it: both lie
        // outside a box drawn round the ink.
        const string text = "of the \r\nBay";
        var boxes = new List<CharBox>();
        for (int i = 0; i < 6; i++) boxes.Add(new CharBox(i, 10 + i * 6, 10, 15 + i * 6, 20));
        for (int i = 6; i < 9; i++) boxes.Add(new CharBox(i, 47, 20, 47, 20));
        for (int i = 9; i < 12; i++) boxes.Add(new CharBox(i, 10 + (i - 9) * 6, 30, 15 + (i - 9) * 6, 40));
        var page = new PageText(text, boxes);
        var block = new LayoutBlock { BBox = new BBox(8, 8, 38, 34) };

        Assert.Equal(text, page.ExtractBlockText(block));
        Assert.Equal(text, Assert.Single(page.ExtractBlockTexts([block])));
        Assert.Equal("of the", page.ExtractBlockText(block, 8, out bool truncated));
        Assert.True(truncated);
    }

    [Fact]
    public void BlockText_SkippedTextOfAnotherColumn_LeavesItsLineBreak()
    {
        // "ab" and "cd" are in the box; "XY" between them is in the next column.
        const string text = "ab\nXY\ncd";
        var boxes = new List<CharBox>
        {
            new(0, 10, 10, 15, 20), new(1, 16, 10, 21, 20), new(2, 90, 20, 90, 20),
            new(3, 80, 10, 85, 20), new(4, 86, 10, 91, 20), new(5, 90, 20, 90, 20),
            new(6, 10, 30, 15, 40), new(7, 16, 30, 21, 40),
        };
        Assert.Equal("ab\ncd", new PageText(text, boxes).ExtractTextInRect(8, 8, 30, 42));
    }
}
