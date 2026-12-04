using System.Runtime.InteropServices;
using RailReader.Core.Models;
using RailReader.Core.Services;
using SkiaSharp;

namespace RailReader.Renderer.Skia;

/// <summary>
/// Renders a layout block region from a PDF page as PNG bytes (or a bitmap).
///
/// Each crop is rendered as a page region (<see cref="PdfRegionRendering.RenderRegionPixmap"/>,
/// issue #228) rather than cut from a whole-page raster, so an equation crop at 300 DPI costs a
/// few hundred pixels of rendering instead of a ~2550 × 3300 px page held under the PDFium gate.
/// Block boxes are in the displayed page's points under <c>viewRotation</c> — the frame layout
/// analysis of a rotated view produces — and the crop is taken from the page rendered the same way.
/// </summary>
public static class BlockCropRenderer
{
    /// <summary>Padding added on each side of a block, as a fraction of its width / height.</summary>
    internal const float PaddingFraction = 0.05f;

    /// <summary>
    /// Above this share of the page area (summed padded crops), <see cref="RenderBlocksAsPng"/>
    /// renders the page once and crops from it instead of rendering each block as a region.
    /// </summary>
    internal const double WholePageAreaFraction = 0.5;

    /// <summary>
    /// Renders the block's box (plus ~5% padding per side) at <paramref name="dpi"/> and returns it
    /// as PNG bytes, or null when the box misses the page or rendering fails.
    /// <paramref name="uprightTurns"/> turns a rotated-text crop upright (see
    /// <see cref="LayoutBlock.UprightTurns"/>).
    /// </summary>
    /// <param name="pageWidth">Unused; kept for compatibility. Boxes are measured against the
    /// backend's own page size under <paramref name="viewRotation"/>, so a caller's size that
    /// disagrees with it can no longer shift a crop.</param>
    /// <param name="pageHeight">Unused; see <paramref name="pageWidth"/>.</param>
    /// <param name="pageRectification">
    /// The page's rectifying homography (<see cref="PageCorrection.Homography"/> from
    /// <see cref="PageRectifier.Plan"/>), or null for a plain crop. When set the crop is the block
    /// rectified — straightened and de-keystoned — and <paramref name="uprightTurns"/> is applied to
    /// the rectified crop, so it must be relative to the page's quarter turn the homography already
    /// includes (<see cref="PageCorrection.TurnsAfter"/>): 0 for a block that turns with its page,
    /// non-zero for one that reads differently (a sideways table on a tilted page). A bare quarter turn
    /// (<see cref="PageCorrection.IsQuarterTurnOnly"/>) is not passed here: post-processing has
    /// already seeded it into every block's <see cref="LayoutBlock.UprightTurns"/>.
    /// </param>
    /// <param name="quad">The block's outline (<see cref="LayoutBlock.Quad"/>), used with
    /// <paramref name="pageRectification"/>; the box's corners when null.</param>
    public static byte[]? RenderBlockAsPng(IPdfService pdf, int pageIndex,
        BBox blockBBox, double pageWidth, double pageHeight, int dpi = 300, int uprightTurns = 0,
        int viewRotation = 0, Homography? pageRectification = null, BlockQuad? quad = null)
    {
        using var bitmap = RenderBlockAsBitmap(pdf, pageIndex, blockBBox, pageWidth, pageHeight, dpi,
            uprightTurns, viewRotation, pageRectification, quad);
        return bitmap is null ? null : EncodePng(bitmap);
    }

