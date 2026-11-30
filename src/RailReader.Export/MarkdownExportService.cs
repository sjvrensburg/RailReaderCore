using System.Text;
using RailReader.Core;
using RailReader.Core.Analysis;
using RailReader.Core.Analysis.WebGpu;
using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Core.Vlm.Anthropic;
using RailReader.Core.Vlm.OpenAI;
using RailReader.Renderer.Skia;

namespace RailReader.Export;

/// <summary>
/// Exports a PDF to structured Markdown using layout analysis, VLM transcription,
/// and annotation extraction. Implements the <see cref="IMarkdownExportService"/> interface.
/// </summary>
public sealed class MarkdownExportService : IMarkdownExportService
{
    private readonly IPdfServiceFactory _factory;
    private readonly ILogger _logger;

    public MarkdownExportService(IPdfServiceFactory factory, ILogger? logger = null)
    {
        _factory = factory;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>The <see cref="IVlmService"/> that speaks <paramref name="provider"/>'s protocol.</summary>
    internal static IVlmService CreateVlmClient(VlmProvider provider) => provider switch
    {
        VlmProvider.Anthropic => new AnthropicVlmClient(),
        _ => new OpenAIVlmClient(),
    };

    /// <summary>
    /// Resolves and constructs the layout analyzer for <paramref name="accelerator"/>.
    /// A GPU request that has no available device, or whose model fails to load on
    /// one, falls back to the CPU descriptor rather than failing the export — GPU is
    /// always additive here, never required. Returns null only if neither the GPU nor
    /// the CPU model file can be found on disk.
    ///
    /// <para>
    /// The analyzer classes' <c>ConfigureSession</c> hooks are process-wide static
    /// state (see <c>WebGpuAccelerator</c>'s "Thread safety" doc), so the *entire*
    /// construction sequence — including the plain CPU-only path, which depends on
    /// the hook being null — runs under <see cref="WebGpuAccelerator.ConstructionLock"/>.
    /// Without that, a concurrent <see cref="ExportAsync"/> call on another thread
    /// could set or clear the hook mid-construction here, e.g. loading the CPU model
    /// onto the WebGPU EP or silently downgrading a concurrent GPU export to CPU.
    /// </para>
    /// </summary>
    private ILayoutAnalyzer? BuildAnalyzer(AcceleratorPreference accelerator)
    {
        lock (WebGpuAccelerator.ConstructionLock)
        {
            var architecture = LayoutModelArchitecture.PPDocLayoutV3;

            // Only actually attempt GPU once a device is confirmed present — a request
            // with no available device (no Vulkan loader, no supported GPU, etc.) drops
            // straight to the CPU path below rather than resolving the GPU descriptor
            // and then discovering the mismatch later.
            bool gpuEnabled = accelerator == AcceleratorPreference.Gpu && WebGpuAccelerator.TryEnable(architecture);
            if (gpuEnabled)
            {
                try
                {
                    var gpuDescriptor = LayoutModelRegistry.Resolve(architecture, AcceleratorPreference.Gpu);
                    var gpuPath = LayoutModelLocator.FindModelPath(gpuDescriptor);
                    if (gpuPath is null)
                    {
                        _logger.Warn("GPU model not found on disk; falling back to CPU.");
                    }
                    else
                    {
                        try
                        {
                            return LayoutAnalyzerFactory.Create(gpuDescriptor, gpuPath);
                        }
                        catch (Exception ex)
                        {
                            _logger.Warn($"GPU analyzer construction failed, falling back to CPU: {ex.Message}");
                        }
                    }
                }
                finally
                {
                    WebGpuAccelerator.Disable(architecture); // don't leak the hook past construction
                }
            }

            var cpuDescriptor = LayoutModelRegistry.Resolve(architecture, AcceleratorPreference.Cpu);
            var cpuPath = LayoutModelLocator.FindModelPath(cpuDescriptor);
            return cpuPath != null ? LayoutAnalyzerFactory.Create(cpuDescriptor, cpuPath) : null;
        }
    }

    public async Task ExportAsync(
        string pdfPath,
        TextWriter output,
        MarkdownExportOptions options,
        string? password = null,
        IProgress<ExportProgress>? progress = null,
        CancellationToken ct = default)
    {
        var pdfService = _factory.CreatePdfService(pdfPath, password);
        var (pages, err) = PageRangeParser.Parse(options.PageRange, pdfService.PageCount);
        if (err != null)
            throw new ArgumentException(err);

        using var analyzer = BuildAnalyzer(options.Accelerator);

        AnnotationFile? annotationFile = null;
        if (options.IncludeAnnotations)
            annotationFile = CompositeAnnotationStore.Default.Load(pdfPath, password);

        var vlmEndpoint = options.VlmEndpoint;
        bool vlmAvailable = options.EnableVlm && vlmEndpoint is { IsConfigured: true };

        // Flatten + bucket the outline once for the whole document so per-page
        // heading resolution is an O(1) lookup rather than a full re-scan per page.
        var flatOutline = HeadingLevelResolver.FlattenOutline(pdfService.Outline);
        var outlineByPage = HeadingLevelResolver.BucketByPage(flatOutline);

        // One text service for the whole document — reused across pages.
        var textService = new PdfTextService();

        // VLM outcomes across the whole export, reported through progress (#234).
        var vlmTally = new VlmTally();

        bool firstPage = true;

        for (int pi = 0; pi < pages!.Count; pi++)
        {
            ct.ThrowIfCancellationRequested();

            int pageIdx = pages[pi];
            progress?.Report(vlmTally.Stamp(new ExportProgress(pi + 1, pages.Count,
                $"Processing page {pageIdx + 1}")));

            string pageMd;

            var pageEntries = outlineByPage.GetValueOrDefault(pageIdx)
                ?? (IReadOnlyList<HeadingLevelResolver.FlatOutlineEntry>)[];

            try
            {
                pageMd = analyzer != null
                    ? await ExportPageWithLayout(
                        pdfService, pageIdx, analyzer, textService, pageEntries,
                        vlmAvailable ? vlmEndpoint : null, options,
                        annotationFile, vlmTally, ct)
                    : ExportPagePlainText(
                        pdfService, pageIdx, textService, pageEntries, annotationFile, options);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A single page failing (a malformed layout block, a transient VLM error, a
                // pdfium quirk on that specific page) must not abort the rest of a large
                // document — the caller would otherwise get a silently truncated export with no
                // indication which page it stopped at. Record the failure inline and continue.
                _logger.Error($"[Export] Page {pageIdx + 1} failed, skipping", ex);
                pageMd = $"\n> **[railmark export error]** Page {pageIdx + 1} failed to export: {ex.Message}\n";
            }

            if (string.IsNullOrWhiteSpace(pageMd))
                continue;

            if (!firstPage && options.InsertPageBreaks)
                await output.WriteLineAsync("---");

            await output.WriteAsync(pageMd);
            firstPage = false;
        }

        await output.FlushAsync(ct);

        if (vlmTally.HasFailures)
        {
            // Failed includes blocks whose crop could not be rendered, which were never sent, so
            // it is not a fraction of Attempted.
            _logger.Warn($"[Export] VLM transcription failed for {vlmTally.Failed + vlmTally.Skipped} "
                + $"block(s) ({vlmTally.Attempted} request(s) sent, {vlmTally.Skipped} block(s) not sent); "
                + "they fell back to their text-layer content");
        }
        progress?.Report(vlmTally.Stamp(new ExportProgress(pages.Count, pages.Count, "Complete")));
    }

    private async Task<string> ExportPageWithLayout(
        IPdfService pdf,
        int pageIdx,
        ILayoutAnalyzer analyzer,
        PdfTextService textService,
        IReadOnlyList<HeadingLevelResolver.FlatOutlineEntry> pageEntries,
        VlmEndpointConfig? vlmEndpoint,
        MarkdownExportOptions options,
        AnnotationFile? annotationFile,
        VlmTally vlmTally,
        CancellationToken ct)
    {
        var (pageW, pageH) = pdf.GetPageSize(pageIdx);

        var (rgbBytes, pxW, pxH) = pdf.RenderPagePixmap(pageIdx, analyzer.Capabilities.InputSize);
        var pageText = textService.ExtractPageText(pdf.PdfBytes, pageIdx, pdf.Password);
        var analysis = LayoutAnalysisPipeline.RunWithPixmap(
            analyzer, rgbBytes, pxW, pxH, pageW, pageH, pageText.CharBoxes, resolver: null, ct);
        var blocks = analysis.Blocks;

        if (blocks.Count == 0)
            return ExportPagePlainText(pdf, pageIdx, textService, pageEntries, annotationFile, options);

        // Extract every block's text once, each character going to one block only: overlapping
        // boxes would otherwise emit their shared text twice (#214).
        var blockTexts = BlockTexts(pageText, blocks);

        var headingLevels = HeadingLevelResolver.ResolveForPage(
            blocks, blockTexts, pageEntries);

        var vlmResults = new Dictionary<int, PageMarkdownBuilder.VlmBlockResult>();
        var figurePaths = new Dictionary<int, string>();

        if (vlmEndpoint != null)
        {
            await RunVlmForPage(
                pdf, pageIdx, pageW, pageH, blocks,
                vlmEndpoint, options, vlmResults, figurePaths, vlmTally, ct);
        }

        var pageAnnotations = ExtractPageAnnotations(annotationFile, pageIdx, options);

        var md = PageMarkdownBuilder.Build(
            blocks, headingLevels, blockTexts, vlmResults, figurePaths);

        if (pageAnnotations != null)
        {
            var sb = new StringBuilder(md);
            PageMarkdownBuilder.AppendAnnotations(sb, pageAnnotations, pageText);
            return sb.ToString();
        }

        return md;
    }

    /// <summary>
    /// Each block's text keyed by block index, with a block that has none left out. Each
    /// character goes to the first block (in reading order) whose box holds it; see
    /// <see cref="PageText.ExtractBlockTexts"/>. Only blocks whose text the page builder emits
    /// claim characters: a figure or running header read first must not swallow the text of a
    /// caption or paragraph it overlaps.
    /// </summary>
    internal static Dictionary<int, string> BlockTexts(PageText pageText, IReadOnlyList<LayoutBlock> blocks)
    {
        var texts = pageText.ExtractBlockTexts(blocks, b => PageMarkdownBuilder.EmitsText(b.Role));
        var byIndex = new Dictionary<int, string>(blocks.Count);
        for (int i = 0; i < texts.Length; i++)
        {
            if (!string.IsNullOrEmpty(texts[i]))
                byIndex[i] = texts[i];
        }
        return byIndex;
    }

    private string ExportPagePlainText(
        IPdfService pdf,
        int pageIdx,
        PdfTextService textService,
        IReadOnlyList<HeadingLevelResolver.FlatOutlineEntry> pageEntries,
        AnnotationFile? annotationFile,
        MarkdownExportOptions options)
    {
        var pageText = textService.ExtractPageText(pdf.PdfBytes, pageIdx, pdf.Password);
        var pageAnnotations = options.IncludeAnnotations
            ? ExtractPageAnnotations(annotationFile, pageIdx, options)
            : null;

        return PageMarkdownBuilder.BuildPlainTextForPage(
            pageText, pageEntries, pageAnnotations);
    }

    private async Task RunVlmForPage(
        IPdfService pdf,
        int pageIdx,
        double pageW,
        double pageH,
        IReadOnlyList<LayoutBlock> blocks,
        VlmEndpointConfig vlmEndpoint,
        MarkdownExportOptions options,
        Dictionary<int, PageMarkdownBuilder.VlmBlockResult> vlmResults,
        Dictionary<int, string> figurePaths,
        VlmTally tally,
        CancellationToken ct)
    {
        var vlmTargets = new List<(int Index, LayoutBlock Block, VlmService.BlockAction Action)>();
        for (int i = 0; i < blocks.Count; i++)
        {
            var action = VlmService.GetBlockAction(blocks[i].Role);
            if (action == null) continue;
            vlmTargets.Add((i, blocks[i], action.Value));
        }

        if (vlmTargets.Count == 0) return;

        // An earlier page hit a failure every request would repeat: don't send blocks the endpoint
        // will refuse. Figure crops are still rendered when the caller wants the image files, so a
        // fatal VLM error doesn't also drop the figures from later pages.
        bool wantFigureFiles = options.IncludeFigureImages && options.FigureOutputDir != null;
        if (tally.FatalError != null)
        {
            tally.AddSkipped(vlmTargets.Count);
            if (!wantFigureFiles)
                return;
            vlmTargets = vlmTargets.Where(t => t.Action == VlmService.BlockAction.Description).ToList();
            if (vlmTargets.Count == 0)
                return;
        }
        bool sendToVlm = tally.FatalError == null;

        var bboxes = vlmTargets.Select(t => t.Block.BBox).ToList();
        List<byte[]?> pngs;
        try
        {
            // Pass each block's UprightTurns so sideways tables/text reach the VLM upright.
            var turns = vlmTargets.Select(t => t.Block.UprightTurns).ToList();
            pngs = BlockCropRenderer.RenderBlocksAsPng(pdf, pageIdx, bboxes, pageW, pageH, 300, turns);
        }
        catch (Exception ex)
        {
            if (!sendToVlm)
            {
                _logger.Warn($"[Export] Page {pageIdx + 1}: could not render figure crops: {ex.Message}");
                return;
            }
            _logger.Warn($"[Export] Page {pageIdx + 1}: could not render block crops for the VLM, "
                + $"{vlmTargets.Count} block(s) fall back to text: {ex.Message}");
            tally.AddFailed(vlmTargets.Count);
            return;
        }

        if (options.IncludeFigureImages && options.FigureOutputDir != null)
        {
            Directory.CreateDirectory(options.FigureOutputDir);
            for (int i = 0; i < vlmTargets.Count; i++)
            {
                var (idx, _, action) = vlmTargets[i];
                if (action == VlmService.BlockAction.Description && pngs[i] != null)
                {
                    var fileName = $"fig_p{pageIdx + 1}_b{idx}.png";
                    var filePath = Path.Combine(options.FigureOutputDir, fileName);
                    File.WriteAllBytes(filePath, pngs[i]!);
                    figurePaths[idx] = Path.Combine(
                        Path.GetFileName(options.FigureOutputDir), fileName);
                }
            }
        }

        if (!sendToVlm)
            return;

        var requests = vlmTargets
            .Select((t, i) => new VlmBlockRequest(t.Index, t.Block.Role, t.Action, pngs[i]))
            .ToList();
        await DescribeBlocksAsync(
            CreateVlmClient(vlmEndpoint.Provider), requests, pageIdx, vlmEndpoint, options,
            vlmResults, tally, _logger, ct);
    }

    /// <summary>One block to send to the VLM: its index on the page, role, action and crop.</summary>
    internal readonly record struct VlmBlockRequest(
        int Index, BlockRole Role, VlmService.BlockAction Action, byte[]? Png);

    /// <summary>
    /// Sends <paramref name="requests"/> to <paramref name="vlm"/> (at most
    /// <see cref="MarkdownExportOptions.VlmConcurrency"/> at once) and records each answer in
    /// <paramref name="vlmResults"/>. Every failure is logged at Warn and counted in
    /// <paramref name="tally"/>; after a fatal one (<see cref="VlmService.VlmResult.Fatal"/>) the
    /// blocks not yet sent are skipped, here and on every later page (#234).
    /// </summary>
    internal static async Task DescribeBlocksAsync(
        IVlmService vlm,
        IReadOnlyList<VlmBlockRequest> requests,
        int pageIdx,
        VlmEndpointConfig vlmEndpoint,
        MarkdownExportOptions options,
        Dictionary<int, PageMarkdownBuilder.VlmBlockResult> vlmResults,
        VlmTally tally,
        ILogger logger,
        CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(Math.Max(1, options.VlmConcurrency));
        var tasks = new List<Task>(requests.Count);

        foreach (var request in requests)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    // Checked after the wait: a request queued behind a fatal failure is not sent.
                    if (tally.FatalError != null)
                    {
                        tally.AddSkipped(1);
                        return;
                    }

                    VlmService.VlmResult result;
                    string? fatal = null;
                    if (request.Png == null)
                    {
                        result = new VlmService.VlmResult(null, "Failed to render crop");
                    }
                    else
                    {
                        tally.AddAttempted();
                        result = await vlm.DescribeBlockAsync(
                            request.Png, request.Action, vlmEndpoint,
                            options.VlmPromptStyle,
                            options.VlmStructuredOutput, ct);
                        // Only a request that was sent says anything about the endpoint.
                        fatal = result.Fatal ? result.Error : tally.RecordUnreachable(result);
                    }

                    if (result.Error != null && !ct.IsCancellationRequested)
                    {
                        string where = $"[Export] Page {pageIdx + 1}, block {request.Index} ({request.Role})";
                        if (result.Text == null)
                        {
                            tally.AddFailed(1);
                            logger.Warn($"{where}: VLM failed, using the text layer instead: {result.Error}");
                        }
                        else
                        {
                            // The raw reply is still used; only its structure was off.
                            logger.Warn($"{where}: {result.Error}; using the raw VLM reply");
                        }

                        if (fatal != null && tally.TrySetFatal(fatal))
                        {
                            logger.Error($"[Export] Stopping VLM transcription for the rest of the export: "
                                + $"{fatal}. Remaining blocks fall back to their text-layer content.");
                        }
                    }

                    lock (vlmResults)
                    {
                        vlmResults[request.Index] = new PageMarkdownBuilder.VlmBlockResult(
                            request.Index, result.Text, result.Error);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }, ct));
        }

