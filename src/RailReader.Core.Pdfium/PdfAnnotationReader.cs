using System.Globalization;
using System.Runtime.InteropServices;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Reads native PDF markup annotations (Acrobat review comments and the like)
/// from a document's /Annots dictionaries and maps them to Core's annotation
/// model. Geometry is returned in page-point space (origin top-left, Y-down),
/// the inverse of the transform used by the annotation export/write path.
///
/// Read-only. Link and Popup annotations are skipped — links are served by
/// <see cref="IPdfLinkService"/>, and popups are companion objects whose
/// content is carried by their parent markup annotation.
/// </summary>
public sealed class PdfAnnotationReader
{
    /// <summary>
    /// Reads every supported markup annotation in the document into an
    /// <see cref="AnnotationFile"/> keyed by page index. Marks each result
    /// <see cref="AnnotationSource.InPdf"/>. Never throws — on failure it logs
    /// and returns whatever was read so far (possibly empty).
    /// </summary>
    public AnnotationFile Read(byte[] pdfBytes, string? password = null)
    {
        var file = new AnnotationFile();

        // The annotation store can be queried before any SkiaPdfService is
        // constructed, so PDFium may not have been initialised by PDFtoImage yet.
        PdfiumResolver.EnsureLibraryInitialized();

        lock (PdfiumGate.Lock)
        {
            IntPtr doc = IntPtr.Zero;
            GCHandle pinned = default;
            try
            {
                pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
                doc = FPDF_LoadMemDocument(pinned.AddrOfPinnedObject(), pdfBytes.Length, password);
                if (doc == IntPtr.Zero)
                {
                    PdfLoadLog.DocumentFailed(pdfBytes);
                    return file;
                }

                int pageCount = FPDF_GetPageCount(doc);
                for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
                {
                    IntPtr page = FPDF_LoadPage(doc, pageIndex);
                    if (page == IntPtr.Zero)
                    {
                        PdfLoadLog.PageFailed(pdfBytes, pageIndex);
                        continue;
                    }
                    try
                    {
                        var pageAnnots = ReadPage(page, doc);
                        if (pageAnnots.Count > 0)
                            file.Pages[pageIndex] = pageAnnots;
                    }
                    finally
                    {
                        FPDF_ClosePage(page);
                    }
                }
            }
            catch (Exception ex)
            {
                RailReaderLogging.Logger.Error("[PdfAnnotationReader] Failed to read annotations", ex);
            }
            finally
            {
                if (doc != IntPtr.Zero) FPDF_CloseDocument(doc);
                if (pinned.IsAllocated) pinned.Free();
            }
        }

        return file;
    }

    private static List<Annotation> ReadPage(IntPtr page, IntPtr doc)
    {
        var result = new List<Annotation>();
        var tx = GetPageTransform(page);

        int count = FPDFPage_GetAnnotCount(page);
        for (int i = 0; i < count; i++)
        {
            IntPtr annot = FPDFPage_GetAnnot(page, i);
            if (annot == IntPtr.Zero) continue;
            try
            {
                var mapped = ReadSingle(annot, tx, doc);
                if (mapped is not null) result.Add(mapped);
            }
            finally
            {
                FPDFPage_CloseAnnot(annot);
            }
        }

        return result;
    }

    /// <summary>
    /// Maps one already-open PDFium annotation handle to a Core annotation (with
    /// metadata), or null for unsupported subtypes. Shared with the reconciling writer.
    /// Caller owns the handle and holds <see cref="PdfiumGate.Lock"/>.
    /// </summary>
    /// <param name="doc">The document, to read an image annotation's picture too; zero leaves
    /// <see cref="ImageAnnotation.Data"/> empty, which is all a comparison needs.</param>
    internal static Annotation? ReadSingle(IntPtr annot, in PageTransform tx, IntPtr doc = default)
    {
        int subtype = FPDFAnnot_GetSubtype(annot);
        var mapped = Map(annot, subtype, tx, doc);
        if (mapped is null) return null;
        ApplyCommonMetadata(annot, mapped);
        return mapped;
    }

