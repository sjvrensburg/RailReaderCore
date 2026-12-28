using System.Runtime.CompilerServices;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Warnings for the read services' fail-soft paths, where a document or page PDFium can't load gives the
/// same empty result as one with nothing in it (#252). Each kind of failure is logged once per document
/// (byte array), whichever service meets it first: these run per page, and a damaged file fails on all of
/// them. Call inside <c>lock (PdfiumGate.Lock)</c>.
/// </summary>
internal static class PdfLoadLog
{
    private static readonly ConditionalWeakTable<byte[], HashSet<string>> s_logged = new();

    /// <summary>Call straight after the failed load: it reads <c>FPDF_GetLastError</c>.</summary>
    internal static void DocumentFailed(byte[] pdfBytes)
    {
        uint error = FPDF_GetLastError();
        string reason = error switch
        {
            FPDF_ERR_FILE => "file not found or unreadable",
            3 => "not a PDF, or damaged",
            FPDF_ERR_PASSWORD => "password missing or wrong",
            5 => "unsupported security handler",
            _ => "unknown reason",
        };
        Warn(pdfBytes, "document", $"PDFium could not load a document of {pdfBytes.Length} bytes: {reason} (error {error}).");
    }

    internal static void PageFailed(byte[] pdfBytes, int pageIndex)
        => Warn(pdfBytes, "page", $"PDFium could not load page index {pageIndex}.");

    internal static void TextPageFailed(byte[] pdfBytes, int pageIndex)
        => Warn(pdfBytes, "text page", $"PDFium could not load the text of page index {pageIndex}.");

    private static void Warn(byte[] pdfBytes, string step, string message)
    {
        if (s_logged.GetOrCreateValue(pdfBytes).Add(step))
            RailReaderLogging.Logger.Warn($"[Pdfium] {message} Treating it as empty; further {step} failures in this document are not logged.");
    }
}
