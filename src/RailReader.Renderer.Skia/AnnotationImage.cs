using RailReader.Core.Models;
using RailReader.Core.Services;
using SkiaSharp;

namespace RailReader.Renderer.Skia;

/// <summary>Turns a picture in any format Skia reads into an <see cref="ImageAnnotation"/>.</summary>
public static class AnnotationImage
{
    /// <summary>Larger pictures are scaled down to this: a photo of the whole page still prints well, and
    /// the PDF doesn't grow by tens of megabytes.</summary>
    public const int MaxPixels = 8_000_000;

    // Skia decodes into memory first, so a file that claims to be enormous is refused, not scaled.
    private const long MaxSourcePixels = 200_000_000;

    /// <summary>
    /// The picture in <paramref name="encoded"/> (PNG, JPEG, WebP, BMP, GIF's first frame…) as an unplaced
    /// annotation, or null when it isn't one. A JPEG that needs no change is kept as it is; anything else
    /// is encoded afresh, without its metadata.
    /// </summary>
    public static ImageAnnotation? Create(byte[] encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        using var stream = new SKMemoryStream(encoded);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;
        long pixels = (long)codec.Info.Width * codec.Info.Height;
        if (pixels is <= 0 or > MaxSourcePixels) return null;

        bool jpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        if (jpeg && codec.EncodedOrigin == SKEncodedOrigin.TopLeft && pixels <= MaxPixels && IsPlainJpeg(encoded))
            return new ImageAnnotation { Data = encoded, PixelWidth = codec.Info.Width, PixelHeight = codec.Info.Height };

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var decoded = new SKBitmap();
        if (!decoded.TryAllocPixels(info)) return null;
        if (codec.GetPixels(info, decoded.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;

        using var upright = Orient(decoded, codec.EncodedOrigin);
        var source = upright ?? decoded;
        double scale = Math.Min(1, Math.Sqrt(MaxPixels / (double)pixels));
        int w = Math.Max(1, (int)(source.Width * scale)), h = Math.Max(1, (int)(source.Height * scale));
        using var scaled = scale < 1
            ? source.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, source.AlphaType, source.ColorSpace), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            : null;
        return Encode(scaled ?? source, jpeg);
    }

    private static ImageAnnotation? Encode(SKBitmap bitmap, bool asJpeg)
    {
        byte[] data;
        if (asJpeg)
        {
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            if (encoded is null) return null;
            data = encoded.ToArray();
        }
        else
        {
            // Straight alpha is what both PNG and PDFium want.
            var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888,
                bitmap.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul, bitmap.ColorSpace);
            var pixels = new byte[info.BytesSize];
            unsafe
            {
                fixed (byte* p = pixels)
                {
                    using var pixmap = bitmap.PeekPixels();
                    if (pixmap is null || !pixmap.ReadPixels(info, (nint)p, info.RowBytes)) return null;
                }
            }
            data = PngCodec.Encode(pixels, bitmap.Width, bitmap.Height);
        }
        return new ImageAnnotation { Data = data, PixelWidth = bitmap.Width, PixelHeight = bitmap.Height };
    }

    /// <summary>The bitmap turned the way its EXIF orientation says (phone photos), or null when it is upright.</summary>
    private static SKBitmap? Orient(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return null;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        float w = bitmap.Width, h = bitmap.Height;
        var turned = new SKBitmap(new SKImageInfo(swap ? bitmap.Height : bitmap.Width, swap ? bitmap.Width : bitmap.Height,
            SKColorType.Bgra8888, bitmap.AlphaType, bitmap.ColorSpace));
        using var canvas = new SKCanvas(turned);
        canvas.Clear(SKColors.Transparent);
        // Maps a stored pixel (x, y) to where it belongs: x' = a·x + b·y + c, y' = d·x + e·y + f.
        canvas.SetMatrix(origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            _ => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1), // LeftBottom
        });
        canvas.DrawBitmap(bitmap, 0, 0);
        return turned;
    }

    /// <summary>
    /// One or three 8-bit components and no Adobe marker: what a PDF viewer shows as the file does. A CMYK
    /// JPEG's inks are often stored inverted, and an Adobe marker can say the colours are not YCbCr.
    /// </summary>
    private static bool IsPlainJpeg(ReadOnlySpan<byte> jpeg)
    {
        bool plain = false;
        for (int pos = 2; pos + 4 <= jpeg.Length;)
        {
            if (jpeg[pos] != 0xFF) return false;
            int marker = jpeg[pos + 1];
            if (marker == 0xFF) { pos++; continue; }
            if (marker == 0xDA) return plain; // the picture itself starts
            int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
            if (length < 2 || pos + 2 + length > jpeg.Length) return false;
            if (marker == 0xEE) return false; // APP14: Adobe
            // SOF0–SOF2: baseline, extended, progressive.
            if (marker is >= 0xC0 and <= 0xC2) plain = length >= 8 && jpeg[pos + 4] == 8 && jpeg[pos + 9] is 1 or 3;
            pos += 2 + length;
        }
        return false;
    }

    /// <summary>Decodes an annotation's picture for drawing, or null when it can't be (or is absurdly large).</summary>
    internal static SKImage? Decode(byte[] data)
    {
        if (data.Length == 0) return null;
        using var stream = new SKMemoryStream(data);
        using var codec = SKCodec.Create(stream);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > PngCodec.MaxPixels) return null;
        using var bitmap = SKBitmap.Decode(codec);
        return bitmap is null ? null : SKImage.FromBitmap(bitmap);
    }
}
