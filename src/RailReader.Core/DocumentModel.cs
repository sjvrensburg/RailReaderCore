using System.Collections.Concurrent;
using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailReader.Core;

/// <summary>
/// Per-document state: PDF, camera, rail nav, analysis cache, annotations.
/// UI-free — no Avalonia dependency.
/// </summary>
public sealed class DocumentModel : IDisposable
{
    private readonly IPdfService _pdf;
    private readonly IPdfTextService _pdfText;
    // Optional capability (see IPdfRulingService): non-null when the platform's text service can
    // also read the page's vector ruling lines, which give exact table column grids. Discovered
    // by cast so no consumer has to change its wiring to gain it.
    private readonly IPdfRulingService? _pdfRulings;
    // Optional capability (see IPdfRasterImageService): where a page draws bitmaps, so a
    // screenshot the model split into widgets stays one figure.
    private readonly IPdfRasterImageService? _pdfImages;
    private readonly IPdfLinkService _pdfLink;
    private readonly IThreadMarshaller _marshaller;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _cts = new();
    internal bool IsDisposed { get; private set; }

    private string _title;
    // Default post-processing params for this document — used by the background scan and as the
    // canonical variant for document-wide consumers. Per-viewport params live on Viewport
    // (railreader2#180 #3); this is the document default seeded from config.
    private AnalysisParams _defaultAnalysisParams = AnalysisParams.Default;
    // Document-level display prefs (railreader2#180 #2: inherited by every viewport, not per-view).
    private bool _debugOverlay;
    private ColourEffect _colourEffect;
    private bool _lineFocusBlur;
    private bool _lineHighlightEnabled = true;
    private bool _marginCropping;
    /// <summary>Fires when a property changes. Parameter is the property name. Doc-level changes
    /// (e.g. Title) fire directly; per-view page changes are forwarded from the primary
    /// <see cref="Viewport.StateChanged"/> (wired in the constructor) so single-viewport
    /// subscribers see the same notifications as before.</summary>
    public Action<string>? StateChanged;

