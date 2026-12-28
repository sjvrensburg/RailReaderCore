using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// Tests for the char-box-based clustering path and atomic-class handling in
/// <see cref="LineDetector"/>. The pixel-projection path is covered by
/// <see cref="LineDetectionTests"/>.
/// </summary>
public class LineDetectorTests
{
    /// <summary>
    /// Builds a list of CharBoxes for a fake page with <paramref name="lineCount"/>
    /// lines of <paramref name="charsPerLine"/> characters. Each char is approximately
    /// <paramref name="charHeight"/> tall, separated by <paramref name="lineGap"/>
    /// vertical units. The block bbox is set to fully enclose them.
    /// </summary>
    private static (LayoutBlock Block, List<CharBox> Chars) MakeLines(
        int lineCount, int charsPerLine, float charHeight = 10f, float lineGap = 4f,
        float left = 100f, float top = 100f, BlockRole role = BlockRole.Text)
    {
        var chars = new List<CharBox>();
        int idx = 0;
        for (int line = 0; line < lineCount; line++)
        {
            float lineTop = top + line * (charHeight + lineGap);
            float lineBottom = lineTop + charHeight;
            for (int c = 0; c < charsPerLine; c++)
            {
                float charLeft = left + c * 8f;
                chars.Add(new CharBox(idx++, charLeft, lineTop, charLeft + 7f, lineBottom));
            }
        }

        float width = charsPerLine * 8f + 4f;
        float height = lineCount * charHeight + (lineCount - 1) * lineGap;
        var block = new LayoutBlock
        {
            BBox = new BBox(left - 2f, top - 2f, width, height + 4f),
            Role = role,
            Confidence = 0.9f,
        };
        return (block, chars);
    }

    [Fact]
    public void CharClustering_SingleLine()
    {
        var (block, chars) = MakeLines(lineCount: 1, charsPerLine: 8);
        var lines = LineDetector.DetectLinesFromChars(block.BBox, chars);
        Assert.Single(lines);
        Assert.InRange(lines[0].Height, 9f, 12f);
    }

    [Fact]
    public void CharClustering_FiveLines()
    {
        var (block, chars) = MakeLines(lineCount: 5, charsPerLine: 8);
        var lines = LineDetector.DetectLinesFromChars(block.BBox, chars);
        Assert.Equal(5, lines.Count);
    }

    [Fact]
    public void CharClustering_DenseFourteenLines()
    {
        // Same configuration as the pixel-projection 14-line test
        var (block, chars) = MakeLines(lineCount: 14, charsPerLine: 12, charHeight: 10f, lineGap: 4f);
        var lines = LineDetector.DetectLinesFromChars(block.BBox, chars);
        Assert.Equal(14, lines.Count);
    }

    [Fact]
    public void CharClustering_SubscriptsDoNotFragmentLine()
    {
        // Three base chars on a single line, with one subscript shifted down by
        // 3 px (typical subscript displacement)
        var chars = new List<CharBox>
        {
            new(0, 100, 100, 107, 110), // H
            new(1, 108, 103, 112, 113), // ₂ subscript: 3px lower
            new(2, 113, 100, 120, 110), // O
        };
        var bbox = new BBox(98, 98, 25, 18);
        var lines = LineDetector.DetectLinesFromChars(bbox, chars);
        Assert.Single(lines);
    }

    [Fact]
    public void CharClustering_SuperscriptsDoNotFragmentLine()
    {
        // x² + y² on one line: superscripts shifted up by 4 px
        var chars = new List<CharBox>
        {
            new(0, 100, 100, 107, 110), // x
            new(1, 108, 96,  112, 105), // ² (shifted up)
            new(2, 115, 100, 122, 110), // +
            new(3, 125, 100, 132, 110), // y
            new(4, 133, 96,  137, 105), // ²
        };
        var bbox = new BBox(98, 94, 42, 18);
        var lines = LineDetector.DetectLinesFromChars(bbox, chars);
        Assert.Single(lines);
    }

    [Fact]
    public void CharClustering_DropCap_DoesNotCollapseSpannedLines()
    {
        // REGRESSION (symptom 1 of the drop-cap bug): a drop cap is a single glyph
        // 2-3 text-lines tall, and PDFium reports it as ONE CharBox with a huge
        // height. It must not swallow the body lines it visually overlaps.
        //
        // Layout: 6 body lines, pitch 14 (10px char height + 4px leading). A
        // 3-line drop cap spans lines 0-2 at the left margin; the body text on
        // those lines is indented to its right (as in print). Lines 3-5 are
        // ordinary full-width body text.
        const float charH = 10f, pitch = 14f, top = 100f, left = 100f;
        float LineTop(int i) => top + i * pitch;

        var chars = new List<CharBox>();
        int idx = 0;

        // The drop cap: one tall glyph from the top of line 0 to the bottom of line 2.
        float capTop = LineTop(0);          // 100
        float capBottom = LineTop(2) + charH; // 138
        chars.Add(new CharBox(idx++, left, capTop, left + 28f, capBottom));

        // Body text for all 6 lines. Lines 0-2 begin to the right of the drop cap.
        for (int line = 0; line < 6; line++)
        {
            float lineTop = LineTop(line);
            float lineBottom = lineTop + charH;
            float startX = line <= 2 ? left + 34f : left; // indent past the drop cap
            for (int c = 0; c < 8; c++)
            {
                float cl = startX + c * 8f;
                chars.Add(new CharBox(idx++, cl, lineTop, cl + 7f, lineBottom));
            }
        }

        float blockBottom = LineTop(5) + charH;        // 180
        float blockRight = left + 34f + 8 * 8f + 7f;   // past the indented body
        var block = new LayoutBlock
        {
            BBox = new BBox(left - 2f, top - 2f, blockRight - (left - 2f), blockBottom - (top - 2f) + 2f),
            Role = BlockRole.Text,
            Confidence = 0.9f,
        };

        var lines = LineDetector.DetectLines(block, chars, rgbBytes: [], imgW: 0, imgH: 0, scaleX: 1, scaleY: 1);

        // Expected: 6 distinct lines.
        //
        // Actual (bug): the drop cap's mid-Y clusters with line 1, and MakeLine's
        // min-top/max-bottom inflates that line's band to the full glyph height
        // [100,138]. NormalizeLines' >50%-overlap merge then cascades, swallowing
        // lines 0-2 into a single line — leaving 4.
        Assert.True(lines.Count == 6,
            $"drop cap collapsed spanned lines: expected 6, got {lines.Count} " +
            $"(heights=[{string.Join(", ", lines.Select(l => l.Height.ToString("0")))}])");

        // The mega-line is the visible artifact: no real text line is taller than
        // ~1.5 pitches, so a band spanning multiple lines is the smoking gun.
        Assert.All(lines, l => Assert.True(l.Height <= pitch * 1.5f,
            $"line height {l.Height:0} spans multiple text lines (pitch {pitch:0})"));
    }

