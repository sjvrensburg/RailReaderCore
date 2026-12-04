using RailReader.Core.Analysis;
using RailReader.Core.Models;
using RailReader.Core.Ocr.RapidOcr;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;
using SkiaSharp;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// Page geometry from PP-DocLayoutV4 (<c>warp_params</c>): the PaddleX port that turns it into a
/// correction (<see cref="PageRectifier"/>), the quarter-turn seed post-processing gives every
/// block, the worker's layout-first OCR of a turned scan, and straightened block crops.
/// </summary>
public class PageGeometryTests
{
    private static PageGeometry Geo(float roll = 0, float conf = 1, float shear = 0, float kx = 0, float ky = 0)
        => new(roll, conf, shear, kx, ky);

    private static void AssertMapsLike(Homography expected, Homography actual, double w, double h, double tol = 1e-6)
    {
        foreach (var (x, y) in new[] { (0.0, 0.0), (w, 0.0), (w, h), (0.0, h), (w / 3, h / 5) })
        {
            var (ex, ey) = expected.Map(x, y);
            var (ax, ay) = actual.Map(x, y);
            Assert.InRange(ax - ex, -tol, tol);
            Assert.InRange(ay - ey, -tol, tol);
        }
    }

    // --- PageGeometry ---

    [Theory]
    [InlineData(0f, 0, 0f)]
    [InlineData(-90.2f, 3, -0.2f)]
    [InlineData(92.6f, 1, 2.6f)]
    [InlineData(179.9f, 2, -0.1f)]
    [InlineData(-180f, 2, 0f)]
    [InlineData(45f, 0, 45f)]     // round half to even, as Python's round()
    [InlineData(135f, 2, -45f)]
    public void SplitRoll_is_quarter_turns_plus_residual(float roll, int turns, float residual)
    {
        var (q, r) = Geo(roll).SplitRoll();
        Assert.Equal(turns, q);
        Assert.Equal(residual, r, 3);
    }

    [Fact]
    public void ConfidentQuarterTurns_needs_confidence_and_finite_values()
    {
        Assert.Equal(3, Geo(-90, conf: 0.95f).ConfidentQuarterTurns());
        Assert.Null(Geo(-90, conf: 0.5f).ConfidentQuarterTurns());
        Assert.Null(Geo(float.NaN).ConfidentQuarterTurns());
        Assert.Equal(0, Geo(1.5f).ConfidentQuarterTurns());
    }

    // --- PageRectifier (port of PaddleX page_rectify.py) ---

    [Fact]
    public void Identity_below_every_threshold()
    {
        Assert.Null(PageRectifier.BuildHomography(Geo(0.1f, shear: 0.1f, kx: 0.001f), 600, 800));
    }

    [Fact]
    public void Plan_gates_like_PaddleX()
    {
        Assert.Null(PageRectifier.Plan(null, 600, 800));
        Assert.Null(PageRectifier.Plan(Geo(5, conf: 0.5f), 600, 800));          // low confidence
        Assert.Null(PageRectifier.Plan(Geo(1.5f, shear: 1f), 600, 800));        // small, upright
        Assert.Null(PageRectifier.Plan(Geo(float.PositiveInfinity), 600, 800)); // broken prediction

        var bare = PageRectifier.Plan(Geo(90.5f), 600, 800);                    // small, quarter turn
        Assert.NotNull(bare);
        Assert.True(bare!.IsQuarterTurnOnly);
        Assert.Equal(1, bare.QuarterTurns);

        var full = PageRectifier.Plan(Geo(-93f), 600, 800);                     // significant residual
        Assert.NotNull(full?.Homography);
        Assert.Equal(3, full!.QuarterTurns);
        Assert.NotNull(PageRectifier.Plan(Geo(shear: 2.5f), 600, 800)?.Homography);
        Assert.NotNull(PageRectifier.Plan(Geo(kx: 0.2f), 600, 800)?.Homography);

        // Quarter turns only: the fine deformation is never resampled.
        var turnsOnly = PageRectifier.Plan(Geo(-93f), 600, 800, RectificationGate.QuarterTurnsOnly);
        Assert.True(turnsOnly!.IsQuarterTurnOnly);
        Assert.Equal(3, turnsOnly.QuarterTurns);
    }

