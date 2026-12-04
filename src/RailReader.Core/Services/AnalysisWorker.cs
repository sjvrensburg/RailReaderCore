using System.Collections.Concurrent;
using System.Threading.Channels;
using RailReader.Core;
using RailReader.Core.Models;

namespace RailReader.Core.Services;

public sealed record AnalysisRequest(
    string FilePath, int Page, byte[] RgbBytes,
    int PxW, int PxH, double PageW, double PageH,
    IReadOnlyList<CharBox>? CharBoxes,
    AnalysisParams Params,
    // The page's vector ruling lines, when the PDF backend can read them (see
    // IPdfRulingService). Null for a backend that cannot, or a page with no vector content.
    PageRulings? Rulings = null,
    // The document ViewRotation the pixmap was rasterised under. Carried through to the result so
    // the consumer can reject a result whose geometry is in a display frame the document has since
    // rotated away from (the caches were cleared; old-frame blocks must not repopulate them).
    int ViewRotation = 0,
    // The page's skew in radians, when a previous OCR pass already measured it and the caller is
    // handing that pass's char boxes back in CharBoxes (see AnalysisResult.OcrSkew).
    // 0 means "not measured", which is also every request for a page with a real text layer.
    // Carrying it is what lets a re-analysis keep the deskew correction without re-running
    // recognition — the expensive half of the OCR path, and the whole of issue #100's cost.
    float OcrSkew = 0f,
    // Cancelled when nobody will consume this request's result any more — in practice the
    // submitting document's own lifetime token, so closing one tab stops that tab's queued
    // work instead of the worker grinding through minutes of recognition for a document that
    // is gone. Default None means "never cancelled", which is every existing call site.
    //
    // Genuinely preemptive on the OCR path as of RapidOcrNet 4.0, which terminates an inference
    // in flight rather than only between them — so an abandoned scan stops within a kernel or
    // two instead of running out its remaining minute. Layout inference is still interrupted only
    // at stage boundaries, which costs at most the ~1s a page takes.
    //
    // Deliberately NOT wired to navigation: analysis for a page the reader has left is still
    // cached and still wanted, so abandoning it would only buy a repeat later.
    CancellationToken Cancellation = default,
    // Where the page draws bitmaps, when the PDF backend can say (see IPdfRasterImageService);
    // lets post-processing keep a screenshot the model split into widgets as one figure. Null for
    // a backend that cannot, or a page with no images.
    IReadOnlyList<BBox>? RasterImages = null);

public sealed record AnalysisResult(
    string FilePath, int Page, AnalysisParams Params, PageAnalysis Analysis,
    int ViewRotation = 0,
    // Text recovered by OCR for a page that had no text layer, in page-point space, or null
    // (page had a text layer, OCR is off, or it ran in Lines mode). The consumer caches it as
    // the page's text so search/export/VLM see a scanned page the same way as a digital one.
    PageText? OcrText = null,
    // The page skew OCR measured, in radians, BEFORE the DeskewOcrLines gate — the raw
    // measurement, so a consumer that caches it alongside OcrText can hand it back on a later
    // request and have the shear re-applied (or dropped) under whatever the setting is then.
    // 0 when OCR did not run or found no confident estimate.
    float OcrSkew = 0f);

/// <summary>
/// A request the worker ended without publishing a result, other than by cancellation: the
/// analyzer threw on the page, or the layout stage was gone (a fatal analyzer startup failure)
/// before the request reached it. Read with <see cref="AnalysisWorker.PollFailure"/>. The
/// request's in-flight key is already released by the time this is readable, so a consumer may
/// resubmit the same (file, page, params) straight away. <paramref name="Error"/> is the
/// exception that ended the request, or null when it was dropped because the layout stage had
/// stopped. <paramref name="ViewRotation"/> is the request's, as on <see cref="AnalysisResult"/>,
/// so a consumer can tell a failure from a frame it has since rotated away from.
/// </summary>
public sealed record AnalysisFailure(
    string FilePath, int Page, AnalysisParams Params, int ViewRotation = 0, Exception? Error = null);

