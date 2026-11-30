using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

public sealed partial class PdfTextService
{
    /// <summary>
    /// Finds the characters a page's mathabx fonts drew (issue #230, see <see cref="MathabxGlyphs"/>),
    /// one entry per glyph, keeping only fonts whose text maps codes by glyph name (#231). Null when
    /// there is nothing to repair. Caller holds <see cref="PdfiumGate.Lock"/>.
    /// </summary>
    private static MathabxTextRepair? CollectMathabxGlyphs(IntPtr textPage, char[] text)
    {
        Dictionary<IntPtr, MathabxGlyphs.Family>? families = null;
        Dictionary<IntPtr, List<(int Start, int Length)>>? glyphsByFont = null;
        IntPtr lastObj = IntPtr.Zero, font = IntPtr.Zero;
        var family = MathabxGlyphs.Family.None;

        for (int i = 0; i < text.Length;)
        {
            // A synthesised space or line break can report its neighbour's text object.
            if (FPDFText_IsGenerated(textPage, i) != 0) { i++; continue; }
            IntPtr obj = FPDFText_GetTextObject(textPage, i);
            if (obj == IntPtr.Zero) { i++; continue; }
            if (obj != lastObj)
            {
                lastObj = obj;
                font = FPDFTextObj_GetFont(obj);
                families ??= [];
                if (!families.TryGetValue(font, out family))
                    families[font] = family = MathabxGlyphs.FamilyOf(ReadFontBaseName(font));
            }
            if (family == MathabxGlyphs.Family.None) { i++; continue; }

            int length = GlyphLength(textPage, text, i, obj);
            glyphsByFont ??= [];
            (glyphsByFont.TryGetValue(font, out var list) ? list : glyphsByFont[font] = []).Add((i, length));
            i += length;
        }
        if (glyphsByFont is null) return null;

        MathabxTextRepair? repair = null;
        foreach (var (f, glyphs) in glyphsByFont)
        {
            var fam = families![f];
            if (HasTextMapping(f, fam, text, glyphs)) continue;
            repair ??= new();
            foreach (var (start, length) in glyphs) repair.Add(fam, f, start, length);
        }
        return repair;
    }

    /// <summary>
    /// True when the font's text layer maps codes to what they draw rather than by glyph name — a
    /// real ToUnicode — judged from the characters it drew on this page (#231). PDFium can't say
    /// what a font maps or which code a character came from, but <c>FPDFFont_GetGlyphPath</c>
    /// looks a character up through the font's ToUnicode first and its encoding second. So for each
    /// character <c>u</c> the font drew, and each slot <c>d</c> that draws <c>u</c>: if the text
    /// layer maps <c>d</c> to <c>u</c>, the glyph found for <c>u</c> is the one found for
    /// <c>d</c>'s placeholder; by glyph name, <c>u</c> finds the slot T1 names after it instead.
    /// One matching slot settles it. It can miss a mapping (slot 0; a ToUnicode that also maps an
    /// unused code to <c>u</c>, which the reverse lookup finds first; a value other than the
    /// table's symbol, which <see cref="MathabxTextRepair"/> catches instead). It compares
    /// outlines, not glyph identity, so two slots drawn identically would count as a match and
    /// leave the font unrepaired (rare: it takes two identical outlines in one font).
    /// </summary>
    private static bool HasTextMapping(IntPtr font, MathabxGlyphs.Family family, char[] text,
        List<(int Start, int Length)> glyphs)
    {
        var tried = new HashSet<char>();
        foreach (var (start, length) in glyphs)
        {
            if (length != 1 || !tried.Add(text[start])) continue;
            char u = text[start];
            foreach (var (_, placeholder) in MathabxGlyphs.SlotsDrawing(family, [u]))
                if (SameGlyphOutline(font, u, placeholder)) return true;
        }
        return false;
    }

    private static bool SameGlyphOutline(IntPtr font, char a, char b)
    {
        // The path belongs to the font; it is not freed. Size is irrelevant to the comparison.
        IntPtr pa = FPDFFont_GetGlyphPath(font, a, 1f);
        IntPtr pb = FPDFFont_GetGlyphPath(font, b, 1f);
        if (pa == IntPtr.Zero || pb == IntPtr.Zero) return false;
        int n = FPDFGlyphPath_CountGlyphSegments(pa);
        if (n <= 0 || n != FPDFGlyphPath_CountGlyphSegments(pb)) return false;
        for (int k = 0; k < n; k++)
        {
            IntPtr sa = FPDFGlyphPath_GetGlyphPathSegment(pa, k);
            IntPtr sb = FPDFGlyphPath_GetGlyphPathSegment(pb, k);
            float ax = 0, ay = 0, bx = 0, by = 0;
            if (FPDFPathSegment_GetType(sa) != FPDFPathSegment_GetType(sb)
                || FPDFPathSegment_GetClose(sa) != FPDFPathSegment_GetClose(sb)
                || !FPDFPathSegment_GetPoint(sa, ref ax, ref ay)
                || !FPDFPathSegment_GetPoint(sb, ref bx, ref by)
                || ax != bx || ay != by)
                return false;
        }
        return true;
    }

    /// <summary>
    /// How many characters, from <paramref name="start"/>, one glyph produced. PDFium spells a glyph
    /// named for a T1 ligature (<c>/ff</c> … <c>/ffl</c>) out letter by letter, every letter with the
    /// glyph's own origin and box; two glyphs drawn at one origin (a zero-width <c>\not</c> before
    /// its relation) have different boxes and, together, spell no placeholder.
    /// </summary>
    private static int GlyphLength(IntPtr textPage, char[] text, int start, IntPtr obj)
    {
        for (int length = Math.Min(3, text.Length - start); length > 1; length--)
        {
            if (!MathabxGlyphs.IsMultiCharPlaceholder(text.AsSpan(start, length))) continue;
            bool same = true;
            for (int j = start + 1; j < start + length && same; j++)
                same = SameGlyph(textPage, start, j, obj);
            if (same) return length;
        }
        return 1;
    }

    private static bool SameGlyph(IntPtr textPage, int a, int b, IntPtr obj)
    {
        if (FPDFText_IsGenerated(textPage, b) != 0 || FPDFText_GetTextObject(textPage, b) != obj)
            return false;
        if (!FPDFText_GetCharOrigin(textPage, a, out double ax, out double ay)
            || !FPDFText_GetCharOrigin(textPage, b, out double bx, out double by)
            || ax != bx || ay != by)
            return false;
        double al = 0, ar = 0, ab = 0, at = 0, bl = 0, br = 0, bb = 0, bt = 0;
        return FPDFText_GetCharBox(textPage, a, ref al, ref ar, ref ab, ref at)
            && FPDFText_GetCharBox(textPage, b, ref bl, ref br, ref bb, ref bt)
            && al == bl && ar == br && ab == bb && at == bt;
    }
}