    [Theory]
    [InlineData(90f, 1)]
    [InlineData(-90f, 3)]
    [InlineData(180f, 2)]
    public void A_pure_quarter_turn_homography_is_the_rigid_quarter_turn(float roll, int turns)
    {
        // PaddleX checks the same thing pixel for pixel: the bare rot90 path and the homography
        // agree, which needs the output unsquash to swap W and H after an odd turn.
        const double W = 600, H = 800;
        var h = PageRectifier.BuildHomography(Geo(roll), W, H);
        Assert.NotNull(h);
        AssertMapsLike(PageRectifier.QuarterTurnMap(turns, W, H), h!.Value, W, H);
    }

    [Fact]
    public void It_undoes_the_deformation_it_describes_on_a_square_page()
    {
        // On a square page the squash is the identity, so the predicted rectification must be the
        // exact inverse of the matching distortion about the page centre.
        const double S = 800;
        var centre = Homography.Translation(S / 2, S / 2);
        var uncentre = Homography.Translation(-S / 2, -S / 2);

        var rotated = centre * Homography.Rotation(5) * uncentre;
        AssertMapsLike(Homography.Identity, PageRectifier.BuildHomography(Geo(-5), S, S)!.Value * rotated, S, S);

        var t = Math.Tan(4 * Math.PI / 180);
        var sheared = centre * new Homography(1, -t, 0, 0, 1, 0, 0, 0, 1) * uncentre;
        AssertMapsLike(Homography.Identity, PageRectifier.BuildHomography(Geo(shear: 4), S, S)!.Value * sheared, S, S);

        var keystoned = centre * new Homography(1, 0, 0, 0, 1, 0, -0.1 / S, 0.05 / S, 1) * uncentre;
        AssertMapsLike(Homography.Identity,
            PageRectifier.BuildHomography(Geo(kx: 0.1f, ky: -0.05f), S, S)!.Value * keystoned, S, S, 1e-4);
    }

    [Fact]
    public void Degenerate_keystone_is_weakened_not_folded()
    {
        // |kx| + |ky| = 2.4 would put the vanishing line on the page; the floor keeps every
        // page point on the positive side.
        var h = PageRectifier.BuildHomography(Geo(kx: 1.2f, ky: 1.2f), 800, 800)!.Value;
        foreach (var (x, y) in new[] { (0.0, 0.0), (800.0, 0.0), (800.0, 800.0), (0.0, 800.0) })
            Assert.True(h.Denominator(x, y) > 0);
    }

    [Fact]
    public void Keystone_degrees_is_the_border_tilt()
    {
        // kx = 0.2 on a 600 x 800 page tilts the top and bottom edges by atan(0.2 * 800 / 1200).
        Assert.Equal(Math.Atan(0.2 * 800 / 1200) * 180 / Math.PI,
            PageRectifier.KeystoneDegrees(Geo(kx: 0.2f), 600, 800), 6);
    }

    [Fact]
    public void Homography_inverse_and_composition()
    {
        var h = Homography.Translation(3, -2) * Homography.Rotation(30) * new Homography(1, 0, 0, 0, 1, 0, 1e-4, 2e-4, 1);
        AssertMapsLike(Homography.Identity, h * h.Inverse(), 500, 500, 1e-9);
        Assert.True(Homography.Identity.IsIdentity());
        Assert.False(h.IsIdentity());
    }

    // --- RasterRotation ---

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Rotating_a_raster_moves_each_pixel_where_UnrotateBox_finds_it(int turns)
    {
        const int W = 5, H = 3;
        var rgb = new byte[W * H * 3];
        for (int i = 0; i < W * H; i++) rgb[i * 3] = (byte)(i + 1);

        var (rot, rw, rh) = RasterRotation.RotateClockwise(rgb, W, H, turns);
        Assert.Equal(turns % 2 == 1 ? (H, W) : (W, H), (rw, rh));

        for (int v = 0; v < rh; v++)
        for (int u = 0; u < rw; u++)
        {
            var back = RasterRotation.UnrotateBox(new BBox(u, v, 1, 1), turns, W, H);
            int x = (int)Math.Round(back.X), y = (int)Math.Round(back.Y);
            Assert.Equal(rgb[(y * W + x) * 3], rot[(v * rw + u) * 3]);
            Assert.Equal(1f, back.W, 4);
            Assert.Equal(1f, back.H, 4);
        }
    }