    /// <summary>
    /// False for an annotation of a subtype the reader maps but which it leaves out all the same: ink
    /// with no points, and a stamp that isn't an image annotation of RailReader's. The writer must not take its absence from the model for a deletion (#254).
    /// </summary>
    internal static bool IsSurfaced(IntPtr annot)
        => FPDFAnnot_GetSubtype(annot) switch
        {
            FPDF_ANNOT_INK => ReadInkStrokeLengths(annot).Count > 0,
            FPDF_ANNOT_STAMP => PdfImageStamp.ImageObjectOf(annot) != IntPtr.Zero,
            _ => true,
        };

    /// <summary>The number of points in each non-empty stroke, in the order <see cref="ReadInk"/> joins them.</summary>
    internal static List<int> ReadInkStrokeLengths(IntPtr annot)
    {
        var lengths = new List<int>();
        int pathCount = FPDFAnnot_GetInkListCount(annot);
        for (uint p = 0; p < pathCount; p++)
            if (FPDFAnnot_GetInkListPath(annot, p, null, 0) is > 0 and var n) lengths.Add((int)n);
        return lengths;
    }

    private static Annotation? Map(IntPtr annot, int subtype, in PageTransform tx, IntPtr doc)
    {
        switch (subtype)
        {
            case FPDF_ANNOT_HIGHLIGHT:
                return new HighlightAnnotation { Rects = ReadQuads(annot, tx) };
            case FPDF_ANNOT_UNDERLINE:
                return new UnderlineAnnotation { Rects = ReadQuads(annot, tx) };
            case FPDF_ANNOT_STRIKEOUT:
                return new StrikeOutAnnotation { Rects = ReadQuads(annot, tx) };
            case FPDF_ANNOT_SQUIGGLY:
                return new SquigglyAnnotation { Rects = ReadQuads(annot, tx) };

            case FPDF_ANNOT_TEXT:
            {
                var (x, y, _, _) = ReadRect(annot, tx);
                return new TextNoteAnnotation { X = x, Y = y };
            }
            case FPDF_ANNOT_CARET:
            {
                var (x, y, w, h) = ReadRect(annot, tx);
                return new CaretAnnotation { X = x, Y = y, W = w, H = h };
            }
            case FPDF_ANNOT_FREETEXT:
            {
                var (x, y, w, h) = ReadRect(annot, tx);
                var ft = new FreeTextAnnotation { X = x, Y = y, W = w, H = h };
                // FreeText carries its text colour and point size in /DA (not /C), so parse
                // it back for a faithful round-trip — the inverse of PdfAnnotationWriter's
                // BuildFreeTextDa. Sets Color/ColorComponents (honoured over the GetColor
                // fallback in ApplyCommonMetadata) and FontSize.
                ApplyFreeTextDa(ft, ReadAnnotString(annot, "DA"));
                return ft;
            }
            case FPDF_ANNOT_SQUARE:
            {
                var (x, y, w, h) = ReadRect(annot, tx);
                var rect = new RectAnnotation { X = x, Y = y, W = w, H = h };
                if (FPDFAnnot_GetBorder(annot, out _, out _, out float bw)) rect.StrokeWidth = bw;
                // /IC (interior colour) present ⇒ filled. (GetColor(INTERIOR) returns a default
                // even when /IC is absent, so test the key directly.)
                rect.Filled = FPDFAnnot_HasKey(annot, "IC");
                return rect;
            }
            case FPDF_ANNOT_INK:
            {
                var points = ReadInk(annot, tx);
                if (points.Count == 0) return null;
                var ink = new FreehandAnnotation { Points = points, StrokeLengths = ReadInkStrokeLengths(annot) };
                if (FPDFAnnot_GetBorder(annot, out _, out _, out float bw) && bw > 0) ink.StrokeWidth = bw;
                return ink;
            }

            case FPDF_ANNOT_STAMP:
            {
                if (PdfImageStamp.Read(annot, doc) is not { } image) return null;
                (image.X, image.Y, image.W, image.H) = ReadRect(annot, tx);
                return image;
            }

            // Link → IPdfLinkService; Popup → companion of its parent; everything else
            // is preserved untouched on save but not surfaced as an editable annotation.
            default:
                return null;
        }
    }

