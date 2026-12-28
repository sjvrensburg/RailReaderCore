using System.Runtime.InteropServices;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Extracts clickable link regions from PDF pages via PDFium P/Invoke.
/// Returns links in page-point space (origin top-left, Y-down).
/// </summary>
public sealed class PdfLinkService : IPdfLinkService
{

    private static readonly List<PdfLink> s_empty = [];

    // Reuses one parsed document across per-page link extraction calls.
    // Guarded by PdfiumGate.Lock; see CachedPdfDocument for the lifetime contract.
    private readonly CachedPdfDocument _docCache = new();

    public List<PdfLink> ExtractPageLinks(byte[] pdfBytes, int pageIndex, string? password = null)
        => ExtractPageLinks(pdfBytes, pageIndex, 0, password);

    public List<PdfLink> ExtractPageLinks(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null)
    {
        lock (PdfiumGate.Lock)
        {
            // May be the first PDFium touch in headless use — see PdfTextService.
            PdfiumResolver.EnsureLibraryInitialized();

            IntPtr page = IntPtr.Zero;

            try
            {
                // Read path is fail-soft: a wrong/missing password yields IntPtr.Zero and an
                // empty result rather than throwing (the open boundary validated the password).
                // The write/open paths use LoadDocumentChecked to throw instead.
                // The document handle is cached across per-page calls (owned by
                // _docCache — do not close it here).
                IntPtr doc = _docCache.GetOrLoad(pdfBytes, password);
                if (doc == IntPtr.Zero)
                {
                    PdfLoadLog.DocumentFailed(pdfBytes);
                    return s_empty;
                }

                page = FPDF_LoadPage(doc, pageIndex);
                if (page == IntPtr.Zero)
                {
                    PdfLoadLog.PageFailed(pdfBytes, pageIndex);
                    return s_empty;
                }

                var tx = GetPageTransform(page, viewRotation);
                var links = new List<PdfLink>();
                // Destinations can target other pages with their own /Rotate; cache
                // each target page's transform so repeated links stay cheap.
                var destTransforms = new Dictionary<int, PageTransform> { [pageIndex] = tx };

                int startPos = 0;
                while (FPDFLink_Enumerate(page, ref startPos, out IntPtr linkAnnot))
                {
                    if (!FPDFLink_GetAnnotRect(linkAnnot, out FsRectF fsRect))
                        continue;

                    var rect = ToPageRect(fsRect, tx);

                    var dest = ResolveDestination(doc, linkAnnot, destTransforms, viewRotation);
                    if (dest is null) continue;

                    links.Add(new PdfLink { Rect = rect, Destination = dest });
                }

                return links;
            }
            catch (Exception ex)
            {
                RailReaderLogging.Logger.Error($"[PdfLink] Failed to extract links for page {pageIndex}", ex);
                return s_empty;
            }
            finally
            {
                if (page != IntPtr.Zero) FPDF_ClosePage(page);
            }
        }
    }

    public List<NamedDestination> ExtractNamedDestinations(byte[] pdfBytes, string? password = null)
    {
        lock (PdfiumGate.Lock)
        {
            PdfiumResolver.EnsureLibraryInitialized();
            try
            {
                IntPtr doc = _docCache.GetOrLoad(pdfBytes, password);
                if (doc == IntPtr.Zero)
                {
                    PdfLoadLog.DocumentFailed(pdfBytes);
                    return [];
                }

                uint count = FPDF_CountNamedDests(doc);
                var result = new List<NamedDestination>((int)Math.Min(count, 4096));
                var transforms = new Dictionary<int, PageTransform>();
                for (int i = 0; i < count; i++)
                {
                    // First call sizes the buffer (bytes, UTF-16LE incl. terminator); the second
                    // fills it. PDFium sets buflen to -1 if the entry can't be read.
                    var len = new CLong(0);
                    IntPtr dest = FPDF_GetNamedDest(doc, i, IntPtr.Zero, ref len);
                    long size = (long)len.Value;
                    if (dest == IntPtr.Zero || size <= 2 || size > 1 << 20) continue;

                    IntPtr buf = Marshal.AllocHGlobal((int)size);
                    string name;
                    try
                    {
                        len = new CLong((nint)size);
                        dest = FPDF_GetNamedDest(doc, i, buf, ref len);
                        if (dest == IntPtr.Zero || (long)len.Value <= 2) continue;
                        name = Marshal.PtrToStringUni(buf, (int)((long)len.Value / 2 - 1));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }

                    int pageIdx = FPDFDest_GetDestPageIndex(doc, dest);
                    if (pageIdx < 0) continue;
                    result.Add(new NamedDestination
                    {
                        Name = name,
                        Destination = MakePageDestination(doc, dest, pageIdx, transforms, 0),
                    });
                }
                return result;
            }
            catch (Exception ex)
            {
                RailReaderLogging.Logger.Error("[PdfLink] Failed to extract named destinations", ex);
                return [];
            }
        }
    }

