using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// Exact quarter-turn rotation of packed RGB rasters and of geometry measured on them — a pixel
/// permutation, no interpolation. Used to run OCR on a page the layout model says is turned
/// (<see cref="PageGeometry"/>) and to map the result back.
/// </summary>
public static class RasterRotation
{
    /// <summary>
    /// <paramref name="rgb"/> (<paramref name="width"/> × <paramref name="height"/>, 3 bytes per
    /// pixel) turned <paramref name="quarterTurns"/> times clockwise. Returns the input unchanged
    /// for 0 turns.
    /// </summary>
    public static (byte[] Rgb, int Width, int Height) RotateClockwise(byte[] rgb, int width, int height, int quarterTurns)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        int q = ((quarterTurns % 4) + 4) % 4;
        if (q == 0) return (rgb, width, height);
        if (rgb.Length < width * height * 3)
            throw new ArgumentException("Pixel buffer is smaller than width × height × 3.", nameof(rgb));

        int outW = (q & 1) == 0 ? width : height, outH = (q & 1) == 0 ? height : width;
        var output = new byte[outW * outH * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (u, v) = q switch
                {
                    1 => (height - 1 - y, x),
                    2 => (width - 1 - x, height - 1 - y),
                    _ => (y, width - 1 - x),
                };
                int s = (y * width + x) * 3, d = (v * outW + u) * 3;
                output[d] = rgb[s];
                output[d + 1] = rgb[s + 1];
                output[d + 2] = rgb[s + 2];
            }
        }
        return (output, outW, outH);
    }

    /// <summary>
    /// A box measured on a raster that was turned <paramref name="quarterTurns"/> clockwise from
    /// a <paramref name="width"/> × <paramref name="height"/> original, mapped back onto the
    /// original (continuous coordinates, so it stays axis-aligned and exact).
    /// </summary>
    public static BBox UnrotateBox(BBox box, int quarterTurns, float width, float height)
    {
        int q = ((quarterTurns % 4) + 4) % 4;
        float x0 = box.X, y0 = box.Y, x1 = box.X + box.W, y1 = box.Y + box.H;
        // Undo one clockwise turn at a time. The raster being undone is (w, h) after the turn;
        // a clockwise turn sent original (x, y) to (h_orig - y, x), so (u, v) came from
        // (v, h_orig - u), where h_orig is the turned raster's width.
        float w = (q & 1) == 0 ? width : height, h = (q & 1) == 0 ? height : width;
        for (int i = 0; i < q; i++)
        {
            float nx0 = y0, nx1 = y1, ny0 = w - x1, ny1 = w - x0;
            (x0, x1, y0, y1) = (nx0, nx1, ny0, ny1);
            (w, h) = (h, w);
        }
        return new BBox(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// An OCR result recognised on a raster turned <paramref name="quarterTurns"/> clockwise from
    /// the <paramref name="width"/> × <paramref name="height"/> pixmap, mapped back onto that
    /// pixmap. Every char box gains the displayed glyph angle the turn implies — text that needed
    /// q clockwise turns to read upright is displayed at (4 − q)·90° — exactly as a text layer
    /// reports sideways glyphs, so <see cref="OrientationDetector"/> marks its blocks sideways.
    /// Skew and the lines' true heights are dropped: both were measured across the turned
    /// raster's lines, which run vertically on the original, where nothing consumes them.
    /// </summary>
    internal static OcrPage UnrotateOcr(OcrPage page, int quarterTurns, int width, int height)
    {
        int q = ((quarterTurns % 4) + 4) % 4;
        if (q == 0) return page;
        float angle = ((4 - q) % 4) * 90f;
        var lines = new List<OcrLine>(page.Lines.Count);
        foreach (var line in page.Lines)
        {
            List<CharBox>? chars = null;
            if (line.Chars is not null)
            {
                chars = new List<CharBox>(line.Chars.Count);
                foreach (var c in line.Chars)
                {
                    var b = UnrotateBox(new BBox(c.Left, c.Top, c.Right - c.Left, c.Bottom - c.Top), q, width, height);
                    chars.Add(c with
                    {
                        Left = b.X, Top = b.Y, Right = b.X + b.W, Bottom = b.Y + b.H,
                        Angle = (c.Angle + angle) % 360f,
                    });
                }
            }
            lines.Add(line with
            {
                Box = UnrotateBox(line.Box, q, width, height),
                Chars = chars,
                Angle = 0f,
                TrueHeight = 0f,
            });
        }
        return new OcrPage(lines, 0f);
    }
}