    /// <summary>Reads QuadPoints into page-space rectangles for text-markup annotations.</summary>
    private static List<HighlightRect> ReadQuads(IntPtr annot, in PageTransform tx)
    {
        var rects = new List<HighlightRect>();
        nuint quadCount = FPDFAnnot_CountAttachmentPoints(annot);
        for (nuint q = 0; q < quadCount; q++)
        {
            if (!FPDFAnnot_GetAttachmentPoints(annot, q, out FsQuadPointsF quad))
                continue;

            // Quad ordering can vary; derive the bounds defensively.
            float pdfLeft = Math.Min(Math.Min(quad.X1, quad.X2), Math.Min(quad.X3, quad.X4));
            float pdfRight = Math.Max(Math.Max(quad.X1, quad.X2), Math.Max(quad.X3, quad.X4));
            float pdfBottom = Math.Min(Math.Min(quad.Y1, quad.Y2), Math.Min(quad.Y3, quad.Y4));
            float pdfTop = Math.Max(Math.Max(quad.Y1, quad.Y2), Math.Max(quad.Y3, quad.Y4));

            var (l, t, r, b) = tx.PdfRectToPage(pdfLeft, pdfBottom, pdfRight, pdfTop);
            rects.Add(new HighlightRect(l, t, r - l, b - t));
        }
        return rects;
    }

    /// <summary>Reads /Rect into page-space (X,Y top-left, W, H). Normalises inverted rects.</summary>
    private static (float X, float Y, float W, float H) ReadRect(IntPtr annot, in PageTransform tx)
    {
        if (!FPDFAnnot_GetRect(annot, out FsRectF r))
            return (0, 0, 0, 0);

        float pdfLeft = Math.Min(r.Left, r.Right);
        float pdfRight = Math.Max(r.Left, r.Right);
        float pdfBottom = Math.Min(r.Bottom, r.Top);
        float pdfTop = Math.Max(r.Bottom, r.Top);

        var (l, t, rt, b) = tx.PdfRectToPage(pdfLeft, pdfBottom, pdfRight, pdfTop);
        return (l, t, rt - l, b - t);
    }

    private static List<PointF> ReadInk(IntPtr annot, in PageTransform tx)
    {
        var points = new List<PointF>();
        int pathCount = FPDFAnnot_GetInkListCount(annot);
        for (uint p = 0; p < pathCount; p++)
        {
            uint n = FPDFAnnot_GetInkListPath(annot, p, null, 0);
            if (n == 0) continue;
            var buffer = new FsPointF[n];
            FPDFAnnot_GetInkListPath(annot, p, buffer, n);
            foreach (var pt in buffer)
            {
                var (x, y) = tx.PdfToPage(pt.X, pt.Y);
                points.Add(new PointF(x, y));
            }
        }
        return points;
    }

