using System.Text;
using RailReader.Core.Models;
using RailReader.Core.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.PdfFonts;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace RailReader.Core.PdfPig;

/// <summary>
/// Pure-managed text extraction via UglyToad.PdfPig. Returns coordinates
/// in page-point space (origin top-left, Y-down) matching the Pdfium
/// implementation, so consumers can swap backends without coordinate
/// fix-ups downstream.
/// </summary>
public sealed partial class PdfTextService : IPdfTextService
{
    private static readonly PageText s_empty = new("", []);

    /// <summary>
    /// The most recently extracted page, so that a second question about the same page does
    /// not re-parse it.
    ///
    /// <para>
    /// This matters because <see cref="GetTextRangeRects(byte[], int, List{ValueTuple{int, int}}, int, string?)"/>
    /// derives its rects from a full page extraction, and its caller has almost always just
    /// asked for that very page's text — search highlighting does exactly this, page by page.
    /// Extraction on this backend is dominated by glyph work and word grouping (measured at
    /// roughly 0.4 s for a dense page), so the repeat is the single most expensive redundant
    /// operation on the PdfPig path.
    /// </para>
    /// <para>
    /// One entry, because the access pattern is a pair of calls about one page rather than
    /// random access, and because a real cache belongs at the document level (which
    /// <c>DocumentModel</c> already has) rather than in a stateless service. Keyed by
    /// <i>reference</i> equality on the PDF bytes: callers pass the same long-lived array for
    /// a given document, and hashing megabytes to identify it would cost more than the parse
    /// it saves. <see cref="PageText"/> is immutable, so handing the same instance to two
    /// callers is safe.
    /// </para>
    /// </summary>
    private sealed record CachedPage(byte[] Bytes, int PageIndex, int ViewRotation, string? Password, PageText Text);

    // Written and read from several threads (analysis prep on the pool, search on the UI
    // thread). A single reference swap of an immutable record needs no lock: a racing pair of
    // extractions costs one redundant parse and one of the two results wins, both correct.
    private CachedPage? _lastPage;

    private PageText? TryGetCached(byte[] pdfBytes, int pageIndex, int viewRotation, string? password)
    {
        var cached = Volatile.Read(ref _lastPage);
        return cached is not null
            && ReferenceEquals(cached.Bytes, pdfBytes)
            && cached.PageIndex == pageIndex
            && cached.ViewRotation == viewRotation
            && cached.Password == password
            ? cached.Text
            : null;
    }

    public PageText ExtractPageText(byte[] pdfBytes, int pageIndex, string? password = null)
        => ExtractPageText(pdfBytes, pageIndex, 0, password);

    public PageText ExtractPageText(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null)
    {
        if (TryGetCached(pdfBytes, pageIndex, viewRotation, password) is { } hit) return hit;

        try
        {
            using var doc = PdfDocument.Open(pdfBytes, PdfPigOpen.Options(password));
            if (pageIndex < 0 || pageIndex >= doc.NumberOfPages) return s_empty;

            // PdfPig pages are 1-indexed; Core's IPdfTextService is 0-indexed.
            var page = doc.GetPage(pageIndex + 1);
            var text = RotateBoxes(BuildPageText(page), page.Width, page.Height, viewRotation);
            Volatile.Write(ref _lastPage, new CachedPage(pdfBytes, pageIndex, viewRotation, password, text));
            return text;
        }
        catch (Exception ex)
        {
            RailReaderLogging.Logger.Error($"[PdfPig.Text] Failed to extract text for page {pageIndex}", ex);
            return s_empty;
        }
    }

    public List<List<RectF>> GetTextRangeRects(byte[] pdfBytes, int pageIndex,
        List<(int CharStart, int CharLength)> ranges, string? password = null)
        => GetTextRangeRects(pdfBytes, pageIndex, ranges, 0, password);

