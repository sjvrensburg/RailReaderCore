using System.Runtime.InteropServices;
using System.Text.Json;
using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;
using SkiaSharp;
using Xunit;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Tests;

/// <summary>Pictures placed on a page (<see cref="ImageAnnotation"/>), written as PDF stamps.</summary>
public class ImageAnnotationTests : IDisposable
{
    private static readonly PdfAnnotationWriter Writer = new();
    private static readonly SKColor[] Quadrants = [SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.Yellow];

    private readonly DocumentModel _doc;
    private readonly AnnotationInteractionHandler _handler = new();

    public ImageAnnotationTests()
    {
        var factory = TestFixtures.CreatePdfFactory();
        var path = TestFixtures.GetTestPdfPath();
        _doc = new DocumentModel(path, factory.CreatePdfService(path), factory.CreatePdfTextService(),
            factory.CreatePdfLinkService(), new AppConfig().ToCoreSettings(), new QueuedThreadMarshaller());
        _doc.LoadPageBitmap();
    }

    public void Dispose() => _doc.Dispose();

    private Viewport Vp => _doc.Primary;

    /// <summary>Red, green / blue, yellow quarters, so a turned or mirrored picture shows.</summary>
    private static SKBitmap Picture(int w = 60, int h = 40, bool transparentLeft = false)
    {
        var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, transparentLeft ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = Quadrants[(y < h / 2 ? 0 : 2) + (x < w / 2 ? 0 : 1)];
                bitmap.SetPixel(x, y, transparentLeft && x < w / 2 ? c.WithAlpha((byte)(x * 7 % 256)) : c);
            }
        return bitmap;
    }

    private static byte[] Encoded(SKBitmap bitmap, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static ImageAnnotation Placed(byte[]? data = null, float x = 100, float y = 200, float w = 60, float h = 40)
    {
        using var picture = Picture();
        var image = AnnotationImage.Create(data ?? Encoded(picture))!;
        (image.X, image.Y, image.W, image.H) = (x, y, w, h);
        return image;
    }

    private static ImageAnnotation ReadOne(byte[] pdf) => Assert.IsType<ImageAnnotation>(Assert.Single(AnnotationTestHelpers.ReadBack(pdf)));

    /// <summary>Page 0 as a viewer shows it, annotations included, one pixel a point.</summary>
    private static SKBitmap Render(byte[] pdf)
    {
        lock (PdfiumGate.Lock)
        {
            var pin = GCHandle.Alloc(pdf, GCHandleType.Pinned);
            var doc = LoadDocumentChecked(pin.AddrOfPinnedObject(), pdf.Length, null);
            var page = FPDF_LoadPage(doc, 0);
            try
            {
                var bitmap = new SKBitmap(new SKImageInfo((int)FPDF_GetPageWidth(page), (int)FPDF_GetPageHeight(page), SKColorType.Bgra8888, SKAlphaType.Opaque));
                bitmap.Erase(SKColors.White);
                var target = FPDFBitmap_CreateEx(bitmap.Width, bitmap.Height, FPDFBitmap_BGRA, bitmap.GetPixels(), bitmap.RowBytes);
                const int withAnnotations = 1;
                FPDF_RenderPageBitmap(target, page, 0, 0, bitmap.Width, bitmap.Height, 0, withAnnotations);
                FPDFBitmap_Destroy(target);
                return bitmap;
            }
            finally
            {
                FPDF_ClosePage(page);
                FPDF_CloseDocument(doc);
                pin.Free();
            }
        }
    }

    /// <summary>The picture shows upright in its box: each quarter's middle has that quarter's colour.</summary>
    private static void AssertShown(SKBitmap page, ImageAnnotation image)
    {
        for (int q = 0; q < 4; q++)
        {
            var c = page.GetPixel((int)(image.X + image.W * (q % 2 == 0 ? 0.25f : 0.75f)), (int)(image.Y + image.H * (q < 2 ? 0.25f : 0.75f)));
            Assert.True(Math.Abs(c.Red - Quadrants[q].Red) + Math.Abs(c.Green - Quadrants[q].Green) + Math.Abs(c.Blue - Quadrants[q].Blue) < 60,
                $"quarter {q}: {c}, expected {Quadrants[q]}");
        }
    }

    private static byte[] TurnedPdf(int rotate) => PdfAnnotationIndirectTests.BuildPdf(
        [$"<< /Type /Page /Parent 2 0 R /MediaBox [10 20 410 620] /Rotate {rotate} /Contents 4 0 R >>"],
        ["<< /Length 0 >>\nstream\n\nendstream"]);

    // --- PNG ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PngCodec_AgreesWithSkia(bool alpha)
    {
        using var picture = Picture(61, 43, alpha);
        var pixels = picture.GetPixelSpan().ToArray();

        var ours = PngCodec.Encode(pixels, 61, 43);
        using var bySkia = SKBitmap.Decode(ours, new SKImageInfo(61, 43, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Assert.Equal(pixels, bySkia.GetPixelSpan().ToArray());

        // Skia's encoder uses every row filter.
        Assert.True(PngCodec.TryDecode(Encoded(picture), out var decoded, out int w, out int h));
        Assert.Equal((61, 43), (w, h));
        Assert.Equal(pixels, decoded);
    }

    [Fact]
    public void PngCodec_RefusesDamagedOrEnormousFiles()
    {
        using var picture = Picture();
        var png = Encoded(picture);
        Assert.False(PngCodec.TryDecode(png.AsSpan(0, png.Length / 2), out _, out _, out _));
        var huge = (byte[])png.Clone();
        huge[16] = 0x7F; // width
        Assert.False(PngCodec.TryDecode(huge, out _, out _, out _));
        Assert.False(PngCodec.TryDecode("not a picture"u8, out _, out _, out _));
    }

    // --- Create ---

    [Fact]
    public void Create_KeepsAPlainJpegAndRefusesWhatIsNoPicture()
    {
        using var picture = Picture();
        var jpeg = Encoded(picture, SKEncodedImageFormat.Jpeg);
        var image = AnnotationImage.Create(jpeg)!;
        Assert.Same(jpeg, image.Data);
        Assert.Equal((60, 40), (image.PixelWidth, image.PixelHeight));
        Assert.Null(AnnotationImage.Create("hello"u8.ToArray()));
        Assert.Null(AnnotationImage.Create([]));
    }

    [Fact]
    public void Create_TurnsAPhonePhotoUpright()
    {
        using var picture = Picture();
        var jpeg = Encoded(picture, SKEncodedImageFormat.Jpeg);
        // An EXIF block saying "turn a quarter clockwise" (6), after the start-of-image marker.
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
        var image = AnnotationImage.Create([.. jpeg[..2], .. exif, .. jpeg[2..]])!;

        Assert.Equal((40, 60), (image.PixelWidth, image.PixelHeight));
        using var upright = SKBitmap.Decode(image.Data);
        Assert.True(upright.GetPixel(10, 10).Blue > 200);  // stored bottom left
        Assert.True(upright.GetPixel(30, 10) is { Red: > 200, Green: < 80 }); // stored top left
    }

    [Fact]
    public void Create_ScalesAnOversizePictureDown()
    {
        using var big = new SKBitmap(new SKImageInfo(5000, 2500, SKColorType.Bgra8888, SKAlphaType.Opaque));
        big.Erase(SKColors.Teal);
        var image = AnnotationImage.Create(Encoded(big))!;
        Assert.InRange((long)image.PixelWidth * image.PixelHeight, 7_900_000, AnnotationImage.MaxPixels);
        Assert.Equal(2.0, image.PixelWidth / (double)image.PixelHeight, 2);
    }

    // --- In the PDF ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedPicture_ReadsBackPixelForPixel(bool alpha)
    {
        using var picture = Picture(transparentLeft: alpha);
        var image = Placed(Encoded(picture));
        var back = ReadOne(Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), AnnotationTestHelpers.OnePage(image)));

        Assert.True(image.WrittenByRailReader);
        Assert.Equal(AnnotationSource.InPdf, image.Source);
        Assert.Equal((60, 40), (back.PixelWidth, back.PixelHeight));
        Assert.Equal(100, back.X, 0.01f);
        Assert.Equal(200, back.Y, 0.01f);
        Assert.Equal(60, back.W, 0.01f);
        Assert.Equal(40, back.H, 0.01f);
        Assert.True(PngCodec.TryDecode(image.Data, out var expected, out _, out _));
        Assert.True(PngCodec.TryDecode(back.Data, out var actual, out _, out _));
        for (int i = 0; i < expected.Length; i++)
        {
            // A fully transparent pixel has no colour to keep; a faint one may round.
            int a = expected[i | 3];
            Assert.True(Math.Abs(expected[i] - actual[i]) <= (i % 4 == 3 || a == 255 ? 0 : a == 0 ? 255 : 1 + 255 / a), $"byte {i}: {expected[i]} → {actual[i]} (alpha {a})");
        }
    }

    [Fact]
    public void SavedJpeg_KeepsItsBytes()
    {
        using var picture = Picture();
        var image = Placed(Encoded(picture, SKEncodedImageFormat.Jpeg));
        var pdf = Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), AnnotationTestHelpers.OnePage(image));
        Assert.Equal(image.Data, ReadOne(pdf).Data);
        AssertShown(Render(pdf), image);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Picture_ShowsUprightInOtherViewers_AfterAMoveToo(int rotate)
    {
        var image = Placed();
        var file = AnnotationTestHelpers.OnePage(image);
        var pdf = Writer.WriteReconciled(TurnedPdf(rotate), file);
        AssertShown(Render(pdf), image);

        (image.X, image.Y, image.W, image.H) = (30, 80, 150, 100);
        pdf = Writer.WriteReconciled(pdf, file);
        using var page = Render(pdf);
        AssertShown(page, image);
        Assert.Equal(SKColors.White, page.GetPixel(170, 230)); // only at the new place
        var back = ReadOne(pdf);
        Assert.Equal((30f, 80f), (MathF.Round(back.X, 2), MathF.Round(back.Y, 2)));
        Assert.Equal(image.NativeId, back.NativeId);
    }

    [Fact]
    public void MovingAPictureAgainAndAgain_DoesNotGrowTheFile()
    {
        var random = new Random(1);
        using var noise = new SKBitmap(new SKImageInfo(300, 200, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 300; x++) noise.SetPixel(x, y, new SKColor((uint)random.Next() | 0xFF000000));
        var image = Placed(Encoded(noise));
        var file = AnnotationTestHelpers.OnePage(image);
        var pdf = Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), file);
        int first = pdf.Length;
        for (int i = 0; i < 5; i++)
        {
            image.X += 10;
            pdf = Writer.WriteReconciled(pdf, file);
        }
        Assert.Equal(150, ReadOne(pdf).X, 0.01f);
        Assert.True(pdf.Length < first * 1.1, $"{first} → {pdf.Length} bytes");
    }

    [Fact]
    public void MetadataEdit_KeepsThePictureAndDeletingRemovesIt()
    {
        var image = Placed();
        var file = AnnotationTestHelpers.OnePage(image);
        var pdf = Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), file);
        image.Contents = "the setup";
        pdf = Writer.WriteReconciled(pdf, file);
        Assert.Equal("the setup", ReadOne(pdf).Contents);
        AssertShown(Render(pdf), image);

        file.Pages[0].Clear();
        pdf = Writer.WriteReconciled(pdf, file);
        Assert.Empty(AnnotationTestHelpers.ReadBack(pdf));
        using var page = Render(pdf);
        Assert.NotEqual(SKColors.Red, page.GetPixel(110, 205));
    }

    [Fact]
    public void PictureThatCannotBeRead_IsNotDeletedByASave()
    {
        var pdf = Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), AnnotationTestHelpers.OnePage(Placed()));
        var unread = ReadOne(pdf);
        unread.Data = [];
        (unread.X, unread.Y) = (200, 300);
        pdf = Writer.WriteReconciled(pdf, AnnotationTestHelpers.OnePage(unread));
        Assert.NotEmpty(ReadOne(pdf).Data);
        AssertShown(Render(pdf), unread);
    }

    [Fact]
    public void AnotherProgramsStamp_IsLeftAlone()
    {
        const string stamp = "<< /Type /Annot /Subtype /Stamp /Rect [100 600 200 700] /NM (their-stamp) /Name /Approved /T (Reviewer) >>";
        var pdf = PdfAnnotationIndirectTests.BuildPdf(
            [$"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [{stamp}] /Contents 4 0 R >>"],
            ["<< /Length 0 >>\nstream\n\nendstream"]);
        Assert.Empty(AnnotationTestHelpers.ReadBack(pdf));
        var saved = Writer.WriteReconciled(pdf, AnnotationTestHelpers.OnePage(Placed()));
        Assert.Contains("their-stamp", System.Text.Encoding.Latin1.GetString(saved));
        ReadOne(saved);
    }

    [Fact]
    public void ReplyToAPicture_StaysLinkedAfterAMove()
    {
        var image = Placed();
        image.NativeId = "the-picture";
        var reply = new TextNoteAnnotation { X = 100, Y = 200, Text = "what is this?", InReplyTo = "the-picture" };
        var file = AnnotationTestHelpers.OnePage(image, reply);
        var pdf = Writer.WriteReconciled(AnnotationTestHelpers.PlainPdfBytes(), file);
        image.X += 50;
        pdf = Writer.WriteReconciled(pdf, file);
        var back = AnnotationTestHelpers.ReadBack(pdf);
        Assert.Equal(150, back.OfType<ImageAnnotation>().Single().X, 0.01f);
        Assert.Equal("the-picture", back.OfType<TextNoteAnnotation>().Single().InReplyTo);
    }

    [Fact]
    public void Sidecar_KeepsThePicture()
    {
        var image = Placed();
        var json = JsonSerializer.Serialize(AnnotationTestHelpers.OnePage(image), RailReaderJsonContext.Default.AnnotationFile);
        var back = Assert.IsType<ImageAnnotation>(JsonSerializer.Deserialize(json, RailReaderJsonContext.Default.AnnotationFile)!.Pages[0][0]);
        Assert.Equal(image.Data, back.Data);
        Assert.Equal((image.X, image.W, image.PixelWidth), (back.X, back.W, back.PixelWidth));
    }

    [Fact]
    public void FlattenedExport_HasThePicture()
    {
        var image = Placed();
        var path = Path.Combine(Path.GetTempPath(), $"rr_image_{Guid.NewGuid():N}.pdf");
        try
        {
            AnnotationExportService.Export(_doc.Pdf, AnnotationTestHelpers.OnePage(image), path);
            AssertShown(Render(File.ReadAllBytes(path)), image);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // --- On screen ---

    [Fact]
    public void Renderer_DrawsThePictureUnderInk()
    {
        var image = Placed();
        var ink = new FreehandAnnotation { Color = "#000000", StrokeWidth = 6, Points = [new PointF(100, 220), new PointF(160, 220)] };
        using var bitmap = new SKBitmap(300, 300);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            AnnotationRenderer.DrawAnnotations(canvas, AnnotationRenderer.SortByZOrder([ink, image]), selected: image);
        }
        AssertShown(bitmap, image);
        Assert.True(bitmap.GetPixel(130, 220).Red < 30);

        image.Data = []; // unreadable: a frame, not a crash
        using var again = new SKCanvas(bitmap);
        AnnotationRenderer.DrawAnnotations(again, [image], selected: null);
    }

    [Fact]
    public void AddImage_FitsAndCentresOnThePage()
    {
        var image = Placed();
        Assert.True(_handler.AddImage(Vp, image, 300, 400));
        Assert.Equal((45f, 30f), (image.W, image.H)); // 96 pixels to the inch
        Assert.Equal((300f, 400f), (image.X + image.W / 2, image.Y + image.H / 2));
        Assert.Same(image, _handler.SelectedAnnotation);

        var second = Placed();
        Assert.True(_handler.AddImage(Vp, second, 0, 0, maxWidth: 30));
        Assert.Equal((0f, 0f, 30f, 20f), (second.X, second.Y, second.W, second.H));

        _doc.Undo();
        Assert.Same(image, Assert.Single(_doc.Annotations.Pages[0]));
        Assert.False(_handler.AddImage(Vp, new ImageAnnotation(), 10, 10));
    }

    [Fact]
    public void DraggingACorner_KeepsTheProportionsAndUndoes()
    {
        var image = Placed(x: 100, y: 200, w: 60, h: 40);
        _doc.AddAnnotation(0, image);
        _handler.SelectedAnnotation = image;

        Assert.True(_handler.HandleBrowsePointerDown(Vp, 163, 243)); // bottom right handle
        _handler.HandleBrowsePointerMove(223, 250);
        Assert.True(_handler.HandleBrowsePointerUp(Vp, 223, 250));
        Assert.Equal((100f, 200f, 120f, 80f), (image.X, image.Y, image.W, image.H));
        _doc.Undo();
        Assert.Equal((60f, 40f), (image.W, image.H));
        _doc.Redo();
        Assert.Equal((120f, 80f), (image.W, image.H));

        // Top left, dragged past the far corner: it stops at the smallest size, never turns over.
        _handler.HandleBrowsePointerDown(Vp, 97, 197);
        _handler.HandleBrowsePointerMove(400, 500);
        _handler.HandleBrowsePointerUp(Vp, 400, 500);
        Assert.Equal((220f, 280f), (image.X + image.W, image.Y + image.H));
        Assert.Equal(10, image.W, 0.01f);
    }

    [Fact]
    public void AnImageHasCornerHandlesOnly_AndMovesFromItsEdge()
    {
        var image = Placed(w: 200, h: 100);
        Assert.Equal(ResizeHandle.TopRight, AnnotationGeometry.HitTestResizeHandle(image, 303, 197));
        Assert.Equal(ResizeHandle.None, AnnotationGeometry.HitTestResizeHandle(image, 200, 197));

        _doc.AddAnnotation(0, image);
        _handler.SelectedAnnotation = image;
        _handler.HandleBrowsePointerDown(Vp, 200, 199);
        _handler.HandleBrowsePointerMove(210, 219);
        _handler.HandleBrowsePointerUp(Vp, 210, 219);
        Assert.Equal((110f, 220f, 200f, 100f), (image.X, image.Y, image.W, image.H));
    }

    [Fact]
    public void WhatLiesOnAPicture_IsSelectedFirst_AndTheEraserSparesThePicture()
    {
        var note = new TextNoteAnnotation { X = 120, Y = 220, Text = "n" };
        var image = Placed();
        _doc.AddAnnotation(0, note);
        _doc.AddAnnotation(0, image); // pasted later, drawn beneath
        _handler.HandleBrowsePointerDown(Vp, 120, 220);
        Assert.Same(note, _handler.SelectedAnnotation);
        _handler.HandleBrowsePointerDown(Vp, 150, 235);
        Assert.Same(image, _handler.SelectedAnnotation);
        _handler.HandleBrowsePointerUp(Vp, 150, 235);

        _handler.SetAnnotationTool(AnnotationTool.Eraser);
        for (int i = 0; i < 2; i++) _handler.HandleAnnotationPointerDown(Vp, 120, 220);
        Assert.Same(image, Assert.Single(_doc.Annotations.Pages[0]));
    }

    [Fact]
    public void CopiedPicture_PastesAsItsOwnAnnotation()
    {
        var image = Placed();
        _doc.AddAnnotation(0, image);
        _handler.SelectedAnnotation = image;
        Assert.True(_handler.CopySelectedAnnotation(Vp));
        var copy = Assert.IsType<ImageAnnotation>(_handler.PasteAnnotation(Vp));
        Assert.Equal(image.Data, copy.Data);
        Assert.Equal((110f, 210f), (copy.X, copy.Y));
    }
}
