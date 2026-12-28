using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;
using SkiaSharp;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>Ink of several strokes, and dots, in the model, on screen and under the pointer (#255).
/// The PDF side is in <see cref="PdfAnnotationForeignLossTests"/>.</summary>
public class FreehandStrokesTests
{
    /// <summary>Two vertical strokes at x = 20 and x = 80, and a dot at (50, 80).</summary>
    private static FreehandAnnotation Ink() => new()
    {
        Color = "#FF0000", Opacity = 1f, StrokeWidth = 6f,
        Points = [new(20, 10), new(20, 60), new(80, 10), new(80, 60), new(50, 80)],
        StrokeLengths = [2, 2, 1],
    };

    [Fact]
    public void StrokesFollowTheLengths()
        => Assert.Equal([(0, 2), (2, 2), (4, 1)], Ink().Strokes());

    [Theory]
    [InlineData(null)]
    [InlineData(new[] { 2, 2 })]
    [InlineData(new[] { 2, 0, 3 })]
    [InlineData(new[] { 6, -1 })]
    [InlineData(new int[0])]
    public void LengthsThatDoNotFitMeanOneStroke(int[]? lengths)
    {
        var ink = Ink();
        ink.StrokeLengths = lengths?.ToList();
        Assert.Equal([(0, 5)], ink.Strokes());
        ink.Points = [];
        Assert.Empty(ink.Strokes());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrokesAreDrawnApartAndDotsAreDrawn(bool preview)
    {
        var ink = Ink();
        using var bmp = Draw(ink, preview);
        Assert.True(Red(bmp, 20, 35) && Red(bmp, 80, 35), "both strokes are drawn");
        Assert.True(Red(bmp, 50, 80), "the dot is drawn");
        Assert.False(Red(bmp, 50, 35), "nothing joins the first stroke's end to the second's start");

        // Same points, other strokes: the cached path must not be reused.
        ink.StrokeLengths = null;
        using var joined = Draw(ink, preview);
        Assert.True(Red(joined, 50, 35));
    }

    private static SKBitmap Draw(FreehandAnnotation ink, bool preview)
    {
        var bmp = new SKBitmap(100, 100);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        if (preview) AnnotationRenderer.DrawPreviewAnnotation(canvas, ink);
        else AnnotationRenderer.DrawAnnotation(canvas, ink, isSelected: false);
        canvas.Flush();
        return bmp;
    }

    private static bool Red(SKBitmap bmp, int x, int y) => bmp.GetPixel(x, y) is { Red: > 200, Green: < 80 };

    [Fact]
    public void HitTestIgnoresTheGapBetweenStrokes()
    {
        var ink = Ink();
        Assert.True(AnnotationGeometry.HitTest(ink, 20, 35));
        Assert.True(AnnotationGeometry.HitTest(ink, 80, 35));
        Assert.True(AnnotationGeometry.HitTest(ink, 50, 80));
        Assert.False(AnnotationGeometry.HitTest(ink, 50, 35));
    }

    [Fact]
    public void ADotHasNoResizeHandlesSoItCanBeDragged()
    {
        var dot = new FreehandAnnotation { Points = [new(50, 50)] };
        Assert.Equal(ResizeHandle.None, AnnotationGeometry.HitTestResizeHandle(dot, 50, 50));
        Assert.NotEqual(ResizeHandle.None, AnnotationGeometry.HitTestResizeHandle(Ink(), 17, 7));
    }

    [Fact]
    public void PastedCopyKeepsItsStrokes()
        => Assert.Equal([2, 2, 1], Assert.IsType<FreehandAnnotation>(Annotation.CloneForPaste(Ink())).StrokeLengths);

    [Fact]
    public void SidecarKeepsStrokesAndOmitsThemWhenNotSpecified()
    {
        var file = AnnotationTestHelpers.OnePage(Ink(), new FreehandAnnotation { Points = [new(1, 1), new(2, 2)] });
        var json = System.Text.Json.JsonSerializer.Serialize(file, RailReaderJsonContext.Default.AnnotationFile);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"stroke_lengths\""));
        var back = System.Text.Json.JsonSerializer.Deserialize(json, RailReaderJsonContext.Default.AnnotationFile)!.Pages[0];
        Assert.Equal([2, 2, 1], ((FreehandAnnotation)back[0]).StrokeLengths);
        Assert.Null(((FreehandAnnotation)back[1]).StrokeLengths);
    }
}