    private static void ApplyCommonMetadata(IntPtr annot, Annotation a)
    {
        a.Source = AnnotationSource.InPdf;
        a.Flags = FPDFAnnot_GetFlags(annot);
        a.Author = ReadAnnotString(annot, "T");
        a.Subject = ReadAnnotString(annot, "Subj");
        a.NativeId = ReadAnnotString(annot, "NM");
        a.WrittenByRailReader = FPDFAnnot_HasKey(annot, PdfAnnotationWriter.OriginMarkKey);
        a.CreatedUtc = ParsePdfDate(ReadAnnotString(annot, "CreationDate"));
        a.ModifiedUtc = ParsePdfDate(ReadAnnotString(annot, "M"));
        a.State = ParseReviewState(ReadAnnotString(annot, "StateModel"), ReadAnnotString(annot, "State"));

        // /Contents is the note body. Text-markup annotations leave it null when the
        // reviewer attached no comment; FreeText/Text always carry it.
        a.Contents = ReadAnnotString(annot, "Contents");

        // Opacity: /CA (constant alpha). Default opaque when absent.
        a.Opacity = FPDFAnnot_GetNumberValue(annot, "CA", out float ca) ? ca : 1.0f;

        // Colour: /C via PDFium. Returns false when the annotation carries a baked
        // /AP appearance stream (true for most Acrobat output) — in that case leave
        // ColorComponents null and fall back to a per-subtype default colour.
        // A subtype reader may already have resolved the colour (FreeText carries its text
        // colour in /DA, not /C — and PDFium's GetColor even reports a bogus black for a
        // FreeText with no /C). Honour that over /C; otherwise read /C, then fall back.
        if (a.ColorComponents is not null)
        {
            // keep the subtype-resolved colour (e.g. FreeText /DA)
        }
        else if (FPDFAnnot_GetColor(annot, FPDFANNOT_COLORTYPE_COLOR,
                out uint r, out uint g, out uint b, out _))
        {
            a.ColorComponents = [r / 255f, g / 255f, b / 255f];
            a.Color = ColorUtils.ToHexColor(r / 255f, g / 255f, b / 255f);
        }
        else if (a is CaretAnnotation && FillColorOfAppearance(annot) is { } fill)
        {
            // A caret is all fill, so its appearance's first fill colour is its colour — the way to
            // read back a caret RailReader wrote (it always carries its own /AP) and most others.
            a.ColorComponents = fill;
            a.Color = ColorUtils.ToHexColor(fill[0], fill[1], fill[2]);
        }
        else
        {
            // No /C (e.g. a baked /AP stream hides it) — fall back to a per-subtype default.
            a.Color = DefaultColorFor(a);
        }

        // Reply linkage: /IRT points at the parent annotation; carry its /NM.
        IntPtr parent = FPDFAnnot_GetLinkedAnnot(annot, "IRT");
        if (parent != IntPtr.Zero)
        {
            try { a.InReplyTo = ReadAnnotString(parent, "NM"); }
            finally { FPDFPage_CloseAnnot(parent); }
            a.ReplyType = string.Equals(ReadAnnotString(annot, "RT"), "Group", StringComparison.Ordinal)
                ? AnnotationReplyType.Group : AnnotationReplyType.Reply;
        }
    }

