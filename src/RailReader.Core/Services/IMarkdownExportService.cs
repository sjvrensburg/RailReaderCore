using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// Export progress. The VLM counters are running totals for the whole export so far; the final
/// report (status "Complete") carries the totals, so a host can warn or exit non-zero when VLM
/// transcription failed and blocks fell back to their text-layer content (#234).
/// </summary>
public record ExportProgress(int CurrentPage, int TotalPages, string Status)
{
    /// <summary>VLM requests sent (one per block routed to the VLM).</summary>
    public int VlmBlocksAttempted { get; init; }

    /// <summary>
    /// Blocks routed to the VLM that came back with no transcription — an error reply, or a crop
    /// that could not be rendered — and so fell back to their text-layer content.
    /// </summary>
    public int VlmBlocksFailed { get; init; }

    /// <summary>
    /// Blocks never sent because an earlier failure was fatal (see <see cref="VlmFatalError"/>);
    /// they fell back to their text-layer content too.
    /// </summary>
    public int VlmBlocksSkipped { get; init; }

    /// <summary>
    /// The error that stopped VLM transcription for the rest of the export (a bad API key, an
    /// unknown model, …; see <see cref="VlmService.VlmResult.Fatal"/>), or null if none did.
    /// </summary>
    public string? VlmFatalError { get; init; }

    /// <summary>Whether any block routed to the VLM fell back to its text-layer content.</summary>
    public bool HasVlmFailures => VlmBlocksFailed > 0 || VlmBlocksSkipped > 0;
}

public record MarkdownExportOptions
{
    public bool EnableVlm { get; init; } = true;
    public bool IncludeAnnotations { get; init; } = true;
    public bool IncludeFigureImages { get; init; } = true;
    public bool InsertPageBreaks { get; init; } = true;
    public string? FigureOutputDir { get; init; }
    public string? PageRange { get; init; }
    public int VlmConcurrency { get; init; } = 2;
    public VlmEndpointConfig? VlmEndpoint { get; init; }
    public VlmService.PromptStyle VlmPromptStyle { get; init; }
    public bool VlmStructuredOutput { get; init; } = true;

    /// <summary>
    /// Which layout-model export to load — see <see cref="LayoutModelRegistry.Resolve"/>.
    /// Defaults to <see cref="AcceleratorPreference.Cpu"/> (unchanged behaviour).
    /// <c>MarkdownExportService</c> (<c>RailReader.Export</c>) already references
    /// <c>RailReader.Core.Analysis.WebGpu</c>, so no extra reference is needed to use
    /// <see cref="AcceleratorPreference.Gpu"/> here — it enables GPU opportunistically
    /// and falls back to CPU if no GPU device is available or the model fails to load
    /// on it. A different <c>IMarkdownExportService</c> implementation is free to wire
    /// GPU differently (or not at all) — this option only names the *preference*, not
    /// how it's honoured.
    /// </summary>
    public AcceleratorPreference Accelerator { get; init; } = AcceleratorPreference.Cpu;

    /// <summary>
    /// Which layout model to export with. Null (the default) picks automatically: the first of
    /// PP-DocLayoutV4, PP-DocLayoutV3, Docling Heron and PP-DocLayout-S whose model is on disk —
    /// the models that supply their own reading order first. A named architecture is tried first;
    /// if its model is not on disk the export warns and continues with the automatic order rather
    /// than without layout. <c>MarkdownExportService</c> logs the model it chose.
    /// </summary>
    public LayoutModelArchitecture? LayoutArchitecture { get; init; }

    /// <summary>
    /// Optional colour-category names keyed by hex colour (e.g. <c>#FFFF00</c> →
    /// "Definition"), shown alongside an annotation's colour in the exported Markdown.
    /// Keys and annotation colours are both compared after <see cref="ColourKey.Normalise"/>;
    /// a blank name counts as no name. Core only reads this map and never owns or persists
    /// the names. Null, empty or unmatched leaves the output exactly as without it.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ColourCategories { get; init; }
}

public interface IMarkdownExportService
{
    /// <summary>
    /// Exports the PDF at <paramref name="pdfPath"/> to Markdown. For an encrypted
    /// (password-protected) PDF — e.g. a paper distributed for moderation — pass the
    /// <paramref name="password"/>; an encrypted document opened without it throws
    /// <see cref="PdfPasswordRequiredException"/>.
    /// </summary>
    Task ExportAsync(
        string pdfPath,
        TextWriter output,
        MarkdownExportOptions options,
        string? password = null,
        IProgress<ExportProgress>? progress = null,
        CancellationToken ct = default);
}