    public List<List<RectF>> GetTextRangeRects(byte[] pdfBytes, int pageIndex,
        List<(int CharStart, int CharLength)> ranges, int viewRotation, string? password = null)
    {
        var result = new List<List<RectF>>(ranges.Count);
        for (int i = 0; i < ranges.Count; i++)
            result.Add([]);

        try
        {
            // Goes through ExtractPageText so a highlight query for the page whose text the
            // caller just read reuses that parse instead of repeating it.
            var pageText = ExtractPageText(pdfBytes, pageIndex, viewRotation, password);
            if (pageText.CharBoxes.Count == 0) return result;
            var boxes = pageText.CharBoxes;
            int textLen = pageText.Text.Length;

            for (int i = 0; i < ranges.Count; i++)
            {
                var (start, length) = ranges[i];
                int end = start + length;
                if (start < 0 || length <= 0 || start >= textLen) continue;
                end = Math.Min(end, textLen);

                // Group contiguous boxes on the same visual line into single rects.
                // Same heuristic as PDFium's FPDFText_GetRect would produce: split
                // when the Y-band changes significantly.
                RectF? current = null;
                float currentMidY = 0f;
                float currentLineHeight = 1f;

                foreach (var box in boxes)
                {
                    if (box.Index < start || box.Index >= end) continue;

                    float midY = (box.Top + box.Bottom) / 2f;
                    float lineHeight = Math.Max(1f, box.Bottom - box.Top);

                    if (current is null)
                    {
                        current = new RectF(box.Left, box.Top, box.Right, box.Bottom);
                        currentMidY = midY;
                        currentLineHeight = lineHeight;
                    }
                    else if (Math.Abs(midY - currentMidY) > currentLineHeight * 0.5f)
                    {
                        result[i].Add(current.Value);
                        current = new RectF(box.Left, box.Top, box.Right, box.Bottom);
                        currentMidY = midY;
                        currentLineHeight = lineHeight;
                    }
                    else
                    {
                        var c = current.Value;
                        current = new RectF(
                            Math.Min(c.Left, box.Left),
                            Math.Min(c.Top, box.Top),
                            Math.Max(c.Right, box.Right),
                            Math.Max(c.Bottom, box.Bottom));
                    }
                }
                if (current is not null) result[i].Add(current.Value);
            }

            return result;
        }
        catch (Exception ex)
        {
            RailReaderLogging.Logger.Error($"[PdfPig.Text] Failed range-rects for page {pageIndex}", ex);
            return result;
        }
    }

