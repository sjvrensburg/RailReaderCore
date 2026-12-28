using RailReader.Core;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Extracts per-page text and character bounding boxes from PDFs via PDFium P/Invoke.
/// Relies on PDFtoImage having already loaded the native pdfium library.
/// </summary>
public sealed partial class PdfTextService : IPdfTextService
{

    private static readonly PageText s_empty = new("", []);

    // Reuses one parsed document across the per-page call bursts issued by the
    // analysis pipeline (ExtractPageText once per analysed page). Guarded by
    // PdfiumGate.Lock; see CachedPdfDocument for the lifetime contract.
    private readonly CachedPdfDocument _docCache = new();

    // Per-page OCR-provenance results for the cached document, so repeat
    // extractions (Export and other direct callers bypass DocumentModel's
    // text cache) do not rescan every page object each time. Keyed by the
    // same bytes-identity contract as CachedPdfDocument; guarded by the gate.
    private byte[]? _ocrFlagBytes;
    private string? _ocrFlagPassword;
    private readonly Dictionary<int, bool> _ocrFlags = new();

    private bool CachedFromOcr(byte[] pdfBytes, string? password, int pageIndex, IntPtr page)
    {
        if (!ReferenceEquals(_ocrFlagBytes, pdfBytes) || _ocrFlagPassword != password)
        {
            _ocrFlags.Clear();
            _ocrFlagBytes = pdfBytes;
            _ocrFlagPassword = password;
        }
        if (_ocrFlags.TryGetValue(pageIndex, out bool cached)) return cached;
        bool fromOcr = false;
        try
        {
            fromOcr = PdfTextLayerWriter.PageHasOcrLayer(page);
            // Only a successful scan is cached: a transient failure must not
            // cement "native" for this page for the document's lifetime.
            _ocrFlags[pageIndex] = fromOcr;
        }
        catch { /* provenance is best-effort; never lose the extracted text */ }
        return fromOcr;
    }

    /// <summary>
    /// Extracts all text and per-character bounding boxes for a given page.
    /// PDFium returns coordinates in PDF user space (origin bottom-left, Y-up).
    /// This method converts them to page-point space (origin top-left, Y-down)
    /// matching BBox and the overlay layers.
    /// </summary>
    public PageText ExtractPageText(byte[] pdfBytes, int pageIndex, string? password = null)
        => ExtractPageText(pdfBytes, pageIndex, 0, password);

    public PageText ExtractPageText(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null)
    {
        return WithTextPage(pdfBytes, pageIndex, viewRotation, password, s_empty, "extract text",
            (page, textPage, tx) =>
            {
                int charCount = FPDFText_CountChars(textPage);
                if (charCount <= 0)
                    return s_empty;

                // Build text character-by-character using FPDFText_GetUnicode to ensure
                // 1:1 index correspondence with FPDFText_GetCharBox.
                var textChars = new char[charCount];
                var charBoxes = new List<CharBox>(charCount);
                for (int i = 0; i < charCount; i++)
                {
                    uint unicode = FPDFText_GetUnicode(textPage, i);
                    textChars[i] = unicode <= 0xFFFF ? (char)unicode : '\uFFFD';

                    // Displayed glyph angle: PDFium reports the content-stream angle
                    // only (unaffected by /Rotate \u2014 see the binding note), so compose
                    // the page/view rotation to get the as-displayed clockwise angle.
                    float rad = FPDFText_GetCharAngle(textPage, i);
                    int contentDeg = (int)Math.Round(rad * 180.0 / Math.PI / 90.0) * 90;
                    float angle = ((contentDeg + 90 * tx.Rotation) % 360 + 360) % 360;

                    double left = 0, right = 0, bottom = 0, top = 0;
                    if (FPDFText_GetCharBox(textPage, i, ref left, ref right, ref bottom, ref top))
                    {
                        var (l, t, r, b) = tx.PdfRectToPage(left, bottom, right, top);
                        charBoxes.Add(new CharBox(i, l, t, r, b, angle));
                    }
                    else
                    {
                        charBoxes.Add(new CharBox(i, 0, 0, 0, 0, angle));
                    }
                }
                // mathabx maths fonts extract as T1 placeholder text (#230); one char for one.
                CollectMathabxGlyphs(textPage, textChars)?.Apply(textChars);
                string text = new string(textChars);

                return new PageText(text, charBoxes)
                {
                    FromOcr = CachedFromOcr(pdfBytes, password, pageIndex, page),
                };
            });
    }