    [Fact]
    public void Four_turns_is_the_original_raster()
    {
        var rgb = Enumerable.Range(0, 2 * 3 * 3).Select(i => (byte)i).ToArray();
        Assert.Same(rgb, RasterRotation.RotateClockwise(rgb, 2, 3, 4).Rgb);
    }

    [Fact]
    public void Unrotated_ocr_reads_as_sideways_glyphs()
    {
        // Recognised on a 600 x 800 raster turned once clockwise from the 800 x 600 pixmap.
        var page = new OcrPage([new OcrLine(new BBox(10, 20, 100, 12), "ab",
            [new CharBox(0, 10, 20, 15, 32), new CharBox(1, 15, 20, 20, 32)], 0.9f, 0.01f, 11f)], 0.02f);

        var back = RasterRotation.UnrotateOcr(page, 1, 800, 600);

        Assert.Equal(0f, back.SkewAngle);
        var line = Assert.Single(back.Lines);
        // A turned raster's (u, v) came from (v, 600 - u): x = 20..32, y = 490..590.
        Assert.Equal(new BBox(20, 490, 12, 100), line.Box);
        Assert.Equal(0f, line.TrueHeight);
        Assert.All(line.Chars!, c => Assert.Equal(270f, c.Angle));
        // The glyph vote turns it back: 270° displayed needs one clockwise turn.
        Assert.Equal(1, OrientationDetector.DetectFromChars(new BBox(0, 0, 800, 600),
            [.. line.Chars!, .. line.Chars!, .. line.Chars!]));
    }

    [Fact]
    public void A_blocks_turns_after_the_page_correction_are_relative_to_it()
    {
        var turnedPage = new PageCorrection(1, Homography.Identity);
        Assert.Equal(0, turnedPage.TurnsAfter(1));   // turns with its page
        Assert.Equal(3, turnedPage.TurnsAfter(0));   // upright on a turned page
        Assert.Equal(1, new PageCorrection(0, Homography.Identity).TurnsAfter(1)); // sideways table, upright page
        Assert.Equal(2, new PageCorrection(3, Homography.Identity).TurnsAfter(1));
    }

    // --- Seeding block orientation from the page ---

    private static List<LayoutBlock> Blocks() =>
    [
        new() { BBox = new BBox(10, 10, 200, 300), Role = BlockRole.Text },
        new() { BBox = new BBox(250, 10, 200, 300), Role = BlockRole.Figure },
        new() { BBox = new BBox(10, 350, 200, 100), Role = BlockRole.Text, UprightTurns = 3 },
    ];

    [Fact]
    public void A_confident_quarter_turn_seeds_every_block_without_its_own()
    {
        var blocks = Blocks();
        BlockPostProcessor.SeedPageTurns(blocks, Geo(91));
        Assert.Equal([1, 1, 3], blocks.Select(b => b.UprightTurns));
    }

    [Fact]
    public void No_seed_when_upright_unconfident_or_absent()
    {
        foreach (var g in new PageGeometry?[] { null, Geo(1), Geo(90, conf: 0.4f) })
        {
            var blocks = Blocks();
            BlockPostProcessor.SeedPageTurns(blocks, g);
            Assert.Equal([0, 0, 3], blocks.Select(b => b.UprightTurns));
        }
    }

    private static List<CharBox> Glyphs(float angle, int n = 12) =>
        Enumerable.Range(0, n).Select(i => new CharBox(i, 10 + i * 8, 20, 17 + i * 8, 32) with { Angle = angle }).ToList();

    [Fact]
    public void A_text_layer_reading_another_way_vetoes_the_seed()
    {
        // An upright text layer outvotes the model's turn, so the page number and figure (too
        // small, or skipped, for a vote of their own) are not left sideways.
        var blocks = Blocks();
        BlockPostProcessor.SeedPageTurns(blocks, Geo(90), Glyphs(0));
        Assert.Equal([0, 0, 3], blocks.Select(b => b.UprightTurns));
    }

    [Fact]
    public void A_text_layer_agreeing_with_the_model_keeps_the_seed()
    {
        // Sideways glyphs (displayed at 270°, as OCR of a turned scan reports them) agree.
        var blocks = Blocks();
        BlockPostProcessor.SeedPageTurns(blocks, Geo(90), Glyphs(270));
        Assert.Equal([1, 1, 3], blocks.Select(b => b.UprightTurns));
    }