    /// <summary>
    /// Walks the words returned by PdfPig's
    /// <see cref="NearestNeighbourWordExtractor"/>, flipping each
    /// letter's Y-up → Y-down using the page height, and emits one
    /// <see cref="CharBox"/> per character in the concatenated text.
    /// Ligature glyphs whose <c>Value</c> is multi-char get one box
    /// per char, all pointing at the same glyph rect — matches
    /// PDFium's per-codepoint behaviour so downstream indexing is
    /// identical.
    ///
    /// <para>
    /// PdfPig's raw <c>Letters</c> collection contains only the
    /// visible glyphs from the PDF content stream — no whitespace
    /// tokens — and naive geometry-based gap detection is unreliable
    /// for justified typesetting where the inter-word gap can be
    /// comparable to intra-word kerning. <c>NearestNeighbourWordExtractor</c>
    /// is purpose-built for this problem and handles tight academic
    /// typesetting correctly. Between consecutive extracted words we
    /// insert a synthetic <c>' '</c> if they share a baseline, or
    /// <c>'\n'</c> if they don't. The synthetic chars get
    /// <see cref="CharBox"/>es positioned in the physical gap so
    /// <see cref="PageText.ExtractTextInRect"/> picks them up when the
    /// drag rect spans the surrounding glyphs.
    /// </para>
    /// </summary>
    private static PageText BuildPageText(Page page)
    {
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToList();
        if (words.Count == 0) return s_empty;

        double pageH = page.Height;
        var sb = new StringBuilder(words.Sum(w => w.Letters.Count));
        var boxes = new List<CharBox>(sb.Capacity);
        // Provenance (#155): the same rule as the PDFium backend
        // (OcrProvenance) — our marked-content tag, or invisible letters in our
        // glyphless font when a producer stripped the marks. Other producers'
        // invisible text is not ours to vouch for either way.
        bool fromOcr = HasOcrMark(page.GetMarkedContents());

        // mathabx maths fonts extract as T1 placeholder text (#230): one Letter is one glyph.
        MathabxTextRepair? mathabx = null;
        string? lastFont = null;
        var lastFamily = MathabxGlyphs.Family.None;
        // sb.Length just after the last mathabx glyph: slot 0x20 of each font (¬, ≬, the
        // text-size {) extracts as ' ', which must not pass for word-separating whitespace.
        int mathabxEnd = -1;
        // Per font: does its text map codes by glyph name (no ToUnicode, or a name-derived one)?
        // Only those fonts' text is placeholder text (#231).
        Dictionary<IFont, bool>? byGlyphName = null;

        float prevWordRight = float.NaN;
        float prevWordTop = float.NaN;
        float prevWordBottom = float.NaN;

        foreach (var word in words)
        {
            // Compute the word's flipped bbox once for break-detection
            // against the previous word.
            var (wLeft, wTop, wRight, wBottom) = FlippedAabb(word.BoundingBox, pageH);
            // Displayed glyph angle for the word — synthetic separators inherit it so
            // sideways runs aren't diluted with angle-0 whitespace in majority votes.
            float wordAngle = word.Letters.Count > 0 ? DisplayAngle(word.Letters[0]) : 0f;

            if (!float.IsNaN(prevWordRight))
            {
                // Same visual line ⇔ the two words' vertical extents overlap. Use range
                // overlap rather than a midpoint-distance heuristic: some producers
                // (e.g. SkiaSharp) emit explicit space glyphs whose box is zero-height
                // and anchored at the baseline. Such a box's midpoint sits ~half a
                // glyph-height below adjacent glyph centres, so a midpoint test
                // mis-reads the space boundary as a line break and fragments words
                // ("Page\n \n1\n of 3" instead of "Page 1 of 3"). A small tolerance
                // absorbs the baseline touch and sub-pixel jitter.
                const float lineTol = 2f;
                float overlapTop    = Math.Max(wTop, prevWordTop);
                float overlapBottom = Math.Min(wBottom, prevWordBottom);
                bool sameLine = overlapTop <= overlapBottom + lineTol;

                // PDFs that encode spacing as explicit ' ' chars in the
                // content stream produce Words whose Letters already
                // contain that whitespace — sometimes as a trailing char
                // of one word, sometimes as a whitespace-only word in
                // its own right. Only inject our synthetic separator if
                // there isn't whitespace already on either side.
                char lastChar  = sb.Length > 0 ? sb[sb.Length - 1] : '\0';
                char firstChar = word.Text.Length > 0 ? word.Text[0] : '\0';
                bool lastIsSpace  = char.IsWhiteSpace(lastChar) && sb.Length != mathabxEnd;
                bool firstIsSpace = char.IsWhiteSpace(firstChar)
                    && MathabxGlyphs.FamilyOf(word.Letters[0].FontName) == MathabxGlyphs.Family.None;
                bool boundaryAlreadyWhitespace = lastIsSpace || firstIsSpace;

                if (sameLine)
                {
                    if (!boundaryAlreadyWhitespace)
                    {
                        int idx = sb.Length;
                        sb.Append(' ');
                        float spaceTop    = Math.Min(prevWordTop, wTop);
                        float spaceBottom = Math.Max(prevWordBottom, wBottom);
                        boxes.Add(new CharBox(idx, prevWordRight, spaceTop, wLeft, spaceBottom, wordAngle));
                    }
                }
                else if (lastChar != '\n')
                {
                    int idx = sb.Length;
                    sb.Append('\n');
                    boxes.Add(new CharBox(idx, prevWordRight, prevWordTop,
                                          prevWordRight + 1f, prevWordBottom, wordAngle));
                }
            }

            foreach (var letter in word.Letters)
            {
                if (!fromOcr && letter.RenderingMode == TextRenderingMode.Neither
                    && letter.FontName?.Contains(OcrProvenance.FontName, StringComparison.Ordinal) == true)
                    fromOcr = true;
                var (left, top, right, bottom) = FlippedAabb(letter.BoundingBox, pageH);
                float angle = DisplayAngle(letter);

                string value = letter.Value ?? "";
                if (value.Length == 0)
                {
                    int index = sb.Length;
                    sb.Append('�');
                    boxes.Add(new CharBox(index, left, top, right, bottom, angle));
                }
                else
                {
                    if (!ReferenceEquals(letter.FontName, lastFont))
                    {
                        lastFont = letter.FontName;
                        lastFamily = MathabxGlyphs.FamilyOf(lastFont);
                    }
                    if (lastFamily != MathabxGlyphs.Family.None)
                    {
                        var font = letter.GetFont();
                        if (MapsByGlyphName(font, lastFamily, ref byGlyphName))
                            (mathabx ??= new()).Add(lastFamily, (object?)font ?? lastFont!, sb.Length, value.Length);
                    }
                    foreach (var ch in value)
                    {
                        int index = sb.Length;
                        sb.Append(ch);
                        boxes.Add(new CharBox(index, left, top, right, bottom, angle));
                    }
                    if (lastFamily != MathabxGlyphs.Family.None) mathabxEnd = sb.Length;
                }
            }

            prevWordRight  = wRight;
            prevWordTop    = wTop;
            prevWordBottom = wBottom;
        }

        string text;
        if (mathabx is null) text = sb.ToString();
        else
        {
            var chars = new char[sb.Length];
            sb.CopyTo(0, chars, chars.Length);
            mathabx.Apply(chars);
            text = new string(chars);
        }
        return new PageText(text, boxes) { FromOcr = fromOcr };
    }