    /// <summary>
    /// As <see cref="RenderBlockAsPng"/>, but returns the crop as a bitmap (already turned upright)
    /// for hosts that only display it and would otherwise decode the PNG straight back. The caller
    /// owns the bitmap.
    /// </summary>
    /// <param name="pageWidth">Unused; see <see cref="RenderBlockAsPng"/>.</param>
    /// <param name="pageHeight">Unused; see <see cref="RenderBlockAsPng"/>.</param>
    /// <param name="pageRectification">See <see cref="RenderBlockAsPng"/>.</param>
    /// <param name="quad">See <see cref="RenderBlockAsPng"/>.</param>
    public static SKBitmap? RenderBlockAsBitmap(IPdfService pdf, int pageIndex,
        BBox blockBBox, double pageWidth, double pageHeight, int dpi = 300, int uprightTurns = 0,
        int viewRotation = 0, Homography? pageRectification = null, BlockQuad? quad = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        try
        {
            var (pageW, pageH) = pdf.GetPageSize(pageIndex, viewRotation);
            if (pageRectification is { } h
                && RenderRectified(quad ?? BlockQuad.FromBBox(blockBBox), h, dpi / 72.0, pageW, pageH,
                    region => SourceRegion(pdf.RenderRegionPixmap(pageIndex, region, dpi / 72.0, viewRotation),
                        region, pageW, pageH, dpi / 72.0)) is { } rectified)
                return TurnUpright(rectified, uprightTurns);
            var region = PaddedRegion(blockBBox);
            if (ClampedArea(region, pageW, pageH) <= 0) return null;
            var pixmap = pdf.RenderRegionPixmap(pageIndex, region, dpi / 72.0, viewRotation);
            return ToUprightBitmap(pixmap, uprightTurns);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// PNG crops for every block of one page, in input order; an entry is null where the block's
    /// crop was empty or failed (one failure doesn't cost the other blocks theirs).
    /// <paramref name="uprightTurns"/> optionally gives each block's
    /// <see cref="LayoutBlock.UprightTurns"/> so rotated-text crops (sideways tables) are turned
    /// upright before the VLM sees them. With a backend that renders regions
    /// (<see cref="IPdfRegionRenderService"/>), blocks are rendered as separate regions while they
    /// are a small part of the page — the usual case; when their padded areas add up to more than
    /// half the page, or the backend can only render whole pages, the page is rendered once and
    /// every crop is cut from it.
    /// </summary>
    /// <param name="pageWidth">Unused; see <see cref="RenderBlockAsPng"/>.</param>
    /// <param name="pageHeight">Unused; see <see cref="RenderBlockAsPng"/>.</param>
    /// <param name="pageRectification">
    /// The page's rectifying homography, or null for plain crops; see <see cref="RenderBlockAsPng"/>.
    /// A block whose rectified crop degenerates or fails gets its plain crop instead. With it set,
    /// <paramref name="uprightTurns"/> are relative to the page's quarter turn
    /// (<see cref="PageCorrection.TurnsAfter"/>).
    /// </param>
    /// <param name="quads">Each block's outline (<see cref="LayoutBlock.Quad"/>), in input order, used
    /// with <paramref name="pageRectification"/>; a missing or null entry uses the box's corners.</param>
    public static List<byte[]?> RenderBlocksAsPng(IPdfService pdf, int pageIndex,
        IReadOnlyList<BBox> blockBBoxes, double pageWidth, double pageHeight, int dpi = 300,
        IReadOnlyList<int>? uprightTurns = null, int viewRotation = 0,
        Homography? pageRectification = null, IReadOnlyList<BlockQuad?>? quads = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        var results = new List<byte[]?>(blockBBoxes.Count);
        if (blockBBoxes.Count == 0) return results;

        // The backend's own page size: both paths below measure boxes against it, so they crop the
        // same box identically whichever is taken.
        var (pageW, pageH) = pdf.GetPageSize(pageIndex, viewRotation);
        var regions = blockBBoxes.Select(PaddedRegion).ToList();
        double scale = dpi / 72.0;

        // Without the capability, RenderRegionPixmap would render the whole page for every block.
        bool wholePage = pdf is not IPdfRegionRenderService
            || regions.Sum(r => ClampedArea(r, pageW, pageH)) > WholePageAreaFraction * pageW * pageH;

        (byte[] RgbBytes, int Width, int Height)? page = null;
        if (wholePage)
        {
            try
            {
                page = PdfRegionRendering.RenderPageForCropping(pdf, pageIndex, scale, viewRotation);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                for (int i = 0; i < regions.Count; i++) results.Add(null);
                return results;
            }
        }

        for (int i = 0; i < regions.Count; i++)
        {
            int turns = uprightTurns is not null && i < uprightTurns.Count ? uprightTurns[i] : 0;
            if (ClampedArea(regions[i], pageW, pageH) <= 0)
            {
                results.Add(null);
                continue;
            }
            try
            {
                if (pageRectification is { } h)
                {
                    var quad = quads is not null && i < quads.Count && quads[i] is { } q
                        ? q : BlockQuad.FromBBox(blockBBoxes[i]);
                    SKBitmap? rectified;
                    try
                    {
                        rectified = RenderRectified(quad, h, scale, pageW, pageH, region =>
                            page is { } whole
                                ? SourceRegion(PdfRegionRendering.CropPagePixmap(whole, region, pageW, pageH), region,
                                    pageW, pageH, Math.Min(whole.Width / pageW, whole.Height / pageH))
                                : SourceRegion(pdf.RenderRegionPixmap(pageIndex, region, scale, viewRotation), region,
                                    pageW, pageH, scale));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        rectified = null; // the plain crop below, as for a degenerate outline
                    }
                    if (rectified is not null)
                    {
                        using var upright = TurnUpright(rectified, turns);
                        results.Add(EncodePng(upright));
                        continue;
                    }
                }
                var pixmap = page is { } p
                    ? PdfRegionRendering.CropPagePixmap(p, regions[i], pageW, pageH)
                    : pdf.RenderRegionPixmap(pageIndex, regions[i], scale, viewRotation);
                using var bitmap = ToUprightBitmap(pixmap, turns);
                results.Add(EncodePng(bitmap));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(null);
            }
        }
        return results;
    }

    /// <summary>Largest growth of a block's longer side the rectified crop may show (PaddleX's guard).</summary>
    internal const double MaxRectifiedGrowth = 4.0;

    /// <summary>Upper bound on either side of a rectified crop, in pixels.</summary>
    private const int MaxRectifiedPixels = 12000;

    /// <summary>A rendered page region with the page point its pixel (0, 0) starts at.</summary>
    private readonly record struct Source((byte[] RgbBytes, int Width, int Height) Pixmap,
        double OriginX, double OriginY, double Scale);

    private static Source SourceRegion((byte[] RgbBytes, int Width, int Height) pixmap, BBox region,
        double pageW, double pageH, double scale)
    {
        var (x0, y0, _, _) = PdfRegionRendering.PixelBounds(region, pageW, pageH, scale);
        return new Source(pixmap, x0 / scale, y0 / scale, scale);
    }

    /// <summary>
    /// The block's outline, padded like a plain crop, rectified by the page homography — a port of
    /// PaddleX's <c>rectify_shape_crop</c>. Every block shares the one page matrix, so a block's
    /// geometry is what it would be cut from a whole rectified page; each is then scaled uniformly so
    /// the rectified outline covers as many points as the original did (keystone correction would
    /// otherwise magnify the far side of the page and shrink the near side). Only the source region
    /// the crop needs is rendered. Null when the outline degenerates or crosses the homography's
    /// vanishing line; the caller then takes the plain crop.
    /// </summary>
    private static SKBitmap? RenderRectified(BlockQuad quad, Homography h, double scale, double pageW, double pageH,
        Func<BBox, Source> render)
    {
        var src = Pad(quad.ToArray());
        var dst = new (double X, double Y)[4];
        for (int i = 0; i < 4; i++)
        {
            if (!(h.Denominator(src[i].X, src[i].Y) > 1e-9)) return null;
            dst[i] = h.Map(src[i].X, src[i].Y);
        }

        double areaSrc = Math.Abs(Shoelace(src.Select(p => ((double)p.X, (double)p.Y)).ToArray()));
        double areaDst = Math.Abs(Shoelace(dst));
        if (!(areaSrc > 0) || !(areaDst > 0) || !double.IsFinite(areaDst)) return null;
        double k = Math.Sqrt(areaSrc / areaDst);

        // Sides sorted by length: after a quarter turn width and height trade places, and an
        // axis-by-axis ratio would read a thin block's own aspect as growth.
        double[] inSides = Sorted(Math.Max(src.Max(p => p.X) - src.Min(p => p.X), 1.0),
            Math.Max(src.Max(p => p.Y) - src.Min(p => p.Y), 1.0));
        double[] outSides = Sorted((dst.Max(p => p.X) - dst.Min(p => p.X)) * k,
            (dst.Max(p => p.Y) - dst.Min(p => p.Y)) * k);
        double grow = Math.Max(outSides[0] / inSides[0], outSides[1] / inSides[1]);
        if (grow > MaxRectifiedGrowth) k *= MaxRectifiedGrowth / grow;

        double left = dst.Min(p => p.X) * k, top = dst.Min(p => p.Y) * k;
        int width = (int)Math.Round((dst.Max(p => p.X) * k - left) * scale);
        int height = (int)Math.Round((dst.Max(p => p.Y) * k - top) * scale);
        if (width < 2 || height < 2 || width > MaxRectifiedPixels || height > MaxRectifiedPixels) return null;

        // Page points -> crop pixels.
        var toCrop = Homography.Scale(scale, scale) * Homography.Translation(-left, -top)
            * Homography.Scale(k, k) * h;
        Homography fromCrop;
        try { fromCrop = toCrop.Inverse(); }
        catch (InvalidOperationException) { return null; }

        // The page area the crop shows: its four corners mapped back, plus the outline itself.
        var xs = new List<double>(8);
        var ys = new List<double>(8);
        foreach (var (cx, cy) in new[] { (0.0, 0.0), (width, 0.0), (width, height), (0.0, height) })
        {
            if (!(fromCrop.Denominator(cx, cy) > 1e-12)) return null;
            var (px, py) = fromCrop.Map(cx, cy);
            xs.Add(px);
            ys.Add(py);
        }
        foreach (var p in src) { xs.Add(p.X); ys.Add(p.Y); }
        double rx0 = Math.Max(0, xs.Min() - 1), ry0 = Math.Max(0, ys.Min() - 1);
        double rx1 = Math.Min(pageW, xs.Max() + 1), ry1 = Math.Min(pageH, ys.Max() + 1);
        if (!(rx1 > rx0) || !(ry1 > ry0)) return null;

        var source = render(new BBox((float)rx0, (float)ry0, (float)(rx1 - rx0), (float)(ry1 - ry0)));
        using var sourceBitmap = FromPackedRgb(source.Pixmap.RgbBytes, source.Pixmap.Width, source.Pixmap.Height);
        using var sourceImage = SKImage.FromBitmap(sourceBitmap);

        // Source pixels -> page points -> crop pixels.
        var m = (toCrop * Homography.Translation(source.OriginX, source.OriginY)
            * Homography.Scale(1 / source.Scale, 1 / source.Scale)).Normalized();
        var matrix = new SKMatrix(
            (float)m.M11, (float)m.M12, (float)m.M13,
            (float)m.M21, (float)m.M22, (float)m.M23,
            (float)m.M31, (float)m.M32, (float)m.M33);

        var output = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(SKColors.White);
            canvas.SetMatrix(matrix);
            canvas.DrawImage(sourceImage, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            canvas.Flush();
        }
        return output;

        static double[] Sorted(double a, double b) => a <= b ? [a, b] : [b, a];
    }

    /// <summary>The outline grown about its centre by <see cref="PaddingFraction"/> of its extent per side.</summary>
    private static PointF[] Pad(PointF[] quad)
    {
        float cx = quad.Average(p => p.X), cy = quad.Average(p => p.Y);
        const float grow = 1 + 2 * PaddingFraction;
        return quad.Select(p => new PointF(cx + (p.X - cx) * grow, cy + (p.Y - cy) * grow)).ToArray();
    }

    private static double Shoelace(IReadOnlyList<(double X, double Y)> pts)
    {
        double a = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var (x0, y0) = pts[i];
            var (x1, y1) = pts[(i + 1) % pts.Count];
            a += x0 * y1 - x1 * y0;
        }
        return a / 2;
    }

    /// <summary>The block's box grown by <see cref="PaddingFraction"/> per side, for context.</summary>
    internal static BBox PaddedRegion(BBox b)
    {
        float padX = b.W * PaddingFraction, padY = b.H * PaddingFraction;
        return new BBox(b.X - padX, b.Y - padY, b.W + 2 * padX, b.H + 2 * padY);
    }

    private static double ClampedArea(BBox r, double pageW, double pageH)
    {
        double w = Math.Min(pageW, (double)r.X + r.W) - Math.Max(0, r.X);
        double h = Math.Min(pageH, (double)r.Y + r.H) - Math.Max(0, r.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    private static byte[]? EncodePng(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    /// <summary>Packed RGB as a bitmap, turned <paramref name="uprightTurns"/> quarter-turns clockwise.</summary>
    private static SKBitmap ToUprightBitmap((byte[] RgbBytes, int Width, int Height) pixmap, int uprightTurns)
    {
        var bitmap = FromPackedRgb(pixmap.RgbBytes, pixmap.Width, pixmap.Height);
        // Rotated-text block: turn the crop upright so the VLM (and any exported figure) sees
        // readable text instead of sideways glyphs.
        int q = ViewRotationMath.Normalize(uprightTurns);
        if (q == 0) return bitmap;
        using (bitmap)
            return RotateBitmap(bitmap, q);
    }

    /// <summary><paramref name="bitmap"/> turned <paramref name="uprightTurns"/> quarter-turns clockwise; takes ownership of it.</summary>
    private static SKBitmap TurnUpright(SKBitmap bitmap, int uprightTurns)
    {
        int q = ViewRotationMath.Normalize(uprightTurns);
        if (q == 0) return bitmap;
        using (bitmap)
            return RotateBitmap(bitmap, q);
    }

    private static SKBitmap FromPackedRgb(byte[] rgb, int width, int height)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        int rowBytes = bitmap.RowBytes;
        var row = new byte[rowBytes];
        IntPtr pixels = bitmap.GetPixels();
        for (int y = 0; y < height; y++)
        {
            int src = y * width * 3;
            for (int x = 0, dst = 0; x < width; x++, src += 3, dst += 4)
            {
                row[dst] = rgb[src];
                row[dst + 1] = rgb[src + 1];
                row[dst + 2] = rgb[src + 2];
                row[dst + 3] = 255;
            }
            Marshal.Copy(row, 0, pixels + y * rowBytes, rowBytes);
        }
        bitmap.NotifyPixelsChanged();
        return bitmap;
    }

    private static SKBitmap RotateBitmap(SKBitmap source, int quarterTurnsCw)
    {
        var rotated = (quarterTurnsCw & 1) == 0
            ? new SKBitmap(source.Width, source.Height)
            : new SKBitmap(source.Height, source.Width);
        using var canvas = new SKCanvas(rotated);
        switch (quarterTurnsCw)
        {
            case 1: canvas.Translate(rotated.Width, 0); break;
            case 2: canvas.Translate(rotated.Width, rotated.Height); break;
            case 3: canvas.Translate(0, rotated.Height); break;
        }
        canvas.RotateDegrees(quarterTurnsCw * 90);
        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return rotated;
    }
}
