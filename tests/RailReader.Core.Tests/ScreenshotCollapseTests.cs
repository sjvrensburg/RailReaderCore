using RailReader.Core.Models;
using RailReader.Core.Services;
using SkiaSharp;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// The screenshot merge rule (<see cref="ScreenshotCollapse"/>): text-like blocks inside an
/// embedded bitmap, with no text-layer characters under them, become one figure.
/// </summary>
public class ScreenshotCollapseTests
{
    private const float PageW = 612f, PageH = 792f;
    private const int FigureClass = 14;

    // A 300×300 screenshot in the middle of the page (about 19 % of it).
    private static readonly BBox Shot = new(150f, 250f, 300f, 300f);

    private static LayoutBlock Block(float x, float y, float w, float h, BlockRole role = BlockRole.Text,
        int classId = 22, float confidence = 0.8f)
        => new() { BBox = new BBox(x, y, w, h), Role = role, ClassId = classId, Confidence = confidence };

    /// <summary>One char per 6 points along a text line at the given top-left.</summary>
    private static List<CharBox> Line(float x, float y, int count)
        => [.. Enumerable.Range(0, count).Select(i => new CharBox(i, x + i * 6f, y, x + i * 6f + 5f, y + 10f))];

    /// <summary>A heading above the screenshot and a paragraph below it, both with real text.</summary>
    private static (List<LayoutBlock> Blocks, List<CharBox> Chars) PageAround(params LayoutBlock[] inside)
    {
        var chars = Line(72f, 80f, 30);
        chars.AddRange(Line(72f, 600f, 60));
        var blocks = new List<LayoutBlock> { Block(70f, 78f, 200f, 14f, BlockRole.Heading) };
        blocks.AddRange(inside);
        blocks.Add(Block(70f, 598f, 400f, 14f));
        for (int i = 0; i < blocks.Count; i++) blocks[i].Order = i;
        return (blocks, chars);
    }

    private static int Apply(List<LayoutBlock> blocks, List<CharBox> chars, params BBox[] images)
        => ScreenshotCollapse.Apply(blocks, images, chars, PageW, PageH, FigureClass);

    [Fact]
    public void WidgetsInsideAScreenshot_BecomeOneFigureInTheirPlace()
    {
        var (blocks, chars) = PageAround(
            Block(160f, 260f, 120f, 20f),
            Block(160f, 300f, 280f, 120f, BlockRole.Table, confidence: 0.9f),
            Block(160f, 440f, 100f, 20f, BlockRole.Heading));

        Assert.Equal(1, Apply(blocks, chars, Shot));

        Assert.Equal(3, blocks.Count);
        Assert.Equal(BlockRole.Heading, blocks[0].Role);
        var figure = blocks[1];
        Assert.Equal(BlockRole.Figure, figure.Role);
        Assert.Equal(Shot, figure.BBox);
        Assert.Equal(FigureClass, figure.ClassId);
        Assert.Equal(0.9f, figure.Confidence);
        Assert.Equal(BlockRole.Text, blocks[2].Role);
        Assert.Equal([0, 1, 2], blocks.Select(b => b.Order));
    }

    [Fact]
    public void AFigureBlockAmongTheWidgets_IsAbsorbedAndLendsItsClass()
    {
        var (blocks, chars) = PageAround(
            Block(155f, 255f, 290f, 60f, BlockRole.Figure, classId: 3),
            Block(160f, 330f, 120f, 20f),
            Block(160f, 360f, 120f, 20f));

        Assert.Equal(1, Apply(blocks, chars, Shot));
        Assert.Equal(3, blocks.Count);
        Assert.Equal(3, blocks[1].ClassId);
    }

    [Fact]
    public void OneTextBlockInsideABitmap_IsLeftAlone()
    {
        // A table pasted in as a picture: one table, which rail steps through by row.
        var (blocks, chars) = PageAround(Block(155f, 255f, 290f, 290f, BlockRole.Table));

        Assert.Equal(0, Apply(blocks, chars, Shot));
        Assert.Equal(BlockRole.Table, blocks[1].Role);
    }

    [Fact]
    public void ATablePastedAsAPictureWithItsTitle_IsLeftAlone()
    {
        var (blocks, chars) = PageAround(
            Block(160f, 255f, 200f, 14f, BlockRole.Caption),
            Block(155f, 275f, 290f, 270f, BlockRole.Table));

        Assert.Equal(0, Apply(blocks, chars, Shot));
        Assert.Equal(4, blocks.Count);
    }