    /// <summary>
    /// Uses PDFium's FPDFText_CountRects/GetRect to get visual bounding rectangles
    /// for character ranges on a page. Returns rects in page-point space (origin top-left, Y-down),
    /// adjusted for CropBox offset so highlights align with the rendered page.
    /// </summary>
    public List<List<RectF>> GetTextRangeRects(byte[] pdfBytes, int pageIndex,
        List<(int CharStart, int CharLength)> ranges, string? password = null)
        => GetTextRangeRects(pdfBytes, pageIndex, ranges, 0, password);

    public List<List<RectF>> GetTextRangeRects(byte[] pdfBytes, int pageIndex,
        List<(int CharStart, int CharLength)> ranges, int viewRotation, string? password = null)
    {
        var result = new List<List<RectF>>(ranges.Count);
        for (int i = 0; i < ranges.Count; i++)
            result.Add([]);

        return WithTextPage(pdfBytes, pageIndex, viewRotation, password, result, "get text range rects",
            (page, textPage, tx) =>
            {
                for (int i = 0; i < ranges.Count; i++)
                {
                    var (charStart, charLength) = ranges[i];
                    int rectCount = FPDFText_CountRects(textPage, charStart, charLength);
                    for (int r = 0; r < rectCount; r++)
                    {
                        double left = 0, top = 0, right = 0, bottom = 0;
                        if (FPDFText_GetRect(textPage, r, ref left, ref top, ref right, ref bottom))
                        {
                            var (l, t, rr, b) = tx.PdfRectToPage(left, bottom, right, top);
                            result[i].Add(new RectF(l, t, rr, b));
                        }
                    }
                }

                return result;
            });
    }

    /// <summary>
    /// Loads a PDFium document and text page from in-memory PDF bytes, invokes
    /// <paramref name="action"/> with the text page handle and CropBox transform,
    /// then tears everything down in a finally block.
    /// Returns <paramref name="defaultValue"/> if the document, page, or text page
    /// fails to load (logged by <see cref="PdfLoadLog"/>), or if an exception is thrown.
    /// </summary>
    private T WithTextPage<T>(byte[] pdfBytes, int pageIndex, int viewRotation, string? password, T defaultValue,
        string operationName, Func<IntPtr, IntPtr, PageTransform, T> action)
    {
        lock (PdfiumGate.Lock)
        {
            // Text extraction can be the first PDFium touch (headless/library use
            // before any render) — initialise defensively like PdfAnnotationReader;
            // FPDF_InitLibrary is idempotent and this is a cheap flag check after
            // the first call.
            PdfiumResolver.EnsureLibraryInitialized();

            IntPtr page = IntPtr.Zero;
            IntPtr textPage = IntPtr.Zero;

            try
            {
                // Read path is fail-soft: a wrong/missing password yields IntPtr.Zero and the
                // default (empty) result rather than throwing — this runs on the render hot
                // path, and the open boundary already validated the password. The write/open
                // paths use LoadDocumentChecked to throw instead.
                // The document handle is cached across per-page calls (owned by
                // _docCache — do not close it here).
                IntPtr doc = _docCache.GetOrLoad(pdfBytes, password);
                if (doc == IntPtr.Zero)
                {
                    PdfLoadLog.DocumentFailed(pdfBytes);
                    return defaultValue;
                }

                page = FPDF_LoadPage(doc, pageIndex);
                if (page == IntPtr.Zero)
                {
                    PdfLoadLog.PageFailed(pdfBytes, pageIndex);
                    return defaultValue;
                }

                var tx = GetPageTransform(page, viewRotation);

                textPage = FPDFText_LoadPage(page);
                if (textPage == IntPtr.Zero)
                {
                    PdfLoadLog.TextPageFailed(pdfBytes, pageIndex);
                    return defaultValue;
                }

                return action(page, textPage, tx);
            }
            catch (Exception ex)
            {
                RailReaderLogging.Logger.Error($"[PdfText] Failed to {operationName} for page {pageIndex}", ex);
                return defaultValue;
            }
            finally
            {
                if (textPage != IntPtr.Zero) FPDFText_ClosePage(textPage);
                if (page != IntPtr.Zero) FPDF_ClosePage(page);
            }
        }
    }
}
