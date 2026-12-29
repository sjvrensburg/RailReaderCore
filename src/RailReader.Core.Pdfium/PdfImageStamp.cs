using System.Runtime.InteropServices;
using System.Text;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// An <see cref="ImageAnnotation"/> as a PDF <c>/Stamp</c> whose appearance is one image object: how it is
/// written and read back. The caller holds <see cref="PdfiumGate.Lock"/>.
/// </summary>
internal static class PdfImageStamp
{
    /// <summary>
    /// The image object of a stamp RailReader wrote, or zero. Another program's stamp ("Approved", a
    /// scanned signature) is never taken for one: it may hold more than the model can carry, so it stays
    /// out of the model and untouched in the PDF.
    /// </summary>
    internal static IntPtr ImageObjectOf(IntPtr annot)
    {
        if (!FPDFAnnot_HasKey(annot, PdfAnnotationWriter.OriginMarkKey) || FPDFAnnot_GetObjectCount(annot) != 1) return IntPtr.Zero;
        var obj = FPDFAnnot_GetObject(annot, 0);
        return obj != IntPtr.Zero && FPDFPageObj_GetType(obj) == FPDF_PAGEOBJ_IMAGE ? obj : IntPtr.Zero;
    }

    /// <summary>Gives a new stamp (whose /Rect is set) the image as its appearance.</summary>
    internal static bool Fill(IntPtr doc, IntPtr annot, ImageAnnotation image, in PageTransform tx)
    {
        var obj = FPDFPageObj_NewImageObj(doc);
        if (obj == IntPtr.Zero) return false;
        if (!(IsJpeg(image.Data) ? LoadJpeg(obj, image.Data) : LoadPng(obj, image.Data)))
        {
            FPDFPageObj_Destroy(obj);
            RailReaderLogging.Logger.Error($"[PdfImageStamp] Could not embed a {image.Data.Length}-byte image");
            return false;
        }
        // An image object fills the unit square, origin at the picture's bottom left. Placing its corners
        // where the page shows them keeps the picture upright on a page with /Rotate.
        var (ox, oy) = tx.PageToPdf(image.X, image.Y + image.H);
        var (rx, ry) = tx.PageToPdf(image.X + image.W, image.Y + image.H);
        var (ux, uy) = tx.PageToPdf(image.X, image.Y);
        var matrix = new FsMatrix { A = rx - ox, B = ry - oy, C = ux - ox, D = uy - oy, E = ox, F = oy };
        FPDFPageObj_SetMatrix(obj, ref matrix);
        if (FPDFAnnot_AppendObject(annot, obj)) return true; // the annotation owns it now
        FPDFPageObj_Destroy(obj);
        return false;
    }

    /// <summary>Reads the picture's size, and the picture itself when <paramref name="doc"/> is given.</summary>
    internal static ImageAnnotation? Read(IntPtr annot, IntPtr doc)
    {
        var obj = ImageObjectOf(annot);
        if (obj == IntPtr.Zero) return null;
        var image = new ImageAnnotation();
        if (FPDFImageObj_GetImagePixelSize(obj, out uint w, out uint h))
            (image.PixelWidth, image.PixelHeight) = ((int)w, (int)h);
        // Unreadable pixels leave Data empty: the annotation still shows (as a frame), so a save doesn't
        // take it for deleted.
        if (doc != IntPtr.Zero) image.Data = ReadJpeg(obj) ?? ReadPixels(doc, obj, image) ?? [];
        return image;
    }

    internal static bool IsJpeg(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);