    [Fact]
    public void AFormTableWithSeveralLabels_IsMerged()
    {
        // A phone's settings screen: the form reads as a table, with labels above and below it.
        var (blocks, chars) = PageAround(
            Block(160f, 255f, 100f, 14f, BlockRole.Heading),
            Block(160f, 275f, 200f, 14f),
            Block(155f, 300f, 290f, 200f, BlockRole.Table),
            Block(160f, 510f, 200f, 14f));

        Assert.Equal(1, Apply(blocks, chars, Shot));
        Assert.Equal(3, blocks.Count);
    }

    [Fact]
    public void ATerminalScreenshot_IsLeftAlone()
    {
        // Terminal output reads as code; rail steps through its lines.
        var (blocks, chars) = PageAround(
            Block(160f, 260f, 280f, 120f, BlockRole.Algorithm),
            Block(160f, 400f, 280f, 120f, BlockRole.Algorithm),
            Block(160f, 530f, 120f, 15f));

        Assert.Equal(0, Apply(blocks, chars, Shot));
        Assert.Equal(5, blocks.Count);
    }

    [Fact]
    public void BlocksWithTextLayerCharacters_AreNotWidgets()
    {
        var (blocks, chars) = PageAround(Block(160f, 260f, 120f, 20f), Block(160f, 300f, 120f, 20f));
        chars.AddRange(Line(162f, 262f, 10));

        // One char-less block left inside: below the two needed.
        Assert.Equal(0, Apply(blocks, chars, Shot));
        Assert.Equal(4, blocks.Count);
    }

    [Fact]
    public void CharactersUnderAnOverhangOutsideTheBitmap_DoNotCount()
    {
        // The model's table runs 6pt past the screenshot's right edge, over text beside it.
        var (blocks, chars) = PageAround(Block(160f, 260f, 120f, 20f), Block(160f, 300f, 296f, 200f, BlockRole.Table),
            Block(160f, 515f, 120f, 20f));
        chars.AddRange(Line(452f, 400f, 3));

        Assert.Equal(1, Apply(blocks, chars, Shot));
        Assert.Equal(3, blocks.Count);
    }

    [Fact]
    public void ABitmapWithTextDrawnOverIt_IsNotAScreenshot()
    {
        var (blocks, chars) = PageAround(Block(160f, 260f, 120f, 20f), Block(160f, 300f, 120f, 20f));
        chars.AddRange(Line(160f, 500f, 30)); // a caption laid over the picture

        Assert.Equal(0, Apply(blocks, chars, Shot));
    }

    [Fact]
    public void ABlockMostlyOutsideTheBitmap_IsNotPartOfIt()
    {
        var (blocks, chars) = PageAround(
            Block(160f, 260f, 120f, 20f),
            Block(160f, 530f, 120f, 60f)); // two thirds below the bitmap

        Assert.Equal(0, Apply(blocks, chars, Shot));
    }

    [Theory]
    [InlineData(0f, 0f, 612f, 792f)]   // a scanned page: the whole page is one bitmap
    [InlineData(200f, 300f, 30f, 30f)] // an icon
    public void PageSizedAndIconSizedBitmaps_AreIgnored(float x, float y, float w, float h)
    {
        var (blocks, chars) = PageAround(Block(205f, 305f, 10f, 8f), Block(205f, 316f, 10f, 8f),
            Block(160f, 260f, 120f, 20f), Block(160f, 300f, 120f, 20f));
        int before = blocks.Count;

        Assert.Equal(0, Apply(blocks, chars, new BBox(x, y, w, h)));
        Assert.Equal(before, blocks.Count);
    }

    [Fact]
    public void APageWithNoTextLayer_IsLeftAlone()
    {
        var (blocks, _) = PageAround(Block(160f, 260f, 120f, 20f), Block(160f, 300f, 120f, 20f));

        Assert.Equal(0, Apply(blocks, []));
    }

    [Fact]
    public void TwoScreenshots_AreMergedSeparately()
    {
        var left = new BBox(40f, 250f, 250f, 300f);
        var right = new BBox(320f, 250f, 250f, 300f);
        var (blocks, chars) = PageAround(
            Block(50f, 260f, 100f, 20f), Block(50f, 300f, 100f, 20f),
            Block(330f, 260f, 100f, 20f), Block(330f, 300f, 100f, 20f));

        Assert.Equal(2, Apply(blocks, chars, left, right));
        Assert.Equal(4, blocks.Count);
        Assert.Equal([left, right], blocks.Where(b => b.Role == BlockRole.Figure).Select(b => b.BBox));
    }