    [Fact]
    public void Glyph_angles_still_decide_a_seeded_block()
    {
        // An upright text layer inside a block wins over the page's predicted turn.
        var blocks = new List<LayoutBlock> { new() { BBox = new BBox(0, 0, 200, 40), Role = BlockRole.Text } };
        var chars = Enumerable.Range(0, 8).Select(i => new CharBox(i, 10 + i * 8, 10, 17 + i * 8, 22)).ToList();
        var pixmap = new byte[400 * 100 * 3];
        Array.Fill(pixmap, (byte)255);

        BlockPostProcessor.PostProcess(blocks, pixmap, 400, 100, 1f, 1f, chars, geometry: Geo(90));

        Assert.Equal(0, blocks[0].UprightTurns);
    }

    // --- The worker: layout first, then OCR turned upright ---

    private sealed class GeometryAnalyzer(PageGeometry geometry) : ILayoutAnalyzer
    {
        public static LayoutModelCapabilities Caps { get; } =
            FakeLayoutAnalyzer.DefaultCapabilities with { ProvidesPageGeometry = true };

        private int _runs;
        public int Runs => Volatile.Read(ref _runs);
        public LayoutModelCapabilities Capabilities => Caps;

        public PageAnalysis RunAnalysis(byte[] rgbBytes, int pxW, int pxH, double pageW, double pageH,
            IReadOnlyList<CharBox>? charBoxes = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _runs);
            return new PageAnalysis
            {
                Blocks = [new LayoutBlock { BBox = new BBox(0, 0, (float)pageW, (float)pageH), Role = BlockRole.Text }],
                PageWidth = pageW, PageHeight = pageH, Geometry = geometry,
            };
        }