    private static bool MapsByGlyphName(IFont? font, MathabxGlyphs.Family family,
        ref Dictionary<IFont, bool>? cache)
    {
        // No font to ask: assume the usual case (no ToUnicode), as PDFium does when its probe
        // finds nothing, rather than silently dropping the #230 repair.
        if (font is null) return true;
        cache ??= new(ReferenceEqualityComparer.Instance);
        if (!cache.TryGetValue(font, out bool byName))
            cache[font] = byName = !MathabxGlyphs.MapsToSymbols(family, code =>
            {
                // MapsToSymbols asks about every slot, not only codes the page drew; a font
                // that can't answer for one must not fail the whole page's text.
                try { return font.TryGetUnicode(code, out var u) ? u : null; }
                catch (Exception) { return null; }
            });
        return byName;
    }

    /// <summary>True when any letter sits inside an <see cref="OcrProvenance.MarkName"/> marked-content sequence.</summary>
    private static bool HasOcrMark(IReadOnlyList<MarkedContentElement> elements)
    {
        foreach (var el in elements)
        {
            if (el.Tag == OcrProvenance.MarkName && el.Letters.Count > 0) return true;
            if (HasOcrMark(el.Children)) return true;
        }
        return false;
    }

    /// <summary>
    /// Applies the extra view rotation to every char box. Word/line detection in
    /// <see cref="BuildPageText"/> runs in the page's own display frame; the view
    /// rotation is a pure per-box geometry remap, so it composes afterwards.
    /// </summary>
    private static PageText RotateBoxes(PageText pageText, double pageW, double pageH, int viewRotation)
    {
        if (ViewRotationMath.Normalize(viewRotation) == 0 || pageText.CharBoxes.Count == 0)
            return pageText;

        int q = ViewRotationMath.Normalize(viewRotation);
        var rotated = new List<CharBox>(pageText.CharBoxes.Count);
        foreach (var b in pageText.CharBoxes)
        {
            var r = ViewRotationMath.RotateRect(
                new RectF(b.Left, b.Top, b.Right, b.Bottom), pageW, pageH, viewRotation);
            float angle = (b.Angle + 90 * q) % 360;
            rotated.Add(new CharBox(b.Index, r.Left, r.Top, r.Right, r.Bottom, angle));
        }
        return pageText with { CharBoxes = rotated };
    }