    private static PdfLinkDestination? ResolveDestination(IntPtr doc, IntPtr link,
        Dictionary<int, PageTransform> destTransforms, int viewRotation)
    {
        // Try direct destination first (most internal links)
        IntPtr dest = FPDFLink_GetDest(doc, link);
        if (dest != IntPtr.Zero)
        {
            int pageIdx = FPDFDest_GetDestPageIndex(doc, dest);
            if (pageIdx >= 0)
                return MakePageDestination(doc, dest, pageIdx, destTransforms, viewRotation);
        }

        // Fall back to action
        IntPtr action = FPDFLink_GetAction(link);
        if (action == IntPtr.Zero) return null;

        uint actionType = FPDFAction_GetType(action);
        switch (actionType)
        {
            case PDFACTION_GOTO:
                dest = FPDFAction_GetDest(doc, action);
                if (dest != IntPtr.Zero)
                {
                    int pageIdx = FPDFDest_GetDestPageIndex(doc, dest);
                    if (pageIdx >= 0)
                        return MakePageDestination(doc, dest, pageIdx, destTransforms, viewRotation);
                }
                break;

            case PDFACTION_URI:
                uint len = FPDFAction_GetURIPath(doc, action, IntPtr.Zero, 0);
                if (len > 0)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)len);
                    try
                    {
                        FPDFAction_GetURIPath(doc, action, buf, len);
                        // PDFium returns the raw URI bytes (7-bit ASCII per spec, but
                        // UTF-8 in the wild). Decode as UTF-8 explicitly —
                        // Marshal.PtrToStringAnsi would use the system codepage on
                        // Windows and mojibake non-ASCII URIs.
                        var uriBytes = new byte[(int)len - 1];
                        Marshal.Copy(buf, uriBytes, 0, uriBytes.Length);
                        string uri = System.Text.Encoding.UTF8.GetString(uriBytes).TrimEnd('\0');
                        if (!string.IsNullOrWhiteSpace(uri))
                            return new UriDestination { Uri = uri };
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
                break;
        }

        return null;
    }

    private static PageDestination MakePageDestination(IntPtr doc, IntPtr dest, int pageIdx,
        Dictionary<int, PageTransform> destTransforms, int viewRotation)
    {
        float? pdfX = null, pdfY = null;
        if (FPDFDest_GetLocationInPage(dest, out int hasX, out int hasY, out _,
                out float x, out float y, out _))
        {
            if (hasX != 0) pdfX = x;
            if (hasY != 0) pdfY = y;
        }

        // Pre-resolve the target position into the destination page's page-point
        // space (CropBox- and /Rotate-aware) so navigation needs no PDF-space math.
        float? pageX = null, pageY = null;
        if ((pdfX is not null || pdfY is not null) &&
            TryGetTransform(doc, pageIdx, destTransforms, viewRotation, out var tx))
        {
            var (px, py) = tx.PdfToPage(pdfX ?? 0, pdfY ?? 0);
            // On 90°/270° pages each displayed axis derives from the other PDF axis;
            // only publish an axis whose source coordinate was actually specified.
            bool haveForX = tx.AxesSwapped ? pdfY is not null : pdfX is not null;
            bool haveForY = tx.AxesSwapped ? pdfX is not null : pdfY is not null;
            if (haveForX) pageX = px;
            if (haveForY) pageY = py;
        }

        return new PageDestination
        {
            PageIndex = pageIdx, PdfX = pdfX, PdfY = pdfY, PageX = pageX, PageY = pageY,
        };
    }

    private static bool TryGetTransform(IntPtr doc, int pageIdx,
        Dictionary<int, PageTransform> cache, int viewRotation, out PageTransform tx)
    {
        if (cache.TryGetValue(pageIdx, out tx)) return true;

        IntPtr page = FPDF_LoadPage(doc, pageIdx);
        if (page == IntPtr.Zero) return false;
        try
        {
            tx = GetPageTransform(page, viewRotation);
            cache[pageIdx] = tx;
            return true;
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// Converts an FsRectF from PDF user space (Y-up, unrotated MediaBox) to a
    /// normalized RectF in displayed page-point space.
    /// </summary>
    private static RectF ToPageRect(FsRectF fsRect, PageTransform tx)
    {
        var (l, t, r, b) = tx.PdfRectToPage(fsRect.Left, fsRect.Bottom, fsRect.Right, fsRect.Top);
        return new RectF(l, t, r, b).Normalized();
    }
}