/// <summary>
/// Runs layout analysis — and, for a page with no text layer, the OCR that has to precede it —
/// off the UI thread, taking requests on one channel and publishing results on another.
///
/// <para>
/// <b>Two stages, two threads.</b> OCR and layout inference run on separate threads connected by
/// a channel, because they are independent for different pages: recognising page N does not have
/// to block inference for page M. A single loop running OCR inline meant one scanned page under a
/// heavy model set held the only worker for its entire recognition — measured at over two minutes
/// with PP-OCRv6 Medium — during which layout analysis stopped for every open document
/// (issue #100). <see cref="Submit"/> routes each request to the stage it actually needs, so a
/// page that comes with its own char boxes never queues behind one that does not.
/// </para>
/// <para>
/// <b>Layout first, for a model that predicts page geometry</b>
/// (<see cref="LayoutModelCapabilities.ProvidesPageGeometry"/>, PP-DocLayoutV4). A page that needs
/// OCR goes layout → OCR → layout: inference first, so the predicted quarter turn
/// (<see cref="PageGeometry.ConfidentQuarterTurns"/>) can turn the pixmap upright for recognition
/// (<see cref="RasterRotation"/>), then post-processing on the inference already run. Inference is
/// done once either way, and a page with a text layer never goes near the OCR stage.
/// </para>
/// <para>
/// The stages have no ordering guarantee between them: a layout-only request submitted second can
/// complete first. Nothing downstream depends on order — every result carries its own
/// (file, page, params) key, and the in-flight set admits one request per key at a time.
/// </para>
/// </summary>
public sealed class AnalysisWorker : IDisposable
{
    /// <summary>
    /// A request that has cleared the OCR stage, carrying whatever that stage recovered. A
    /// request needing no OCR is written straight here by <see cref="Submit"/>.
    /// </summary>
    private readonly record struct LayoutJob(
        AnalysisRequest Request, PageText? OcrText, List<BBox>? OcrLines, float OcrSkew,
        PageAnalysis? Inferred = null, bool PendingOcr = false);

    /// <summary>
    /// A request bound for the OCR stage. <see cref="Inferred"/> is the layout inference already run
    /// for it — set when the model predicts page geometry, so layout ran first — and
    /// <see cref="QuarterTurns"/> the clockwise turns that geometry says read the page upright,
    /// which recognition runs under (<see cref="RunOcr"/>).
    /// </summary>
    private readonly record struct OcrJob(AnalysisRequest Request, PageAnalysis? Inferred = null, int QuarterTurns = 0);

    private readonly Channel<OcrJob> _ocrChannel;
    private readonly Channel<LayoutJob> _layoutChannel;
    private readonly Channel<AnalysisResult> _resultChannel;
    // Bounded, dropping the oldest: a host that drains Poll but predates PollFailure never reads
    // this, and must not accumulate one entry per failed page for the session. A host that does
    // read it drains every frame, so it never comes near the cap.
    private readonly Channel<AnalysisFailure> _failureChannel = Channel.CreateBounded<AnalysisFailure>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
    // Thread-safe by construction, NOT UI-thread-only: the worker stage threads release keys
    // directly (ReleaseInFlight), and with SynchronousThreadMarshaller (headless hosts) the
    // marshalled prep callbacks that reach Submit run inline on pool threads, genuinely
    // concurrent with the host thread's Poll/IsInFlight — a plain HashSet corrupts under that
    // and the resulting exception was swallowed by the prep task, silently dropping the page's
    // analysis (issue #167). The "call on the UI thread" contract on Submit/Poll/IsInFlight/
    // IsIdle still stands; this only keeps a headless host that can't honour it safe. Keyed by
    // params too (railreader2#180 #3) so the same page can be in flight under two different
    // post-processing variants.
    private readonly ConcurrentDictionary<(string FilePath, int Page, AnalysisParams Params), byte> _inFlight = new();
    private readonly CancellationTokenSource _cts = new();
    // Cancelled, and the cause recorded, when the layout analyzer fails to load. Nothing the OCR
    // stage recognises after that has a consumer, so the stage aborts the recognition in progress
    // (the token is joined into its per-request token) and fails the requests still queued
    // without running them, instead of paying up to a minute a page on a heavy tier (#177).
    // Never disposed: it has no timer, and nothing reads its WaitHandle, so it holds nothing to
    // release, while disposing it would race the OCR thread linking a request to it.
    private readonly CancellationTokenSource _layoutStopped = new();
    private volatile Exception? _layoutStartupFailure;
    private readonly Task _layoutTask;
    // Null when no OCR service was supplied: nothing is ever routed to the OCR stage, so
    // starting a thread to drain it would be a thread parked forever.
    private readonly Task? _ocrTask;
    private readonly ILogger _logger;
    private readonly IThreadMarshaller _marshaller;
    private readonly IReadingOrderResolver _readingOrder;
    private readonly Func<IOcrService>? _ocrServiceFactory;
    private readonly LineDetectionTuning _tuning;
    private readonly Action? _onResultAvailable;
    // Guards _onResultAvailable after Dispose: the layout loop can still be mid-write when
    // Dispose runs (it only cancels/completes, it doesn't wait), so a notification can still be
    // in flight. Volatile because it's written on the UI thread (Dispose) and read on the
    // layout stage thread.
    private volatile bool _disposed;