    /// <summary>
    /// Displayed glyph angle in clockwise degrees {0, 90, 180, 270}, matching the
    /// PDFium backend's CharBox.Angle convention. PdfPig letters are already in the
    /// page's /Rotate display frame, and TextOrientation maps directly onto the
    /// displayed clockwise angle — calibrated empirically
    /// (tools/rotation-probe-pdfpig): \rotatebox{90} content = Rotate270 (270° CW);
    /// a /Rotate 90 page's upright content = Rotate90 (90° CW) — both matching
    /// PDFium's values exactly. TextOrientation is used rather than
    /// BoundingBox.Rotation because the latter reads 0 for many rotated glyphs
    /// (only ~30% of the fixture table's glyphs report it); the free-angle Other
    /// case falls back to the glyph rotation, negated (PdfPig rotation is
    /// counter-clockwise-positive).
    /// </summary>
    private static float DisplayAngle(Letter letter)
    {
        switch (letter.TextOrientation)
        {
            case TextOrientation.Horizontal: return 0f;
            case TextOrientation.Rotate90: return 90f;
            case TextOrientation.Rotate180: return 180f;
            case TextOrientation.Rotate270: return 270f;
            default:
                int deg = (int)Math.Round(letter.BoundingBox.Rotation / 90.0) * 90;
                return ((-deg) % 360 + 360) % 360;
        }
    }

    /// <summary>
    /// Converts a PdfPig rectangle to a Y-flipped axis-aligned box
    /// (Left, Top, Right, Bottom in page-point space, Y-down).
    /// PdfPig rectangles are <b>oriented</b>: for glyphs rotated by the page
    /// /Rotate attribute or by an in-content rotation, Left/Right and
    /// Top/Bottom follow the glyph's own axes and can come back inverted
    /// (Left &gt; Right), which used to produce degenerate boxes on rotated
    /// text. Taking the min/max over the four corners yields the correct
    /// axis-aligned bounds regardless of glyph orientation. Verified
    /// empirically (tools/rotation-probe-pdfpig): ink coverage 1.000 on all
    /// four /Rotate values and on 90°-rotated in-content text.
    /// </summary>
    private static (float Left, float Top, float Right, float Bottom) FlippedAabb(
        UglyToad.PdfPig.Core.PdfRectangle rect, double pageH)
    {
        double minX = Math.Min(Math.Min(rect.TopLeft.X, rect.TopRight.X),
                               Math.Min(rect.BottomLeft.X, rect.BottomRight.X));
        double maxX = Math.Max(Math.Max(rect.TopLeft.X, rect.TopRight.X),
                               Math.Max(rect.BottomLeft.X, rect.BottomRight.X));
        double minY = Math.Min(Math.Min(rect.TopLeft.Y, rect.TopRight.Y),
                               Math.Min(rect.BottomLeft.Y, rect.BottomRight.Y));
        double maxY = Math.Max(Math.Max(rect.TopLeft.Y, rect.TopRight.Y),
                               Math.Max(rect.BottomLeft.Y, rect.BottomRight.Y));
        return ((float)minX, (float)(pageH - maxY), (float)maxX, (float)(pageH - minY));
    }
}
