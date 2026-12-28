using System.Text;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>A document or page PDFium can't load gives an empty result and one warning (#252).</summary>
public class PdfLoadLogTests
{
    private sealed class WarnLog : ILogger
    {
        public readonly List<string> Warnings = [];
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) => Warnings.Add(message);
        public void Error(string message, Exception? ex = null) { }
    }

    private static List<string> WarningsFrom(Action act)
    {
        var previous = RailReaderLogging.Logger;
        var log = new WarnLog();
        RailReaderLogging.Logger = log;
        try { act(); }
        finally { RailReaderLogging.Logger = previous; }
        return log.Warnings;
    }

    [Fact]
    public void UnloadableDocumentIsLoggedOnceAcrossServices()
    {
        var bytes = Encoding.ASCII.GetBytes("not a pdf");
        var text = new PdfTextService();
        var warnings = WarningsFrom(() =>
        {
            Assert.Empty(text.ExtractPageText(bytes, 0).Text);
            text.ExtractPageText(bytes, 1);
            text.ExtractRulings(bytes, 0);
            new PdfLinkService().ExtractPageLinks(bytes, 0);
            new PdfOutlineService().Extract(bytes);
            new PdfAnnotationReader().Read(bytes);
        });
        Assert.Contains("not a PDF, or damaged (error 3)", Assert.Single(warnings));

        // Another document gets its own warning.
        Assert.Single(WarningsFrom(() => text.ExtractPageText([.. bytes], 0)));
    }

    [Fact]
    public void MissingPageIsLoggedWithItsIndex()
    {
        var bytes = AnnotationTestHelpers.PlainPdfBytes();
        var text = new PdfTextService();
        Assert.Empty(WarningsFrom(() => text.ExtractPageText(bytes, 0)));
        var warnings = WarningsFrom(() => { text.ExtractPageText(bytes, 99); text.ExtractPageText(bytes, 98); });
        Assert.Contains("page index 99", Assert.Single(warnings));
    }
}
