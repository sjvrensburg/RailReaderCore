using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailReader.Export;

/// <summary>
/// Convenience wrapper around the full layout-analysis pipeline for consumers
/// that bypass <see cref="AnalysisWorker"/> (CLI commands, the export library).
/// Mirrors the worker's behaviour: detection → reading-order assignment →
/// overlap resolution + line detection.
/// </summary>
public static class LayoutAnalysisPipeline
{
    /// <summary>
    /// Rasterises the page (at the analyzer's required input size), extracts text,
    /// runs detection, assigns reading order, then post-processes for overlaps + lines.
    /// The resolver defaults to <see cref="ModelOrderResolver"/> when the analyzer
    /// provides reading order, otherwise <see cref="XYCutPlusPlusResolver"/>.
    /// </summary>
    public static PageAnalysis Run(
        ILayoutAnalyzer analyzer,
        IPdfService pdf,
        IPdfTextService pdfText,
        int pageIndex,
        IReadingOrderResolver? resolver = null,
        CancellationToken ct = default)
    {
        var (pageW, pageH) = pdf.GetPageSize(pageIndex);
        var (rgbBytes, pxW, pxH) = pdf.RenderPagePixmap(pageIndex, analyzer.Capabilities.InputSize);
        var pageText = pdfText.ExtractPageText(pdf.PdfBytes, pageIndex, pdf.Password);
        var images = (pdfText as IPdfRasterImageService)?.ExtractRasterImages(pdf.PdfBytes, pageIndex, 0, pdf.Password);

        return RunWithPixmap(analyzer, rgbBytes, pxW, pxH, pageW, pageH, pageText.CharBoxes, resolver, ct, images);
    }

    /// <summary>
    /// Same as <see cref="Run"/> but lets the caller supply a pre-rendered pixmap
    /// and char boxes. Used when those are already available (e.g. inside the export
    /// loop, which extracts text separately). Pass <paramref name="rasterImages"/> (from
    /// <see cref="IPdfRasterImageService"/>) to keep a screenshot the model split into widgets as
    /// one figure, as the worker does.
    /// </summary>
    public static PageAnalysis RunWithPixmap(
        ILayoutAnalyzer analyzer,
        byte[] rgbBytes, int pxW, int pxH,
        double pageW, double pageH,
        IReadOnlyList<CharBox>? charBoxes,
        IReadingOrderResolver? resolver = null,
        CancellationToken ct = default,
        IReadOnlyList<BBox>? rasterImages = null)
    {
        var analysis = analyzer.RunAnalysis(rgbBytes, pxW, pxH, pageW, pageH, charBoxes, ct);

        resolver ??= analyzer.Capabilities.ProvidesReadingOrder
            ? new ModelOrderResolver()
            : new XYCutPlusPlusResolver();
        resolver.AssignOrder(analysis.Blocks, analysis.PageWidth, analysis.PageHeight, charBoxes);

        float mapScaleX = pxW > 0 ? (float)(pageW / pxW) : 1f;
        float mapScaleY = pxH > 0 ? (float)(pageH / pxH) : 1f;
        BlockPostProcessor.PostProcess(analysis.Blocks, rgbBytes, pxW, pxH, mapScaleX, mapScaleY, charBoxes,
            rasterImages: rasterImages, figureClassId: BlockPostProcessor.FigureClassId(analyzer.Capabilities),
            geometry: analysis.Geometry);

        return analysis;
    }
}