        public void Dispose() { }
    }

    private sealed class RecordingOcr : IOcrService
    {
        public (int W, int H)? Seen;
        public OcrPage Recognize(byte[] rgbBytes, int width, int height, OcrMode mode, CancellationToken ct = default)
        {
            Seen = (width, height);
            // One upright line of eight glyphs, in whatever raster it was handed.
            var chars = Enumerable.Range(0, 8).Select(i => new CharBox(i, 40 + i * 20, 40, 58 + i * 20, 70)).ToList();
            return new OcrPage([new OcrLine(new BBox(40, 40, 160, 30), "abcdefgh", chars)]);
        }
        public void Dispose() { }
    }

    private static AnalysisResult Run(PageGeometry geometry, RecordingOcr ocr, out GeometryAnalyzer analyzer)
    {
        var a = analyzer = new GeometryAnalyzer(geometry);
        using var worker = new AnalysisWorker(GeometryAnalyzer.Caps, () => a, new QueuedThreadMarshaller(),
            ocrServiceFactory: () => ocr, ocrMode: OcrMode.Full);
        // 800 x 600 px landscape pixmap of a 400 x 300 pt page, no text layer.
        Assert.True(worker.Submit(new AnalysisRequest("/tmp/turned.pdf", 0, new byte[800 * 600 * 3], 800, 600,
            400d, 300d, null, new AnalysisParams())));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            if (worker.Poll() is { } r) return r;
            Thread.Sleep(10);
        }
        throw new TimeoutException("worker produced no result");
    }

    [Fact]
    public void A_turned_scan_is_recognised_upright_and_read_back_sideways()
    {
        var ocr = new RecordingOcr();
        var result = Run(Geo(90), ocr, out var analyzer);

        Assert.Equal((600, 800), ocr.Seen);             // recognised on the raster turned upright
        Assert.Equal(1, analyzer.Runs);                 // inference ran once, before OCR
        Assert.NotNull(result.Analysis.Geometry);
        var text = result.OcrText!;
        Assert.Equal("abcdefgh\n", text.Text);
        Assert.All(text.CharBoxes, c => Assert.Equal(270f, c.Angle));
        // Upright (u, v) on the 600 x 800 raster came from (v, 600 - u) px = half that in points.
        Assert.Equal(20f, text.CharBoxes[0].Left, 3);
        Assert.Equal(35f, text.CharBoxes[0].Right, 3);
        Assert.Equal(271f, text.CharBoxes[0].Top, 3);
        Assert.Equal(280f, text.CharBoxes[0].Bottom, 3);
        Assert.Equal(1, result.Analysis.Blocks[0].UprightTurns);
        Assert.Equal(0f, result.OcrSkew);
    }

    [Fact]
    public void An_upright_scan_is_recognised_as_is()
    {
        var ocr = new RecordingOcr();
        var result = Run(Geo(0.5f), ocr, out var analyzer);

        Assert.Equal((800, 600), ocr.Seen);
        Assert.Equal(1, analyzer.Runs);
        Assert.All(result.OcrText!.CharBoxes, c => Assert.Equal(0f, c.Angle));
        Assert.Equal(0, result.Analysis.Blocks[0].UprightTurns);
    }

    // --- Straightened block crops ---

    [Fact]
    public void A_quarter_turn_rectification_crops_like_an_upright_turn()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rectify-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var stream = File.Create(path))
            using (var doc = SKDocument.CreatePdf(stream))
            {
                var canvas = doc.BeginPage(612, 792);
                using var red = new SKPaint { Color = SKColors.Red };
                canvas.DrawRect(100, 100, 200, 50, red);
                doc.EndPage();
                doc.Close();
            }
            var pdf = new SkiaPdfService(path);
            var block = new BBox(100, 100, 200, 50);
            var h = PageRectifier.QuarterTurnMap(1, 612, 792);

            using var plain = BlockCropRenderer.RenderBlockAsBitmap(pdf, 0, block, 612, 792, 144, uprightTurns: 1);
            using var rectified = BlockCropRenderer.RenderBlockAsBitmap(pdf, 0, block, 612, 792, 144,
                uprightTurns: 0, pageRectification: h);

            Assert.NotNull(plain);
            Assert.NotNull(rectified);
            Assert.InRange(rectified!.Width - plain!.Width, -2, 2);
            Assert.InRange(rectified.Height - plain.Height, -2, 2);
            Assert.True(rectified.Height > rectified.Width);
            var centre = rectified.GetPixel(rectified.Width / 2, rectified.Height / 2);
            Assert.True(centre.Red > 200 && centre.Green < 60, $"centre {centre}");
        }
        finally { try { File.Delete(path); } catch { } }
    }

    [Fact]
    public void A_tilted_block_comes_out_straight()
    {
        // A red bar drawn at 8°; the matching rectification rotates it back, so the crop's middle
        // row is red almost all the way across while a plain crop's is not.
        string path = Path.Combine(Path.GetTempPath(), $"rectify-tilt-{Guid.NewGuid():N}.pdf");
        try
        {
            const float W = 600, H = 600;
            using (var stream = File.Create(path))
            using (var doc = SKDocument.CreatePdf(stream))
            {
                var canvas = doc.BeginPage(W, H);
                using var red = new SKPaint { Color = SKColors.Red, IsAntialias = true };
                canvas.Save();
                canvas.RotateDegrees(8, W / 2, H / 2);
                canvas.DrawRect(150, 280, 300, 40, red);
                canvas.Restore();
                doc.EndPage();
                doc.Close();
            }
            var pdf = new SkiaPdfService(path);
            var h = PageRectifier.BuildHomography(Geo(-8), W, H)!.Value;
            // The bar's outline: its corners rotated 8° about the page centre.
            var rot = Homography.Translation(W / 2, H / 2) * Homography.Rotation(8) * Homography.Translation(-W / 2, -H / 2);
            PointF P(double x, double y) { var (u, v) = rot.Map(x, y); return new PointF((float)u, (float)v); }
            var quad = new BlockQuad(P(150, 280), P(450, 280), P(450, 320), P(150, 320));
            var box = new BBox(quad.ToArray().Min(p => p.X), quad.ToArray().Min(p => p.Y),
                quad.ToArray().Max(p => p.X) - quad.ToArray().Min(p => p.X),
                quad.ToArray().Max(p => p.Y) - quad.ToArray().Min(p => p.Y));

            using var straight = BlockCropRenderer.RenderBlockAsBitmap(pdf, 0, box, W, H, 144,
                pageRectification: h, quad: quad);
            Assert.NotNull(straight);
            // Padded 5% per side: 330 x 44 pt of an upright bar, at 2 px/pt.
            Assert.InRange(straight!.Width, 650, 670);
            Assert.InRange(straight.Height, 80, 96);
            Assert.True(RedRun(straight) > 0.85, $"red run {RedRun(straight):0.00}");

            // A block that reads a turn away from its (upright, tilted) page is turned after
            // straightening: uprightTurns is relative to the page correction.
            using var turned = BlockCropRenderer.RenderBlockAsBitmap(pdf, 0, box, W, H, 144,
                uprightTurns: 1, pageRectification: h, quad: quad);
            Assert.NotNull(turned);
            Assert.Equal((straight.Height, straight.Width), (turned!.Width, turned.Height));
        }
        finally { try { File.Delete(path); } catch { } }

        static double RedRun(SKBitmap b)
        {
            int y = b.Height / 2, red = 0;
            for (int x = 0; x < b.Width; x++)
            {
                var c = b.GetPixel(x, y);
                if (c.Red > 200 && c.Green < 80) red++;
            }
            return red / (double)b.Width;
        }
    }
}