    /// <summary>Static capabilities of the analyzer running in this worker. Available before the analyzer finishes loading.</summary>
    public LayoutModelCapabilities Capabilities { get; }

    /// <summary>Page-rasterisation size the analyzer expects. Convenience alias for <c>Capabilities.InputSize</c>.</summary>
    public int InputSize => Capabilities.InputSize;

    /// <summary>Set to true once the worker loop has initialized the analyzer.</summary>
    public bool IsReady { get; private set; }

    /// <summary>Set if the worker loop failed to start (e.g. model load failure).</summary>
    public string? StartupError { get; private set; }

    // Read by the worker thread, written by the UI thread (OcrMode setter) — int-backed so
    // the access is atomic without a lock.
    private int _ocrMode;

    /// <summary>
    /// How much OCR to run on pages that arrive with no char boxes. Defaults to the value
    /// passed to the constructor and may be changed at any time (the next request picks it
    /// up); has no effect when no OCR service was supplied. Pages that already have a text
    /// layer never invoke OCR regardless of this setting.
    /// </summary>
    public OcrMode OcrMode
    {
        get => (OcrMode)Volatile.Read(ref _ocrMode);
        set => Volatile.Write(ref _ocrMode, (int)value);
    }

    // Same shape and rationale as _ocrMode: read on the worker thread, written on the UI thread.
    private int _deskewEnabled;

    /// <summary>
    /// Whether to correct page skew when grouping OCR output into lines. Applies only to pages
    /// that went through OCR — a page with its own text layer was never skewed to begin with,
    /// and with <see cref="OcrMode.Off"/> there is nothing to estimate an angle from.
    /// </summary>
    public bool DeskewEnabled
    {
        get => Volatile.Read(ref _deskewEnabled) != 0;
        set => Volatile.Write(ref _deskewEnabled, value ? 1 : 0);
    }

    /// <summary>Set if the OCR service failed to load; layout analysis continues without it.</summary>
    public string? OcrStartupError { get; private set; }

    /// <summary>
    /// Create a worker. Pass the analyzer's <see cref="LayoutModelCapabilities"/>
    /// eagerly (these must match what <paramref name="analyzerFactory"/> will
    /// later construct) so consumers can read <see cref="InputSize"/> immediately
    /// without waiting for the model to load.
    ///
    /// <paramref name="readingOrderResolver"/> is optional: if null, the worker
    /// picks <see cref="ModelOrderResolver"/> when the model provides reading
    /// order, otherwise <see cref="XYCutPlusPlusResolver"/>.
    /// </summary>
    /// <param name="ocrServiceFactory">
    /// Optional OCR engine for pages with no text layer, constructed on the worker thread
    /// alongside the analyzer (so a missing or broken model surfaces as
    /// <see cref="OcrStartupError"/> rather than a startup crash). Used only when
    /// <paramref name="ocrMode"/> is not <see cref="Services.OcrMode.Off"/>.
    /// </param>
    /// <param name="ocrMode">Initial <see cref="OcrMode"/>; changeable later via the property.</param>
    /// <param name="lineTuning">
    /// Optional override of the raster thresholds used by post-processing (see
    /// <see cref="LineDetectionTuning"/>). Detection thresholds are the analyzer's business — set
    /// those on the instance <paramref name="analyzerFactory"/> builds.
    /// </param>
    /// <param name="onResultAvailable">
    /// Optional callback invoked once per result written to the result channel, and once per
    /// failure written for <see cref="PollFailure"/>, so the host can drive <see cref="Poll"/> off
    /// arrival instead of polling on a timer (issue #118). Invoked
    /// via <paramref name="marshaller"/>'s <see cref="IThreadMarshaller.Post"/>, so it always
    /// runs on the UI thread like the rest of the worker's host-facing surface, and is a no-op
    /// once <see cref="Dispose"/> has run.
    /// </param>
    public AnalysisWorker(
        LayoutModelCapabilities capabilities,
        Func<ILayoutAnalyzer> analyzerFactory,
        IThreadMarshaller marshaller,
        IReadingOrderResolver? readingOrderResolver = null,
        ILogger? logger = null,
        Func<IOcrService>? ocrServiceFactory = null,
        OcrMode ocrMode = OcrMode.Off,
        LineDetectionTuning? lineTuning = null,
        Action? onResultAvailable = null)
    {
        Capabilities = capabilities;
        _tuning = lineTuning ?? LineDetectionTuning.Default;
        _ocrMode = (int)ocrMode;
        _ocrServiceFactory = ocrServiceFactory;
        _onResultAvailable = onResultAvailable;
        _readingOrder = readingOrderResolver ?? (capabilities.ProvidesReadingOrder
            ? new ModelOrderResolver()
            : new XYCutPlusPlusResolver());
        _logger = logger ?? NullLogger.Instance;
        _marshaller = marshaller;
        _ocrChannel = Channel.CreateUnbounded<OcrJob>();
        _layoutChannel = Channel.CreateUnbounded<LayoutJob>();
        _resultChannel = Channel.CreateUnbounded<AnalysisResult>();

        _layoutTask = Observe(Task.Run(() => LayoutLoop(analyzerFactory, _cts.Token)), "layout");
        if (_ocrServiceFactory is not null)
            _ocrTask = Observe(Task.Run(() => OcrLoop(_cts.Token)), "OCR");
    }

