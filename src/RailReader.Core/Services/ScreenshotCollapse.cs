using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// Keeps a screenshot one figure when the layout model has read it as an app's widgets.
///
/// <para>
/// A model trained on documents can parse a screenshot of an app — a phone's settings screen, a
/// dialog — as a small page of its own: the form becomes a table, each label a text block, the
/// keyboard another table. Rail mode then stops on every one of them. PP-DocLayoutV4 does this
/// on phone screenshots (45 stops on the 5 screenshots of a 3-page setup guide, where Heron has
/// none); V3 and Heron do it occasionally (<c>tools/v4-probe/screenshots.py</c>).
/// </para>
/// <para>
/// The PDF says which blocks those are. A screenshot is an embedded bitmap
/// (<see cref="IPdfRasterImageService"/>), and the words in it are pixels, so no text-layer
/// character lies under them. When at least <see cref="MinWidgets"/> text-carrying blocks sit
/// inside one bitmap with no characters under the part of them inside it, they and every other
/// such block inside it become one <see cref="BlockRole.Figure"/> block covering the bitmap.
/// </para>
/// <para>
/// What is left alone, on purpose:
/// <list type="bullet">
/// <item>A bitmap holding one text-carrying block, or one table and one other block — a table
/// pasted in as a picture, alone or with its title or footer, which rail steps through by row.</item>
/// <item>Blocks with characters under them: real text drawn over or beside a picture.</item>
/// <item>A bitmap holding a code block: a terminal or editor screenshot, whose lines rail reads
/// one by one (models class terminal output as code).</item>
/// <item>A bitmap holding more than <see cref="MaxCharsInImage"/> characters: a background
/// picture behind a page's text, not a screenshot.</item>
/// <item>A bitmap covering most of the page (a scan) or a sliver of it, and any page with no
/// text layer at all — without characters the test means nothing.</item>
/// </list>
/// </para>
/// </summary>
internal static class ScreenshotCollapse
{
    /// <summary>Text-carrying blocks inside one bitmap needed before it counts as split.</summary>
    internal const int MinWidgets = 2;

    /// <summary>Share of a block's area that must lie inside the bitmap for it to belong to it.</summary>
    internal const float InsideFraction = 0.7f;

    /// <summary>Bitmaps larger than this share of the page are scans or backgrounds.</summary>
    internal const float MaxImageFraction = 0.85f;

    /// <summary>Bitmaps smaller than this share of the page, or <see cref="MinImageSide"/>, are icons.</summary>
    internal const float MinImageFraction = 0.02f;

    internal const float MinImageSide = 36f;

    /// <summary>More text-layer characters than this inside a bitmap means text drawn over a picture.</summary>
    internal const int MaxCharsInImage = 20;

    /// <summary>
    /// Merges the widget blocks of each screenshot on the page. <paramref name="blocks"/> must be in
    /// reading order; a merged figure takes the place of its first widget, and every block is then
    /// renumbered so <see cref="LayoutBlock.Order"/> equals its index. Returns the number of
    /// bitmaps merged.
    /// </summary>
    /// <param name="figureClassId">The model's class id for a figure, used when none of the merged
    /// blocks was already one (-1 if the model has none).</param>
    internal static int Apply(List<LayoutBlock> blocks, IReadOnlyList<BBox>? images,
        IReadOnlyList<CharBox>? charBoxes, float pageW, float pageH, int figureClassId)
    {
        if (images is not { Count: > 0 } || charBoxes is not { Count: > 0 } || blocks.Count < MinWidgets)
            return 0;

        float pageArea = pageW * pageH;
        int merged = 0;
        // Largest first, so an icon inside a screenshot cannot claim the screenshot's widgets.
        foreach (var image in images.OrderByDescending(r => r.W * r.H))
        {
            float fraction = image.W * image.H / pageArea;
            if (fraction > MaxImageFraction || fraction < MinImageFraction
                || image.W < MinImageSide || image.H < MinImageSide)
                continue;
            if (CountChars(charBoxes, image) > MaxCharsInImage)
                continue;
            if (MergeImage(blocks, image, charBoxes, pageW, pageH, figureClassId))
                merged++;
        }

        if (merged > 0)
            for (int i = 0; i < blocks.Count; i++)
                blocks[i].Order = i;
        return merged;
    }