    [Fact]
    public void CharClustering_MultipleOversizeGlyphs_OrderIndependent()
    {
        // REGRESSION: with two oversize glyphs near a line boundary, each glyph's
        // span and target line must be decided against the ORIGINAL clustered bands,
        // so the result cannot depend on the order PDFium emitted the glyphs. (The
        // earlier loop mutated bands mid-iteration and indexed by list position, so
        // swapping the two glyphs' emission order changed the detected line bands.)
        var line0 = new List<CharBox>();
        var line1 = new List<CharBox>();
        for (int c = 0; c < 6; c++)
        {
            float x = 140 + c * 8;
            line0.Add(new CharBox(100 + c, x, 100, x + 7, 110)); // line 0: y[100,110]
            line1.Add(new CharBox(200 + c, x, 130, x + 7, 140)); // line 1: y[130,140]
        }
        var g1 = new CharBox(1, 100, 100, 128, 128); // oversize; overlaps only line 0 in the originals
        var g2 = new CharBox(2, 100, 120, 125, 145); // oversize; overlaps only line 1 in the originals

        var block = new LayoutBlock { BBox = new BBox(98, 98, 200, 50), Role = BlockRole.Text, Confidence = 0.9f };

        List<CharBox> WithCapOrder(CharBox first, CharBox second)
        {
            var cs = new List<CharBox> { first, second };
            cs.AddRange(line0);
            cs.AddRange(line1);
            return cs;
        }

        var a = LineDetector.DetectLines(block, WithCapOrder(g1, g2), [], 0, 0, 1, 1);
        var b = LineDetector.DetectLines(block, WithCapOrder(g2, g1), [], 0, 0, 1, 1);

        Assert.Equal(a, b); // LineInfo is a record struct → value equality of the whole list
    }

    [Fact]
    public void CharClustering_FiltersCharsOutsideBlock()
    {
        // Chars from two lines, but block only covers the first
        var (_, chars) = MakeLines(lineCount: 2, charsPerLine: 5);
        var narrowBbox = new BBox(98, 98, 50, 14); // only encloses line 1
        var lines = LineDetector.DetectLinesFromChars(narrowBbox, chars);
        Assert.Single(lines);
    }

    [Fact]
    public void CharClustering_SkipsDegenerateBoxes()
    {
        // Whitespace chars often have zero-width or zero-height boxes
        var chars = new List<CharBox>
        {
            new(0, 100, 100, 107, 110), // visible
            new(1, 108, 0,   108, 0),   // degenerate (space)
            new(2, 110, 100, 117, 110), // visible
        };
        var bbox = new BBox(98, 98, 25, 14);
        var lines = LineDetector.DetectLinesFromChars(bbox, chars);
        Assert.Single(lines);
    }

    [Fact]
    public void CharClustering_EmptyInputReturnsEmpty()
    {
        var bbox = new BBox(0, 0, 100, 100);
        var lines = LineDetector.DetectLinesFromChars(bbox, []);
        Assert.Empty(lines);
    }

    [Fact]
    public void DisplayFormula_KeepsPerLineStructure()
    {
        // Stepwise derivations (γ₁ = Cov(…) / = Cov(…) / = -θσ²) are common in
        // math content and read line-by-line in rail mode. Display formulas
        // therefore must NOT collapse to one atomic line — char clustering
        // should expose the individual lines.
        var (block, chars) = MakeLines(lineCount: 4, charsPerLine: 8);
        block.Role = BlockRole.DisplayMath;

        var lines = LineDetector.DetectLines(block, chars, rgbBytes: [], imgW: 0, imgH: 0, scaleX: 1, scaleY: 1);
        Assert.Equal(4, lines.Count);
    }

