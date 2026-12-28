using RailReader.Core;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Raster-image bounds for the PDFium backend — the <see cref="IPdfRasterImageService"/> half of
/// the text service. Walks the page object list as the ruling extraction does, descending into
/// form XObjects with their matrices composed. An image object draws the unit square through its
/// matrix, so its bounds are the transformed unit square, converted to the displayed frame by the
/// same <see cref="PageTransform"/> char boxes use.
/// </summary>
public sealed partial class PdfTextService : IPdfRasterImageService
{
    public IReadOnlyList<BBox> ExtractRasterImages(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null)
    {
        lock (PdfiumGate.Lock)
        {
            PdfiumResolver.EnsureLibraryInitialized();

            IntPtr page = IntPtr.Zero;
            try
            {
                IntPtr doc = _docCache.GetOrLoad(pdfBytes, password);
                if (doc == IntPtr.Zero)
                {
                    PdfLoadLog.DocumentFailed(pdfBytes);
                    return [];
                }

                page = FPDF_LoadPage(doc, pageIndex);
                if (page == IntPtr.Zero)
                {
                    PdfLoadLog.PageFailed(pdfBytes, pageIndex);
                    return [];
                }

                var tx = GetPageTransform(page, viewRotation);
                var images = new List<BBox>();
                int count = FPDFPage_CountObjects(page);
                for (int i = 0; i < count; i++)
                    CollectImages(FPDFPage_GetObject(page, i), FsMatrix.Identity, tx, images, depth: 0);
                return images;
            }
            catch (Exception ex)
            {
                RailReaderLogging.Logger.Error($"[PdfImages] Failed to extract raster images for page {pageIndex}", ex);
                return [];
            }
            finally
            {
                if (page != IntPtr.Zero) FPDF_ClosePage(page);
            }
        }
    }

    private static void CollectImages(IntPtr obj, in FsMatrix parent, in PageTransform tx, List<BBox> images, int depth)
    {
        if (obj == IntPtr.Zero) return;

        int type = FPDFPageObj_GetType(obj);
        if (type != FPDF_PAGEOBJ_IMAGE && type != FPDF_PAGEOBJ_FORM) return;

        var own = FsMatrix.Identity;
        if (!FPDFPageObj_GetMatrix(obj, ref own)) own = FsMatrix.Identity;
        var matrix = own.Concat(parent);

        if (type == FPDF_PAGEOBJ_FORM)
        {
            if (depth >= MaxFormDepth) return;
            int inner = FPDFFormObj_CountObjects(obj);
            for (int i = 0; i < inner; i++)
                CollectImages(FPDFFormObj_GetObject(obj, (uint)i), matrix, tx, images, depth + 1);
            return;
        }

        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var (ux, uy) in UnitSquare)
        {
            var (px, py) = matrix.Apply(ux, uy);
            var (x, y) = tx.PdfToPage(px, py);
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        if (right > left && bottom > top)
            images.Add(new BBox(left, top, right - left, bottom - top));
    }

    private static readonly (float X, float Y)[] UnitSquare = [(0, 0), (1, 0), (1, 1), (0, 1)];
}
