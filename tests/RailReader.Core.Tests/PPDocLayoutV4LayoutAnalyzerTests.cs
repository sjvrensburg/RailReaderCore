using RailReader.Core.Analysis;
using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// Model-free tests of <see cref="PPDocLayoutV4LayoutAnalyzer"/>'s pre- and
/// post-processing: synthetic <c>logits</c>/<c>pred_boxes</c>/order tensors built
/// from known pixel-space geometry go through <c>BuildBlocks</c>, which must give
/// back that geometry in page space (undoing the 800×800 stretch), pick classes
/// and scores, snap near-upright quads, and carry the decoded reading order.
/// </summary>
public class PPDocLayoutV4LayoutAnalyzerTests
{
    private const int Classes = 25;
    private const int Text = 22, ParagraphTitle = 17;

    // Portrait pixmap, so the 800×800 stretch is anisotropic; page = 0.75 × pixmap.
    private const int PxW = 600, PxH = 800;
    private const double PageW = 450, PageH = 600;
    private const float MapScale = 0.75f;

    private static PointF[] RotatedRect(float cx, float cy, float halfW, float halfH, float degrees)
    {
        double t = degrees * Math.PI / 180;
        float cos = (float)Math.Cos(t), sin = (float)Math.Sin(t);
        PointF Rot(float x, float y) => new(cx + x * cos - y * sin, cy + x * sin + y * cos);
        return [Rot(-halfW, -halfH), Rot(halfW, -halfH), Rot(halfW, halfH), Rot(-halfW, halfH)];
    }

    /// <summary>Encodes pixmap corners as a pred_boxes row (normalised to the stretched canvas).</summary>
    private static float[] Row(PointF[] px)
    {
        float cx = px.Average(p => p.X) / PxW, cy = px.Average(p => p.Y) / PxH;
        var row = new float[10];
        row[0] = cx; row[1] = cy;
        for (int i = 0; i < 4; i++)
        {
            row[2 + 2 * i] = px[i].X / PxW - cx + 0.5f;
            row[3 + 2 * i] = px[i].Y / PxH - cy + 0.5f;
        }
        return row;
    }

    private sealed class Outputs(int queries)
    {
        public readonly int Queries = queries;
        public readonly float[] Logits = Enumerable.Repeat(-10f, queries * Classes).ToArray();
        public readonly float[] Boxes = new float[queries * 10];
        public readonly float[] Relative = new float[queries * queries];
        public readonly float[] Successor = Enumerable.Repeat(-5f, queries * queries).ToArray();

        public void Set(int q, int classId, float logit, PointF[] corners)
        {
            Logits[q * Classes + classId] = logit;
            Row(corners).CopyTo(Boxes, q * 10);
        }

        /// <summary>Declares that <paramref name="before"/> is read directly before <paramref name="after"/>.</summary>
        public void Precedes(int before, int after)
        {
            Successor[before * Queries + after] = 3f;
            Relative[before * Queries + after] = 3f;
            Relative[after * Queries + before] = -3f;
        }

        public List<LayoutBlock> Build() => PPDocLayoutV4LayoutAnalyzer.BuildBlocks(
            Logits, Boxes, Relative, Successor, Queries, Classes, PxW, PxH, PageW, PageH,
            PPDocLayoutV4Roles.Classes, LayoutDetectionTuning.Default);
    }

    [Fact]
    public void BuildBlocks_KeepsQueriesAboveThreshold_WithArgmaxClassAndSigmoidScore()
    {
        var o = new Outputs(3);
        o.Set(0, Text, 4f, RotatedRect(300, 200, 200, 40, 0));
        o.Set(1, Text, -1f, RotatedRect(300, 400, 200, 40, 0));        // sigmoid 0.27 < 0.4
        o.Logits[1 * Classes + 3] = -0.5f;                              // still below threshold
        o.Set(2, ParagraphTitle, 2f, RotatedRect(300, 600, 200, 20, 0));
        o.Logits[2 * Classes + Text] = 1f;                              // runner-up class

        var blocks = o.Build();

        Assert.Equal(2, blocks.Count);
        var text = Assert.Single(blocks, b => b.ClassId == Text);
        var title = Assert.Single(blocks, b => b.ClassId == ParagraphTitle);
        Assert.Equal(BlockRole.Text, text.Role);
        Assert.Equal(BlockRole.Heading, title.Role);
        Assert.Equal(1f / (1f + MathF.Exp(-4f)), text.Confidence, 5);
        Assert.Equal(1f / (1f + MathF.Exp(-2f)), title.Confidence, 5);
    }

    [Fact]
    public void BuildBlocks_UndoesTheStretch_IntoPageSpace()
    {
        var o = new Outputs(1);
        o.Set(0, Text, 4f, RotatedRect(300, 200, 200, 40, 0));   // pixmap box x 100–500, y 160–240

        var b = Assert.Single(o.Build()).BBox;

        Assert.Equal(100 * MapScale, b.X, 2);
        Assert.Equal(160 * MapScale, b.Y, 2);
        Assert.Equal(400 * MapScale, b.W, 2);
        Assert.Equal(80 * MapScale, b.H, 2);
    }

