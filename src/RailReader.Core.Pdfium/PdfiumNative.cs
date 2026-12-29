using System.Runtime.InteropServices;

namespace RailReader.Core.Services;

/// <summary>
/// Centralised PDFium P/Invoke declarations.
/// </summary>
internal static class PdfiumNative
{
    private const string Lib = "pdfium";

    // Library lifecycle. FPDF_InitLibrary is idempotent in PDFium (guarded by a
    // global flag), so calling it is safe even when PDFtoImage has already
    // initialised the library.
    [DllImport(Lib)] internal static extern void FPDF_InitLibrary();

    // Document
    // The password is FPDF_BYTESTRING and PDFium tries UTF-8 first (required for
    // AES-256/R6 documents). Marshal explicitly as UTF-8: the default (no CharSet)
    // is ANSI, which is UTF-8 on Unix but the active system codepage on Windows —
    // non-ASCII passwords would be mis-encoded and spuriously rejected there.
    [DllImport(Lib)] internal static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    // Loads lazily from a path: PDFium parses the header, xref and trailer and reads objects on
    // demand, so a document-level question (the signature count) costs a few KB of I/O rather
    // than the whole file. The path is FPDF_STRING, decoded as UTF-8 by PDFium on every platform
    // (Windows included — it converts to a wide path itself). The handle holds the file open;
    // callers close it before returning so no lock outlives the probe.
    [DllImport(Lib)] internal static extern IntPtr FPDF_LoadDocument(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filePath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Lib)] internal static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Lib)] internal static extern int FPDF_GetSignatureCount(IntPtr document);
    // Document Info dictionary entry (Title, Author, ...): byte length incl. the UTF-16LE terminator.
    [DllImport(Lib)] internal static extern uint FPDF_GetMetaText(IntPtr document,
        [MarshalAs(UnmanagedType.LPStr)] string tag, IntPtr buffer, uint buflen);

    // FPDF_GetLastError returns the failure reason for the most recent load on this
    // thread. Only meaningful immediately after a load returned IntPtr.Zero.
    // Declared as uint, NOT ulong: PDFium's C signature is `unsigned long`, which is
    // 32-bit on Windows (LLP64) and 64-bit on Linux/macOS (LP64). The error codes are
    // tiny and returned in EAX, so reading 32 bits is correct on both ABIs — whereas
    // marshalling as a 64-bit ulong on Windows reads the undefined upper half of RAX
    // and can make the == FPDF_ERR_PASSWORD comparison spuriously fail.
    [DllImport(Lib)] internal static extern uint FPDF_GetLastError();

    // FPDF_ERR_* codes (subset). 4 = the document is password-protected and the
    // supplied password was missing or incorrect.
    internal const uint FPDF_ERR_PASSWORD = 4;
    // 2 = the file could not be found or opened (as opposed to 3 = parsed but malformed).
    internal const uint FPDF_ERR_FILE = 2;

    /// <summary>
    /// Loads a document from pinned bytes, translating a PDFium password failure into
    /// a <see cref="PdfPasswordRequiredException"/>. Returns <see cref="IntPtr.Zero"/>
    /// for every other load failure so the caller can apply its own fallback (graceful
    /// empty result vs. throw). Must be called inside <see cref="PdfiumGate.Lock"/>.
    /// </summary>
    internal static IntPtr LoadDocumentChecked(IntPtr data, int size, string? password, string? filePath = null)
    {
        var doc = FPDF_LoadMemDocument(data, size, password);
        if (doc == IntPtr.Zero && FPDF_GetLastError() == FPDF_ERR_PASSWORD)
            throw new PdfPasswordRequiredException(!string.IsNullOrEmpty(password), filePath);
        return doc;
    }

    // Pages
    [DllImport(Lib)] internal static extern int FPDF_GetPageCount(IntPtr document);
    [DllImport(Lib)] internal static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);
    [DllImport(Lib)] internal static extern void FPDF_ClosePage(IntPtr page);

    // Rendering into a caller-owned buffer (tiled page render, issue #147). FPDFBitmap_CreateEx wraps
    // `firstScan` without copying, so a band of a larger bitmap is rendered by pointing it at the
    // band's first row with the full bitmap's stride. Format 4 = FPDFBitmap_BGRA.
    internal const int FPDFBitmap_BGRx = 3;
    internal const int FPDFBitmap_BGRA = 4;
    internal const int FPDFBitmap_BGRA_Premul = 5;
    [DllImport(Lib)] internal static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format,
        IntPtr firstScan, int stride);
    [DllImport(Lib)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Lib)] internal static extern int FPDFBitmap_GetFormat(IntPtr bitmap);
    [DllImport(Lib)] internal static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
    [DllImport(Lib)] internal static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
    [DllImport(Lib)] internal static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Lib)] internal static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    // Image objects, and an annotation's own page objects (image annotations). FPDFAnnot_AppendObject
    // takes ownership of the object and supports ink and stamp annotations only.
    [DllImport(Lib)] internal static extern int FPDFAnnot_GetObjectCount(IntPtr annot);
    [DllImport(Lib)] internal static extern IntPtr FPDFAnnot_GetObject(IntPtr annot, int index);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_AppendObject(IntPtr annot, IntPtr pageObject);
    [DllImport(Lib)] internal static extern IntPtr FPDFPageObj_NewImageObj(IntPtr document);
    [DllImport(Lib)] internal static extern bool FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr imageObject, IntPtr bitmap);
    [DllImport(Lib)] internal static extern bool FPDFImageObj_LoadJpegFileInline(IntPtr pages, int count, IntPtr imageObject,
        ref FpdfFileAccess fileAccess);
    [DllImport(Lib)] internal static extern bool FPDFImageObj_GetImagePixelSize(IntPtr imageObject, out uint width, out uint height);
    [DllImport(Lib)] internal static extern IntPtr FPDFImageObj_GetRenderedBitmap(IntPtr document, IntPtr page, IntPtr imageObject);
    [DllImport(Lib)] internal static extern int FPDFImageObj_GetImageFilterCount(IntPtr imageObject);
    // The C type is `unsigned long`: 4 bytes on Windows, 8 elsewhere.
    [DllImport(Lib)] internal static extern CULong FPDFImageObj_GetImageFilter(IntPtr imageObject, int index, byte[] buffer, CULong length);
    [DllImport(Lib)] internal static extern CULong FPDFImageObj_GetImageDataRaw(IntPtr imageObject, byte[]? buffer, CULong length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int GetBlockDelegate(IntPtr param, CULong position, IntPtr buffer, CULong size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FpdfFileAccess
    {
        public CULong FileLen;
        public IntPtr GetBlock;
        public IntPtr Param;
    }
    // rotate is in clockwise quarter-turns on top of the page's own /Rotate; flags 0 = no annotations,
    // full anti-aliasing (PDFtoImage's RenderOptions defaults, which RenderPage uses).
    [DllImport(Lib)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page,
        int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [DllImport(Lib)] internal static extern double FPDF_GetPageWidth(IntPtr page);
    [DllImport(Lib)] internal static extern double FPDF_GetPageHeight(IntPtr page);
    [DllImport(Lib)] internal static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Lib)] internal static extern bool FPDFPage_GetCropBox(IntPtr page,
        ref float left, ref float bottom, ref float right, ref float top);
    [DllImport(Lib)] internal static extern bool FPDFPage_GetMediaBox(IntPtr page,
        ref float left, ref float bottom, ref float right, ref float top);

    // Bookmarks
    [DllImport(Lib)] internal static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr document, IntPtr bookmark);
    [DllImport(Lib)] internal static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr document, IntPtr bookmark);
    [DllImport(Lib)] internal static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, IntPtr buffer, uint buflen);
    [DllImport(Lib)] internal static extern IntPtr FPDFBookmark_GetDest(IntPtr document, IntPtr bookmark);
    [DllImport(Lib)] internal static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
    [DllImport(Lib)] internal static extern IntPtr FPDFAction_GetDest(IntPtr document, IntPtr action);
    [DllImport(Lib)] internal static extern int FPDFDest_GetDestPageIndex(IntPtr document, IntPtr dest);

    // Links
    [DllImport(Lib)] internal static extern bool FPDFLink_Enumerate(IntPtr page, ref int startPos, out IntPtr linkAnnot);
    [DllImport(Lib)] internal static extern bool FPDFLink_GetAnnotRect(IntPtr linkAnnot, out FsRectF rect);
    [DllImport(Lib)] internal static extern IntPtr FPDFLink_GetDest(IntPtr document, IntPtr link);
    [DllImport(Lib)] internal static extern IntPtr FPDFLink_GetAction(IntPtr link);
    [DllImport(Lib)] internal static extern uint FPDFAction_GetType(IntPtr action);
    [DllImport(Lib)] internal static extern uint FPDFAction_GetURIPath(IntPtr document, IntPtr action, IntPtr buffer, uint buflen);
    [DllImport(Lib)] internal static extern IntPtr FPDFLink_GetLinkAtPoint(IntPtr page, double x, double y);
    [DllImport(Lib)] internal static extern bool FPDFDest_GetLocationInPage(IntPtr dest,
        out int hasXVal, out int hasYVal, out int hasZoomVal,
        out float x, out float y, out float zoom);

    // Named destinations. buflen is a C `long*` (32-bit on Windows, 64-bit on Linux) — hence CLong.
    [DllImport(Lib)] internal static extern uint FPDF_CountNamedDests(IntPtr document);
    [DllImport(Lib)] internal static extern IntPtr FPDF_GetNamedDest(IntPtr document, int index,
        IntPtr buffer, ref CLong buflen);

    // PDFium action types
    internal const uint PDFACTION_GOTO = 1;      // Internal "go to destination"
    internal const uint PDFACTION_REMOTEGOTO = 2; // Remote "go to destination" (another PDF)
    internal const uint PDFACTION_URI = 3;        // Open a URI
    internal const uint PDFACTION_LAUNCH = 4;     // Launch an application

    [StructLayout(LayoutKind.Sequential)]
    internal struct FsRectF
    {
        public float Left;
        public float Bottom;
        public float Right;
        public float Top;
    }

    /// <summary>
    /// Computes the PDF-user-space ↔ page-point-space transform for a loaded page,
    /// honouring both the CropBox offset and the page's /Rotate attribute.
    /// PDFium geometry APIs (char boxes, annotation rects, link rects) return
    /// coordinates in <b>unrotated</b> MediaBox space, while the rendered pixmap
    /// (and PDFtoImage's GetPageSize) honour /Rotate — so the transform must fold
    /// the rotation in for overlays to line up.
    /// <paramref name="extraQuarterTurns"/> composes an additional user-requested
    /// view rotation (clockwise quarter-turns) on top of the page's own /Rotate.
    /// </summary>
    internal static PageTransform GetPageTransform(IntPtr page, int extraQuarterTurns = 0)
    {
        float left = 0, bottom = 0, right = 0, top = 0;
        float cropLeft = 0, cropBottom = 0;
        double visibleWidth, visibleHeight;
        if (FPDFPage_GetCropBox(page, ref left, ref bottom, ref right, ref top) ||
            FPDFPage_GetMediaBox(page, ref left, ref bottom, ref right, ref top))
        {
            cropLeft = left;
            cropBottom = bottom;
            visibleWidth = right - left;
            visibleHeight = top - bottom;
        }
        else
        {
            // No boxes at all: fall back to the page dimensions, un-rotating them
            // (FPDF_GetPageWidth/Height return display dimensions, i.e. post-/Rotate).
            double w = FPDF_GetPageWidth(page), h = FPDF_GetPageHeight(page);
            bool odd = (FPDFPage_GetRotation(page) & 1) != 0;
            visibleWidth = odd ? h : w;
            visibleHeight = odd ? w : h;
        }

        int rotation = ((FPDFPage_GetRotation(page) + extraQuarterTurns) % 4 + 4) % 4;
        return new PageTransform(cropLeft, cropBottom, (float)visibleWidth, (float)visibleHeight, rotation);
    }

    // Document creation & page copying
    [DllImport(Lib)] internal static extern IntPtr FPDF_CreateNewDocument();
    [DllImport(Lib)] internal static extern bool FPDF_ImportPages(IntPtr destDoc, IntPtr srcDoc,
        [MarshalAs(UnmanagedType.LPStr)] string? pageRange, int insertIndex);
    [DllImport(Lib)] internal static extern bool FPDF_SaveAsCopy(
        IntPtr document, ref FpdfFileWrite fileWrite, uint flags);
    [DllImport(Lib)] internal static extern bool FPDFPage_RemoveAnnot(IntPtr page, int index);

    // FPDF_SaveAsCopy flags
    internal const uint FPDF_INCREMENTAL = 1;
    internal const uint FPDF_NO_INCREMENTAL = 2;
    internal const uint FPDF_REMOVE_SECURITY = 3;

    // Annotation creation
    [DllImport(Lib)] internal static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int subtype);
    [DllImport(Lib)] internal static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_SetRect(IntPtr annot, ref FsRectF rect);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_SetColor(IntPtr annot, int colorType,
        uint r, uint g, uint b, uint a);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_SetBorder(IntPtr annot,
        float horizontalRadius, float verticalRadius, float borderWidth);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_SetFlags(IntPtr annot, int flags);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_SetStringValue(IntPtr annot,
        [MarshalAs(UnmanagedType.LPStr)] string key, IntPtr value);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_AppendAttachmentPoints(
        IntPtr annot, ref FsQuadPointsF quadPoints);
    [DllImport(Lib)] internal static extern int FPDFAnnot_AddInkStroke(
        IntPtr annot, FsPointF[] points, nuint pointCount);

    // Annotation reading (PR 1 — view native annotations)
    [DllImport(Lib)] internal static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Lib)] internal static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Lib)] internal static extern int FPDFPage_GetAnnotIndex(IntPtr page, IntPtr annot);
    [DllImport(Lib)] internal static extern int FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Lib)] internal static extern int FPDFAnnot_GetFlags(IntPtr annot);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_GetRect(IntPtr annot, out FsRectF rect);
    // -1 when the document has no security handler (not encrypted).
    [DllImport(Lib)] internal static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);

    // The appearance stream's content (UTF-16LE, length in bytes incl. terminator); mode 0 = /N.
    [DllImport(Lib)] internal static extern uint FPDFAnnot_GetAP(IntPtr annot, int appearanceMode, IntPtr buffer, uint buflen);
    internal const int FPDF_ANNOT_APPEARANCEMODE_NORMAL = 0;

    [DllImport(Lib)] internal static extern bool FPDFAnnot_GetColor(IntPtr annot, int colorType,
        out uint r, out uint g, out uint b, out uint a);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_GetBorder(IntPtr annot,
        out float horizontalRadius, out float verticalRadius, out float borderWidth);
    [DllImport(Lib)] internal static extern nuint FPDFAnnot_CountAttachmentPoints(IntPtr annot);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_GetAttachmentPoints(IntPtr annot,
        nuint quadIndex, out FsQuadPointsF quadPoints);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_HasKey(IntPtr annot,
        [MarshalAs(UnmanagedType.LPStr)] string key);
    [DllImport(Lib)] internal static extern uint FPDFAnnot_GetStringValue(IntPtr annot,
        [MarshalAs(UnmanagedType.LPStr)] string key, IntPtr buffer, uint buflen);
    [DllImport(Lib)] internal static extern bool FPDFAnnot_GetNumberValue(IntPtr annot,
        [MarshalAs(UnmanagedType.LPStr)] string key, out float value);
    [DllImport(Lib)] internal static extern int FPDFAnnot_GetInkListCount(IntPtr annot);
    [DllImport(Lib)] internal static extern uint FPDFAnnot_GetInkListPath(IntPtr annot,
        uint pathIndex, [Out] FsPointF[]? buffer, uint length);
    [DllImport(Lib)] internal static extern IntPtr FPDFAnnot_GetLinkedAnnot(IntPtr annot,
        [MarshalAs(UnmanagedType.LPStr)] string key);

    /// <summary>
    /// Reads a string-valued annotation entry (e.g. /Contents, /T, /M, /NM, /Subj)
    /// and decodes PDFium's UTF-16LE buffer. Returns null when the key is absent or empty.
    /// </summary>
    internal static string? ReadAnnotString(IntPtr annot, string key)
    {
        // First call with a null buffer to learn the required length (UTF-16LE bytes,
        // including the 2-byte NUL terminator).
        uint len = FPDFAnnot_GetStringValue(annot, key, IntPtr.Zero, 0);
        if (len <= 2) return null; // empty string is just the terminator

        var buffer = Marshal.AllocHGlobal((int)len);
        try
        {
            FPDFAnnot_GetStringValue(annot, key, buffer, len);
            return Marshal.PtrToStringUni(buffer, (int)(len / 2) - 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // Annotation subtype constants (PDFium FPDF_ANNOTATION_SUBTYPE)
    internal const int FPDF_ANNOT_TEXT = 1;
    internal const int FPDF_ANNOT_LINK = 2;
    internal const int FPDF_ANNOT_FREETEXT = 3;
    internal const int FPDF_ANNOT_SQUARE = 5;
    internal const int FPDF_ANNOT_HIGHLIGHT = 9;
    internal const int FPDF_ANNOT_UNDERLINE = 10;
    internal const int FPDF_ANNOT_SQUIGGLY = 11;
    internal const int FPDF_ANNOT_STRIKEOUT = 12;
    internal const int FPDF_ANNOT_STAMP = 13;
    internal const int FPDF_ANNOT_CARET = 14;
    internal const int FPDF_ANNOT_INK = 15;
    internal const int FPDF_ANNOT_POPUP = 16;
    internal const int FPDF_ANNOT_FLAG_PRINT = 4;
    internal const int FPDF_ANNOT_FLAG_NOROTATE = 16;
    internal const int FPDFANNOT_COLORTYPE_COLOR = 0;
    internal const int FPDFANNOT_COLORTYPE_INTERIOR = 1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FsQuadPointsF
    {
        public float X1, Y1, X2, Y2, X3, Y3, X4, Y4;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FsPointF { public float X, Y; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int WriteBlockDelegate(IntPtr self, IntPtr data, uint size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FpdfFileWrite
    {
        public int Version;
        public IntPtr WriteBlock;
    }

    // (Point conversions live on PageTransform; see GetPageTransform.)

    // Text
    [DllImport(Lib)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Lib)] internal static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Lib)] internal static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Lib)] internal static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Lib)] internal static extern bool FPDFText_GetCharBox(IntPtr textPage, int index,
        ref double left, ref double right, ref double bottom, ref double top);
    // Per-char glyph rotation in radians. Empirically (tools/rotation-probe): the
    // value reads as CLOCKWISE degrees of glyph rotation in the page's Y-down
    // display frame at /Rotate 0 — LaTeX \rotatebox{90} (visually 90° CCW) text
    // reports 270°, and /Rotate never affects it (content-stream angle only).
    [DllImport(Lib)] internal static extern float FPDFText_GetCharAngle(IntPtr textPage, int index);
    // 1 for a character PDFium synthesised (an inferred space or line break), 0 for one drawn
    // by the content stream, -1 on error. A synthesised character can still report the
    // neighbouring glyph's text object, so it must be filtered before reading the font.
    [DllImport(Lib)] internal static extern int FPDFText_IsGenerated(IntPtr textPage, int index);
    // The text object that drew the character; owned by the page, not to be destroyed.
    [DllImport(Lib)] internal static extern IntPtr FPDFText_GetTextObject(IntPtr textPage, int index);
    [DllImport(Lib)] internal static extern bool FPDFText_GetCharOrigin(IntPtr textPage, int index,
        out double x, out double y);
    [DllImport(Lib)] internal static extern int FPDFText_CountRects(IntPtr textPage, int startIndex, int count);
    [DllImport(Lib)] internal static extern bool FPDFText_GetRect(IntPtr textPage, int rectIndex,
        ref double left, ref double top, ref double right, ref double bottom);

    // --- Page objects and paths (vector ruling extraction) -------------------------
    // Used by PdfTextService's IPdfRulingService implementation to read a page's table
    // rules from the drawing operators themselves rather than inferring them from dark
    // pixel runs. Read-only: nothing here mutates the document.

    /// <summary>Page-object type constants returned by <see cref="FPDFPageObj_GetType"/>.</summary>
    internal const int FPDF_PAGEOBJ_PATH = 2;
    internal const int FPDF_PAGEOBJ_IMAGE = 3;
    internal const int FPDF_PAGEOBJ_FORM = 5;

    /// <summary>Segment types returned by <see cref="FPDFPathSegment_GetType"/>.</summary>
    internal const int FPDF_SEGMENT_UNKNOWN = -1;
    internal const int FPDF_SEGMENT_LINETO = 0;
    internal const int FPDF_SEGMENT_BEZIERTO = 1;
    internal const int FPDF_SEGMENT_MOVETO = 2;

    /// <summary>PDF transformation matrix, PDFium's <c>FS_MATRIX</c> ([a b c d e f]).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FsMatrix
    {
        public float A, B, C, D, E, F;

        internal static FsMatrix Identity => new() { A = 1, B = 0, C = 0, D = 1, E = 0, F = 0 };

        /// <summary>Applies this matrix to a point in the object's own space.</summary>
        internal readonly (float X, float Y) Apply(float x, float y)
            => (A * x + C * y + E, B * x + D * y + F);

        /// <summary>Returns <c>this ∘ outer</c> — this matrix followed by <paramref name="outer"/>.</summary>
        internal readonly FsMatrix Concat(in FsMatrix outer) => new()
        {
            A = A * outer.A + B * outer.C,
            B = A * outer.B + B * outer.D,
            C = C * outer.A + D * outer.C,
            D = C * outer.B + D * outer.D,
            E = E * outer.A + F * outer.C + outer.E,
            F = E * outer.B + F * outer.D + outer.F,
        };
    }

    [DllImport(Lib)] internal static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Lib)] internal static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Lib)] internal static extern int FPDFPageObj_GetType(IntPtr pageObject);
    [DllImport(Lib)] internal static extern bool FPDFPageObj_GetMatrix(IntPtr pageObject, ref FsMatrix matrix);

    [DllImport(Lib)] internal static extern int FPDFPath_CountSegments(IntPtr path);
    [DllImport(Lib)] internal static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
    // `stroke` is an FPDF_BOOL out-param (4-byte int in C); taken as int rather than
    // ref bool so the marshalling is unambiguous.
    [DllImport(Lib)] internal static extern bool FPDFPath_GetDrawMode(IntPtr path, ref int fillMode, ref int stroke);
    [DllImport(Lib)] internal static extern int FPDFPathSegment_GetType(IntPtr segment);
    [DllImport(Lib)] internal static extern bool FPDFPathSegment_GetPoint(IntPtr segment, ref float x, ref float y);
    [DllImport(Lib)] internal static extern bool FPDFPathSegment_GetClose(IntPtr segment);

    // Form XObjects nest their own object lists; a table drawn inside one is invisible to
    // FPDFPage_GetObject alone.
    [DllImport(Lib)] internal static extern int FPDFFormObj_CountObjects(IntPtr formObject);
    [DllImport(Lib)] internal static extern IntPtr FPDFFormObj_GetObject(IntPtr formObject, uint index);

    // --- Text objects (invisible OCR text layer, issue #155) --------------------
    internal const int FPDF_PAGEOBJ_TEXT = 1;
    internal const int FPDF_TEXTRENDERMODE_INVISIBLE = 3;
    internal const int FPDF_FONT_TRUETYPE = 2;

    [DllImport(Lib)] internal static extern IntPtr FPDFPageObj_NewTextObj(IntPtr document,
        [MarshalAs(UnmanagedType.LPStr)] string font, float fontSize);
    [DllImport(Lib)] internal static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr document,
        IntPtr font, float fontSize);
    [DllImport(Lib)] internal static extern IntPtr FPDFText_LoadStandardFont(IntPtr document,
        [MarshalAs(UnmanagedType.LPStr)] string font);
    [DllImport(Lib)] internal static extern IntPtr FPDFText_LoadFont(IntPtr document,
        byte[] data, uint size, int fontType, int cid);
    [DllImport(Lib)] internal static extern IntPtr FPDFText_LoadCidType2Font(IntPtr document,
        byte[] fontData, uint fontDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string toUnicodeCmap,
        byte[] cidToGidMapData, uint cidToGidMapDataSize);
    [DllImport(Lib)] internal static extern void FPDFFont_Close(IntPtr font);
    [DllImport(Lib)] internal static extern bool FPDFText_SetText(IntPtr textObject, IntPtr text);
    [DllImport(Lib)] internal static extern bool FPDFText_SetCharcodes(IntPtr textObject,
        uint[] charcodes, nuint count);
    [DllImport(Lib)] internal static extern bool FPDFTextObj_SetTextRenderMode(IntPtr textObject, int renderMode);
    [DllImport(Lib)] internal static extern int FPDFTextObj_GetTextRenderMode(IntPtr textObject);
    [DllImport(Lib)] internal static extern IntPtr FPDFTextObj_GetFont(IntPtr textObject);
    [DllImport(Lib)] internal static extern nuint FPDFFont_GetBaseFontName(IntPtr font,
        byte[]? buffer, nuint length);
    // The outline of the glyph the font draws for a Unicode value: looked up through the font's
    // ToUnicode map first, then its encoding (CPDF_SimpleFont::CharCodeFromUnicode). Owned by the
    // font; null when neither finds it. glyph is a uint32 code point (16-bit wchar on Windows).
    [DllImport(Lib)] internal static extern IntPtr FPDFFont_GetGlyphPath(IntPtr font, uint glyph, float fontSize);
    [DllImport(Lib)] internal static extern int FPDFGlyphPath_CountGlyphSegments(IntPtr glyphPath);
    [DllImport(Lib)] internal static extern IntPtr FPDFGlyphPath_GetGlyphPathSegment(IntPtr glyphPath, int index);

    [DllImport(Lib)] internal static extern void FPDFPage_InsertObject(IntPtr page, IntPtr pageObject);
    [DllImport(Lib)] internal static extern bool FPDFPage_RemoveObject(IntPtr page, IntPtr pageObject);
    [DllImport(Lib)] internal static extern void FPDFPageObj_Destroy(IntPtr pageObject);
    [DllImport(Lib)] internal static extern bool FPDFPage_GenerateContent(IntPtr page);
    [DllImport(Lib)] internal static extern bool FPDFPageObj_SetMatrix(IntPtr pageObject, ref FsMatrix matrix);

    // Marked content (provenance tag on OCR text objects)
    [DllImport(Lib)] internal static extern int FPDFPageObj_CountMarks(IntPtr pageObject);
    // index is C `unsigned long` — nuint, as for GetName below.
    [DllImport(Lib)] internal static extern IntPtr FPDFPageObj_GetMark(IntPtr pageObject, nuint index);
    [DllImport(Lib)] internal static extern IntPtr FPDFPageObj_AddMark(IntPtr pageObject,
        [MarshalAs(UnmanagedType.LPStr)] string name);
    // buflen/out_buflen are C `unsigned long` (4 bytes on Windows LLP64, 8 on
    // LP64). nuint is pointer-sized: on Win64 the native side writes only the
    // low 4 bytes of the zero-initialised out slot, which reads back correctly
    // on little-endian; a plain uint out would be overflowed by 4 bytes on LP64.
    [DllImport(Lib)] internal static extern bool FPDFPageObjMark_GetName(IntPtr mark,
        IntPtr buffer, nuint buflen, out nuint outBuflen);

    /// <summary>Reads a content-mark name (UTF-16LE). Returns null on failure.</summary>
    internal static string? ReadMarkName(IntPtr mark)
    {
        if (!FPDFPageObjMark_GetName(mark, IntPtr.Zero, 0, out nuint needed) || needed < 2 || needed > 4096)
            return null;
        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!FPDFPageObjMark_GetName(mark, buffer, needed, out _)) return null;
            return Marshal.PtrToStringUni(buffer, (int)(needed / 2) - 1);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Reads a font's BaseFont name (UTF-8). Returns null on failure.
    /// The reported length is capped: callers only substring-check the name, and
    /// a corrupt font must not be able to force an unbounded allocation.</summary>
    internal static string? ReadFontBaseName(IntPtr font)
    {
        if (font == IntPtr.Zero) return null;
        nuint needed = FPDFFont_GetBaseFontName(font, null, 0);
        if (needed < 2 || needed > 4096) return null;
        var buffer = new byte[needed];
        if (FPDFFont_GetBaseFontName(font, buffer, needed) != needed) return null;
        int len = (int)needed - 1; // trailing NUL included in the count
        return System.Text.Encoding.UTF8.GetString(buffer, 0, Math.Max(0, len));
    }
}