    private static bool LoadPng(IntPtr obj, byte[] png)
    {
        if (!PngCodec.TryDecode(png, out var bgra, out int width, out int height)) return false;
        bool opaque = true;
        for (int i = 3; i < bgra.Length && opaque; i += 4) opaque = bgra[i] == 255;
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            // BGRx for an opaque picture, so it isn't given a soft mask that masks nothing.
            var bitmap = FPDFBitmap_CreateEx(width, height, opaque ? FPDFBitmap_BGRx : FPDFBitmap_BGRA, pin.AddrOfPinnedObject(), width * 4);
            if (bitmap == IntPtr.Zero) return false;
            try { return FPDFImageObj_SetBitmap(IntPtr.Zero, 0, obj, bitmap); }
            finally { FPDFBitmap_Destroy(bitmap); }
        }
        finally
        {
            pin.Free();
        }
    }

    private static bool LoadJpeg(IntPtr obj, byte[] jpeg)
    {
        GetBlockDelegate getBlock = (_, position, buffer, size) =>
        {
            ulong at = position.Value, n = size.Value;
            if (at > (ulong)jpeg.Length || n > (ulong)jpeg.Length - at) return 0;
            Marshal.Copy(jpeg, (int)at, buffer, (int)n);
            return 1;
        };
        var access = new FpdfFileAccess { FileLen = new CULong((uint)jpeg.Length), GetBlock = Marshal.GetFunctionPointerForDelegate(getBlock) };
        bool ok = FPDFImageObj_LoadJpegFileInline(IntPtr.Zero, 0, obj, ref access); // "inline" copies the data now
        GC.KeepAlive(getBlock);
        return ok;
    }

    private static byte[]? ReadJpeg(IntPtr obj)
    {
        if (FPDFImageObj_GetImageFilterCount(obj) != 1) return null;
        var name = new byte[32];
        var n = FPDFImageObj_GetImageFilter(obj, 0, name, new CULong((uint)name.Length)).Value;
        if (n is 0 or > 32 || Encoding.ASCII.GetString(name, 0, (int)n - 1) != "DCTDecode") return null;
        var length = (ulong)FPDFImageObj_GetImageDataRaw(obj, null, new CULong(0)).Value;
        if (length is 0 or > int.MaxValue) return null;
        var data = new byte[length];
        FPDFImageObj_GetImageDataRaw(obj, data, new CULong((uint)length));
        return IsJpeg(data) ? data : null;
    }

    /// <summary>The pixels, transparency included, as a PNG.</summary>
    private static byte[]? ReadPixels(IntPtr doc, IntPtr obj, ImageAnnotation image)
    {
        int w = image.PixelWidth, h = image.PixelHeight;
        if (w <= 0 || h <= 0 || (long)w * h > PngCodec.MaxPixels) return null;
        // FPDFImageObj_GetBitmap leaves the soft mask out, so render the object, at one unit a pixel. The
        // changed matrix is only this handle's: nothing is saved without FPDFAnnot_UpdateObject.
        var own = FsMatrix.Identity;
        FPDFPageObj_GetMatrix(obj, ref own);
        var pixels = new FsMatrix { A = w, D = h };
        FPDFPageObj_SetMatrix(obj, ref pixels);
        var bitmap = FPDFImageObj_GetRenderedBitmap(doc, IntPtr.Zero, obj);
        FPDFPageObj_SetMatrix(obj, ref own);
        if (bitmap == IntPtr.Zero) return null;
        try
        {
            int bw = FPDFBitmap_GetWidth(bitmap), bh = FPDFBitmap_GetHeight(bitmap), stride = FPDFBitmap_GetStride(bitmap);
            int format = FPDFBitmap_GetFormat(bitmap);
            if (bw < w || bh < h || format is not (FPDFBitmap_BGRA or FPDFBitmap_BGRx or FPDFBitmap_BGRA_Premul)) return null;
            var bgra = new byte[w * h * 4];
            var scan = FPDFBitmap_GetBuffer(bitmap);
            for (int y = 0; y < h; y++) Marshal.Copy(scan + y * stride, bgra, y * w * 4, w * 4);
            for (int i = 0; i < bgra.Length; i += 4)
            {
                int a = bgra[i + 3];
                if (format == FPDFBitmap_BGRx) bgra[i + 3] = 255;
                else if (format == FPDFBitmap_BGRA_Premul && a is > 0 and < 255)
                    for (int c = 0; c < 3; c++) bgra[i + c] = (byte)Math.Min(255, (bgra[i + c] * 255 + a / 2) / a);
            }
            return PngCodec.Encode(bgra, w, h);
        }
        finally
        {
            FPDFBitmap_Destroy(bitmap);
        }
    }
}