    /// <summary>Observes a stage task so a fault surfaces in the log instead of as an
    /// UnobservedTaskException at some unrelated later GC.</summary>
    private Task Observe(Task task, string stage)
    {
        task.ContinueWith(t =>
        {
            if (t.IsFaulted)
                _logger.Error($"[Worker] {stage} task faulted", t.Exception?.InnerException);
        }, TaskContinuationOptions.OnlyOnFaulted);
        return task;
    }

    /// <summary>Points-per-pixel for a request's pixmap — the factors that map detections and
    /// OCR geometry back into page space.</summary>
    private static (float X, float Y) MapScale(AnalysisRequest request) => (
        request.PxW > 0 ? (float)(request.PageW / request.PxW) : 1f,
        request.PxH > 0 ? (float)(request.PageH / request.PxH) : 1f);

    /// <summary>
    /// Releases a request's in-flight key. Every path that ends a request without publishing
    /// a result must call this: <see cref="Poll"/> is what normally clears the key, so a
    /// dropped request would otherwise leave <see cref="IsInFlight"/> true for its page
    /// forever (blocking resubmission) and <see cref="IsIdle"/> false (blocking lookahead
    /// and background analysis document-wide). The set is concurrent, so a worker stage
    /// thread releases directly — no marshalling to the key's former UI-thread owner.
    /// </summary>
    private void ReleaseInFlight(AnalysisRequest request)
        => _inFlight.TryRemove((request.FilePath, request.Page, request.Params), out _);

    /// <summary>
    /// Ends a request that will never produce a result and tells the host (issue #172). Without
    /// the report, a view waiting on the page keeps its pending rail setup with nothing in
    /// flight, which also holds off background analysis for the whole document. The key is
    /// released <b>before</b> the failure is published, so a consumer that resubmits on reading
    /// it is admitted rather than refused as a duplicate of the request that just died.
    /// </summary>
    private void Fail(AnalysisRequest request, Exception? error)
    {
        ReleaseInFlight(request);
        _failureChannel.Writer.TryWrite(new AnalysisFailure(request.FilePath, request.Page, request.Params, request.ViewRotation, error));
        NotifyResultAvailable();
    }

    /// <summary>
    /// True when nobody will consume this request any more (see
    /// <see cref="AnalysisRequest.Cancellation"/>). Releases the key as a side effect, so the
    /// call sites read as a plain skip.
    /// </summary>
    private bool Abandoned(AnalysisRequest request)
    {
        if (!request.Cancellation.IsCancellationRequested) return false;
        _logger.Debug($"[Worker] Dropping abandoned request for {Path.GetFileName(request.FilePath)} page {request.Page}");
        ReleaseInFlight(request);
        return true;
    }

    /// <summary>
    /// Joins the worker's lifetime token to the request's own (and, for the OCR stage, the
    /// layout-stopped token), so a stage stops at its next checkpoint for any of them. They are
    /// distinguished at the catch site — the worker's ends the loop, a stopped layout stage fails
    /// the request, the request's drops one request — by testing each source in turn, since
    /// <see cref="OperationCanceledException"/> alone does not say which fired.
    /// </summary>
    private static CancellationTokenSource Link(AnalysisRequest request, CancellationToken workerToken,
        CancellationToken extra = default)
        => CancellationTokenSource.CreateLinkedTokenSource(workerToken, request.Cancellation, extra);

