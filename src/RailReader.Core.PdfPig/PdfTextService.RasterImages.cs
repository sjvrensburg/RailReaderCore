using RailReader.Core.Models;
using RailReader.Core.Services;
using UglyToad.PdfPig;

namespace RailReader.Core.PdfPig;

/// <summary>
/// Raster-image bounds — the <see cref="IPdfRasterImageService"/> half of the text service, on the
/// same type for the same reason as the rulings: Core discovers it by casting the text service.
/// Bounds come from PdfPig's placed images and are converted to the displayed frame with the
/// flip-and-rotate the text and ruling paths use.
/// </summary>
public sealed partial class PdfTextService : IPdfRasterImageService
{
    public IReadOnlyList<BBox> ExtractRasterImages(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null)
    {
        try
        {
            using var doc = PdfDocument.Open(pdfBytes, PdfPigOpen.Options(password));
            if (pageIndex < 0 || pageIndex >= doc.NumberOfPages) return [];

            var page = doc.GetPage(pageIndex + 1);
            double pageH = page.Height;
            var images = new List<BBox>();
            foreach (var image in page.GetImages())
            {
                var b = image.BoundingBox;
                // PdfPig is bottom-left origin, Y-up; Core is top-left, Y-down.
                var rect = new RectF((float)b.Left, (float)(pageH - b.Top), (float)b.Right, (float)(pageH - b.Bottom));
                if (viewRotation != 0)
                    rect = ViewRotationMath.RotateRect(rect, page.Width, page.Height, viewRotation);
                float w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
                if (w > 0 && h > 0)
                    images.Add(new BBox(rect.Left, rect.Top, w, h));
            }
            return images;
        }
        catch (Exception ex)
        {
            RailReaderLogging.Logger.Error($"[PdfPig.Images] Failed to extract raster images for page {pageIndex}", ex);
            return [];
        }
    }
}