    /// <summary>Sets a backing field and fires StateChanged if the value changed.</summary>
    private bool SetField<T>(ref T field, T value, string propertyName)
    {
        _marshaller.AssertUIThread();
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        StateChanged?.Invoke(propertyName);
        return true;
    }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value, nameof(Title));
    }

    // Page position + dimensions are per-view (on Viewport); these delegate to the primary view.
    public int CurrentPage
    {
        get => Primary.CurrentPage;
        set => Primary.CurrentPage = value;
    }

    public double PageWidth
    {
        get => Primary.PageWidth;
        set => Primary.PageWidth = value;
    }

    public double PageHeight
    {
        get => Primary.PageHeight;
        set => Primary.PageHeight = value;
    }

    // Document-level display prefs (railreader2#180 #2): one value per document, inherited by every
    // viewport. Each fires the doc-level StateChanged; the per-view Viewport accessors read/write
    // these through Owner, so toggling on any view changes the whole document consistently.
    public bool DebugOverlay
    {
        get => _debugOverlay;
        set => SetField(ref _debugOverlay, value, nameof(DebugOverlay));
    }

    public bool PendingRailSetup
    {
        get => Primary.PendingRailSetup;
        set => Primary.PendingRailSetup = value;
    }

    public ColourEffect ColourEffect
    {
        get => _colourEffect;
        set => SetField(ref _colourEffect, value, nameof(ColourEffect));
    }

    public bool LineFocusBlur
    {
        get => _lineFocusBlur;
        set => SetField(ref _lineFocusBlur, value, nameof(LineFocusBlur));
    }

    public bool LineHighlightEnabled
    {
        get => _lineHighlightEnabled;
        set => SetField(ref _lineHighlightEnabled, value, nameof(LineHighlightEnabled));
    }

    public bool MarginCropping
    {
        get => _marginCropping;
        set => SetField(ref _marginCropping, value, nameof(MarginCropping));
    }

    private int _viewRotation;

    /// <summary>
    /// User-requested view rotation in clockwise quarter-turns (0–3), composed on
    /// top of each page's own /Rotate attribute. Document-level (not per-viewport):
    /// analysis, text, and link geometry are cached per document in the displayed
    /// frame, so every view of a document must share one rotation. Setting it
    /// drops all cached geometry and rasterised bitmaps and re-renders each view;
    /// the host should then re-trigger analysis via
    /// <see cref="DocumentController.SetViewRotation"/>, which does both.
    /// Persisting the value across sessions is the host's job.
    /// </summary>
    public int ViewRotation
    {
        get => _viewRotation;
        set
        {
            _marshaller.AssertUIThread();
            int q = ViewRotationMath.Normalize(value);
            if (q == _viewRotation) return;
            _viewRotation = q;
            OnViewRotationChanged();
            StateChanged?.Invoke(nameof(ViewRotation));
        }
    }

    /// <summary>
    /// Every cached artefact — text boxes, link rects, analysis blocks, content
    /// fraction, rasterised bitmaps — is geometry in the OLD display frame; drop
    /// them all and re-render each view in the new frame. Analysis re-runs lazily
    /// (controller resubmission / background queue), not here: the model doesn't
    /// hold the worker or the navigable-role set.
    /// </summary>
    private void OnViewRotationChanged()
    {
        // Gated so a prep install cannot interleave between the text-cache clears.
        lock (_textCacheGate)
        {
            _textCache.Clear();
            _ocrPages.Clear();
            _ocrSkew.Clear();
            _textlessPages.Clear();
        }
        _rulingCache.Clear();
        _imageCache.Clear();
        _linkCache.Clear();
        _analysisCache.Clear();
        _analysisFailures.Clear();
        DocumentContentFraction = null;
        BackgroundQueue.Reset(Primary.CurrentPage);
        // Only rebuild eagerly if a layout already existed (i.e. continuous scroll has actually
        // been used on this document) — I7 only promises "one layout per (document, ViewRotation)"
        // *while a layout exists*; a single-page-only consumer must not pay for a document-wide
        // GetPageSizes() scan on every rotation (I1: rotation is not otherwise a continuous-scroll
        // code path). A never-built layout stays null and is built lazily on first real use.
        bool hadLayout = _pageLayout is not null;
        _pageLayout = null;
        if (hadLayout) EnsurePageLayout();
        foreach (var vp in _viewports)
            vp.OnViewRotationChanged();
    }

    private PageLayout? _pageLayout;

    /// <summary>
    /// Document-wide page layout (prefix sums of page heights + gap, pages centred in a
    /// column as wide as the widest page). Null until <see cref="EnsurePageLayout"/> runs.
    /// One layout per (document, ViewRotation) — invalidated and rebuilt by
    /// <see cref="OnViewRotationChanged"/> before per-viewport rotation handlers run (I7).
    /// </summary>
    public PageLayout? PageLayout => _pageLayout;

    /// <summary>Builds <see cref="PageLayout"/> if it hasn't been built yet. Idempotent, safe to call eagerly.</summary>
    public void EnsurePageLayout()
    {
        if (_pageLayout is not null) return;
        var sizes = _pdf.GetPageSizes(_viewRotation);
        _pageLayout = new PageLayout(sizes, _config.ContinuousPageGapPts);
    }

    /// <summary>Latest settings snapshot. Read by <see cref="Viewport"/> for continuous-scroll mode
    /// and tuning (<see cref="CoreSettings.ContinuousScroll"/>, gap, render-window cap) since the
    /// viewport does not hold its own config copy.</summary>
    internal CoreSettings Config => _config;

    public string FilePath { get; }
    public int PageCount { get; }
    public IPdfService Pdf => _pdf;
    public IPdfTextService PdfText => _pdfText;
    // Doc-level dependencies the per-view render path (moved onto Viewport) reaches via Owner.
    internal IThreadMarshaller Marshaller => _marshaller;
    internal ILogger Logger => _logger;

    /// <summary>
    /// The document's primary view — always <c>Viewports[0]</c>. Holds a camera and rasterised-page
    /// cache like any view; <see cref="DocumentModel"/>'s camera/render-surface members delegate here.
    /// Originally the single embedded view; as of Phase 4 it is whichever view sits at index 0, so the
    /// host can <see cref="PromotePrimary"/> another view (or remove the current primary's surface) and
    /// the model is never left with an orphaned primary.
    /// </summary>
    public Viewport Primary => _viewports[0];

    private readonly List<Viewport> _viewports;
    // Forwards the primary view's per-view property changes (CurrentPage/PageWidth/PageHeight) to the
    // doc-level StateChanged facade. Stored (not an inline lambda) so it can be re-homed onto a newly
    // promoted primary. Wired to the initial primary in the constructor.
    private readonly Action<string> _primaryStateForwarder;
    /// <summary>All views of this document — always ≥1, with <c>Viewports[0] == <see cref="Primary"/></c>.
    /// A document starts with just <see cref="Primary"/>; <see cref="AddViewport"/> appends detached
    /// views (split-pane / tear-off windows), each with its own camera and rasterised-page cache.</summary>
    public IReadOnlyList<Viewport> Viewports => _viewports;

    public Camera Camera => Primary.Camera;
    public RailNav Rail => Primary.Rail;
    // Analysis cache keyed on (page, params): each page can hold several post-processed variants so
    // two viewports with different table/cell-nav params see different block structure for the same
    // page (railreader2#180 #3). Look up a variant with TryGetAnalysis(page, params, …); document-wide
    // consumers use the canonical TryGetAnalysis(page, …) overload (top-level blocks are param-invariant).
    private readonly Dictionary<int, Dictionary<AnalysisParams, PageAnalysis>> _analysisCache = [];
    // Worker failures per (page, params) since that variant last analysed successfully — what
    // OnAnalysisFailed uses to tell a transient failure (retry) from one that will recur (give
    // up). UI-thread only, like the analysis cache it shadows.
    private readonly Dictionary<(int Page, AnalysisParams Params), int> _analysisFailures = [];
    // Automatic resubmissions of a failed foreground page before its waiting views give up.
    // Navigating back to the page always tries again; this bounds only the retries nobody asked for.
    private const int MaxAnalysisRetries = 1;
    // The text-cache family is concurrent: analysis-prep tasks mutate it inside their marshalled
    // callback (CacheExtractedText), which under SynchronousThreadMarshaller runs inline on a
    // pool thread, genuinely concurrent with direct host-thread access (SetOcrText via Poll,
    // GetOrExtractText, eviction) — plain collections corrupt under that (issue #167, the same
    // family as the worker's _inFlight). Compound sequences across these collections
    // (CacheExtractedText / SetOcrText / AnalysisInputFor installs and reads, and the
    // eviction / invalidate / rotation-clear passes) additionally hold _textCacheGate so
    // the "a real text layer always wins over OCR" guard and pin-vs-evict stay atomic.
    private readonly object _textCacheGate = new();
    private readonly ConcurrentDictionary<int, PageText> _textCache = new();
    private readonly Dictionary<int, List<PdfLink>> _linkCache = [];
    // Pages whose cached text came from OCR rather than from a text layer. Pinned against
    // eviction (see EvictDistantPageCaches) and the exact set whose analysis depends on the OCR
    // mode (see InvalidateOcrDependentAnalysis). A byte-valued dictionary stands in for a set.
    private readonly ConcurrentDictionary<int, byte> _ocrPages = new();
    // Page skew in radians as OCR measured it (raw, before the DeskewOcrLines gate), for the
    // pages in _ocrPages. Kept beside the recovered text because it is the other half of what a
    // re-analysis needs: hand both back on the request and the page keeps its deskewed line
    // grouping without a second recognition pass, which is the whole cost in issue #100.
    private readonly ConcurrentDictionary<int, float> _ocrSkew = new();
    // Pages the extractor found to have no text layer of their own — the pages where turning OCR
    // on or off changes the answer. Recorded even when an OCR entry is what stays cached.
    private readonly ConcurrentDictionary<int, byte> _textlessPages = new();
    // Vector rulings by (page, view rotation). Extraction re-opens and re-parses the whole
    // document on the PdfPig backend — a second full parse per page, under the same gate that
    // serialises rendering — and all three submission paths ask for the same pages, so this is
    // cached. Concurrent because the prep tasks run it off the UI thread; keyed on the rotation
    // so an in-flight task can never seed the cache with old-frame geometry.
    private readonly ConcurrentDictionary<(int Page, int Rotation), PageRulings?> _rulingCache = new();
    // Raster-image bounds by (page, view rotation), cached for the same reasons as rulings.
    private readonly ConcurrentDictionary<(int Page, int Rotation), IReadOnlyList<BBox>?> _imageCache = new();
    public IReadOnlyDictionary<int, PageText> TextCache => _textCache;
    public IReadOnlyDictionary<int, List<PdfLink>> LinkCache => _linkCache;

    /// <summary>The document's default post-processing params (from config) — the canonical variant
    /// used by the background scan and document-wide consumers.</summary>
    public AnalysisParams DefaultAnalysisParams => _defaultAnalysisParams;

    /// <summary>True if the given page has its <paramref name="pars"/> variant cached.</summary>
    public bool IsAnalysed(int page, AnalysisParams pars)
        => _analysisCache.TryGetValue(page, out var byParams) && byParams.ContainsKey(pars);

    /// <summary>True if the given page has any analysis variant cached (background-scan coverage).</summary>
    public bool IsPageAnalysed(int page) => _analysisCache.ContainsKey(page);

    /// <summary>Page indices with at least one cached analysis variant.</summary>
    public IReadOnlyCollection<int> AnalysedPages => _analysisCache.Keys;

    /// <summary>Looks up the analysis for a page under the exact post-processing
    /// <paramref name="pars"/>. Use this for per-viewport rail / table-cell seating.</summary>
    public bool TryGetAnalysis(int page, AnalysisParams pars, out PageAnalysis analysis)
    {
        if (_analysisCache.TryGetValue(page, out var byParams) && byParams.TryGetValue(pars, out var a))
        {
            analysis = a;
            return true;
        }
        analysis = null!;
        return false;
    }

    /// <summary>Looks up the canonical analysis for a page for document-wide consumers (figure/table/
    /// equation index, content fraction, page descriptions, debug overlay) that don't care which
    /// per-viewport variant produced it — top-level blocks are invariant across params. Prefers the
    /// document-default variant, else any cached variant.</summary>
    public bool TryGetAnalysis(int page, out PageAnalysis analysis)
    {
        if (_analysisCache.TryGetValue(page, out var byParams) && byParams.Count > 0)
        {
            if (byParams.TryGetValue(_defaultAnalysisParams, out var a)) { analysis = a; return true; }
            foreach (var v in byParams.Values) { analysis = v; return true; }
        }
        analysis = null!;
        return false;
    }

    /// <summary>A fresh snapshot mapping each analysed page to its canonical analysis variant — for
    /// document-wide consumers (the figure/table/equation index via <c>PeekIndexBuilder</c>) that want
    /// the whole cache as a page-keyed dictionary. Rebuilt on each call (the cache is now keyed on
    /// <c>(page, params)</c>), so call it for an index rebuild, not per frame.</summary>
    public IReadOnlyDictionary<int, PageAnalysis> CanonicalAnalyses
    {
        get
        {
            var snapshot = new Dictionary<int, PageAnalysis>(_analysisCache.Count);
            foreach (var page in _analysisCache.Keys)
                if (TryGetAnalysis(page, out var a))
                    snapshot[page] = a;
            return snapshot;
        }
    }

    /// <summary>Drops cached analysis for every page outside the inclusive <c>[keepFrom, keepTo]</c>
    /// window (all param variants), reclaiming memory after a whole-document scan. The text/link caches
    /// have their own eviction (<see cref="EvictDistantPageCaches"/>); this targets the analysis cache,
    /// which is otherwise never evicted. UI-thread only.</summary>
    public void EvictAnalysisOutside(int keepFrom, int keepTo)
    {
        _marshaller.AssertUIThread();
        List<int>? stale = null;
        foreach (var page in _analysisCache.Keys)
            if (page < keepFrom || page > keepTo)
                (stale ??= []).Add(page);
        if (stale is null) return;
        foreach (var page in stale)
            _analysisCache.Remove(page);
    }
    // Pages farther than this from any view's current page are dropped from the
    // text/link caches; <= 0 disables eviction. See CoreSettings.PageCacheRadius.
    private int _pageCacheRadius;
    // Latest settings snapshot — kept so AddViewport can build a new view from current config.
    private CoreSettings _config;

    internal BackgroundAnalysisQueue BackgroundQueue { get; private set; } = null!;

    /// <summary>Number of pages with cached analysis results.</summary>
    public int AnalysedPageCount => _analysisCache.Count;

    /// <summary>Whether this document has unanalysed pages remaining.</summary>
    public bool HasPendingBackgroundWork => !BackgroundQueue.IsExhausted;

    /// <summary>
    /// True when a user-initiated PDFium render (DPI re-render or page prefetch)
    /// is in flight on ANY viewport. Background work should defer while this is true to keep
    /// the PDFium gate free for the in-flight task and any follow-up scroll-path
    /// calls (text/link extraction) the user is about to need — a detached pane's in-flight
    /// render contends for the same gate, so it must count too.
    /// </summary>
    public bool IsPdfiumBusy => _viewports.Any(v => v.DpiRenderPending || v.PrefetchPending);

    /// <summary>True if any viewport is still awaiting its foreground rail analysis seat.</summary>
    private bool AnyViewportPendingRailSetup() => _viewports.Any(v => v.PendingRailSetup);

    /// <summary>Fires on the UI thread when a new page analysis result is cached.</summary>
    public event Action? AnalysisCacheUpdated;

    /// <summary>
    /// When set, this page was reached via rail navigation and should be
    /// skipped if analysis reveals no navigable blocks. Cleared on landing.
    /// </summary>
    public PendingPageSkip? PendingSkip { get => Primary.PendingSkip; set => Primary.PendingSkip = value; }
    public List<OutlineEntry> Outline { get; }

    // Navigation history (back/forward) — per-view so each viewport navigates independently
    public int BackStackCount => Primary.BackStack.Count;
    public int ForwardStackCount => Primary.ForwardStack.Count;
    public int PeekBack() => Primary.PeekBack()?.Page ?? throw new InvalidOperationException("Back stack is empty.");
    public int PeekForward() => Primary.PeekForward()?.Page ?? throw new InvalidOperationException("Forward stack is empty.");

    // Annotations (shared via AnnotationFileManager when set)
    public AnnotationFile Annotations { get; set; } = new();
    public Stack<IUndoAction> UndoStack { get; } = new();
    public Stack<IUndoAction> RedoStack { get; } = new();
    private AnnotationFileManager? _annotationManager;

    // Cached rendered page and the DPI it was rendered at (delegated to the view).
    public IRenderedPage? CachedPage { get => Primary.CachedPage; private set => Primary.CachedPage = value; }
    public int CachedDpi { get => Primary.CachedDpi; private set => Primary.CachedDpi = value; }

    /// <summary>
    /// Document-wide content fraction: the smallest page-fractional rectangle that
    /// contains the union of analysed blocks across all pages seen so far.
    /// Only grows outward as more analyses land. Null until any analysis arrives.
    /// </summary>
    public ContentFraction? DocumentContentFraction { get; private set; }

    // Small pre-scaled thumbnail used by the minimap (≤200×280 px).
    public IRenderedPage? MinimapPage { get => Primary.MinimapPage; private set => Primary.MinimapPage = value; }

    public DocumentModel(string filePath, IPdfService pdf, IPdfTextService pdfText, IPdfLinkService pdfLink,
        CoreSettings config, IThreadMarshaller marshaller, ILogger? logger = null)
    {
        _config = config;
        var primary = new Viewport(config, this);
        _viewports = [primary];
        // Forward the primary view's per-view property changes to the doc-level StateChanged facade
        // so existing single-viewport subscribers keep seeing CurrentPage/PageWidth/PageHeight events.
        // Stored so PromotePrimary/RemoveViewport can move it onto a new primary.
        _primaryStateForwarder = name => StateChanged?.Invoke(name);
        primary.StateChanged += _primaryStateForwarder;
        _marshaller = marshaller;
        _logger = logger ?? NullLogger.Instance;
        FilePath = filePath;
        _pdf = pdf;
        _pdfText = pdfText;
        _pdfRulings = pdfText as IPdfRulingService;
        _pdfImages = pdfText as IPdfRasterImageService;
        _pdfLink = pdfLink;
        PageCount = _pdf.PageCount;
        _title = Path.GetFileName(filePath);
        _colourEffect = config.ColourEffect;
        _lineFocusBlur = config.LineFocusBlur;
        _lineHighlightEnabled = config.LineHighlightEnabled;
        _marginCropping = config.MarginCropping;
        _defaultAnalysisParams = new AnalysisParams(config.TableRowReading, config.CellNavigation);
        Outline = _pdf.Outline;
        _pageCacheRadius = config.PageCacheRadius;
        Primary.RenderDpi = config.RenderDpi;
        BackgroundQueue = new BackgroundAnalysisQueue(PageCount, config.BackgroundAnalysisWindowPages);
    }

    /// <summary>
    /// Applies background-analysis / cache tuning from an updated settings
    /// snapshot. Mirrors how <see cref="RailNav.UpdateConfig"/> propagates rail
    /// settings; called from the controller's config-changed path.
    /// </summary>
    /// <summary>Returns true if the table/cell-nav analysis params changed, so the caller can
    /// re-fetch each viewport's current page under the new variant (the cache is keyed by params,
    /// so the on-screen structure would otherwise stay stale until the user navigates away and back).</summary>
    internal bool UpdateBackgroundSettings(CoreSettings config)
    {
        _marshaller.AssertUIThread();
        _config = config;
        BackgroundQueue.WindowPages = config.BackgroundAnalysisWindowPages;
        _pageCacheRadius = config.PageCacheRadius;
        // When the global table/cell-nav default actually changes, adopt it as the new document
        // default and apply it to every viewport (matching the old doc-level behaviour). Unrelated
        // config changes (dark mode, scroll speed, …) leave any per-viewport divergence intact.
        var newParams = new AnalysisParams(config.TableRowReading, config.CellNavigation);
        bool paramsChanged = newParams != _defaultAnalysisParams;
        if (paramsChanged)
        {
            _defaultAnalysisParams = newParams;
            foreach (var vp in _viewports)
                vp.AnalysisParams = newParams;
        }
        EvictDistantPageCaches();
        return paramsChanged;
    }

    /// <summary>
    /// Drops text/link cache entries for pages no view needs, called when a viewport's page changes
    /// or cache tuning updates. A page is kept if it is within ±<see cref="_pageCacheRadius"/> of ANY
    /// view's current page (union over all viewports), so one view advancing can't drop a page another
    /// view still sits on (§5). The analysis-geometry cache is left intact (cheap to hold, expensive to
    /// recompute). No-op when eviction is disabled (<see cref="_pageCacheRadius"/> &lt;= 0).
    /// </summary>
    internal void EvictDistantPageCaches()
    {
        if (_pageCacheRadius <= 0) return;
        // OCR-recovered text is pinned. It cost a full recognition pass, it is small, and
        // nothing would ever re-run it: OCR only happens inside an analysis request, and a page
        // whose analysis is already cached is never resubmitted. Evicting it would silently and
        // permanently blank the page for search, export and reading position.
        EvictUnneeded(_textCache, _ocrPages);
        EvictUnneeded(_linkCache);

        List<(int, int)>? staleRulings = null;
        foreach (var key in _rulingCache.Keys)
            if (!AnyViewportNeeds(key.Page))
                (staleRulings ??= []).Add(key);
        if (staleRulings is not null)
            foreach (var key in staleRulings)
                _rulingCache.TryRemove(key, out _);

        List<(int, int)>? staleImages = null;
        foreach (var key in _imageCache.Keys)
            if (!AnyViewportNeeds(key.Page))
                (staleImages ??= []).Add(key);
        if (staleImages is not null)
            foreach (var key in staleImages)
                _imageCache.TryRemove(key, out _);
    }

    private void EvictUnneeded<TValue>(Dictionary<int, TValue> cache)
    {
        List<int>? stale = null;
        foreach (var page in cache.Keys)
            if (!AnyViewportNeeds(page))
                (stale ??= []).Add(page);
        if (stale is null) return;
        foreach (var page in stale)
            cache.Remove(page);
    }

    private void EvictUnneeded<TValue>(ConcurrentDictionary<int, TValue> cache, ConcurrentDictionary<int, byte> pinned)
    {
        // Gated so the pin scan and the removals are atomic against gated installs
        // (CacheExtractedText / SetOcrText): a page pinned after the scan must not be
        // removed by it (pinned OCR text is never re-recovered).
        lock (_textCacheGate)
        {
            List<int>? stale = null;
            foreach (var page in cache.Keys)
                if (!AnyViewportNeeds(page) && !pinned.ContainsKey(page))
                    (stale ??= []).Add(page);
            if (stale is null) return;
            foreach (var page in stale)
                cache.TryRemove(page, out _);
        }
    }

    private bool AnyViewportNeeds(int page)
    {
        // Only LIVE viewports pin caches: a parked view (IsLive=false — an orphaned Primary or a hidden
        // background tab) costs nothing, so its frozen page's text/link caches can be evicted. The host
        // owns the flag (visible/focused views are IsLive=true by default), mirroring the analysis
        // fan-out's IsViewportLive visibility gate; this method is model-level so it trusts the flag.
        foreach (var vp in _viewports)
            if (vp.IsLive && Math.Abs(page - vp.CurrentPage) <= _pageCacheRadius)
                return true;
        return false;
    }

    /// <summary>
    /// Adds a detached view of this document (split-pane / tear-off window): a fresh
    /// <see cref="Viewport"/> seeded from the current settings and the primary view's size, starting
    /// on page 0 with a default camera. The caller positions it (page / centre / zoom). Its render
    /// cache and camera are independent of the primary's. UI-thread only. A non-primary view's camera,
    /// zoom, rail-snap, auto-scroll, rasterisation, per-view page navigation and analysis fan-out are
    /// all fully independent (see <c>docs/multi-viewport-design.md</c> §5).
    /// </summary>
    public Viewport AddViewport()
    {
        _marshaller.AssertUIThread();
        // Display prefs are document-level now (#2) — the new view reads them via Owner. Its analysis
        // params are seeded from the document default in the Viewport constructor. Only the per-view
        // render-DPI tuning needs seeding here.
        var vp = new Viewport(_config, this)
        {
            RenderDpi = _config.RenderDpi,
        };
        vp.SetSize(Primary.Width, Primary.Height);
        _viewports.Add(vp);
        return vp;
    }

    /// <summary>
    /// Raised after a viewport is removed and disposed. The controller subscribes so it can re-point
    /// focus off a view that no longer exists (it owns no list of which view is focused). A proper
    /// event (not a single-slot callback like <see cref="StateChanged"/>) because a host subscribing
    /// for its own pane teardown must not be able to displace the controller's dangling-focus hook —
    /// clobbering it would leave <c>FocusedViewport</c> pointing at a disposed view.
    /// </summary>
    public event Action<Viewport>? ViewportRemoved;

    /// <summary>
    /// Removes and disposes a view (cancelling its in-flight renders and freeing its bitmaps). The
    /// <b>last</b> remaining view cannot be removed — the model needs ≥1 view for its lifetime. Removing
    /// the current <see cref="Primary"/> while siblings remain is allowed: the next view becomes Primary
    /// (Phase 4 — no orphaned primary). No-op if the view isn't ours. UI-thread only.
    /// </summary>
    public void RemoveViewport(Viewport vp)
    {
        _marshaller.AssertUIThread();
        // No-op if the view isn't ours (checked first, so removing a foreign/stale view never throws —
        // matching the documented contract even when only one view remains).
        if (!_viewports.Contains(vp)) return;
        if (_viewports.Count == 1)
            throw new InvalidOperationException("Cannot remove the last viewport.");

        bool wasPrimary = ReferenceEquals(vp, _viewports[0]);
        _viewports.Remove(vp);

        // If the primary was removed, the new index-0 view becomes Primary: re-home the forwarder and
        // announce the facade switch. (vp.Dispose() below also drops vp's own handlers.)
        if (wasPrimary)
            OnPrimaryChanged(vp, _viewports[0]);

        vp.Dispose();
        // Tell the controller before the caller's next tick, so a removed focused view can't be
        // ticked/dereferenced after its Cts and callbacks were torn down.
        ViewportRemoved?.Invoke(vp);
    }

    /// <summary>
    /// Promotes <paramref name="vp"/> to <see cref="Primary"/> (moves it to <c>Viewports[0]</c>),
    /// re-homing the doc-level StateChanged forwarder and announcing the facade switch. Lets the host
    /// keep a chosen surviving surface as primary before closing the original primary's surface, so the
    /// model is never left with an orphaned primary. No-op if already primary; throws if the view isn't
    /// ours. UI-thread only.
    /// </summary>
    public void PromotePrimary(Viewport vp)
    {
        _marshaller.AssertUIThread();
        var old = _viewports[0];
        if (ReferenceEquals(vp, old)) return;
        if (!_viewports.Contains(vp))
            throw new InvalidOperationException("Viewport does not belong to this document.");

        _viewports.Remove(vp);
        _viewports.Insert(0, vp);   // reorder first so the facade getters below see the new primary
        OnPrimaryChanged(old, vp);
    }

    /// <summary>
    /// Re-homes the doc-level StateChanged forwarder from <paramref name="oldPrimary"/> to
    /// <paramref name="newPrimary"/> and notifies subscribers that the Primary-delegating facade
    /// (<see cref="CurrentPage"/>/<see cref="PageWidth"/>/<see cref="PageHeight"/>) now reflects a
    /// different view. Called whenever <c>Viewports[0]</c> changes (promotion / primary removal) so a
    /// facade-bound consumer doesn't read a stale page across the swap. Caller has already updated
    /// <c>_viewports</c>.
    /// </summary>
    private void OnPrimaryChanged(Viewport oldPrimary, Viewport newPrimary)
    {
        oldPrimary.StateChanged -= _primaryStateForwarder;
        newPrimary.StateChanged += _primaryStateForwarder;
        StateChanged?.Invoke(nameof(CurrentPage));
        StateChanged?.Invoke(nameof(PageWidth));
        StateChanged?.Invoke(nameof(PageHeight));
    }

    /// <summary>
    /// Renders the current page bitmap. Safe to call from a background thread.
    /// Does NOT submit analysis (which requires UI-thread access to the worker).
    /// Returns false if the page could not be rendered.
    /// Uses prefetched bitmap if available for the current page (seamless auto-scroll transitions).
    /// </summary>
    public bool LoadPageBitmap() => Primary.LoadPageBitmap();

    /// <summary>
    /// Schedules background rendering of the specified page for seamless auto-scroll
    /// page transitions. The prefetched bitmap is consumed by the next LoadPageBitmap()
    /// call if it targets the same page. No-op if a prefetch is already pending or
    /// the page is out of range.
    /// </summary>
    internal void PrefetchPage(int pageIndex) => Primary.PrefetchPage(pageIndex);

    /// <summary>
    /// Set to true when a DPI re-render completes. The next animation frame
    /// picks this up and invalidates the page layer atomically with the
    /// camera update, avoiding mid-frame bitmap swaps. (Delegated to the view.)
    /// </summary>
    public bool DpiRenderReady { get => Primary.DpiRenderReady; internal set => Primary.DpiRenderReady = value; }

    /// <summary>
    /// Called on the UI thread when a DPI re-render completes, so the view can
    /// request an animation frame to pick up the new bitmap. (Delegated to the view.)
    /// </summary>
    public Action? OnDpiRenderComplete { get => Primary.OnDpiRenderComplete; set => Primary.OnDpiRenderComplete = value; }

    /// <summary>
    /// Checks if the current zoom demands a different DPI and schedules an
    /// async re-render on a background thread. A render-quality change sets a
    /// pending "dirty" flag (see <see cref="OnRenderQualityChanged"/>) that is
    /// treated as a forced re-render: it bypasses the hysteresis band so the new
    /// DPI takes effect on any change, not just large ones. It still respects the
    /// scroll-skip guard below — a forced re-render is deferred (stays dirty)
    /// while scrolling and retried from the animation tick (which polls
    /// <see cref="RenderDpiPending"/>) the moment scrolling stops.
    /// </summary>
    public bool UpdateRenderDpiIfNeeded() => Primary.UpdateRenderDpiIfNeeded();

    /// <summary>True while a render-quality change is queued but not yet applied
    /// (PDFium was busy, or the user is scrolling). Polled every frame by the
    /// animation tick so the deferred re-render fires as soon as the gate and
    /// scroll allow, even while another animation is still running.</summary>
    internal bool RenderDpiPending => Primary.RenderDpiDirty;

    /// <summary>
    /// Applies a new render-quality preset at runtime and invalidates the page
    /// cache so already-rasterised pages re-render at the new DPI — no restart.
    /// Called from the controller's config-changed path for every open document.
    /// No-op unless the resolved DPI tuning actually changed, so unrelated config
    /// changes (dark mode, scroll speed, …) don't needlessly drop the prefetch
    /// buffer or schedule a render. When it does change, the prefetched page
    /// (rasterised at the old DPI) is dropped and the current page is forced to
    /// re-render — deferred via the dirty flag while PDFium is busy or scrolling.
    /// </summary>
    internal void OnRenderQualityChanged(in RenderDpiSettings settings) => Primary.OnRenderQualityChanged(in settings);

    // Analysis submission + lookahead are per-view (they read the viewport's CurrentPage / page dims
    // / PendingRailSetup / lookahead queue) but write the document-level caches and feed the single
    // shared worker. Each takes the target Viewport; the no-vp overloads delegate to Primary so every
    // existing call site is unchanged (capstone §5.5 / analysis-fan-out phase).

    public void SubmitAnalysis(Viewport vp, AnalysisWorker? worker, IReadOnlySet<BlockRole> navigableRoles)
    {
        var pars = vp.AnalysisParams;
        if (TryGetAnalysis(vp.CurrentPage, pars, out var cached))
        {
            _logger.Debug($"[SubmitAnalysis] Page {vp.CurrentPage}: cache hit, {cached.Blocks.Count} blocks");
            ApplyAnalysis(vp, cached, navigableRoles);
            return;
        }

        if (worker is null) return;

        if (worker.IsInFlight(FilePath, vp.CurrentPage, pars))
        {
            _logger.Debug($"[SubmitAnalysis] Page {vp.CurrentPage}: already in flight");
            vp.PendingRailSetup = true;
            return;
        }

        int page = vp.CurrentPage;
        double pageW = vp.PageWidth, pageH = vp.PageHeight;
        string filePath = FilePath;
        int viewRotation = _viewRotation;
        vp.PendingRailSetup = true;

        _logger.Debug($"[SubmitAnalysis] Page {page}: scheduling pixmap on background thread...");
        var ct = _cts.Token;
        Task.Run(() =>
        {
            _logger.Debug($"[PDFium] analysis-pixmap pg {page} tid={Environment.CurrentManagedThreadId} file={Path.GetFileName(FilePath)}");
            try
            {
                ct.ThrowIfCancellationRequested();
                var (rgb, pxW, pxH) = _pdf.RenderPagePixmap(page, worker.InputSize, viewRotation);
                var pageText = _pdfText.ExtractPageText(_pdf.PdfBytes, page, viewRotation, _pdf.Password);
                var rulings = ExtractRulings(page, viewRotation);
                var images = ExtractRasterImages(page, viewRotation);
                _logger.Debug($"[SubmitAnalysis] Page {page}: pixmap ready {pxW}x{pxH}, {pageText.CharBoxes.Count} chars, submitting...");
                _marshaller.Post(() =>
                {
                    // vp.IsDisposed: the view may have been removed (RemoveViewport) while this
                    // prep task ran — it watches the document CTS, not the view's — so don't submit
                    // a worker request or write state for a view that's gone. viewRotation: a rotation
                    // that landed mid-prep cleared the text/analysis caches — this old-frame pageText
                    // and pixmap must not repopulate them (SetViewRotation resubmits in the new frame).
                    if (IsDisposed || vp.IsDisposed || vp.CurrentPage != page
                        || viewRotation != _viewRotation) return;
                    CacheExtractedText(page, pageText);
                    var (charBoxes, skew) = AnalysisInputFor(page, pageText);
                    // False with the key in flight is a duplicate, and that request's result seats
                    // this view. False with nothing in flight is a refusal (the worker's stages
                    // stopped after a fatal startup failure) and nothing ever will (issue #172).
                    if (!worker.Submit(new AnalysisRequest(filePath, page, rgb, pxW, pxH, pageW, pageH,
                            charBoxes, pars, rulings, viewRotation, skew, ct, images))
                        && !worker.IsInFlight(filePath, page, pars))
                        AbandonRailSetup(vp);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.Error($"Failed to prepare analysis input: {ex.Message}", ex);
                // Only for the page this task prepared, and only if no other request for it got
                // through: the view may have moved on, or a retry's prep may have succeeded.
                // Same staleness test as the success path: after a rotation or a params change the
                // view is waiting on a newer prep, which this failure says nothing about.
                _marshaller.Post(() =>
                {
                    if (!IsDisposed && !vp.IsDisposed && vp.CurrentPage == page
                        && viewRotation == _viewRotation && vp.AnalysisParams == pars
                        && !worker.IsInFlight(filePath, page, pars))
                        AbandonRailSetup(vp);
                });
            }
        }, ct);
    }

    public void SubmitAnalysis(AnalysisWorker? worker, IReadOnlySet<BlockRole> navigableRoles)
        => SubmitAnalysis(Primary, worker, navigableRoles);

    public void ReapplyNavigableRoles(Viewport vp, IReadOnlySet<BlockRole> navigableRoles)
    {
        if (TryGetAnalysis(vp.CurrentPage, vp.AnalysisParams, out var cached))
            vp.Rail.SetAnalysis(cached, navigableRoles, vp.PreserveRailOnSeat, vp.CurrentFocusBlockIndex);
    }

    public void ReapplyNavigableRoles(IReadOnlySet<BlockRole> navigableRoles)
        => ReapplyNavigableRoles(Primary, navigableRoles);

    private void ApplyAnalysis(Viewport vp, PageAnalysis analysis, IReadOnlySet<BlockRole> navigableRoles)
    {
        vp.Rail.SetAnalysis(analysis, navigableRoles, vp.PreserveRailOnSeat, vp.CurrentFocusBlockIndex);
        vp.PendingRailSetup = false;
    }

    /// <summary>
    /// Handles a request the worker gave up on (issue #172). Each view of this document waiting on
    /// that page and params is resubmitted the first time, since most failures are transient, and
    /// after that stops waiting (<see cref="AbandonRailSetup"/>). A view whose page already has a
    /// newer request in flight is left alone, because that request's result seats it. Returns true
    /// if any view stopped waiting, so the caller repaints. UI-thread only.
    /// </summary>
    internal bool OnAnalysisFailed(AnalysisFailure failure, AnalysisWorker worker,
        IReadOnlySet<BlockRole> navigableRoles)
    {
        _marshaller.AssertUIThread();
        // A failure from a frame this document has rotated away from says nothing about the
        // current frame: like a stale-frame result, it only frees the key, so resubmit any view
        // whose new-frame submission it suppressed, without spending that view's retry.
        bool staleFrame = failure.ViewRotation != _viewRotation;
        var key = (failure.Page, failure.Params);
        int failures = 0;   // counted once, and only when a view was actually waiting on it

        bool abandoned = false;
        foreach (var vp in _viewports)
        {
            if (vp.CurrentPage != failure.Page || !vp.PendingRailSetup
                || vp.AnalysisParams != failure.Params) continue;
            if (worker.IsInFlight(FilePath, failure.Page, failure.Params)) continue;

            if (staleFrame)
            {
                SubmitAnalysis(vp, worker, navigableRoles);
                continue;
            }
            if (failures == 0)
                _analysisFailures[key] = failures = _analysisFailures.GetValueOrDefault(key) + 1;

            if (failures <= MaxAnalysisRetries)
            {
                _logger.Debug($"[Analysis] Page {failure.Page}: analysis failed, retrying");
                SubmitAnalysis(vp, worker, navigableRoles);
            }
            else
            {
                _logger.Warn($"[Analysis] Page {failure.Page}: analysis failed {failures} times; no rail for this page");
                AbandonRailSetup(vp);
                abandoned = true;
            }
        }
        return abandoned;
    }

    /// <summary>
    /// Stops <paramref name="vp"/> waiting on an analysis that is never coming, so it no longer
    /// holds off lookahead and background analysis. The deferred skip and history seat waiting on
    /// that analysis go with it. So does the rail, unless it already holds a cached variant of this
    /// page: during the wait it usually still holds the previous page's (or old rotation's)
    /// geometry, which the pending flag was what kept from being navigated.
    /// </summary>
    internal void AbandonRailSetup(Viewport vp)
    {
        if (!vp.PendingRailSetup) return;
        vp.PendingRailSetup = false;
        vp.PendingSkip = null;
        vp.PendingHistorySeat = null;
        bool railOnThisPage = vp.Rail.Analysis is { } held
            && _analysisCache.TryGetValue(vp.CurrentPage, out var byParams)
            && byParams.Values.Any(a => ReferenceEquals(a, held));
        if (!railOnThisPage) vp.Rail.ClearAnalysis();
    }

    public void QueueLookahead(Viewport vp, int count)
    {
        vp.PendingAnalysis.Clear();
        if (_analysisCache.Count < PageCount)
            BackgroundQueue.Reset(vp.CurrentPage);
        var pars = vp.AnalysisParams;
        for (int i = 1; i <= count; i++)
        {
            int page = vp.CurrentPage + i;
            if (page < PageCount && !IsAnalysed(page, pars))
                vp.PendingAnalysis.Enqueue(page);
        }
    }

    public void QueueLookahead(int count) => QueueLookahead(Primary, count);

    public bool SubmitPendingLookahead(Viewport vp, AnalysisWorker? worker)
    {
        if (worker is null || !worker.IsIdle) return false;
        if (vp.PendingRailSetup) return false;

        var pars = vp.AnalysisParams;
        while (vp.PendingAnalysis.Count > 0)
        {
            int page = vp.PendingAnalysis.Dequeue();
            if (IsAnalysed(page, pars) || worker.IsInFlight(FilePath, page, pars)) continue;

            string filePath = FilePath;
            int viewRotation = _viewRotation;
            var ct = _cts.Token;
            Task.Run(() =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    // The page's OWN size, not the view's: the view is on another page, and pages of
                    // one document can differ (a cover page), which scaled every block off its text.
                    var (pageW, pageH) = _pdf.GetPageSize(page, viewRotation);
                    var (rgb, pxW, pxH) = _pdf.RenderPagePixmap(page, worker.InputSize, viewRotation);
                    var pageText = _pdfText.ExtractPageText(_pdf.PdfBytes, page, viewRotation, _pdf.Password);
                    var rulings = ExtractRulings(page, viewRotation);
                    var images = ExtractRasterImages(page, viewRotation);
                    _marshaller.Post(() =>
                    {
                        // viewRotation: same stale-frame guard as SubmitAnalysis — don't repopulate
                        // the caches a mid-prep rotation just cleared with old-frame geometry.
                        if (!IsDisposed && viewRotation == _viewRotation)
                        {
                            CacheExtractedText(page, pageText);
                            var (charBoxes, skew) = AnalysisInputFor(page, pageText);
                            worker.Submit(new AnalysisRequest(filePath, page, rgb, pxW, pxH, pageW, pageH,
                                charBoxes, pars, rulings, viewRotation, skew, ct, images));
                        }
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logger.Error($"Lookahead prepare failed for page {page + 1}: {ex.Message}", ex);
                }
            }, ct);
            return true;
        }
        return false;
    }

    public bool SubmitPendingLookahead(AnalysisWorker? worker) => SubmitPendingLookahead(Primary, worker);

    /// <summary>
    /// How many candidate pages one call may reject before giving up until the next frame. Only
    /// pages that would trigger speculative OCR are rejected, and rejecting one costs at most a
    /// text extraction (nothing is rasterised until a page is accepted), so a small budget is
    /// enough to skip past a run of scanned pages without a visible hitch on the UI thread.
    /// </summary>
    private const int MaxBackgroundProbesPerCall = 8;

    /// <summary>
    /// Submits the next background analysis page (outside the lookahead window).
    /// Returns true if a page was submitted, false if exhausted or worker busy.
    /// Prepares its input synchronously on the UI thread to avoid concurrent PDFium access —
    /// the pixmap is only 800x800 so that part takes ~5ms. Ruling extraction (backends that
    /// support it) is the expensive part, which is why it is cached per page.
    ///
    /// <para>
    /// Pages that would need OCR are skipped entirely while the mode is on (issue #100).
    /// Read-ahead is speculative by definition, and recognition is not a speculative-sized cost:
    /// one scanned page can occupy the OCR stage for tens of seconds — and the read-ahead window
    /// is <see cref="CoreSettings.BackgroundAnalysisWindowPages"/> pages on either side of the
    /// reader, so a scanned document would commit the engine to that for the whole window. Such a
    /// page is left to the on-demand path, which runs when the reader actually arrives at it.
    /// With OCR off nothing is skipped and the scan behaves exactly as it always did.
    /// </para>
    /// </summary>
    public bool SubmitBackgroundAnalysis(AnalysisWorker worker)
    {
        _marshaller.AssertUIThread();
        if (!worker.IsIdle) return false;
        // Defer while ANY viewport is still waiting on its own foreground rail analysis — not just the
        // Primary facade — so a background page can't jump the worker queue ahead of the page a focused
        // secondary/detached pane is actively waiting to read (mirrors IsPdfiumBusy's all-viewport gate).
        if (AnyViewportPendingRailSetup()) return false;
        if (IsPdfiumBusy) return false;
        if (BackgroundQueue.IsExhausted) return false;

        // Background scan produces the document-default variant (the canonical analysis the
        // document-wide index / content-fraction consume). A page counts as covered once any variant
        // is cached. Per-viewport non-default variants are produced on demand when a view navigates.
        var pars = _defaultAnalysisParams;
        bool ocrOn = worker.OcrMode != OcrMode.Off;

        for (int probe = 0; probe < MaxBackgroundProbesPerCall; probe++)
        {
            int? nextPage = BackgroundQueue.TryGetNext(
                IsPageAnalysed, page => worker.IsInFlight(FilePath, page, pars));
            if (nextPage is not { } page) return false;

            // Cheapest rejection first: a page already known to have no text layer of its own, and
            // no OCR output cached to stand in for one, needs no extraction to be ruled out.
            if (ocrOn && _textlessPages.ContainsKey(page) && !_ocrPages.ContainsKey(page)) continue;

            try
            {
                // Text before pixmap: it is the cheap half and it decides whether this page is
                // worth rasterising at all.
                var pageText = GetOrExtractText(page);
                var (charBoxes, skew) = AnalysisInputFor(page, pageText);
                if (ocrOn && charBoxes.Count == 0) continue;

                var (pageW, pageH) = _pdf.GetPageSize(page, _viewRotation);
                var (rgb, pxW, pxH) = _pdf.RenderPagePixmap(page, worker.InputSize, _viewRotation);
                worker.Submit(new AnalysisRequest(FilePath, page, rgb, pxW, pxH, pageW, pageH,
                    charBoxes, pars, ExtractRulings(page, _viewRotation), _viewRotation, skew,
                    _cts.Token, ExtractRasterImages(page, _viewRotation)));
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error($"Background analysis prepare failed for page {page + 1}: {ex.Message}", ex);
                return false;
            }
        }

        return false;
    }

    public bool GoToPage(Viewport vp, int page, AnalysisWorker? worker, IReadOnlySet<BlockRole> navigableRoles, double windowWidth, double windowHeight)
        => GoToPage(vp, page, worker, navigableRoles, windowWidth, windowHeight, PageTransition.Default);

    public bool GoToPage(Viewport vp, int page, AnalysisWorker? worker, IReadOnlySet<BlockRole> navigableRoles,
        double windowWidth, double windowHeight, PageTransition transition)
    {
        page = Math.Clamp(page, 0, PageCount - 1);
        if (page == vp.CurrentPage) return true;

        // Confinement chokepoint: a block-confined (portal) viewport must never leave its focus block's
        // page. Returns true (a silent no-op, like the same-page early-return above) rather than false,
        // because callers read false as a render failure. The mutating callers (back/forward history,
        // GoToPage(int), link clicks) are guarded at their entry points so nothing is half-applied before
        // this refusal; Viewport.CurrentPage's setter is the even-deeper backstop for the Primary facade.
        //
        // To MOVE a portal, a host re-aims it WITHOUT GoToPage: assign Focus for the new page FIRST (so
        // the view is momentarily un-confined — the new page doesn't match yet), then set CurrentPage,
        // LoadPageBitmap, and SubmitAnalysis (which reseats + re-collapses the rail). That is the only
        // bitmap/analysis-correct way to relocate a confined view.
        if (vp.CurrentFocusBlockIndex is not null) return true;

        int oldPage = vp.CurrentPage;
        double oldZoom = vp.Camera.Zoom;

        // In continuous mode, PreserveScreen re-anchors without moving the screen: compute the new
        // offset from the OLD anchor's camera and the shared layout BEFORE anything about the view
        // changes (docs/continuous-scroll-plan.md §1.2's renaming — see Viewport.PageOffset).
        bool continuous = vp.ContinuousScroll;
        bool preserve = continuous && transition == PageTransition.PreserveScreen && PageLayout is not null;
        double preservedOx = 0, preservedOy = 0;
        if (preserve)
        {
            var layout = PageLayout!;
            double z = vp.Camera.Zoom;
            // Re-anchor a→b: ox' = ox + (Left[b]-Left[a])·z (new minus old) — verified against the
            // plan's own invariance proof (§1.2): off_p must be identical whether computed from the
            // old anchor's camera or the new one's, which only holds with this sign, not the
            // (Left[a]-Left[b]) the plan document's line 62 states (a documented deviation: this is
            // the correct sign, confirmed independently by the DocOff-invariance derivation).
            preservedOx = vp.Camera.OffsetX + (layout.Left(page) - layout.Left(oldPage)) * z;
            preservedOy = vp.Camera.OffsetY + (layout.Top(page) - layout.Top(oldPage)) * z;
        }

        // Clear stale state from the previous page — the background task
        // for the old page will check vp.CurrentPage != page and discard its
        // result, so these flags must not linger.
        ClearPendingState(vp);

        double oldOx = vp.Camera.OffsetX, oldOy = vp.Camera.OffsetY;

        vp.CurrentPage = page;

        // Assign the new offset BEFORE LoadPageBitmap runs: in continuous mode LoadPageBitmap calls
        // EnsureRenderWindow, which reads DocumentOffsetY (derived from CurrentPage + Camera.OffsetY
        // together) to pick which neighbour pages to rasterise. CurrentPage is already the new anchor
        // at this point, so leaving Camera.OffsetY at its pre-transition value here would make that
        // one EnsureRenderWindow call compute the window from a page/offset pair that never actually
        // existed (old offset, new anchor) — picking the wrong neighbours for that call.
        if (preserve)
        {
            vp.Camera.OffsetX = preservedOx;
            vp.Camera.OffsetY = preservedOy;
        }
        else if (continuous)
        {
            // Explicit jump in continuous mode: page top lands at the viewport top; keep OffsetX as-is
            // (horizontal position is not page-relative the way vertical scroll position is).
            vp.Camera.OffsetY = 0;
        }

        if (!vp.LoadPageBitmap())
        {
            // Roll back through the confinement-bypassing setter: when a Focus targets the failed
            // destination page (the RetargetFocus flow assigns Focus first, then navigates), the view
            // became confined the instant CurrentPage committed above, and the public setter's
            // confinement guard would silently refuse this rollback — stranding CurrentPage on a page
            // whose bitmap never loaded while CachedPage/PageWidth/PageHeight still hold the old page.
            vp.Camera.OffsetX = oldOx;
            vp.Camera.OffsetY = oldOy;
            vp.ForceCurrentPage(oldPage);
            return false;
        }
        SubmitAnalysis(vp, worker, navigableRoles);
        vp.Camera.Zoom = oldZoom;
        // A page start lands flush (or centred, for a short page) — the strict clamp, not the
        // over-scroll one (#199), so a pan into the margin on the old page isn't carried over. A
        // PreserveScreen re-anchor must not move the screen, so it keeps the margin.
        vp.ClampCamera(windowWidth, windowHeight, overscroll: preserve);
        return true;
    }

    public bool GoToPage(int page, AnalysisWorker? worker, IReadOnlySet<BlockRole> navigableRoles, double windowWidth, double windowHeight)
        => GoToPage(Primary, page, worker, navigableRoles, windowWidth, windowHeight, PageTransition.Default);

    /// <summary>
    /// Clears transient state tied to a view's current page. Call before
    /// navigating that view away so that stale flags don't leak across pages.
    /// </summary>
    internal void ClearPendingState(Viewport vp)
    {
        vp.PendingRailSetup = false;
        vp.PendingSkip = null;
        vp.PendingHistorySeat = null;
        // A genuine page change resets rail position, so a lingering config-toggle preserve request
        // must not carry onto the new page.
        vp.PreserveRailOnSeat = false;
        vp.Prefetched?.Dispose();
        vp.Prefetched = null;
    }

    // --- Camera geometry: delegated to the view (capstone slice 2). The bodies live on
    //     Viewport (reading its own Camera/Rail/page dims + Owner.DocumentContentFraction);
    //     these wrappers keep DocumentModel's public surface and call sites untouched. ---

    /// <summary>
    /// Returns the page-space rectangle used by fit/centre operations.
    /// With margin cropping off (or no analysis yet), this is the full page.
    /// With margin cropping on, it's the content region of the page.
    /// </summary>
    public (double X, double Y, double W, double H) GetFitRect() => Primary.GetFitRect();

    /// <summary>
    /// Zoom that fits <paramref name="box"/> within the viewport with a uniform margin,
    /// clamped to the camera range. The limiting dimension wins so the whole block shows.
    /// </summary>
    public double ComputeBlockFitZoom(BBox box, double viewportW, double viewportH,
        double marginFraction = 0.08, bool floorAtZoomMin = true)
        => Primary.ComputeBlockFitZoom(box, viewportW, viewportH, marginFraction, floorAtZoomMin);

    /// <summary>
    /// Camera target (zoom + offsets) that centres <paramref name="box"/> in the viewport,
    /// fitting it via <see cref="ComputeBlockFitZoom"/> unless <paramref name="targetZoom"/> is
    /// given. Unlike rail framing this does NOT floor at the rail threshold — a large figure can
    /// be shown whole below 3×. Used by geometric centred framing for non-navigable blocks
    /// (figures/tables/charts) that the rail index can't seat. <paramref name="floorAtZoomMin"/>
    /// false lets an oversized confined block frame below <see cref="Camera"/>.ZoomMin (issue #81 item F).
    /// </summary>
    public (double Zoom, double OffsetX, double OffsetY) ComputeCenteredFrame(
        BBox box, double viewportW, double viewportH, double? targetZoom = null, bool floorAtZoomMin = true)
        => Primary.ComputeCenteredFrame(box, viewportW, viewportH, targetZoom, floorAtZoomMin);

    public void CenterPage(double windowWidth, double windowHeight) => Primary.CenterPage(windowWidth, windowHeight);

    public void FitWidth(double windowWidth, double windowHeight) => Primary.FitWidth(windowWidth, windowHeight);

    /// <summary>
    /// Applies the fit-width zoom while keeping the page-space y currently at
    /// the viewport top edge in place. Used when toggling margin cropping at
    /// fit-width zoom so the reading position stays anchored to the top.
    /// Horizontally, content is centred (same as <see cref="FitWidth"/>).
    /// </summary>
    public void FitWidthPreservingTop(double windowWidth, double windowHeight)
        => Primary.FitWidthPreservingTop(windowWidth, windowHeight);

    public void ClampCamera(double windowWidth, double windowHeight) => Primary.ClampCamera(windowWidth, windowHeight);

    public void ApplyZoom(double newZoom, double windowWidth, double windowHeight)
        => Primary.ApplyZoom(newZoom, windowWidth, windowHeight);

    public void UpdateRailZoom(double windowWidth, double windowHeight,
        double? cursorPageX = null, double? cursorPageY = null)
        => Primary.UpdateRailZoom(windowWidth, windowHeight, cursorPageX, cursorPageY);

    public void StartSnap(double windowWidth, double windowHeight) => Primary.StartSnap(windowWidth, windowHeight);

    public void StartSnapPreservingPosition(double windowWidth, double windowHeight,
        double horizontalFraction, double lineScreenY)
        => Primary.StartSnapPreservingPosition(windowWidth, windowHeight, horizontalFraction, lineScreenY);

    public void StartSnapToEnd(double windowWidth, double windowHeight) => Primary.StartSnapToEnd(windowWidth, windowHeight);

    public void LoadAnnotations(AnnotationFileManager manager)
    {
        _annotationManager = manager;
        Annotations = manager.Checkout(FilePath, _pdf.Password);
    }

    /// <summary>
    /// Generation counter incremented on every annotation mutation.
    /// Used by the UI to detect changes without deep comparison.
    /// </summary>
    public int AnnotationGeneration { get; private set; }

    public void MarkAnnotationsDirty()
    {
        AnnotationGeneration++;
        _annotationManager?.MarkDirty(FilePath);
    }

    // --- Bookmarks ---

    public void AddBookmark(string name, int page)
    {
        Annotations.Bookmarks.Add(new BookmarkEntry { Name = name, Page = page });
        MarkAnnotationsDirty();
    }

    public void RemoveBookmark(int index)
    {
        if (index < 0 || index >= Annotations.Bookmarks.Count) return;
        Annotations.Bookmarks.RemoveAt(index);
        MarkAnnotationsDirty();
    }

    public void RenameBookmark(int index, string newName)
    {
        if (index < 0 || index >= Annotations.Bookmarks.Count) return;
        Annotations.Bookmarks[index].Name = newName;
        MarkAnnotationsDirty();
    }

    public void AddAnnotation(int page, Annotation annotation)
    {
        // Annotation geometry is persisted in the rotation-0 display frame (the
        // sidecar and the PDF /Annots writer both assume it). Authoring while the
        // view is rotated would bake rotated-frame coordinates into the store, so
        // it is refused here as a backstop — hosts should disable annotation tools
        // while ViewRotation != 0 (see the ViewRotation docs).
        if (_viewRotation != 0)
        {
            _logger.Warn($"[Annotations] Refusing to add an annotation while ViewRotation={_viewRotation} — geometry would be stored in the rotated frame");
            return;
        }

        if (!Annotations.Pages.TryGetValue(page, out var list))
        {
            list = [];
            Annotations.Pages[page] = list;
        }
        list.Add(annotation);

        var action = new AddAnnotationAction(page, annotation);
        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
    }

    /// <summary>
    /// Edits a sticky note's body. Equivalent to <see cref="UpdateAnnotationContents"/>; kept for
    /// callers that have a typed note in hand.
    /// </summary>
    public void UpdateAnnotationText(int page, TextNoteAnnotation note, string newText)
        => UpdateAnnotationContents(page, note, newText);

    /// <summary>
    /// Sets the comment body (<see cref="Annotation.Contents"/>) of ANY annotation — a sticky
    /// note's text, or the comment attached to a highlight/underline/box — as one undo step.
    /// Null, empty, or whitespace-only clears the comment (the same "no comment" rule
    /// <see cref="TextMarkupMerge.TryBuildMerged"/> and the renderer's glyph apply). A note's legacy
    /// <c>Text</c> field is kept in sync: <see cref="Annotation.EffectiveContents"/> prefers
    /// <c>Contents</c> over <c>Text</c> (native PDF notes carry their body in <c>Contents</c>), so an
    /// edit to a native note would otherwise silently lose to the stale value. No-op when the body
    /// is unchanged.
    /// </summary>
    public void UpdateAnnotationContents(int page, Annotation annotation, string? newContents)
    {
        var next = string.IsNullOrWhiteSpace(newContents) ? null : newContents;
        var previous = string.IsNullOrWhiteSpace(annotation.Contents) ? null : annotation.Contents;
        if (annotation is TextNoteAnnotation { Contents: null } legacy && !string.IsNullOrWhiteSpace(legacy.Text))
            previous = legacy.Text;
        if (string.Equals(previous, next, StringComparison.Ordinal)) return;

        var action = new EditContentsAction(annotation, previous, next);
        action.Redo(Annotations);
        annotation.ModifiedUtc = DateTimeOffset.UtcNow;
        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
    }

    /// <summary>
    /// Merges <paramref name="seed"/> with every same-style text markup on <paramref name="page"/>
    /// it (transitively) overlaps — same subtype, colour, and opacity — into one annotation with a
    /// unioned rect list (<see cref="TextMarkupMerge"/>), as a single undo step. Returns the merged
    /// annotation, or null when nothing overlapped, the cluster carries conflicting comments, or a
    /// member is part of a reply thread (reported through <paramref name="refusal"/>; the page is
    /// then left untouched).
    /// <para>The seed may be a not-yet-added annotation (see <see cref="AddTextMarkupMerging"/>);
    /// it is then part of the merge but never added by itself.</para>
    /// </summary>
    public TextMarkupAnnotation? MergeOverlappingTextMarkup(int page, TextMarkupAnnotation seed,
        out TextMarkupMerge.Refusal refusal)
    {
        refusal = TextMarkupMerge.Refusal.NothingToMerge;
        if (!Annotations.Pages.TryGetValue(page, out var list)) return null;
        return MergeCluster(page, list, TextMarkupMerge.FindCluster(list, seed), out refusal);
    }

    /// <summary>
    /// Merges every cluster of overlapping same-style text markups on <paramref name="page"/>
    /// (one undo step per cluster). Clusters that are refused (conflicting comments, reply
    /// threads) are skipped. Returns the number of source annotations merged away (0 when nothing
    /// overlapped).
    /// </summary>
    public int MergeOverlappingTextMarkup(int page)
    {
        if (!Annotations.Pages.TryGetValue(page, out var list)) return 0;
        int mergedAway = 0;
        var visited = new HashSet<Annotation>();
        // Snapshot: each merge mutates the live list. Every member of a visited cluster is
        // marked, so a source merged away earlier in the pass is never re-seeded.
        foreach (var ann in list.ToList())
        {
            if (ann is not TextMarkupAnnotation m || visited.Contains(m)) continue;
            var cluster = TextMarkupMerge.FindCluster(list, m);
            foreach (var c in cluster) visited.Add(c);
            if (cluster.Count < 2) continue;
            if (MergeCluster(page, list, cluster, out _) is not null)
                mergedAway += cluster.Count - 1;
        }
        return mergedAway;
    }

    /// <summary>
    /// Applies one cluster merge as a single undo step, or refuses it: fewer than two members,
    /// conflicting comments (<see cref="TextMarkupMerge.TryBuildMerged"/>), or a member that is
    /// itself a reply (<see cref="TextMarkupMerge.IsThreaded"/>). Replies <i>to</i> a merged-away
    /// source are re-pointed at the merged annotation as part of the same undo step.
    /// </summary>
    private TextMarkupAnnotation? MergeCluster(int page, List<Annotation> list,
        List<TextMarkupAnnotation> cluster, out TextMarkupMerge.Refusal refusal)
    {
        refusal = TextMarkupMerge.TryBuildMerged(cluster, out var merged);
        if (refusal == TextMarkupMerge.Refusal.None && TextMarkupMerge.IsThreaded(list, cluster))
            refusal = TextMarkupMerge.Refusal.Threaded;
        if (refusal != TextMarkupMerge.Refusal.None || merged is null)
        {
            if (refusal != TextMarkupMerge.Refusal.NothingToMerge)
                _logger.Info($"[Annotations] Not merging {cluster.Count} markups on page {page}: {refusal}");
            return null;
        }

        var action = new MergeAnnotationsAction(page, cluster, merged);
        action.Redo(Annotations);
        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
        return merged;
    }

    /// <summary>
    /// Adds a freshly authored text markup, merging it into any same-style markup it overlaps
    /// (one undo step either way). Same rotation guard as <see cref="AddAnnotation"/>. Returns
    /// the annotation now on the page: <paramref name="markup"/> itself when nothing overlapped
    /// (or the merge was refused), else the merged one.
    /// </summary>
    public TextMarkupAnnotation? AddTextMarkupMerging(int page, TextMarkupAnnotation markup)
    {
        if (_viewRotation != 0)
        {
            _logger.Warn($"[Annotations] Refusing to add an annotation while ViewRotation={_viewRotation} — geometry would be stored in the rotated frame");
            return null;
        }
        if (Annotations.Pages.TryGetValue(page, out _)
            && MergeOverlappingTextMarkup(page, markup, out _) is { } merged)
            return merged;
        AddAnnotation(page, markup);
        return markup;
    }

    public void PushUndoAction(IUndoAction action)
    {
        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
    }

    /// <summary>
    /// Adds a reply to <paramref name="parent"/> as one undo step and returns it (null when the
    /// text is blank, the parent is not in this document, or the view is rotated — same guard as
    /// <see cref="AddAnnotation"/>). The reply is a <see cref="TextNoteAnnotation"/> anchored at the
    /// thread root's top-left corner, with <see cref="Annotation.Author"/> and
    /// <see cref="Annotation.CreatedUtc"/> stamped (author only when non-empty).
    /// <para>Threads are flat: replying to a reply attaches to that thread's <i>root</i>
    /// (<see cref="AnnotationThreads.RootOf"/>), never nests deeper. The root gets a
    /// <see cref="Annotation.NativeId"/> if it has none, as part of the same undo step.</para>
    /// </summary>
    public TextNoteAnnotation? AddReply(Annotation parent, string text, string? author = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (_viewRotation != 0)
        {
            _logger.Warn($"[Annotations] Refusing to add a reply while ViewRotation={_viewRotation} — geometry would be stored in the rotated frame");
            return null;
        }
        if (AnnotationThreads.PageOf(Annotations, parent) is null) return null;

        var root = AnnotationThreads.RootOf(Annotations, parent);
        if (AnnotationThreads.PageOf(Annotations, root) is not { } page) return null;

        // An in-PDF annotation with no /NM is unidentifiable to the writer: minting an id would make
        // it look like a missing annotation (duplicated on save, or deleted again after an undo).
        if (string.IsNullOrEmpty(root.NativeId) && root.Source == AnnotationSource.InPdf)
        {
            _logger.Warn("[Annotations] Refusing to reply to an in-PDF annotation that has no /NM");
            return null;
        }

        string? minted = string.IsNullOrEmpty(root.NativeId) ? Guid.NewGuid().ToString() : null;
        var bounds = AnnotationGeometry.GetAnnotationBounds(root);
        var reply = new TextNoteAnnotation
        {
            X = bounds?.Left ?? 0,
            Y = bounds?.Top ?? 0,
            Color = "#FFFF00",
            Opacity = 0.9f,
            Text = text,
            Contents = text,
            InReplyTo = minted ?? root.NativeId,
            CreatedUtc = DateTimeOffset.UtcNow,
        };
        if (!string.IsNullOrWhiteSpace(author)) reply.Author = author;

        var action = new AddReplyAction(page, root, reply, minted);
        action.Redo(Annotations);
        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
        return reply;
    }

    /// <summary>The reply threads of this document (see <see cref="AnnotationThreads.Build"/>),
    /// optionally only those rooted on <paramref name="page"/>.</summary>
    public List<AnnotationThread> GetThreads(int? page = null) => AnnotationThreads.Build(Annotations, page);

    /// <summary>
    /// Removes an annotation as one undo step, together with every reply beneath it (as Acrobat does),
    /// so deleting a comment never leaves its replies stranded as unrelated notes.
    /// </summary>
    public void RemoveAnnotation(int page, Annotation annotation)
    {
        var action = new RemoveAnnotationAction(page, annotation);
        action.Redo(Annotations);

        UndoStack.Push(action);
        RedoStack.Clear();
        MarkAnnotationsDirty();
    }

    public void Undo()
    {
        if (UndoStack.Count == 0) return;
        var action = UndoStack.Pop();
        action.Undo(Annotations);
        RedoStack.Push(action);
        MarkAnnotationsDirty();
    }

    public void Redo()
    {
        if (RedoStack.Count == 0) return;
        var action = RedoStack.Pop();
        action.Redo(Annotations);
        UndoStack.Push(action);
        MarkAnnotationsDirty();
    }

    /// <summary>
    /// Returns cached text for a page, extracting it on first access.
    /// Must be called on the UI thread (PDFium is not thread-safe).
    /// </summary>
    public PageText GetOrExtractText(int pageIndex)
    {
        _marshaller.AssertUIThread();
        if (_textCache.TryGetValue(pageIndex, out var cached))
            return cached;
        var text = _pdfText.ExtractPageText(_pdf.PdfBytes, pageIndex, _viewRotation, _pdf.Password);
        // The guard inside only bites when an OCR entry landed while we extracted (SetOcrText
        // from a result callback, which a headless marshaller runs on the worker thread) —
        // return whatever won, so a caller never sees an empty extraction over cached OCR text.
        CacheExtractedText(pageIndex, text);
        return _textCache.GetValueOrDefault(pageIndex, text);
    }

    /// <summary>
    /// Returns cached links for a page, extracting them on first access.
    /// Must be called on the UI thread (PDFium is not thread-safe).
    /// </summary>
    public List<PdfLink> GetOrExtractLinks(int pageIndex)
    {
        _marshaller.AssertUIThread();
        if (_linkCache.TryGetValue(pageIndex, out var cached))
            return cached;
        var links = _pdfLink.ExtractPageLinks(_pdf.PdfBytes, pageIndex, _viewRotation, _pdf.Password);
        _linkCache[pageIndex] = links;
        return links;
    }

    /// <summary>
    /// Hit-tests a point (page-point space) against PDF links on <paramref name="page"/>.
    /// Uses the cached link list for fast in-memory lookup. Per-page so a focused detached pane
    /// can hit-test links on ITS page, not the Primary facade's.
    /// </summary>
    public PdfLink? HitTestLink(int page, double pageX, double pageY)
    {
        var links = GetOrExtractLinks(page);
        foreach (var link in links)
        {
            if (link.Rect.Contains((float)pageX, (float)pageY))
                return link;
        }
        return null;
    }

    /// <summary>Hit-tests links on the current (Primary-facade) page. See the per-page overload.</summary>
    public PdfLink? HitTestLink(double pageX, double pageY) => HitTestLink(CurrentPage, pageX, pageY);

    // --- Cache mutation methods ---

    internal void SetAnalysis(int page, AnalysisParams pars, PageAnalysis analysis)
    {
        _marshaller.AssertUIThread();
        if (!_analysisCache.TryGetValue(page, out var byParams))
            _analysisCache[page] = byParams = [];
        byParams[pars] = analysis;
        _analysisFailures.Remove((page, pars));

        // Content fraction is param-invariant (top-level blocks don't change with row/cell splitting),
        // so accumulate from whatever variant lands; the union only grows.
        var frac = PageCropUtil.ComputeFraction(analysis);
        var next = DocumentContentFraction is { } existing ? existing.Union(frac) : frac;
        if (!next.Equals(DocumentContentFraction))
            DocumentContentFraction = next;

        AnalysisCacheUpdated?.Invoke();
    }

    internal void SetText(int page, PageText text)
    {
        _marshaller.AssertUIThread();
        CacheExtractedText(page, text);
    }

    /// <summary>
    /// Caches the text a prep task extracted from the page's own text layer.
    ///
    /// <para>
    /// An empty extraction must not evict OCR-recovered text for the same page. OCR only ever
    /// runs where the extractor found nothing, so re-extraction of that page produces nothing
    /// again — and overwriting with it blanks the page for search, export and reading position
    /// until the next analysis result lands (and, once the analysis is cached, for good).
    /// <see cref="SetOcrText"/> guards the same collision from the other side.
    /// </para>
    /// <para>
    /// An empty extraction is also how a page is known to have no text layer, which is what
    /// <see cref="InvalidateOcrDependentAnalysis"/> keys on — so it is recorded either way.
    /// </para>
    /// </summary>
    private void CacheExtractedText(int page, PageText text)
    {
        lock (_textCacheGate)
        {
            if (text.CharBoxes.Count == 0)
            {
                _textlessPages.TryAdd(page, 0);
                if (_textCache.TryGetValue(page, out var existing) && existing.CharBoxes.Count > 0) return;
            }
            else
            {
                _textlessPages.TryRemove(page, out _);
                _ocrPages.TryRemove(page, out _);
                _ocrSkew.TryRemove(page, out _);
            }
            _textCache[page] = text;
        }
    }

    /// <summary>
    /// The char boxes and skew an analysis request for <paramref name="page"/> should carry,
    /// given what the extractor just returned in <paramref name="extracted"/>.
    ///
    /// <para>
    /// For a page with a text layer this is simply that text. For a scanned page it is the OCR
    /// output of an earlier pass, when there is one: the worker skips recognition whenever the
    /// request already carries char boxes, so handing them back turns a re-analysis from tens of
    /// seconds into the ~1 s of layout inference it should have been (issue #100). The skew rides
    /// along because the worker gates it on the <i>current</i> DeskewOcrLines setting rather than
    /// the one in force when it was measured — that is what makes toggling deskew cheap.
    /// </para>
    /// <para>
    /// Reads the text caches under <see cref="_textCacheGate"/> so the (pin, text, skew) triple
    /// is consistent: all three submission paths resolve their input in their marshalled
    /// callback, which a synchronous (headless) marshaller runs on a pool thread.
    /// </para>
    /// </summary>
    private (IReadOnlyList<CharBox> CharBoxes, float Skew) AnalysisInputFor(int page, PageText extracted)
    {
        // Membership of _ocrPages is itself the test for "no text layer of its own": the moment a
        // real extraction produces char boxes, CacheExtractedText drops the page from the set. So
        // this needs no comparison against `extracted` — which on the background path is often the
        // recovered text already, since it comes from the same cache.
        lock (_textCacheGate)
        {
            if (_ocrPages.ContainsKey(page)
                && _textCache.TryGetValue(page, out var recovered)
                && recovered.CharBoxes.Count > 0)
                return (recovered.DedupedCharBoxes, _ocrSkew.GetValueOrDefault(page));
        }

        return (extracted.DedupedCharBoxes, 0f);
    }

    /// <summary>
    /// Reads a page's vector ruling lines, or null when the backend cannot supply them.
    ///
    /// <para>
    /// Called from the analysis-prep background tasks, alongside text extraction and on the
    /// same thread, so it inherits their thread-safety story. Best-effort by design: rulings
    /// only ever sharpen table column detection, and a backend that throws on an unusual page
    /// must cost that page nothing more than the raster fallback it would have used anyway.
    /// </para>
    /// <para>
    /// Cached per (page, rotation): on the PdfPig backend this re-opens the document and walks
    /// the page's paths, a second full content-stream parse on top of text extraction and under
    /// the same gate that serialises rendering — and the foreground, lookahead and background
    /// submission paths all ask for the same pages.
    /// </para>
    /// </summary>
    /// <summary>
    /// The page's raster-image bounds (<see cref="IPdfRasterImageService"/>), or null when the
    /// backend cannot report them, the page has none, or extraction failed — in each case the
    /// model's blocks are used as they are. Cached per (page, rotation) like
    /// <see cref="ExtractRulings"/>.
    /// </summary>
    private IReadOnlyList<BBox>? ExtractRasterImages(int page, int viewRotation)
    {
        if (_pdfImages is null) return null;
        var key = (page, viewRotation);
        if (_imageCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var images = _pdfImages.ExtractRasterImages(_pdf.PdfBytes, page, viewRotation, _pdf.Password);
            var result = images.Count == 0 ? null : images;
            _imageCache[key] = result;
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error($"Raster-image extraction failed for page {page}; screenshots are not merged", ex);
            _imageCache[key] = null;
            return null;
        }
    }

    private PageRulings? ExtractRulings(int page, int viewRotation)
    {
        if (_pdfRulings is null) return null;
        var key = (page, viewRotation);
        if (_rulingCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var rulings = _pdfRulings.ExtractRulings(_pdf.PdfBytes, page, viewRotation, _pdf.Password);
            var result = rulings.IsEmpty ? null : rulings;
            _rulingCache[key] = result;
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error($"Ruling extraction failed for page {page}; falling back to raster rules", ex);
            _rulingCache[key] = null;
            return null;
        }
    }

    /// <summary>
    /// Installs OCR-recovered text for a page that has no text layer of its own. Refuses to
    /// overwrite a cached entry that already carries char boxes: OCR only ever runs for a page
    /// the extractor found empty, but the extraction and the analysis race (the prep task
    /// caches the extracted text, the worker returns the OCR text later), and a real text layer
    /// must always win.
    /// </summary>
    /// <param name="skew">
    /// The page skew OCR measured, in radians, raw — i.e. before the DeskewOcrLines gate. Cached
    /// with the text so a later request for the same page can carry both and skip recognition.
    /// </param>
    internal void SetOcrText(int page, PageText text, float skew = 0f)
    {
        _marshaller.AssertUIThread();
        lock (_textCacheGate)
        {
            if (_textCache.TryGetValue(page, out var existing) && existing.CharBoxes.Count > 0) return;
            _textCache[page] = text;
            _textlessPages.TryAdd(page, 0);
            if (text.CharBoxes.Count > 0)
            {
                _ocrPages.TryAdd(page, 0);
                _ocrSkew[page] = skew;
            }
        }
    }

    /// <summary>
    /// Drops the cached analysis — and, unless told otherwise, any OCR text — for every page with
    /// no text layer of its own, so a change to the OCR mode actually reaches pages that were
    /// already analysed. Returns those pages, for the caller to resubmit the views sitting on them.
    ///
    /// <para>
    /// The worker's mode flag only steers requests it has yet to receive, and a page whose
    /// analysis is cached is never resubmitted — so without this, switching OCR on affects
    /// nothing already read and switching it off leaves OCR-derived blocks in place, both for
    /// the rest of the session. Pages that have a text layer are untouched: OCR never ran for
    /// them and never will, so their analysis cannot depend on the mode.
    /// </para>
    /// </summary>
    /// <param name="dropRecoveredText">
    /// Whether to discard the OCR text too. True for a change to the OCR <i>mode</i>, which
    /// changes what recognition would produce. False for a setting that only changes how the
    /// existing output is post-processed — deskew being the one that does — where keeping the
    /// text lets the resubmission reuse it instead of paying for recognition again (issue #100).
    /// </param>
    internal IReadOnlyList<int> InvalidateOcrDependentAnalysis(bool dropRecoveredText = true)
    {
        _marshaller.AssertUIThread();
        var affected = new List<int>();
        // Gated so the textless snapshot and the per-page drops are atomic against gated
        // installs/reads: a page a prep marks textless mid-invalidate is either fully
        // before or fully after this pass, never half-dropped.
        lock (_textCacheGate)
        {
            if (_textlessPages.IsEmpty) return [];
            foreach (int page in _textlessPages.Keys)
            {
                if (_analysisCache.Remove(page)) affected.Add(page);
                if (!dropRecoveredText) continue;
                if (_ocrPages.TryRemove(page, out _))
                {
                    _ocrSkew.TryRemove(page, out _);
                    _textCache.TryRemove(page, out _);
                }
            }
        }
        if (affected.Count > 0) BackgroundQueue.Reset(Primary.CurrentPage);
        return affected;
    }

    internal void SetLinks(int page, List<PdfLink> links)
    {
        _marshaller.AssertUIThread();
        _linkCache[page] = links;
    }

    // Navigation history is per-view: mutation lives on Viewport (PushHistory/PopBack/PopForward) and
    // the controller routes Back/Forward through FocusedViewport. The read-only BackStackCount /
    // ForwardStackCount / PeekBack / PeekForward facades above remain Primary-scoped for the existing
    // single-view query surface.

    /// <summary>
    /// Base render DPI at zoom 1.0 (before the tier-step quantisation and
    /// clamping). A PDF point is 1/72", so 150 is ~2.08× oversampling — headroom
    /// that keeps the rasterised page sharp through the compositor's display-scale
    /// upscale on HiDPI screens without the renderer needing to know the scale.
    /// </summary>
    private const double BaseDpiPerZoom = 150.0;

    /// <summary>
    /// Calculates the appropriate render DPI for a zoom level, quantised to the
    /// preset's tier step, clamped to the preset's [MinDpi, MaxDpi] band, and
    /// finally lowered if a full-page bitmap at that DPI would exceed the preset's
    /// pixel-area ceiling. Pure math — no rendering-library dependency.
    /// </summary>
    /// <param name="zoom">Camera zoom factor.</param>
    /// <param name="pageWidthPts">Page width in PDF points (1/72"). <c>&lt;= 0</c> skips the area ceiling.</param>
    /// <param name="pageHeightPts">Page height in PDF points. <c>&lt;= 0</c> skips the area ceiling.</param>
    /// <param name="settings">Resolved render-quality tuning (see <see cref="RenderDpiSettings"/>).</param>
    public static int CalculateRenderDpi(double zoom, double pageWidthPts, double pageHeightPts, in RenderDpiSettings settings)
    {
        // Defensively normalise the bounds: ForPreset always yields valid values,
        // but this is a public entry point and `in` settings could be a default
        // (all-zero) or hand-built struct. Guarantee step >= 1, a positive floor
        // (never return 0 DPI to RenderPage), and MaxDpi >= MinDpi (Math.Clamp
        // throws on an inverted range). Valid presets are unaffected.
        int step = Math.Max(1, settings.TierStep);
        int minDpi = Math.Max(1, settings.MinDpi);
        int maxDpi = Math.Max(minDpi, settings.MaxDpi);
        int raw = (int)(zoom * BaseDpiPerZoom);
        int rounded = ((raw + step / 2) / step) * step;
        int dpi = Math.Clamp(rounded, minDpi, maxDpi);

        // Pixel-area ceiling: a full page rendered at `dpi` is
        // (w/72 · dpi) × (h/72 · dpi) px. If that exceeds the megapixel budget,
        // drop to the largest DPI that fits — but never below the readability
        // floor, even for a pathologically large page.
        if (settings.MaxMegapixels > 0 && pageWidthPts > 0 && pageHeightPts > 0)
        {
            double pageAreaSqInches = (pageWidthPts / 72.0) * (pageHeightPts / 72.0);
            double maxDpiByArea = Math.Sqrt(settings.MaxMegapixels * 1_000_000.0 / pageAreaSqInches);
            if (maxDpiByArea < dpi)
                dpi = Math.Max(minDpi, (int)maxDpiByArea);
        }
        return dpi;
    }

    /// <summary>
    /// The render DPI a continuous-scroll neighbour page should use — one tier step below the
    /// anchor DPI a plain <see cref="CalculateRenderDpi"/> call would return for the same zoom/size,
    /// clamped to <see cref="RenderDpiSettings.MinDpi"/> (issue #115: a neighbour is, by
    /// construction, only partially visible and never the rail page, so it does not need the same
    /// sharpness the anchor does — the reduction cuts its bitmap's pixel count, and hence memory, by
    /// roughly (lowerDpi/anchorDpi)² without touching what actually gets read). When the neighbour
    /// becomes the anchor (<c>Viewport.TryTakeFromWindow</c>), <c>Viewport.LoadPageBitmap</c> flags a
    /// forced re-render so the page is promoted back to full anchor quality rather than staying at
    /// the lower tier indefinitely.
    /// </summary>
    public static int CalculateNeighbourRenderDpi(double zoom, double pageWidthPts, double pageHeightPts, in RenderDpiSettings settings)
    {
        int anchorDpi = CalculateRenderDpi(zoom, pageWidthPts, pageHeightPts, settings);
        int minDpi = Math.Max(1, settings.MinDpi);
        int step = Math.Max(1, settings.TierStep);
        return Math.Max(minDpi, anchorDpi - step);
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        // §6 disposal ordering: cancel the doc-level analysis tasks, then dispose every view. Each
        // Viewport.Dispose cancels its own in-flight render/prefetch/DPI tasks before freeing the
        // bitmaps they touch, and clears its callbacks (incl. the auto-scroll StateChanged hook wired
        // in DocumentController.AddDocument). Each task's Post callback re-checks IsDisposed and
        // disposes its own result, so a late one is harmless.
        _cts.Cancel();
        _annotationManager?.Release(FilePath);
        foreach (var vp in _viewports)
            vp.Dispose();
        _cts.Dispose();

        StateChanged = null;
        AnalysisCacheUpdated = null;
        ViewportRemoved = null;
    }
}