    /// <summary>
    /// The OCR stage. Recovers what a missing text layer would have given us and hands the
    /// request on to the layout stage, which is free to be working on a different page
    /// throughout — the whole point of the split (issue #100).
    /// </summary>
    private async Task OcrLoop(CancellationToken ct)
    {
        // OCR is optional and secondary: a failure to load it must leave layout analysis working,
        // so the error is recorded and the stage keeps running as a pass-through. (Requests are
        // routed here on the presence of a *factory*, which is all Submit can see.)
        IOcrService? ocr = null;
        try
        {
            ocr = _ocrServiceFactory!();
            _logger.Debug("[Worker] OCR service ready");
        }
        catch (Exception ex)
        {
            OcrStartupError = ex.Message;
            _logger.Error("[Worker] OCR service failed to load; continuing without OCR", ex);
        }

        using (ocr)
        {
            await foreach (var ocrJob in _ocrChannel.Reader.ReadAllAsync(ct))
            {
                var request = ocrJob.Request;
                // Cheapest possible win, and the one the queue exists for: a scanned page whose
                // document closed while it waited costs nothing at all.
                if (Abandoned(request)) continue;
                if (_layoutStartupFailure is { } dead)
                {
                    Fail(request, dead);
                    continue;
                }

                LayoutJob job;
                using var linked = Link(request, ct, _layoutStopped.Token);
                try
                {
                    var (sx, sy) = MapScale(request);
                    var (ocrText, ocrLines, ocrSkew) = RunOcr(ocr, request, request.CharBoxes, sx, sy, linked.Token,
                        ocrJob.QuarterTurns);
                    // A pass that measured nothing leaves the request's own carried-forward angle
                    // standing, so this is the effective skew from here on either way.
                    job = new LayoutJob(request, ocrText, ocrLines,
                        ocrLines is null ? request.OcrSkew : ocrSkew, ocrJob.Inferred);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw; // Dispose path — let the loop end
                }
                catch (OperationCanceledException) when (_layoutStartupFailure is { } stopped
                                                          && !request.Cancellation.IsCancellationRequested)
                {
                    // Interrupted because the layout stage is gone, not because anyone left:
                    // the request is a failure the host has to hear about (#172, #177).
                    Fail(request, stopped);
                    continue;
                }
                catch (OperationCanceledException)
                {
                    // This request alone was abandoned mid-recognition. Release its key and take
                    // the next one; the worker itself is still healthy.
                    ReleaseInFlight(request);
                    continue;
                }
                catch (Exception ex)
                {
                    // RunOcr swallows engine failures itself, so reaching here means something
                    // outside it broke. Pass the request through unrecovered rather than dropping
                    // it: the page still deserves its layout analysis.
                    _logger.Error($"[Worker] OCR stage failed for page {request.Page}; analysing without it", ex);
                    job = new LayoutJob(request, null, null, request.OcrSkew, ocrJob.Inferred);
                }

                if (!_layoutChannel.Writer.TryWrite(job))
                {
                    // The layout stage is gone (fatal analyzer failure, or disposal): fail the
                    // request so IsInFlight/IsIdle don't stay stuck on a request nobody will finish.
                    Fail(request, _layoutStartupFailure);
                }
            }
        }
    }