        await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Thread-safe running VLM counts for one export; see the matching
    /// <see cref="ExportProgress"/> properties.
    /// </summary>
    internal sealed class VlmTally
    {
        /// <summary>
        /// Unreachable failures in a row (<see cref="VlmService.VlmResult.Unreachable"/>) after which
        /// the export treats the endpoint as down and stops sending.
        /// </summary>
        public const int MaxConsecutiveUnreachable = 3;

        private int _attempted, _failed, _skipped, _unreachableRun;
        private string? _fatalError;

        public int Attempted => Volatile.Read(ref _attempted);
        public int Failed => Volatile.Read(ref _failed);
        public int Skipped => Volatile.Read(ref _skipped);
        public string? FatalError => Volatile.Read(ref _fatalError);
        public bool HasFailures => Failed > 0 || Skipped > 0;

        public void AddAttempted() => Interlocked.Increment(ref _attempted);
        public void AddFailed(int n) => Interlocked.Add(ref _failed, n);
        public void AddSkipped(int n) => Interlocked.Add(ref _skipped, n);

        /// <summary>
        /// Tracks the run of consecutive <see cref="VlmService.VlmResult.Unreachable"/> results: any
        /// other reply ends it. Returns the error to stop on once the run reaches
        /// <see cref="MaxConsecutiveUnreachable"/>, else null.
        /// </summary>
        public string? RecordUnreachable(VlmService.VlmResult result)
        {
            if (!result.Unreachable)
            {
                Interlocked.Exchange(ref _unreachableRun, 0);
                return null;
            }
            int run = Interlocked.Increment(ref _unreachableRun);
            return run >= MaxConsecutiveUnreachable
                ? $"{result.Error} ({run} failures in a row)"
                : null;
        }

        /// <summary>Records the first fatal error; false if one was already recorded.</summary>
        public bool TrySetFatal(string error) =>
            Interlocked.CompareExchange(ref _fatalError, error, null) == null;

        public ExportProgress Stamp(ExportProgress progress) => progress with
        {
            VlmBlocksAttempted = Attempted,
            VlmBlocksFailed = Failed,
            VlmBlocksSkipped = Skipped,
            VlmFatalError = FatalError,
        };
    }

    private static PageMarkdownBuilder.PageAnnotations? ExtractPageAnnotations(
        AnnotationFile? annotationFile, int pageIdx, MarkdownExportOptions options)
    {
        if (annotationFile == null) return null;
        if (!annotationFile.Pages.TryGetValue(pageIdx, out var pageAnns) || pageAnns.Count == 0)
            return null;

        // Pass the page's annotations through in document order. PageMarkdownBuilder decides
        // which actually render (markups always; comment-bearing types when they have text;
        // decoration-only drawings are dropped), so the surfacing rule lives in one place.
        return new PageMarkdownBuilder.PageAnnotations(pageAnns)
        {
            ColourCategories = options.ColourCategories,
        };
    }
}