    [Fact]
    public void Table_RowReading_SplitsIntoRows()
    {
        // With table-row reading on (the default), a table is detected row-by-row
        // so rail mode can step through it — essential for reading financial
        // statements at high magnification.
        var (block, chars) = MakeLines(lineCount: 6, charsPerLine: 10);
        block.Role = BlockRole.Table;

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1);
        Assert.Equal(6, lines.Count);
    }

    [Fact]
    public void Table_RowReadingDisabled_CollapsesToOneLine()
    {
        // With the flag off, a table stays atomic (legacy whole-table-as-one-line).
        var (block, chars) = MakeLines(lineCount: 6, charsPerLine: 10);
        block.Role = BlockRole.Table;

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1, tableRowReading: false);
        Assert.Single(lines);
    }

    // --- Cell navigation (table rows split into cells) ---

    /// <summary>
    /// Builds a Table block: <paramref name="rowCount"/> rows, each row laying down
    /// <paramref name="charsPerCell"/>-glyph runs at each X in <paramref name="colStarts"/>.
    /// Columns are separated by wide whitespace (the gaps in <paramref name="colStarts"/>),
    /// glyphs within a run by ~1px — exactly the whitespace-aligned layout of a financial
    /// statement.
    /// </summary>
    private static (LayoutBlock Block, List<CharBox> Chars) MakeTable(
        float[] colStarts, int rowCount = 3, int charsPerCell = 4,
        float charHeight = 10f, float rowPitch = 20f, float top = 100f)
    {
        var chars = new List<CharBox>();
        int idx = 0;
        float maxRight = 0f;
        for (int r = 0; r < rowCount; r++)
        {
            float rowTop = top + r * rowPitch;
            float rowBottom = rowTop + charHeight;
            foreach (var colStart in colStarts)
                for (int c = 0; c < charsPerCell; c++)
                {
                    float cl = colStart + c * 8f;
                    chars.Add(new CharBox(idx++, cl, rowTop, cl + 7f, rowBottom));
                    maxRight = Math.Max(maxRight, cl + 7f);
                }
        }

        float left = colStarts[0] - 2f;
        float height = (rowCount - 1) * rowPitch + charHeight;
        var block = new LayoutBlock
        {
            BBox = new BBox(left, top - 2f, maxRight - left + 2f, height + 4f),
            Role = BlockRole.Table,
            Confidence = 0.9f,
        };
        return (block, chars);
    }

    [Fact]
    public void Table_CellNavigation_SplitsRowIntoCells()
    {
        // Three columns separated by wide gaps → three cells per row.
        var (block, chars) = MakeTable([100f, 300f, 450f]);

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1,
            tableRowReading: true, cellNavigation: true);

        Assert.Equal(3, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.NotNull(l.Cells);
            Assert.Equal(3, l.Cells!.Count);
        });
    }

    [Fact]
    public void Table_CellNavigation_DisabledByDefault_NoCells()
    {
        // Row reading on, cell navigation off (the default) → rows, but no cells.
        var (block, chars) = MakeTable([100f, 300f, 450f]);

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1);

        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Null(l.Cells));
    }

    [Fact]
    public void Table_CellNavigation_RequiresRowReading()
    {
        // With row reading off the table is atomic; cells are never computed even
        // when cellNavigation is requested.
        var (block, chars) = MakeTable([100f, 300f, 450f]);

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1,
            tableRowReading: false, cellNavigation: true);

        Assert.Single(lines);
        Assert.Null(lines[0].Cells);
    }

    [Fact]
    public void Table_CellNavigation_CellsAreOrderedAndColumnAlignedAcrossRows()
    {
        var (block, chars) = MakeTable([100f, 300f, 450f]);

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1,
            tableRowReading: true, cellNavigation: true);

        foreach (var l in lines)
        {
            // Cells are listed left-to-right with strictly increasing centres.
            Assert.True(l.Cells![0].CenterX < l.Cells[1].CenterX);
            Assert.True(l.Cells[1].CenterX < l.Cells[2].CenterX);
        }
        // The Nth cell holds the Nth column's content, with identical geometry on every row.
        // Cells are the table's shared column bands (block edge to gutter midpoint to block
        // edge), not boxes hugging each row's glyphs — the same contiguous form the ruled
        // path produces, which is what lets a blank cell exist at the right column index.
        var first = lines[0].Cells!;
        Assert.All(lines, l => Assert.Equal(first, l.Cells));
        foreach (var (columnLeft, index) in new[] { (100f, 0), (300f, 1), (450f, 2) })
        {
            var cell = first[index];
            Assert.InRange(columnLeft, cell.X, cell.X + cell.Width);          // column start...
            Assert.InRange(columnLeft + 31f, cell.X, cell.X + cell.Width);    // ...and its last glyph
        }
    }

    [Fact]
    public void Table_CellNavigation_TightlySpacedGlyphsStayOneCell()
    {
        // A single column (no wide gaps) → one cell spanning the whole run, never
        // fragmented by the ordinary ~1px inter-glyph spacing.
        var (block, chars) = MakeTable([100f], charsPerCell: 8);

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1,
            tableRowReading: true, cellNavigation: true);

        Assert.All(lines, l => Assert.Single(l.Cells!));
    }

    [Fact]
    public void NonTable_CellNavigation_ProducesNoCells()
    {
        // cellNavigation only affects Table blocks; a Text block never gets cells.
        var (block, chars) = MakeTable([100f, 300f]);
        block.Role = BlockRole.Text;

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1,
            tableRowReading: true, cellNavigation: true);

        Assert.All(lines, l => Assert.Null(l.Cells));
    }

    [Fact]
    public void RobustGapThreshold_IgnoresShortGlyphCluster()
    {
        // 30 dash-height glyphs (1pt) + 10 digit-height glyphs (8pt): a dash-heavy statistical row.
        // The plain median lands in the dash cluster (1pt) and would collapse the gap threshold so
        // the intra-thousands space shatters "1 288 272"; the robust threshold recovers the digit
        // height. (issue #67 failure-mode #2.)
        var heights = new List<float>();
        for (int i = 0; i < 30; i++) heights.Add(1f);
        for (int i = 0; i < 10; i++) heights.Add(8f);
        heights.Sort();

        Assert.Equal(1f, heights[heights.Count / 2]);                 // plain median collapses
        Assert.Equal(8f, LineDetector.RobustGapThreshold(heights), 1f); // robust recovers digit height
    }

    [Fact]
    public void RobustGapThreshold_UnchangedForUniformHeights()
    {
        // No short cluster → robust threshold equals the plain median × multiplier (no regression
        // for ordinary fully-populated tables).
        var heights = new List<float> { 10f, 10f, 10f, 10f, 10f };
        Assert.Equal(10f * LineDetector.CellGapMultiplier, LineDetector.RobustGapThreshold(heights), 1f);
    }

    [Fact]
    public void DetectColumnGrid_FindsVerticalRulesAsBoundaries()
    {
        // 100×80 white RGB image with three full-height dark vertical rules at x = 25, 50, 75.
        const int W = 100, H = 80;
        var rgb = new byte[W * H * 3];
        Array.Fill(rgb, (byte)255);
        foreach (int rx in new[] { 25, 50, 75 })
            for (int y = 0; y < H; y++)
            {
                int idx = (y * W + rx) * 3;
                rgb[idx] = rgb[idx + 1] = rgb[idx + 2] = 0;
            }

        // scaleX = scaleY = 1 → point space == pixel space.
        var bounds = LineDetector.DetectColumnGrid(rgb, W, H, new BBox(0, 0, W, H), 1f, 1f, LineDetectionTuning.Default);

        Assert.NotNull(bounds);
        Assert.Equal(new[] { 0f, 25f, 50f, 75f, 100f }, bounds!.ToArray());
    }

    [Fact]
    public void DetectColumnGrid_NullWhenUnruled()
    {
        // A blank (text-only) crop has no continuous dark columns → no grid → caller falls back.
        const int W = 60, H = 40;
        var rgb = new byte[W * H * 3];
        Array.Fill(rgb, (byte)255);
        Assert.Null(LineDetector.DetectColumnGrid(rgb, W, H, new BBox(0, 0, W, H), 1f, 1f, LineDetectionTuning.Default));
    }

    [Fact]
    public void Table_CellNavigation_SnapsToRuleGrid_WithStableColumnCountAcrossRows()
    {
        // A ruled table where the gap heuristic would go ragged: one row has a "missing" cell, yet
        // every row must report the same 4 columns because the vector grid defines them (#67 #3/#4).
        const int W = 80, H = 60;
        var rgb = new byte[W * H * 3];
        Array.Fill(rgb, (byte)255);
        foreach (int rx in new[] { 20, 40, 60 })          // 3 interior rules → 4 columns
            for (int y = 0; y < H; y++)
            {
                int idx = (y * W + rx) * 3;
                rgb[idx] = rgb[idx + 1] = rgb[idx + 2] = 0;
            }

        // Glyphs (point space == pixel space) forming 3 rows; row 1 deliberately omits band 2.
        var chars = new List<CharBox>();
        int idx2 = 0;
        var rowTops = new[] { 5f, 25f, 45f };
        float[][] perRowBandLefts =
        {
            new[] { 2f, 22f, 42f, 62f },   // full row
            new[] { 2f, 42f, 62f },        // missing the band starting at 22 (a blank cell)
            new[] { 2f, 22f, 42f, 62f },   // full row
        };
        for (int r = 0; r < rowTops.Length; r++)
            foreach (var bl in perRowBandLefts[r])
                chars.Add(new CharBox(idx2++, bl, rowTops[r], bl + 8f, rowTops[r] + 8f));

        var block = new LayoutBlock
        {
            BBox = new BBox(0, 0, W, H),
            Role = BlockRole.Table,
            Confidence = 0.9f,
        };

        var lines = LineDetector.DetectLines(block, chars, rgb, W, H, 1f, 1f,
            tableRowReading: true, cellNavigation: true);

        Assert.Equal(3, lines.Count);
        // Every row reports the SAME four grid columns — the missing cell becomes an empty band, not
        // a dropped one, so column index k is the same span on every row.
        Assert.All(lines, l =>
        {
            Assert.NotNull(l.Cells);
            Assert.Equal(4, l.Cells!.Count);
            Assert.Equal(0f, l.Cells[0].X, 1f);
            Assert.Equal(20f, l.Cells[1].X, 1f);
            Assert.Equal(40f, l.Cells[2].X, 1f);
            Assert.Equal(60f, l.Cells[3].X, 1f);
        });
    }

    [Fact]
    public void AtomicClass_Image_CollapsesToOneLine()
    {
        var (block, chars) = MakeLines(lineCount: 3, charsPerLine: 5);
        block.Role = BlockRole.Figure;

        var lines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1);
        Assert.Single(lines);
    }

    [Fact]
    public void DetectLines_PrefersCharBoxesOverPixels()
    {
        // Char boxes describe two clear lines. Pixel bytes are empty (would
        // produce zero lines via pixel projection). The char path should win.
        var (block, chars) = MakeLines(lineCount: 2, charsPerLine: 6);

        var lines = LineDetector.DetectLines(block, chars, rgbBytes: [], imgW: 0, imgH: 0, scaleX: 1, scaleY: 1);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void DetectLines_FallsBackToPixelsWhenNoChars()
    {
        // No char boxes — the pixel path runs. Build a tiny 20×30 RGB image
        // with three dark bands separated by white gaps; expect three lines.
        const int imgW = 20;
        const int imgH = 30;
        var rgb = new byte[imgW * imgH * 3];
        Array.Fill(rgb, (byte)255); // white background

        void DrawBand(int yStart, int yEnd)
        {
            for (int y = yStart; y < yEnd; y++)
                for (int x = 0; x < imgW; x++)
                {
                    int idx = (y * imgW + x) * 3;
                    rgb[idx] = rgb[idx + 1] = rgb[idx + 2] = 0;
                }
        }

        DrawBand(2, 7);
        DrawBand(12, 17);
        DrawBand(22, 27);

        var block = new LayoutBlock
        {
            BBox = new BBox(0, 0, imgW, imgH),
            Role = BlockRole.Text,
        };

        var lines = LineDetector.DetectLines(block, null, rgb, imgW, imgH, scaleX: 1f, scaleY: 1f);
        Assert.Equal(3, lines.Count);
    }

    // --- P0: horizontal extent, normalization, math merge ---

    [Fact]
    public void CharClustering_PopulatesHorizontalExtent()
    {
        // One line of chars from x=100 (left of first) to x=157 (right of last).
        var chars = new List<CharBox>();
        for (int c = 0; c < 8; c++)
            chars.Add(new CharBox(c, 100 + c * 8, 100, 100 + c * 8 + 7, 110));
        var bbox = new BBox(90, 98, 90, 14);

        var lines = LineDetector.DetectLinesFromChars(bbox, chars);
        Assert.Single(lines);
        Assert.Equal(100f, lines[0].X, 1f);              // min char left (c=0)
        Assert.Equal(63f, lines[0].Width, 1f);           // max right (156+7=163) - 100
    }

    [Fact]
    public void NormalizeLines_SortsClampsAndMergesOverlaps()
    {
        var block = new BBox(0, 0, 100, 100);
        var input = new List<LineInfo>
        {
            new(60, 10, 0, 100),
            new(20, 10, 0, 100),
            new(22, 10, 0, 100),   // overlaps the y=20 line -> merge
            new(5, 0, 0, 100),     // zero height -> dropped
            new(200, 10, 0, 100),  // outside block -> clamped away / dropped
        };
        var outp = LineDetector.NormalizeLines(input, block);

        for (int i = 1; i < outp.Count; i++)
            Assert.True(outp[i - 1].Y <= outp[i].Y, "lines must be sorted by Y");
        foreach (var l in outp)
        {
            Assert.True(l.Height > 0);
            Assert.True(l.Y - l.Height / 2 >= -0.01f && l.Y + l.Height / 2 <= 100.01f, "within block");
        }
        // y=20 and y=22 merged -> two distinct lines remain (merged-20, 60).
        Assert.Equal(2, outp.Count);
    }

    [Fact]
    public void NormalizeLines_HorizontalExtentOutsideBlock_StaysInsideBlock()
    {
        // A line whose X/Width lies entirely to the right of the block must not
        // be emitted outside the block (renderers draw highlight/crop from X/Width).
        var block = new BBox(40, 50, 200, 100);
        var input = new List<LineInfo> { new(80, 20, 400, 50) }; // extent [400,450], block right = 240

        var outp = LineDetector.NormalizeLines(input, block);

        Assert.Single(outp);
        Assert.True(outp[0].X >= 40 - 0.01f, "line left inside block");
        Assert.True(outp[0].X + outp[0].Width <= 240 + 0.01f, "line right inside block");
        Assert.True(outp[0].Width > 0);
    }

    [Fact]
    public void DisplayMath_MergesTightRowsThatTextWouldSplit()
    {
        // Rows spaced 1.1x char height: Text splits them, DisplayMath (1.3x
        // threshold) merges — without collapsing to atomic.
        var (block, chars) = MakeLines(lineCount: 4, charsPerLine: 6, charHeight: 10f, lineGap: 1f);

        block.Role = BlockRole.Text;
        var textLines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1);

        block.Role = BlockRole.DisplayMath;
        var mathLines = LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1);

        Assert.True(mathLines.Count < textLines.Count,
            $"math({mathLines.Count}) should merge tighter than text({textLines.Count})");
    }

    private static List<LineInfo> Normalize(params (float Top, float Bottom)[] bands)
        => LineDetector.NormalizeLines(
            bands.Select(b => new LineInfo((b.Top + b.Bottom) / 2, b.Bottom - b.Top, 40, 300)).ToList(), new BBox(0, 0, 400, 400));

    [Theory]
    [InlineData(665.64f)]   // PDFium 162: a space has no height
    [InlineData(665.63f)]   // PDFium 147: a hairline
    public void SubscriptComma_StaysOnItsLine_WhateverHeightSpacesHave(float spaceTop)
    {
        // #259: "none" twelve times on one baseline, the sixth with a subscript "1,".
        var boxes = new List<CharBox>();
        float x = 40;
        void Put(float top, float bottom, float width)
        {
            boxes.Add(new CharBox(boxes.Count, x, top, x + width, bottom));
            x += width + 0.4f;
        }
        for (int word = 0; word < 12; word++)
        {
            for (int i = 0; i < 4; i++) Put(661.70f, 665.70f, 3.5f);
            if (word == 5) { Put(663.46f, 667.74f, 1.8f); Put(667.10f, 668.63f, 0.9f); }
            boxes.Add(new CharBox(boxes.Count, x, spaceTop, x, 665.64f));
            x += 2.5f;
        }
        var block = new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(30, 655, 400, 20) };

        var line = Assert.Single(LineDetector.DetectLines(block, boxes, [], 0, 0, 1, 1));
        Assert.Equal(668.63f, line.Y + line.Height / 2, 0.01f);
    }

    [Fact]
    public void Sliver_JoinsTheLineItOverlapsMore()
    {
        var lines = Normalize((10, 20), (19, 23), (22.5f, 32.5f));
        Assert.Equal(2, lines.Count);
        Assert.Equal(13f, lines[0].Height, 0.01f);
        Assert.Equal(10f, lines[1].Height, 0.01f);
    }

    [Fact]
    public void LineThatTookInASliver_DoesNotSwallowTheNextLine()
    {
        // With the sliver above it the first line is 19 high, so the second (10) is under 60% of it
        // and overlaps it; judged on the bands as detected, the two are lines of their own.
        Assert.Equal(2, Normalize((1, 6), (5, 20), (18, 28)).Count);
    }

    [Fact]
    public void ShortBandThatOnlyTouches_StaysALine()
        => Assert.Equal(2, Normalize((10, 30), (29.9f, 40)).Count);

    [Fact]
    public void DashesOutnumberingLetters_DoNotShatterTheRow()
    {
        // A dashed rule, then a row whose letters differ in mid-Y by more than a dash is high.
        var boxes = new List<CharBox>();
        for (int i = 0; i < 90; i++) boxes.Add(new CharBox(i, 20 + i * 4, 20, 23 + i * 4, 21));
        float[] tops = [40, 42.5f, 40, 42.5f, 40, 42.5f, 40, 42.5f, 40, 42.5f, 40, 42.5f];
        for (int i = 0; i < tops.Length; i++)
            boxes.Add(new CharBox(90 + i, 20 + i * 7, tops[i], 26 + i * 7, i % 3 == 0 ? 50.5f : 48));
        var block = new LayoutBlock { Role = BlockRole.Table, BBox = new BBox(10, 10, 380, 60) };

        Assert.Equal(2, LineDetector.DetectLines(block, boxes, [], 0, 0, 1, 1).Count);
    }

    [Fact]
    public void RowOfHairlineSpaces_IsNotALine()
    {
        var (block, chars) = MakeLines(lineCount: 1, charsPerLine: 20);
        chars.Add(new CharBox(chars.Count, 100, 129.99f, 103, 130));
        block.BBox = new BBox(90, 90, 200, 60);
        Assert.Single(LineDetector.DetectLines(block, chars, [], 0, 0, 1, 1));
    }

    /// <summary>Two lines 10.5 apart, x-height glyphs 4 high with some ascenders and descenders.</summary>
    private static List<CharBox> TwoTightLines()
    {
        var boxes = new List<CharBox>();
        foreach (float y in new[] { 179.2f, 189.7f })
            for (int i = 0; i < 40; i++)
                boxes.Add(new CharBox(boxes.Count, 40 + i * 5, i % 5 == 0 ? y - 1.9f : y, 44 + i * 5, i % 7 == 0 ? y + 5.9f : y + 4));
        return boxes;
    }

    private static List<LineInfo> DetectText(List<CharBox> boxes, float width = 220)
        => LineDetector.DetectLines(new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, 170, width, 35) }, boxes, [], 0, 0, 1, 1);

    [Fact]
    public void SubscriptsOfASubscript_AndPrimesBelow_GoBackToTheirOwnLines()
    {
        // The n of "d_Γₙ" falls past the split threshold, and the raised glyphs of the next line are
        // near enough to join it: one band made of pieces of two lines.
        var boxes = TwoTightLines();
        for (int i = 0; i < 6; i++) boxes.Add(new CharBox(boxes.Count, 60 + i * 20, 184.4f, 62 + i * 20, 186.7f));
        boxes.Add(new CharBox(boxes.Count, 190, 187.5f, 192, 190.7f));

        var lines = DetectText(boxes);

        Assert.Equal(2, lines.Count);
        Assert.Equal(186.7f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(187.5f, lines[1].Y - lines[1].Height / 2, 0.01f);
    }

    [Fact]
    public void LineOfAnotherColumn_BetweenTwoLines_IsNotDissolved()
    {
        // In a column of its own it is a line, though every glyph overlaps both others.
        var boxes = TwoTightLines();
        for (int i = 0; i < 6; i++) boxes.Add(new CharBox(boxes.Count, 300 + i * 5, 182.6f, 304 + i * 5, 189.6f));

        Assert.Equal(3, DetectText(boxes, width: 320).Count);
    }

    [Fact]
    public void Hat_InABandWithSubscripts_GoesToItsLetter()
    {
        // #262: low glyphs of the line above, and a hat that clears the whole line below.
        var boxes = TwoTightLines();
        for (int i = 0; i < 6; i++) boxes.Add(new CharBox(boxes.Count, 60 + i * 20, 184.4f, 62 + i * 20, 186.7f));
        boxes.Add(new CharBox(boxes.Count, 190, 186.3f, 192, 187.6f));   // the line below starts at 187.8

        var lines = DetectText(boxes);

        Assert.Equal(2, lines.Count);
        Assert.Equal(186.7f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(186.3f, lines[1].Y - lines[1].Height / 2, 0.01f);
    }

    /// <summary>
    /// #264: a mark in a band of its own between two lines, with a letter close below it. Positions are from
    /// two papers: the comma of a subscript, beside its n, and a hat that grazes a subscript of the line above.
    /// </summary>
    [Theory]
    [InlineData(661.70f, 4f, 664.95f, 667.79f, 667.10f, 668.63f, 670.26f, 672.20f, true)]
    [InlineData(585.60f, 5f, 588.62f, 594.34f, 594.06f, 596.05f, 597.29f, 599.10f, false)]
    public void MarkBetweenLines_GoesToTheLineItStandsIn(float line1, float xHeight, float subTop, float subBottom,
        float markTop, float markBottom, float letterTop, float line2, bool above)
    {
        var boxes = new List<CharBox>();
        void Put(float x, float top, float width, float bottom) => boxes.Add(new CharBox(boxes.Count, x, top, x + width, bottom));
        for (int i = 0; i < 40; i++)
        {
            if (i != 20) Put(40 + i * 5, line1, 4, line1 + xHeight);   // nothing straight above the mark
            Put(40 + i * 5, i == 20 ? letterTop : line2, 4, line2 + xHeight);
        }
        Put(141, markTop, 2, markBottom);
        Put(144, subTop, 3, subBottom);

        var lines = LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, line1 - 5, 220, 25) }, boxes, [], 0, 0, 1, 1);

        Assert.Equal(2, lines.Count);
        Assert.Equal(above ? markBottom : subBottom, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(above ? letterTop : markTop, lines[1].Y - lines[1].Height / 2, 0.01f);
    }

    /// <summary>
    /// #266: a low mark clustered with the tall letters of the next line. As a subscript's comma it stands
    /// beside the n in the text; as a bar its text neighbours are the letters of its own line, although it
    /// is just as level with that n. Boxes of the comma, n and tall letter are from Noto Sans.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarkClusteredWithTheNextLine_GoesByItsNeighboursInTheText(bool isComma)
    {
        var boxes = new List<CharBox>();
        void Put(float x, float top, float bottom, float width = 4) => boxes.Add(new CharBox(boxes.Count, x, top, x + width, bottom));
        for (int i = 0; i < 40; i++)
        {
            if (i == 20)
            {
                if (isComma) Put(140.5f, 102.30f, 103.77f, 1);
                Put(142, 99.7f, 103.0f, 2.5f);
            }
            else Put(40 + i * 5, 94.54f, 100f);
        }
        for (int i = 0; i < 40; i++)
        {
            Put(40 + i * 5, i % 3 == 0 ? 104.40f : 106.54f, 112);
            if (i == 20 && !isComma) Put(140.5f, 102.30f, 103.77f, 1);
        }

        var lines = LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, 90, 220, 26) }, boxes, [], 0, 0, 1, 1);

        Assert.Equal(2, lines.Count);
        Assert.Equal(isComma ? 103.77f : 103.0f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(isComma ? 104.40f : 102.30f, lines[1].Y - lines[1].Height / 2, 0.01f);
    }

    /// <summary>
    /// #268: in tightly set lines the hat of β̂ is near enough to the line above to be clustered with it. The
    /// β (boxes from a journal article) is tall enough to be lifted out of the clustering; the shorter letter,
    /// without a descender, is not. PDFs hold the hat before or after its letter.
    /// </summary>
    [Theory]
    [InlineData(553.00f, true)]
    [InlineData(553.00f, false)]
    [InlineData(551.10f, true)]
    [InlineData(551.10f, false)]
    public void HatClusteredWithTheLineAbove_GoesToItsLetter(float letterBottom, bool hatFirst)
    {
        var boxes = new List<CharBox>();
        void Put(float x, float top, float bottom, float width = 4) => boxes.Add(new CharBox(boxes.Count, x, top, x + width, bottom));
        for (int i = 0; i < 40; i++) Put(40 + i * 5, i % 5 == 0 ? 533.20f : 535.30f, i % 7 == 0 ? 542.20f : 540.20f);
        for (int i = 0; i < 40; i++)
        {
            if (i != 20) { Put(40 + i * 5, 546.20f, 551.10f); continue; }
            if (hatFirst) Put(140.5f, 541.10f, 542.85f, 3);
            Put(140, 543.88f, letterBottom);
            if (!hatFirst) Put(140.5f, 541.10f, 542.85f, 3);
        }

        var lines = LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, 530, 220, 26) }, boxes, [], 0, 0, 1, 1);

        Assert.Equal(2, lines.Count);
        Assert.Equal(542.20f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(541.10f, lines[1].Y - lines[1].Height / 2, 0.01f);
        Assert.Equal(letterBottom, lines[1].Y + lines[1].Height / 2, 0.01f);
    }

    /// <summary>Letters of 4.94 pt in a line from <paramref name="x"/>, as in the papers the tests below are from.</summary>
    private static void PutLetters(List<CharBox> boxes, float x, float top, int count)
    {
        for (int i = 0; i < count; i++) boxes.Add(new CharBox(boxes.Count, x + i * 5, top, x + i * 5 + 4, top + 4.94f));
    }

    private static void Put(List<CharBox> boxes, params (float Left, float Right, float Top, float Bottom)[] glyphs)
    {
        foreach (var g in glyphs) boxes.Add(new CharBox(boxes.Count, g.Left, g.Top, g.Right, g.Bottom));
    }

    private static List<LineInfo> DetectAt(float top, List<CharBox> boxes) => LineDetector.DetectLines(
        new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, top, 450, 35) }, boxes, [], 0, 0, 1, 1);

    [Fact]
    public void SuperscriptsThatClearTheLettersOfTheirLine_StayInIt()
    {
        // μ̂ and σ̂², each with superscript (t+1) and subscript B, alone on the last line of a list item (boxes
        // from arXiv 2611.00326, p. 5; #268). Only the parentheses reach down to the letters.
        var boxes = new List<CharBox>();
        PutLetters(boxes, 100, 168.36f, 60);
        Put(boxes,
            (106.1f, 112.0f, 185.76f, 192.93f), (107.9f, 110.8f, 183.01f, 184.69f),
            (113.2f, 115.2f, 178.85f, 186.82f), (115.9f, 118.4f, 179.85f, 184.90f), (119.2f, 124.8f, 180.02f, 185.65f),
            (126.1f, 128.9f, 179.53f, 184.83f), (130.0f, 132.0f, 178.85f, 186.82f),
            (112.8f, 118.7f, 188.57f, 194.02f), (134.3f, 135.5f, 189.42f, 192.68f),
            (138.6f, 144.4f, 185.88f, 190.69f), (140.0f, 142.9f, 183.01f, 184.69f),
            (145.2f, 148.6f, 179.53f, 184.83f), (149.9f, 151.8f, 178.85f, 186.82f), (152.5f, 155.1f, 179.85f, 184.90f),
            (155.8f, 161.5f, 180.02f, 185.65f), (162.7f, 165.5f, 179.53f, 184.83f), (166.7f, 168.7f, 178.85f, 186.82f),
            (144.8f, 150.7f, 188.57f, 194.02f), (177.5f, 178.6f, 189.48f, 190.57f));

        var lines = DetectAt(165, boxes);

        Assert.Equal(2, lines.Count);
        Assert.Equal(178.85f, lines[1].Y - lines[1].Height / 2, 0.01f);
        Assert.Equal(194.02f, lines[1].Y + lines[1].Height / 2, 0.01f);
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(8, false)]
    [InlineData(60, true)]
    public void SubscriptAndSuperscriptBetweenTwoLines_DoNotJoinThem(int lettersInSecondLine, bool afterSumSign)
    {
        // The comma of a subscript in the first line is clustered with a superscript of the second (boxes from
        // Bühlmann and McNeil 2002). All of the second line's text is then beside that cluster. The upper limit of a
        // sum stands beside nothing in the text: the tall sign is not in a cluster, and the lower limit is below it.
        var boxes = new List<CharBox>();
        PutLetters(boxes, 95, 66.80f, 10);
        for (int k = 0; k < 2; k++)
        {
            Put(boxes, (145 + k * 150, 147.6f + k * 150, 69.57f, 74.63f), (148.6f + k * 150, 149.5f + k * 150, 73.67f, 76.09f));
            PutLetters(boxes, 153 + k * 150, 66.80f, 28);
        }
        PutLetters(boxes, 95, 81.37f, afterSumSign ? 2 : 4);
        if (afterSumSign) Put(boxes, (105, 113, 78, 89));
        Put(boxes, (114, 117.4f, 76.94f, 82.24f));
        if (afterSumSign) Put(boxes, (114, 117.4f, 84, 88.4f));
        PutLetters(boxes, 118.4f, 81.37f, lettersInSecondLine - 2);

        var lines = DetectAt(62, boxes);

        Assert.Equal(2, lines.Count);
        Assert.Equal(76.09f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(76.94f, lines[1].Y - lines[1].Height / 2, 0.01f);
        Assert.Equal(95, lines[1].X, 0.01f);
    }

    [Fact]
    public void LowSubscriptClusteredWithTheNextLine_DoesNotJoinTheTwo()
    {
        // The first line ends in a subscript so low that it is clustered with the second line, and a full stop.
        // Both of its stretches of text are then beside a glyph of that cluster, but the text goes on at the far
        // left of it.
        var boxes = new List<CharBox>();
        PutLetters(boxes, 40, 96.42f, 59);
        Put(boxes, (335, 339, 96.42f, 102.39f), (340, 343, 102.2f, 105.6f), (344, 345, 100.3f, 101.36f));
        PutLetters(boxes, 40, 105.3f, 70);

        Assert.Equal(2, DetectAt(92, boxes).Count);
    }

    [Fact]
    public void ClosingBracketOfVerticalText_StaysWithTheGlyphItCloses()
    {
        // Boxes from a newspaper title set downwards: 西进』的. The bracket is over the 的, and nearer to it.
        List<CharBox> boxes =
        [
            new(0, 966.9f, 284.8f, 996.4f, 312.0f), new(1, 966.4f, 318.8f, 996.6f, 348.9f),
            new(2, 966.5f, 356.3f, 996.7f, 366.1f), new(3, 968.5f, 372.4f, 995.5f, 402.9f),
        ];

        var lines = LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Title, BBox = new BBox(960, 280, 42, 130) }, boxes, [], 0, 0, 1, 1);

        Assert.Equal(3, lines.Count);
        Assert.Equal(366.1f, lines[1].Y + lines[1].Height / 2, 0.01f);
        Assert.Equal(372.4f, lines[2].Y - lines[2].Height / 2, 0.01f);
    }

    [Fact]
    public void DotOfASubscriptThatFellToTheNextLine_StaysInItsOwn()
    {
        // The body and dot of the i of δᵢⱼ, from a paper. The body is so low that it is clustered with the second
        // line. If the dot, a glyph of its own in some fonts, followed it, the two lines would overlap by more
        // than half and become one.
        var boxes = new List<CharBox>();
        void Put(float x, float top, float bottom, float width = 4) => boxes.Add(new CharBox(boxes.Count, x, top, x + width, bottom));
        for (int i = 0; i < 40; i++)
        {
            if (i % 13 == 6) Put(40 + i * 5, 154.60f, 161.50f);
            else Put(40 + i * 5, i % 5 == 0 ? 150.60f : 152.60f, 157.10f);
            if (i != 20) continue;
            Put(145, 157.70f, 162.20f, 2);
            Put(145.5f, 156.00f, 156.80f, 1);
        }
        for (int i = 0; i < 40; i++)
        {
            if (i % 5 == 0) Put(40 + i * 5, 160.70f, 167.20f);
            else Put(40 + i * 5, 165.60f, 170.10f);
        }

        var lines = LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(35, 148, 220, 28) }, boxes, [], 0, 0, 1, 1);

        Assert.Equal(2, lines.Count);
        Assert.Equal(161.50f, lines[0].Y + lines[0].Height / 2, 0.01f);
        Assert.Equal(157.70f, lines[1].Y - lines[1].Height / 2, 0.01f);
    }

    [Fact]
    public void Hat_AboveTheFirstLine_IsNotALine()
    {
        var boxes = TwoTightLines();
        boxes.Add(new CharBox(boxes.Count, 90, 174.8f, 93, 176.1f));

        var lines = DetectText(boxes);

        Assert.Equal(2, lines.Count);
        Assert.Equal(174.8f, lines[0].Y - lines[0].Height / 2, 0.01f);
    }

    [Fact]
    public void PageNumberBelowAFooter_StaysApart()
    {
        // Overlaps the last line and has glyphs beside it, but is not a mark.
        var boxes = TwoTightLines();
        boxes.Add(new CharBox(boxes.Count, 46, 193, 49, 199));
        Assert.Equal(3, DetectText(boxes).Count);
    }
}