    /// <summary>
    /// The layout stage: inference, reading order, and block post-processing. Every request
    /// reaches it, either straight from <see cref="Submit"/> or via the OCR stage.
    /// </summary>
    private async Task LayoutLoop(Func<ILayoutAnalyzer> analyzerFactory, CancellationToken ct)
    {
        ILayoutAnalyzer analyzer;
        try
        {
            analyzer = analyzerFactory();
            IsReady = true;
            _logger.Debug("[Worker] Layout analyzer ready, waiting for requests...");
        }
        catch (Exception ex)
        {
            StartupError = ex.Message;
            // Before the channels complete, so the OCR stage sees the cause on the requests the
            // completion strands, and stops recognising for a stage that will never read them.
            _layoutStartupFailure = ex;
            _layoutStopped.Cancel();
            _logger.Error("[Worker] FATAL: Failed to create layout analyzer", ex);
            // Nothing downstream of here can run, so close both intake channels too: Submit refuses
            // from now on. Requests already in the OCR queue are failed unrecognised by that stage
            // (it checks _layoutStartupFailure), and ones queued for this stage are failed below.
            _ocrChannel.Writer.TryComplete();
            _layoutChannel.Writer.TryComplete();
            _resultChannel.Writer.TryComplete();
            // Requests submitted while the analyzer was loading are queued behind a stage that
            // will never read them; fail them so their keys don't stay in flight forever.
            // (An abandoned one is dropped silently, as everywhere else: nobody is waiting on it.)
            while (_layoutChannel.Reader.TryRead(out var stranded))
                if (!Abandoned(stranded.Request))
                    Fail(stranded.Request, ex);
            return;
        }

        using (analyzer)
        {
            await foreach (var job in _layoutChannel.Reader.ReadAllAsync(ct))
            {
                var request = job.Request;

                // Checked again here, not only at the OCR stage: a document can close during a
                // long recognition, and this is the first moment after it that costs anything.
                if (Abandoned(request)) continue;

                // A per-request failure (ORT exception on a bad raster, geometry edge case in the
                // resolver, …) must not fault the loop: that would silently kill analysis for the
                // rest of the session AND strand the request's _inFlight key, so IsInFlight stays
                // true forever (blocking resubmission for its page) and IsIdle stays false
                // (blocking lookahead/background analysis document-wide). Log, fail the request
                // (releasing its key), and keep serving requests.
                using var linked = Link(request, ct);
                try
                {
                    var (mapScaleX, mapScaleY) = MapScale(request);

                    // OCR, when it ran, stands in for the missing text layer so the rest of the
                    // pipeline — layout analysis, reading order, line and cell detection — takes
                    // the same path a born-digital page takes.
                    var charBoxes = job.OcrText?.DedupedCharBoxes ?? request.CharBoxes;

                    // The shear term line grouping reasons with. Tangent rather than the angle
                    // because every consumer wants exactly that, and because a bare float that
                    // is 0 on all but scanned skewed pages makes the "no angle ⇒ the code that
                    // ran before this feature existed" invariant visible at each call site. The
                    // DeskewEnabled gate lives here rather than at the measurement, so a page
                    // whose angle was measured by an earlier pass and handed back on the request
                    // honours the setting as it is *now*.
                    float skewTan = !DeskewEnabled || job.OcrSkew == 0f ? 0f : MathF.Tan(job.OcrSkew);

                    PageAnalysis analysis;
                    if (job.Inferred is { } inferred)
                    {
                        analysis = inferred; // inference ran before OCR (layout-first routing)
                    }
                    else
                    {
                        _logger.Debug($"[Worker] Running analyzer for {Path.GetFileName(request.FilePath)} page {request.Page}...");
                        analysis = analyzer.RunAnalysis(
                            request.RgbBytes, request.PxW, request.PxH, request.PageW, request.PageH,
                            charBoxes, linked.Token);
                    }

                    if (job.PendingOcr)
                    {
                        // Layout-first: the model's page geometry says which way up the page is,
                        // so recognition runs on it turned upright rather than reading sideways
                        // lines. Post-processing waits for the recovered text (it consumes it).
                        int turns = analysis.Geometry?.ConfidentQuarterTurns() ?? 0;
                        if (turns != 0)
                            _logger.Debug($"[Worker] Page {request.Page}: model reads the page {turns * 90}° clockwise; OCR runs turned upright");
                        if (!_ocrChannel.Writer.TryWrite(new OcrJob(request, analysis, turns)))
                            Fail(request, _layoutStartupFailure); // shutting down: tell the host, as the OCR stage does
                        continue;
                    }

                    // Pipeline: assign reading order → trim overlaps + detect lines.
                    _readingOrder.AssignOrder(analysis.Blocks, analysis.PageWidth, analysis.PageHeight,
                        charBoxes);

                    BlockPostProcessor.PostProcess(
                        analysis.Blocks, request.RgbBytes, request.PxW, request.PxH,
                        mapScaleX, mapScaleY, charBoxes, request.Params.TableRowReading,
                        request.Params.CellNavigation, job.OcrLines, request.Rulings, _tuning, skewTan,
                        request.RasterImages, BlockPostProcessor.FigureClassId(Capabilities), analysis.Geometry);

                    _logger.Debug($"[Worker] Page {request.Page}: {analysis.Blocks.Count} blocks detected");

                    await _resultChannel.Writer.WriteAsync(
                        new AnalysisResult(request.FilePath, request.Page, request.Params, analysis,
                            request.ViewRotation, job.OcrText, job.OcrSkew), ct);
                    NotifyResultAvailable();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw; // Dispose path — let the loop end
                }
                catch (OperationCanceledException)
                {
                    ReleaseInFlight(request);   // this request alone was abandoned
                }
                catch (Exception ex)
                {
                    _logger.Error($"[Worker] Analysis failed for {Path.GetFileName(request.FilePath)} page {request.Page}; worker continues", ex);
                    Fail(request, ex);
                }
            }
        }
    }