    /// <summary>The first DeviceRGB/Gray fill colour (<c>r g b rg</c> / <c>g g</c>) in the normal appearance, or null.</summary>
    internal static float[]? FillColorOfAppearance(IntPtr annot)
    {
        uint len = FPDFAnnot_GetAP(annot, FPDF_ANNOT_APPEARANCEMODE_NORMAL, IntPtr.Zero, 0);
        if (len <= 2 || len > 1 << 20) return null;
        var buffer = Marshal.AllocHGlobal((int)len);
        string content;
        try
        {
            FPDFAnnot_GetAP(annot, FPDF_ANNOT_APPEARANCEMODE_NORMAL, buffer, len);
            content = Marshal.PtrToStringUni(buffer, (int)(len / 2) - 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return FillColorOfContent(content);
    }

    internal static float[]? FillColorOfContent(string content)
    {
        var t = content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        for (int i = 0; i < t.Length; i++)
        {
            if (t[i] == "rg" && i >= 3 && F(t[i - 3], out var r) && F(t[i - 2], out var g) && F(t[i - 1], out var b))
                return [Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1)];
            if (t[i] == "g" && i >= 1 && F(t[i - 1], out var gray))
                return [Math.Clamp(gray, 0, 1), Math.Clamp(gray, 0, 1), Math.Clamp(gray, 0, 1)];
        }
        return null;
    }

    /// <summary>
    /// Parses a FreeText /DA (default appearance) string for its font size (<c>… Tf</c>) and
    /// text colour (<c>… rg</c>/<c>… g</c>/<c>… k</c>), applying both to <paramref name="ft"/>.
    /// The inverse of <c>PdfAnnotationWriter.BuildFreeTextDa</c>; tolerant of operand order
    /// and unknown operators.
    /// </summary>
    private static void ApplyFreeTextDa(FreeTextAnnotation ft, string? da)
    {
        if (string.IsNullOrWhiteSpace(da)) return;
        var t = da.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        static bool F(string s, out float v)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        void SetColor(float r, float g, float b)
        {
            r = Math.Clamp(r, 0, 1); g = Math.Clamp(g, 0, 1); b = Math.Clamp(b, 0, 1);
            ft.ColorComponents = [r, g, b];
            ft.Color = ColorUtils.ToHexColor(r, g, b);
        }

        for (int i = 0; i < t.Length; i++)
        {
            switch (t[i])
            {
                case "Tf" when i >= 1 && F(t[i - 1], out float sz) && sz > 0:
                    ft.FontSize = sz;
                    break;
                case "g" when i >= 1 && F(t[i - 1], out float gray):
                    SetColor(gray, gray, gray);
                    break;
                case "rg" when i >= 3 && F(t[i - 3], out float cr) && F(t[i - 2], out float cg) && F(t[i - 1], out float cb):
                    SetColor(cr, cg, cb);
                    break;
                case "k" when i >= 4 && F(t[i - 4], out float c) && F(t[i - 3], out float m) && F(t[i - 2], out float y) && F(t[i - 1], out float kk):
                    SetColor((1 - c) * (1 - kk), (1 - m) * (1 - kk), (1 - y) * (1 - kk));
                    break;
            }
        }
    }

    // Mirrors AnnotationInteractionHandler.AnnotationColors / DefaultColorIndices — the fixed
    // five-colour palette every colour-capable tool authors from — so a PDF-native annotation
    // with no readable /C falls back to a colour the palette can actually reproduce.
    private static string DefaultColorFor(Annotation a) => a switch
    {
        HighlightAnnotation or TextNoteAnnotation => "#FFFF00", // yellow
        UnderlineAnnotation or SquigglyAnnotation => "#00A000", // green
        StrikeOutAnnotation => "#FF0000", // red
        RectAnnotation => "#0066FF", // blue
        FreeTextAnnotation => "#000000", // black
        _ => "#FFFF00", // yellow
    };

    private static ReviewState ParseReviewState(string? stateModel, string? state)
    {
        if (!string.Equals(stateModel, "Review", StringComparison.OrdinalIgnoreCase))
            return ReviewState.None;
        return state switch
        {
            "Accepted" => ReviewState.Accepted,
            "Rejected" => ReviewState.Rejected,
            "Cancelled" => ReviewState.Cancelled,
            "Completed" => ReviewState.Completed,
            _ => ReviewState.None,
        };
    }

    /// <summary>
    /// Parses a PDF date string ("D:YYYYMMDDHHmmSS±HH'mm'") into a DateTimeOffset.
    /// Tolerates truncated forms (date-only, no timezone). Returns null on failure.
    /// </summary>
    internal static DateTimeOffset? ParsePdfDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal)) s = s[2..];
        if (s.Length < 4) return null;

        try
        {
            int year = int.Parse(s.AsSpan(0, 4), CultureInfo.InvariantCulture);
            int month = s.Length >= 6 ? int.Parse(s.AsSpan(4, 2), CultureInfo.InvariantCulture) : 1;
            int day = s.Length >= 8 ? int.Parse(s.AsSpan(6, 2), CultureInfo.InvariantCulture) : 1;
            int hour = s.Length >= 10 ? int.Parse(s.AsSpan(8, 2), CultureInfo.InvariantCulture) : 0;
            int min = s.Length >= 12 ? int.Parse(s.AsSpan(10, 2), CultureInfo.InvariantCulture) : 0;
            int sec = s.Length >= 14 ? int.Parse(s.AsSpan(12, 2), CultureInfo.InvariantCulture) : 0;

            var offset = TimeSpan.Zero;
            int tzStart = 14;
            if (s.Length > tzStart)
            {
                char sign = s[tzStart];
                if (sign is '+' or '-')
                {
                    // ±HH'mm'
                    var rest = s[(tzStart + 1)..].Replace("'", "");
                    int oh = rest.Length >= 2 ? int.Parse(rest.AsSpan(0, 2), CultureInfo.InvariantCulture) : 0;
                    int om = rest.Length >= 4 ? int.Parse(rest.AsSpan(2, 2), CultureInfo.InvariantCulture) : 0;
                    offset = new TimeSpan(oh, om, 0);
                    if (sign == '-') offset = -offset;
                }
                else if (sign == 'Z')
                {
                    offset = TimeSpan.Zero;
                }
            }

            return new DateTimeOffset(year, month, day, hour, min, sec, offset);
        }
        catch
        {
            return null;
        }
    }
}