    [Fact]
    public void PostProcess_MergesBeforeSplittingLines()
    {
        var (blocks, chars) = PageAround(Block(160f, 260f, 120f, 20f), Block(160f, 300f, 120f, 20f));
        int imgW = 612, imgH = 792;
        var rgb = Enumerable.Repeat((byte)255, imgW * imgH * 3).ToArray();

        BlockPostProcessor.PostProcess(blocks, rgb, imgW, imgH, 1f, 1f, chars,
            rasterImages: [Shot], figureClassId: FigureClass);

        Assert.Equal(3, blocks.Count);
        Assert.Equal(BlockRole.Figure, blocks[1].Role);
        Assert.Single(blocks[1].Lines); // a figure is one atomic line
    }
}

/// <summary>
/// Raster-image bounds from the PDFium backend, asserted against where the fixture drew the
/// bitmap — under a transform, so an extractor ignoring the object matrix would miss it.
/// </summary>
public class PdfiumRasterImageTests
{
    internal const float PageW = 612f, PageH = 792f;

    /// <summary>A page drawing a 100×50-pixel bitmap scaled to 200×150 points at (100, 300).</summary>
    internal static byte[] ImagePdf()
    {
        using var stream = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(stream))
        {
            using var canvas = doc.BeginPage(PageW, PageH);
            using var bitmap = new SKBitmap(100, 50);
            bitmap.Erase(SKColors.SteelBlue);
            using var paint = new SKPaint { Color = SKColors.Black };
            canvas.DrawText("Some real text above the picture", 72f, 100f, new SKFont(), paint);
            canvas.Save();
            canvas.Translate(100f, 300f);
            canvas.Scale(2f, 3f);
            canvas.DrawBitmap(bitmap, 0f, 0f);
            canvas.Restore();
            doc.EndPage();
            doc.Close();
        }
        return stream.ToArray();
    }

    internal static void AssertNear(BBox expected, BBox actual)
    {
        Assert.InRange(actual.X, expected.X - 0.5f, expected.X + 0.5f);
        Assert.InRange(actual.Y, expected.Y - 0.5f, expected.Y + 0.5f);
        Assert.InRange(actual.W, expected.W - 0.5f, expected.W + 0.5f);
        Assert.InRange(actual.H, expected.H - 0.5f, expected.H + 0.5f);
    }

    internal static BBox Rotated(BBox b, int turns)
    {
        var r = ViewRotationMath.RotateRect(new RectF(b.X, b.Y, b.X + b.W, b.Y + b.H), PageW, PageH, turns);
        return new BBox(Math.Min(r.Left, r.Right), Math.Min(r.Top, r.Bottom),
            Math.Abs(r.Right - r.Left), Math.Abs(r.Bottom - r.Top));
    }

    [Fact]
    public void BitmapBounds_AreWhereTheyWereDrawn()
    {
        var images = new PdfTextService().ExtractRasterImages(ImagePdf(), 0, 0);

        AssertNear(new BBox(100f, 300f, 200f, 150f), Assert.Single(images));
    }

    [Fact]
    public void ViewRotation_MovesTheBoundsIntoTheDisplayedFrame()
    {
        var images = new PdfTextService().ExtractRasterImages(ImagePdf(), 0, 1);

        AssertNear(Rotated(new BBox(100f, 300f, 200f, 150f), 1), Assert.Single(images));
    }

    [Fact]
    public void APageWithoutImages_HasNone()
    {
        using var stream = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(stream))
        {
            doc.BeginPage(PageW, PageH);
            doc.EndPage();
            doc.Close();
        }
        Assert.Empty(new PdfTextService().ExtractRasterImages(stream.ToArray(), 0, 0));
    }
}

/// <summary>The same fixture through the PdfPig backend (run serially, like every test here).</summary>
public class PdfPigRasterImageTests
{
    [Fact]
    public void BitmapBounds_AreWhereTheyWereDrawn()
    {
        var images = new RailReader.Core.PdfPig.PdfTextService()
            .ExtractRasterImages(PdfiumRasterImageTests.ImagePdf(), 0, 0);

        PdfiumRasterImageTests.AssertNear(new BBox(100f, 300f, 200f, 150f), Assert.Single(images));
    }

    [Fact]
    public void ViewRotation_MovesTheBoundsIntoTheDisplayedFrame()
    {
        var images = new RailReader.Core.PdfPig.PdfTextService()
            .ExtractRasterImages(PdfiumRasterImageTests.ImagePdf(), 0, 1);

        PdfiumRasterImageTests.AssertNear(
            PdfiumRasterImageTests.Rotated(new BBox(100f, 300f, 200f, 150f), 1), Assert.Single(images));
    }
}