    /// <summary>
    /// Runs OCR for a page that arrived without a text layer, mapping the result into
    /// page-point space. Returns <c>(null, null)</c> whenever OCR does not apply: no engine,
    /// mode <see cref="OcrMode.Off"/>, the page already has char boxes, or nothing was found.
    ///
    /// <para>
    /// OCR is best-effort — a failure here (bad raster, model quirk) must not cost the page
    /// its layout analysis, so it is caught and logged and the page proceeds down the
    /// no-text-layer path it would have taken anyway. Cancellation is rethrown so the
    /// dispose path still ends the loop.
    /// </para>
    /// <para>
    /// The skew is returned <b>raw</b> — the <see cref="DeskewEnabled"/> gate is applied by the
    /// layout stage, so the measurement can be published on the result, cached by the consumer,
    /// and re-gated on a later request without paying for recognition twice.
    /// </para>
    /// </summary>
    /// <param name="quarterTurns">
    /// Clockwise quarter turns to apply to the pixmap before recognition (the page's upright
    /// orientation, from the layout model's geometry); the result is mapped back onto the
    /// unturned pixmap, char boxes carrying the matching sideways glyph angle.
    /// </param>
    private (PageText? Text, List<BBox>? Lines, float Skew) RunOcr(
        IOcrService? ocr, AnalysisRequest request, IReadOnlyList<CharBox>? charBoxes,
        float mapScaleX, float mapScaleY, CancellationToken ct, int quarterTurns = 0)
    {
        var mode = OcrMode;
        if (ocr is null || mode == OcrMode.Off || charBoxes is { Count: > 0 })
            return (null, null, 0f);

        try
        {
            OcrPage page;
            if (quarterTurns == 0)
            {
                page = ocr.Recognize(request.RgbBytes, request.PxW, request.PxH, mode, ct);
            }
            else
            {
                var (rgb, w, h) = RasterRotation.RotateClockwise(request.RgbBytes, request.PxW, request.PxH, quarterTurns);
                page = RasterRotation.UnrotateOcr(ocr.Recognize(rgb, w, h, mode, ct), quarterTurns, request.PxW, request.PxH);
            }
            if (page.Lines.Count == 0) return (null, null, 0f);

            var (text, lines, skew) = OcrPageMapper.ToPageSpace(page, mapScaleX, mapScaleY);
            // The skew is logged because it is the only diagnostic a field report will carry:
            // line grouping consumes it and nothing downstream of this worker ever sees it.
            _logger.Debug(
                $"[Worker] Page {request.Page}: OCR ({mode}) found {lines.Count} lines, " +
                $"{text?.CharBoxes.Count ?? 0} chars, skew {skew * 180f / MathF.PI:F2}°");
            return (text, lines, skew);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Error($"[Worker] OCR failed for page {request.Page}; continuing without it", ex);
            return (null, null, 0f);
        }
    }

    /// <summary>
    /// Tells the host a new result or failure is waiting, on the UI thread. Called from a stage
    /// thread right after the write, so it fires exactly once per result and once per
    /// <see cref="AnalysisFailure"/> — never speculatively, never for an abandoned request.
    /// </summary>
    private void NotifyResultAvailable()
    {
        if (_onResultAvailable is null || _disposed) return;
        _marshaller.Post(() =>
        {
            if (!_disposed) _onResultAvailable();
        });
    }

