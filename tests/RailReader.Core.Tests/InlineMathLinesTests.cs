using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// A formula box standing alone in a line of prose must take in the words beside it (#268): they are in no
/// block otherwise, so rail skips them and an export drops them.
/// </summary>
public class InlineMathLinesTests
{
    private const float GlyphW = 5, GlyphH = 8;

    private static LayoutBlock Block(float x, float y, float w, float h, BlockRole role, int order = 0)
        => new() { BBox = new BBox(x, y, w, h), Role = role, Confidence = 0.9f, Order = order, ClassId = role == BlockRole.Text ? 22 : 5 };

    /// <summary><paramref name="count"/> glyphs side by side from <paramref name="x"/>.</summary>
    private static IEnumerable<CharBox> Word(float x, float y, int count, float h = GlyphH)
        => Enumerable.Range(0, count).Select(i => new CharBox(0, x + i * GlyphW, y, x + (i + 1) * GlyphW - 1, y + h));

    private static List<CharBox> Glyphs(params IEnumerable<CharBox>[] words)
        => [.. words.SelectMany(w => w).Select((c, i) => c with { Index = i })];

    [Fact]
    public void WordsBesideAFormula_JoinItInATextBlock()
    {
        // "where [formula] and", with a paragraph below.
        var blocks = new List<LayoutBlock>
        {
            Block(80, 100, 60, 10, BlockRole.InlineMath),
            Block(50, 130, 200, 40, BlockRole.Text, order: 1),
        };
        var glyphs = Glyphs(Word(50, 101, 5), Word(81, 101, 11), Word(143, 101, 3), Word(50, 132, 30));

        BlockPostProcessor.PostProcess(blocks, [], 0, 0, 1, 1, glyphs);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(BlockRole.Text, blocks[0].Role);
        Assert.Equal(22, blocks[0].ClassId);
        Assert.Equal(50, blocks[0].BBox.X);
        Assert.Equal(157, blocks[0].BBox.X + blocks[0].BBox.W);
        Assert.Single(blocks[0].Lines);
        Assert.Equal(130, blocks[1].BBox.Y);
    }

    [Fact]
    public void SeveralFormulasInOneLine_BecomeOneBlock()
    {
        var blocks = new List<LayoutBlock>
        {
            Block(50, 60, 200, 20, BlockRole.DisplayMath),
            Block(80, 100, 30, 10, BlockRole.InlineMath, order: 1),
            Block(135, 100, 30, 10, BlockRole.InlineMath, order: 2),
            Block(50, 130, 200, 40, BlockRole.Text, order: 3),
        };
        var glyphs = Glyphs(Word(50, 101, 5), Word(81, 101, 5), Word(115, 101, 3), Word(136, 101, 5));

        InlineMathLines.Apply(blocks, glyphs);

        Assert.Equal([BlockRole.DisplayMath, BlockRole.Text, BlockRole.Text], blocks.Select(b => b.Role));
        Assert.Equal(new BBox(50, 100, 115, 10), blocks[1].BBox);
        Assert.Equal([0, 1, 2], blocks.Select(b => b.Order));
    }

    [Fact]
    public void LineWithATallFraction_StaysOneLine()
    {
        var blocks = new List<LayoutBlock> { Block(80, 90, 60, 30, BlockRole.InlineMath) };
        // "where x = a/b": numerator and denominator stand clear of the line's own glyphs.
        var glyphs = Glyphs(Word(50, 101, 5), Word(81, 101, 5), Word(110, 95, 5, h: 6), Word(110, 109, 5, h: 6));

        BlockPostProcessor.PostProcess(blocks, [], 0, 0, 1, 1, glyphs);

        Assert.Equal(BlockRole.Text, blocks[0].Role);
        Assert.Single(blocks[0].Lines);
    }

    [Fact]
    public void TallFormula_IsNotHeldBackByTheParagraphsAroundIt()
    {
        // The formula's box reaches into the last line of the paragraph above, which is another block's
        // text but not level with the words beside the formula.
        var blocks = new List<LayoutBlock>
        {
            Block(50, 60, 200, 32, BlockRole.Text),
            Block(80, 84, 60, 40, BlockRole.InlineMath, order: 1),
        };
        var glyphs = Glyphs(Word(50, 82, 40), Word(50, 101, 5), Word(81, 101, 11));

        InlineMathLines.Apply(blocks, glyphs);

        Assert.Equal(BlockRole.Text, blocks[1].Role);
        Assert.Equal(50, blocks[1].BBox.X);
    }

    [Fact]
    public void LineThatRunsOnIntoAnotherBlock_IsLeftAlone()
    {
        // The paragraph's box misses the end of its last line. That end is no line of its own.
        var blocks = new List<LayoutBlock>
        {
            Block(50, 60, 130, 50, BlockRole.Text),
            Block(200, 100, 30, 10, BlockRole.InlineMath, order: 1),
        };
        var glyphs = Glyphs(Word(50, 101, 26), Word(181, 101, 3), Word(201, 101, 5));

        InlineMathLines.Apply(blocks, glyphs);

        Assert.Equal(BlockRole.InlineMath, blocks[1].Role);
        Assert.Equal(new BBox(200, 100, 30, 10), blocks[1].BBox);
    }

    [Theory]
    [InlineData(141, 1)]   // the formula's own full stop
    [InlineData(200, 12)]  // the next column
    public void FormulaWithNoWordsOfItsLine_IsLeftAlone(float x, int count)
    {
        var blocks = new List<LayoutBlock> { Block(80, 100, 60, 10, BlockRole.InlineMath) };

        InlineMathLines.Apply(blocks, Glyphs(Word(81, 101, 11), Word(x, 101, count)));

        Assert.Equal(BlockRole.InlineMath, blocks[0].Role);
        Assert.Equal(new BBox(80, 100, 60, 10), blocks[0].BBox);
    }

    [Fact]
    public void FormulaInsideAParagraph_IsLeftAlone()
    {
        var blocks = new List<LayoutBlock>
        {
            Block(50, 90, 200, 40, BlockRole.Text),
            Block(80, 100, 30, 10, BlockRole.InlineMath, order: 1),
        };

        InlineMathLines.Apply(blocks, Glyphs(Word(50, 101, 40)));

        Assert.Equal(BlockRole.InlineMath, blocks[1].Role);
        Assert.Equal(new BBox(50, 90, 200, 40), blocks[0].BBox);
    }
}