    [Theory]
    [InlineData(5f)]
    [InlineData(-3f)]
    [InlineData(20f)]
    public void BuildBlocks_KeepsARealTilt_InPageSpace(float degrees)
    {
        var o = new Outputs(1);
        o.Set(0, Text, 4f, RotatedRect(300, 400, 200, 40, degrees));

        var block = Assert.Single(o.Build());

        Assert.NotNull(block.Quad);
        Assert.Equal(degrees, block.Quad!.Value.AngleDegrees, 2);
        Assert.NotEqual(BlockQuad.FromBBox(block.BBox), block.Quad.Value);
        // Corners are the pixmap corners scaled to page space.
        var expected = RotatedRect(300, 400, 200, 40, degrees);
        Assert.Equal(expected[0].X * MapScale, block.Quad.Value.TopLeft.X, 1);
        Assert.Equal(expected[2].Y * MapScale, block.Quad.Value.BottomRight.Y, 1);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.1f)]
    [InlineData(-0.15f)]
    public void BuildBlocks_SnapsNearUprightQuads_ToTheBox(float degrees)
    {
        var o = new Outputs(1);
        o.Set(0, Text, 4f, RotatedRect(300, 400, 200, 40, degrees));

        var block = Assert.Single(o.Build());

        Assert.Equal(BlockQuad.FromBBox(block.BBox), block.Quad);
    }

    [Fact]
    public void BuildBlocks_ClampsGeometryToThePixmap()
    {
        var o = new Outputs(1);
        o.Set(0, Text, 4f, [new(-20, -10), new(650, -10), new(650, 100), new(-20, 100)]);

        var block = Assert.Single(o.Build());

        Assert.Equal(0, block.BBox.X, 3);
        Assert.Equal(0, block.BBox.Y, 3);
        Assert.Equal(PageW, block.BBox.X + block.BBox.W, 2);
        Assert.Equal(BlockQuad.FromBBox(block.BBox), block.Quad);
    }

    [Fact]
    public void BuildBlocks_CarriesTheDecodedReadingOrder()
    {
        // Query index order (0, 1, 2) is not reading order (2 → 0 → 1).
        var o = new Outputs(3);
        o.Set(0, Text, 4f, RotatedRect(300, 300, 200, 40, 0));
        o.Set(1, Text, 4f, RotatedRect(300, 500, 200, 40, 0));
        o.Set(2, ParagraphTitle, 4f, RotatedRect(300, 100, 200, 20, 0));
        o.Precedes(2, 0);
        o.Precedes(0, 1);
        o.Relative[2 * 3 + 1] = 3f;
        o.Relative[1 * 3 + 2] = -3f;

        var byY = o.Build().OrderBy(b => b.BBox.Y).ToList();

        Assert.Equal(new[] { 0, 1, 2 }, byY.Select(b => b.Order));
    }

    [Fact]
    public void BuildBlocks_NoQueryAboveThreshold_GivesNoBlocks()
    {
        Assert.Empty(new Outputs(4).Build());
    }

    [Fact]
    public void DecodeCorners_AppliesTheHalfOffset()
    {
        // Centre (0.5, 0.25); offsets of exactly 0.5 put every corner on the centre.
        float[] row = [0.5f, 0.25f, 0.4f, 0.5f, 0.6f, 0.5f, 0.6f, 0.6f, 0.4f, 0.6f];
        Span<float> xs = stackalloc float[4], ys = stackalloc float[4];

        PPDocLayoutV4LayoutAnalyzer.DecodeCorners(row, 1000, 2000, xs, ys);

        Assert.Equal(new[] { 400f, 600f, 600f, 400f }, xs.ToArray().Select(v => MathF.Round(v, 3)));
        Assert.Equal(new[] { 500f, 500f, 700f, 700f }, ys.ToArray().Select(v => MathF.Round(v, 3)));
    }

    [Fact]
    public void Preprocess_StretchesToTheModelInput_InUnitRange()
    {
        int w = 300, h = 500;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)51);
        float[]? buffer = null;

        var chw = PPDocLayoutV4LayoutAnalyzer.PreprocessImage(rgb, w, h, ref buffer);

        Assert.Equal(3 * 800 * 800, chw.Length);
        Assert.All(chw, v => Assert.Equal(51f / 255f, v));
    }

    [Fact]
    public void Preprocess_ReusesTheBuffer_AndBlanksADegenerateSource()
    {
        float[]? buffer = null;
        var first = PPDocLayoutV4LayoutAnalyzer.PreprocessImage(Enumerable.Repeat((byte)255, 12).ToArray(), 2, 2, ref buffer);
        Assert.Equal(1f, first[0]);

        var second = PPDocLayoutV4LayoutAnalyzer.PreprocessImage([], 0, 0, ref buffer);

        Assert.Same(first, second);
        Assert.All(second, v => Assert.Equal(0f, v));
    }
}