    /// <summary>
    /// Submit an analysis request. Must be called on the UI thread.
    ///
    /// <para>
    /// Routes to the stage the request actually needs: only a page that arrives with no char
    /// boxes, with an OCR engine wired, goes through the OCR stage. Everything else — a page with
    /// a text layer, a page whose OCR text the caller is handing back — goes straight to layout
    /// inference and so never waits behind a recognition pass (issue #100).
    /// </para>
    /// </summary>
    public bool Submit(AnalysisRequest request)
    {
        _marshaller.AssertUIThread();
        if (request.Cancellation.IsCancellationRequested) return false;

        var key = (request.FilePath, request.Page, request.Params);
        if (!_inFlight.TryAdd(key, 0))
            return false;

        // Routed on the page alone — whether it arrives with char boxes — never on the current
        // OcrMode. The mode has always been read where OCR runs, so that a request already queued
        // when the mode changes picks the new one up (DocumentController.OcrMode's resubmission is
        // suppressed for exactly those requests by IsInFlight, so nothing else would reach them).
        // Routing here on the mode would sample it too early and strand them. With the mode Off
        // the OCR stage is never busy, so the extra hop is free; a page whose OCR text the caller
        // handed back has char boxes and takes the direct route either way.
        bool needsOcr = _ocrTask is not null && request.CharBoxes is not { Count: > 0 };

        // A model that predicts page geometry knows which way up a scanned page is, and OCR of a
        // sideways page recognises the lines sideways: run its inference first, then OCR the page
        // turned upright, then post-process. The scanned page pays one layout pass of latency
        // before recognition (well under a second, against seconds of OCR); pages with a text
        // layer are routed exactly as before. Like needsOcr, this ignores the current OcrMode: a
        // request queued while OCR is off must still be recognised turned upright if the mode is
        // switched on before the OCR stage reaches it (recovered text is never re-recognised).
        bool layoutFirst = needsOcr && Capabilities.ProvidesPageGeometry;

        bool written = layoutFirst
            ? _layoutChannel.Writer.TryWrite(new LayoutJob(request, null, null, request.OcrSkew, PendingOcr: true))
            : needsOcr
                ? _ocrChannel.Writer.TryWrite(new OcrJob(request))
                : _layoutChannel.Writer.TryWrite(new LayoutJob(request, null, null, request.OcrSkew));

        if (!written)
        {
            _inFlight.TryRemove(key, out _);
            return false;
        }
        return true;
    }

    /// <summary>Poll for completed results. Must be called on the UI thread.</summary>
    public AnalysisResult? Poll()
    {
        _marshaller.AssertUIThread();
        if (!_resultChannel.Reader.TryRead(out var result))
            return null;

        _inFlight.TryRemove((result.FilePath, result.Page, result.Params), out _);
        return result;
    }

    /// <summary>
    /// Poll for requests the worker gave up on (see <see cref="AnalysisFailure"/>). Must be called
    /// on the UI thread. Hosts that wait on a page's result should drain this alongside
    /// <see cref="Poll"/>, or a failed page leaves them waiting forever (issue #172).
    /// </summary>
    public AnalysisFailure? PollFailure()
    {
        _marshaller.AssertUIThread();
        return _failureChannel.Reader.TryRead(out var failure) ? failure : null;
    }

    /// <summary>Check if a page is currently being analyzed under the given post-processing params.
    /// Must be called on the UI thread.</summary>
    public bool IsInFlight(string filePath, int page, AnalysisParams pars)
    {
        _marshaller.AssertUIThread();
        return _inFlight.ContainsKey((filePath, page, pars));
    }

    /// <summary>Check if no analysis requests are in flight. Must be called on the UI thread.</summary>
    public bool IsIdle
    {
        get
        {
            _marshaller.AssertUIThread();
            return _inFlight.IsEmpty;
        }
    }

    /// <summary>How long <see cref="Dispose"/> waits for the stage threads to stop.</summary>
    public static TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Stops both stages and waits (up to <see cref="ShutdownTimeout"/>) for their threads to finish,
    /// which is when the layout analyzer and OCR service release their ONNX Runtime sessions. Without the
    /// wait, a host that exits right after disposing tore down native libraries while a thread-pool thread
    /// was still inside a GPU inference, crashing the process at exit (railreader2#276: SIGSEGV in the
    /// NVIDIA driver, or a jump to a null address). An in-flight inference is abandoned through the
    /// cancellation token, so the wait is normally short.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ocrChannel.Writer.TryComplete();
        _layoutChannel.Writer.TryComplete();
        _cts.Cancel();
        var stages = _ocrTask is null ? new[] { _layoutTask } : new[] { _layoutTask, _ocrTask };
        try
        {
            if (!Task.WaitAll(stages, ShutdownTimeout))
                _logger.Warn($"[Worker] Stages still running {ShutdownTimeout.TotalSeconds:0.#} s after shutdown was requested");
        }
        catch (AggregateException) { } // faults are already logged by Observe
        _cts.Dispose();
    }
}