    private static bool MergeImage(List<LayoutBlock> blocks, BBox image, IReadOnlyList<CharBox> charBoxes,
        float pageW, float pageH, int figureClassId)
    {
        var widgets = new List<int>();
        int textWidgets = 0, tables = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            // Characters are counted only where the block overlaps the bitmap: a model's box can
            // overhang a screenshot's edge onto the page's own text, which says nothing about
            // the part of it that is pixels.
            if (FractionInside(b.BBox, image) < InsideFraction || CountChars(charBoxes, Intersect(b.BBox, image)) > 0)
                continue;
            // Code in a bitmap is a terminal or editor screenshot: its lines are the content, and
            // rail reads them one by one. Every model classes it as code (Algorithm).
            if (b.Role == BlockRole.Algorithm) return false;
            widgets.Add(i);
            if (CarriesText(b.Role)) textWidgets++;
            if (b.Role == BlockRole.Table) tables++;
        }
        if (textWidgets < MinWidgets) return false;
        // One table and one other block is a table pasted in as a picture with its title or
        // footer ("Table 1: …", "5572 rows × 2 columns"); rail steps through its rows. A phone
        // screen read as a form has the form table and several labels, or several tables.
        if (tables == 1 && textWidgets == MinWidgets) return false;

        int classId = figureClassId;
        float confidence = 0f;
        foreach (int i in widgets)
        {
            confidence = Math.Max(confidence, blocks[i].Confidence);
            if (classId == figureClassId && blocks[i].Role == BlockRole.Figure)
                classId = blocks[i].ClassId;
        }

        float x0 = Math.Max(0f, image.X), y0 = Math.Max(0f, image.Y);
        float x1 = Math.Min(pageW, image.X + image.W), y1 = Math.Min(pageH, image.Y + image.H);
        var figure = new LayoutBlock
        {
            BBox = new BBox(x0, y0, x1 - x0, y1 - y0),
            Role = BlockRole.Figure,
            ClassId = classId,
            Confidence = confidence,
        };

        int first = widgets[0];
        for (int k = widgets.Count - 1; k >= 0; k--)
            blocks.RemoveAt(widgets[k]);
        blocks.Insert(first, figure);
        return true;
    }

    /// <summary>Roles whose blocks rail mode would stop on or read as text.</summary>
    private static bool CarriesText(BlockRole role) => role is
        BlockRole.Text or BlockRole.Heading or BlockRole.Title or BlockRole.Caption
        or BlockRole.DisplayMath or BlockRole.InlineMath
        or BlockRole.Footnote or BlockRole.Table or BlockRole.Reference or BlockRole.Aside;

    private static float FractionInside(BBox b, BBox r)
    {
        float ix = Math.Max(0f, Math.Min(b.X + b.W, r.X + r.W) - Math.Max(b.X, r.X));
        float iy = Math.Max(0f, Math.Min(b.Y + b.H, r.Y + r.H) - Math.Max(b.Y, r.Y));
        float area = b.W * b.H;
        return area > 0f ? ix * iy / area : 0f;
    }

    private static BBox Intersect(BBox a, BBox b)
    {
        float x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y);
        float x1 = Math.Min(a.X + a.W, b.X + b.W), y1 = Math.Min(a.Y + a.H, b.Y + b.H);
        return new BBox(x0, y0, Math.Max(0f, x1 - x0), Math.Max(0f, y1 - y0));
    }

    /// <summary>Characters whose midpoint lies inside <paramref name="r"/>.</summary>
    private static int CountChars(IReadOnlyList<CharBox> chars, BBox r)
    {
        int n = 0;
        foreach (var c in chars)
        {
            float cx = (c.Left + c.Right) * 0.5f, cy = (c.Top + c.Bottom) * 0.5f;
            if (cx >= r.X && cx <= r.X + r.W && cy >= r.Y && cy <= r.Y + r.H) n++;
        }
        return n;
    }
}