/// <summary>
/// End to end with the real PP-DocLayoutV4 model and RapidOCR: the sideways-scan fixture,
/// rasterised so it has no text layer, comes back with its text recognised and every block marked
/// to be read one clockwise turn round. Skipped when the model is not installed.
/// </summary>
public class PageGeometryModelTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "rotation", name);

    [V4ModelFact]
    public void A_sideways_scan_is_read_upright()
    {
        var pdf = new SkiaPdfService(Fixture("landscape-scan.pdf"));
        var (pageW, pageH) = pdf.GetPageSize(0);
        // 1600 px: OCR shares the layout pixmap, and 12 pt text needs more than the 800 the
        // analyzer itself uses (it stretches whatever it gets to 800 x 800).
        var (rgb, w, h) = pdf.RenderPagePixmap(0, 1600);
        string model = V4ModelFactAttribute.ModelPath!;

        using var worker = new AnalysisWorker(PPDocLayoutV4Roles.Capabilities,
            () => new PPDocLayoutV4LayoutAnalyzer(model), new QueuedThreadMarshaller(),
            ocrServiceFactory: () => new RapidOcrService(), ocrMode: OcrMode.Full);
        Assert.True(worker.Submit(new AnalysisRequest(Fixture("landscape-scan.pdf"), 0, rgb, w, h, pageW, pageH,
            null, new AnalysisParams())));

        AnalysisResult? result = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (result is null && sw.Elapsed < TimeSpan.FromSeconds(120))
        {
            result = worker.Poll();
            if (result is null) Thread.Sleep(20);
        }
        Assert.NotNull(result);

        Assert.Equal(1, result!.Analysis.Geometry?.ConfidentQuarterTurns());
        var text = result.OcrText?.Text ?? "";
        Assert.Contains("quick brown fox", text, StringComparison.OrdinalIgnoreCase);
        // Recognised upright, the lines come out in reading order. Recognising the sideways
        // raster as is (RapidOCR turns tall crops itself) put the heading last and the final
        // line before the one above it, and reported every glyph upright.
        int mark = text.IndexOf("SCANMARK", StringComparison.Ordinal);
        int fox = text.IndexOf("quick brown fox", StringComparison.OrdinalIgnoreCase);
        int bands = text.IndexOf("horizontal bands", StringComparison.Ordinal);
        int final = text.IndexOf("Final line", StringComparison.Ordinal);
        Assert.True(mark >= 0 && mark < fox && fox < bands && bands < final, text);
        Assert.All(result.OcrText!.CharBoxes, c => Assert.Equal(270f, c.Angle));
        Assert.Contains(result.Analysis.Blocks, b => b.Role == BlockRole.Text);
        Assert.All(result.Analysis.Blocks.Where(b => b.Role == BlockRole.Text), b => Assert.Equal(1, b.UprightTurns));
    }
}

/// <summary>A [Fact] skipped (with a reason) when no PP-DocLayoutV4 model is installed.</summary>
public sealed class V4ModelFactAttribute : FactAttribute
{
    public static string? ModelPath { get; } =
        LayoutModelLocator.FindModelPath(LayoutModelRegistry.PPDocLayoutV4)
        ?? LayoutModelLocator.FindModelPath(LayoutModelRegistry.PPDocLayoutV4Int8);

    public V4ModelFactAttribute()
    {
        if (ModelPath is null)
            Skip = "PP-DocLayoutV4 model not found; run scripts/download-model.sh v4 to enable this test.";
    }
}
