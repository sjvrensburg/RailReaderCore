using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

public sealed partial class PdfTextService
{
    /// <summary>
    /// Finds the characters a page's mathabx fonts drew (issue #230, see <see cref="MathabxGlyphs"/>),
    /// one entry per glyph. Null when the page uses none. Caller holds <see cref="PdfiumGate.Lock"/>.
    /// </summary>
    private static MathabxTextRepair? CollectMathabxGlyphs(IntPtr textPage, char[] text)
    {
        MathabxTextRepair? repair = null;
        Dictionary<IntPtr, (MathabxGlyphs.Family Family, string? Name)>? fonts = null;
        IntPtr lastObj = IntPtr.Zero;
        var family = MathabxGlyphs.Family.None;
        string? name = null;

        for (int i = 0; i < text.Length;)
        {
            // A synthesised space or line break can report its neighbour's text object.
            if (FPDFText_IsGenerated(textPage, i) != 0) { i++; continue; }
            IntPtr obj = FPDFText_GetTextObject(textPage, i);
            if (obj == IntPtr.Zero) { i++; continue; }
            if (obj != lastObj)
            {
                lastObj = obj;
                IntPtr font = FPDFTextObj_GetFont(obj);
                fonts ??= [];
                if (!fonts.TryGetValue(font, out var f))
                {
                    string? baseName = ReadFontBaseName(font);
                    // PDFium strips the subset tag, so two embedded subsets (a figure's own
                    // TeX-matha10 beside the text's) share a base name: key by the handle too,
                    // or one font's real ToUnicode would exempt the other.
                    fonts[font] = f = (MathabxGlyphs.FamilyOf(baseName), $"{baseName}@{font:x}");
                }
                (family, name) = f;
            }
            if (family == MathabxGlyphs.Family.None) { i++; continue; }

            int length = GlyphLength(textPage, text, i, obj);
            (repair ??= new()).Add(family, name!, i, length);
            i += length;
        }
        return repair;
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
