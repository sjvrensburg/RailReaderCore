# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

**RailReaderCore** is a set of .NET 10 libraries extracted from [RailReader2](https://github.com/sjvrensburg/railreader2) — a desktop PDF viewer with AI-guided "rail reading" for high-magnification viewing. This repository is the source-of-truth for the portable parts of that codebase, packaged so the same business logic can power desktop and (planned) mobile apps. RailReaderLite, a WebAssembly build via Avalonia.Browser, was frozen at v0.8.0 (2026-05-27) — heuristic layout analysis on PDF.js text extraction hit a structural accuracy ceiling with no room for a real model in a WASM bundle. The next non-desktop target is a native .NET MAUI mobile app (Android only — no macOS/iOS planned) reusing `RailReader.Core`'s algorithmic layer against ONNX Runtime + PP-DocLayoutV3/PP-DocLayout-S.

- **License**: MIT
- **Remote**: `https://github.com/sjvrensburg/RailReaderCore.git`
- **Default branch**: `main`
- **Parent project**: `https://github.com/sjvrensburg/railreader2` (the Avalonia desktop app consumes these libraries as NuGet packages)

## Build & Develop

Prerequisites: .NET 10 SDK. Uses RTK (Rust Token Killer) for token-optimized CLI commands — `rtk --version` to verify installation.

```bash
# Build every project + tests
dotnet build RailReaderCore.slnx -c Release

# Run all tests
dotnet test tests/RailReader.Core.Tests -c Release

# Run a specific test class or method
dotnet test tests/RailReader.Core.Tests --filter "FullyQualifiedName~RailReader.Core.Tests.CameraTests"
dotnet test tests/RailReader.Core.Tests --filter "FullyQualifiedName~TestMethodName"

# Run a single test repeatedly (useful for flaky test diagnostics)
for i in {1..10}; do dotnet test tests/RailReader.Core.Tests -c Release --filter "FullyQualifiedName~TestName" || break; done

# Download a layout-detection ONNX model (only needed for RailReader.Core.Analysis consumers)
./scripts/download-model.sh           # default: Docling Heron, backbone INT8 (~69 MB)
./scripts/download-model.sh ppdoc     # PP-DocLayoutV3 (~125 MB)
./scripts/download-model.sh pps       # PP-DocLayout-S (~4.7 MB, lightweight, mobile target)
./scripts/download-model.sh heron     # Docling Heron FP32 (~164 MB)
./scripts/download-model.sh v4-int8   # PP-DocLayoutV4, Conv INT8 (~64 MB; SHA-256 verified)
./scripts/download-model.sh v4        # PP-DocLayoutV4 FP32 (~136 MB; the GPU model)
./scripts/download-model.sh all       # all of them

# Download a multilingual OCR recognition model (opt-in; bundled default is Latin-only)
./scripts/download-ocr-model.sh       # default: PP-OCRv6 Tiny (~6 MB)
./scripts/download-ocr-model.sh small   # PP-OCRv6 Small (~31 MB)
./scripts/download-ocr-model.sh medium  # PP-OCRv6 Medium (~138 MB, most accurate)
```

**Always use `-c Release`** — debug builds are significantly slower for the inference paths. OCR char-box tightening (v0.54.0+) requires the corresponding model set; validate output validity when upgrading models.

### Model Selection Guide

| Use Case | Layout Model | OCR Model | Why |
|----------|--------------|-----------|-----|
| Desktop (RailReader2) | Heron INT8 (69 MB; bundled) or PP-DocLayoutV4 INT8 | Small or Medium | Max accuracy, local resources available |
| Mobile (MAUI, planned) | PP-DocLayout-S (4.7 MB) | Tiny | Smallest footprint; rasterize at 1920 for best results; validate at device resolution |
| Model reading order + quads + page geometry | PP-DocLayoutV4 INT8 (64 MB) | as above | Opt-in (not the default yet); ~0.4× V3's CPU time, V3's class table, regressed rotated quads |
| Pure text (no layouts) | TextLayoutAnalyzer (built-in) | (not needed) | Fallback when no model; recovers blocks from text layer only |
| Scanned PDFs | any model | Full recognition needed | Text layer is missing; OCR fills in char boxes & line order |

**Quantization notes**: INT8 backbone quantization (Conv layers) is safe and proven ~3× faster on Heron with 99% output fidelity. MatMul/decoder quantization is risky — validate any such quant against a known-good corpus before shipping.

```bash
# Produce NuGet packages (output in dist/)
dotnet pack RailReaderCore.slnx -c Release -o dist/
```

## NuGet Publishing

Every `src/` project (11) produces a NuGet package, sharing a single version set in `Directory.Build.props` (`VersionPrefix`). Package metadata (license, source link, deterministic builds) is centralized there.

**Publishing workflow:** tag-triggered via `.github/workflows/build.yml` using NuGet Trusted Publishing (OIDC — no stored API keys). Pushing any `v*` tag publishes real packages to nuget.org.

```bash
# 1. Bump VersionPrefix in Directory.Build.props
# 2. Add a section to CHANGELOG.md describing the changes
# 3. Commit, then:
git tag vX.Y.Z
git push origin main --tags
```

**One-time setup:** on nuget.org → Account → Trusted Publishing, add policy: owner=`sjvrensburg`, repo=`RailReaderCore`, workflow=`build.yml`, environment=`production`.

Before publishing, test against the desktop app (`railreader2`) since public API changes will break it until matching updates land there.

> ⚠ **Release actions require explicit user instruction.** Do not open PRs, merge, tag, or push tags on your own initiative — a tag push triggers a live NuGet publish. `CHANGELOG.md` is the source of truth for breaking changes and public-API promotions; consult it when reasoning about compatibility.

## Architecture

```
RailReaderCore.slnx
├── src/RailReader.Core/             ← Portable abstractions: models, controllers, interfaces. No PDFium, no ONNX, no filesystem, no non-system NuGet deps.
├── src/RailReader.Core.Pdfium/      ← Desktop PDFium impls of IPdfTextService/IPdfLinkService/IPdfOutlineService + filesystem-backed AppConfig/AnnotationService/ConsoleLogger/LayoutModelLocator + native PDF annotation read/write (PdfAnnotationReader/Writer/Store, CompositeAnnotationStore)
├── src/RailReader.Core.PdfPig/      ← Pure-managed (PdfPig) IPdfTextService/IPdfLinkService/IPdfOutlineService + IPdfRulingService — parsing only, no PDFium
├── src/RailReader.Core.Analysis/    ← ONNX-backed ILayoutAnalyzer (PP-DocLayoutV3, PP-DocLayoutV4, PP-DocLayout-S, Docling Heron)
├── src/RailReader.Core.Analysis.WebGpu/ ← Opt-in GPU acceleration for the analyzers (ORT WebGPU plugin EP; `WebGpuAccelerator`)
├── src/RailReader.Core.Vlm.OpenAI/  ← IVlmService impl for OpenAI-compatible chat-completions endpoints
├── src/RailReader.Core.Vlm.Anthropic/ ← IVlmService impl for Claude (Anthropic Messages API over HttpClient + source-gen JSON; NativeAOT-safe)
├── src/RailReader.Core.Ocr.RapidOcr/ ← IOcrService impl (RapidOcrNet / PaddleOCR PP-OCR ONNX) for pages with no text layer
├── src/RailReader.Renderer.Skia/    ← SkiaSharp rasterisation + IPdfServiceFactory (PDFium-backed)
├── src/RailReader.Renderer.PdfPigSkia/ ← PDFium-free IPdfService/IPdfServiceFactory (Core.PdfPig + PdfPig.Rendering.Skia; serialised by `PdfPigGate`)
├── src/RailReader.Export/           ← PDF→Markdown pipeline (`MarkdownExportService`, `LayoutAnalysisPipeline`, heading-level heuristics, per-block VLM transcription). Layout model: `MarkdownExportOptions.LayoutArchitecture`, or automatically the first on disk of V4 → V3 → Heron → PP-S
└── tests/RailReader.Core.Tests/     ← xUnit headless tests
```

Reference graph (all arrows point downward):

```
Export           ──→ Core + Core.Pdfium + Core.Analysis(+WebGpu) + Renderer.Skia + Core.Vlm.OpenAI + Core.Vlm.Anthropic
Renderer.Skia    ──→ Core + Core.Pdfium
Renderer.PdfPigSkia ─→ Core + Core.PdfPig
Core.Analysis.WebGpu ─→ Core + Core.Analysis
Core.PdfPig      ──→ Core
Core.Analysis    ──→ Core
Core.Pdfium      ──→ Core
Core.Vlm.OpenAI  ──→ Core
Core.Vlm.Anthropic ─→ Core
Core.Ocr.RapidOcr ─→ Core
Core             ←── (root; no project refs, no non-system NuGet deps)
```

The deliberate split: `Core` is the only project a non-desktop consumer (mobile) needs to take. It has zero non-system NuGet deps. All native binaries (PDFium, ONNX) and provider transports (the OpenAI SDK; a hand-rolled Anthropic client) live in sibling projects, behind interfaces — further VLM providers (Gemini, …) would slot in as more `Core.Vlm.*` packages.

### RailReader.Core (the portable layer)

UI-free, rendering-free, IO-free. Holds the orchestration surface (`DocumentController`, `DocumentState`), the data models, and the platform-boundary interfaces in `Services/I*.cs` (`IPdfService`, `IPdfTextService`, `IPdfLinkService`, `IPdfOutlineService`, `IPdfServiceFactory`, `IAnnotationStore`, `IRecentFilesStore`, `ILayoutAnalyzer`, `IReadingOrderResolver`, `IVlmService`, `IMarkdownExportService`). The reading-order resolvers (`ModelOrderResolver`, `XYCutPlusPlusResolver`) also live here — pure-geometry, no model. So does `TextLayoutAnalyzer`, a model-free `ILayoutAnalyzer` that recovers blocks from the text layer by bottom-up grouping (Docstrum-style: thresholds from the page's own nearest-neighbour spacing, not constants) — it exists so a no-ONNX build (web / low-end mobile) still has a rail pipeline, and as a fallback when a model is missing. All blocks come back `BlockRole.Text` (no model ⇒ no classes, so role-keyed features are inert) and it needs a text layer. Logging is injected once via `RailReaderLogging.Logger`; defaults to `NullLogger.Instance`.

**Multi-viewport (`Viewport`).** A `DocumentState` is the document *model* and owns N independent `Viewport`s (`DocumentState.Viewports`, with `Viewports[0] == Primary`) — each carries its own camera, `RailNav` rail state, current page + dimensions, render cache, render-DPI state machine, and zoom/auto-scroll/edge-hold animation, so split-pane and tear-off reading can show different pages/zooms of one open PDF. `DocumentState` keeps its **full single-view surface as a thin facade over `Primary`** (`CurrentPage`, `Camera`, `Rail`, display prefs, the analysis/nav methods all delegate), so a single-viewport consumer is byte-for-byte unaffected. On the controller: `FocusedViewport` is the input/search/annotation target and the **single source of truth** — `ActiveDocument`/`ActiveDocumentIndex` derive from it. A host adds/removes panes with `DocumentState.AddViewport()`/`RemoveViewport(vp)`, drives each visible pane's frame from `controller.TickViewport(vp, dt, pumpAnalysis:…)` (pump the worker once per frame, not once per view), subscribes to per-`Viewport` `PageChanged`/`ReadingPositionChanged` for pane chrome, and toggles per-view `Viewport.IsLive` + display prefs (`DebugOverlay`/`ColourEffect`/`LineFocusBlur`/`LineHighlightEnabled`/`MarginCropping`). Analysis fans out to every view sitting on the analysed page (§5.4); config (`OnConfigChanged`/`OnSliderChanged`) fans out to every view. Controller input/camera methods (`GoToPage`/`FitPage`/`FitWidth`/`HandleZoom`/`HandlePan`/`ScrollToDestination`/`HandleVerticalNav`/…) route through `FocusedViewport`. As of 0.41.0 (#74) the routing is complete: **annotations and search resolve the focused view's page** (`AnnotationInteractionHandler` methods take a `Viewport`; `SearchService` is focused-view-aware with `MatchesForPage(page)` for per-pane highlights), and **per-view geometry is threaded everywhere** — `TickViewport`, clamp, the async rail seat (`ApplyAnalysisToViewport`), and the input/camera methods read each view's own `Viewport.Width/Height` rather than the controller's ambient `GetViewportSize()`. Full design + phase status: `docs/multi-viewport-design.md`.

`VlmService` (static, in Core) is the pure half of the VLM surface: prompt assembly, structured-output JSON schemas, layout-class → action routing, and the `BlockAction`/`PromptStyle` enums. The actual chat-completions call lives behind `IVlmService` in a provider-specific sibling package.

Settings flow through `CoreSettings` (an immutable record): the platform builds one from its own mutable config and pushes updates via `controller.OnConfigChanged(newSettings)`. Core never sees a mutable settings type and never writes anything.

**Continuous scroll (`PageLayout`, page-anchored camera).** Opt-in via `CoreSettings.ContinuousScroll`
(default off — single-page mode is byte-for-byte unchanged when it's off). `PageLayout` (pure
geometry, `DocumentModel.PageLayout`/`EnsurePageLayout()`) is a document-wide prefix-sum layout —
page heights stacked with `ContinuousPageGapPts` gaps, pages centred in a column as wide as the
widest page. `Camera` itself is untouched and still describes the *anchor page's* (`Viewport.CurrentPage`)
transform; every other page's transform is *derived* (`Viewport.PageOffset`), and `DocumentOffsetX/Y`
give the anchor-independent document-space position. `Viewport.VisiblePages` is a per-view render
window (bounded by `ContinuousRenderWindowPages`) of neighbouring-page bitmaps drawn at their own
offsets — a host's draw loop iterates it instead of a single page. `EnsureRenderWindow` schedules
each missing/stale neighbour's rasterisation on a background `Task.Run` (mirrors
`PrefetchPage`/`UpdateRenderDpiIfNeeded` — never blocks the UI thread); a page still in flight
appears in `VisiblePages` with `Bitmap: null` (its geometry needs only `PageLayout`, not a
completed render), and a stale-DPI entry keeps serving its old bitmap until the fresh one lands.
`ClampCamera` clamps against the
whole document extent in continuous mode (degenerating to the ordinary page clamp for a one-page
document). Page transitions take a `PageTransition`: `Default` (single-page: unchanged; continuous:
explicit jump, page-top-at-viewport-top) or `PreserveScreen` (re-anchors the camera onto a new page
**without moving the screen** — the "page-anchored camera" renaming) — used by
`DocumentController`'s automatic scroll re-anchor (`ReanchorIfNeeded`, gated on rail being
inactive/unpaused, not confined, no zoom animation in flight) and by rail's page-advance
(`SkipToNavigablePage`), so a line advance across a page boundary re-anchors instead of cutting and
the existing snap then animates across the visible gap. Rail itself stays **page-local** in v1 (no
cross-page chunks yet — see `docs/continuous-scroll-plan.md` §9 for the deferred v2 scope).
`HandleClick`/`ActivateRailAt` resolve a screen point to its page via `Viewport.ResolvePoint` and
call `DocumentController.AnchorToPage` first when it lands on a neighbour. A confined (`FocusBlock`)
view ignores continuous mode entirely. Full design: `docs/continuous-scroll-plan.md`.

**Optional backend capabilities.** Some interfaces are opt-in extras discovered by *casting* the service Core was handed, rather than by widening `IPdfServiceFactory` (which would force every consumer to change wiring for something one backend supports). `IPdfRulingService` — a page's vector ruling lines, used for exact table column grids and for row recovery — is the current example, implemented by **both** backends: `Core.PdfPig` walks `page.Paths`, `Core.Pdfium` walks the page object list (`FPDFPage_GetObject`/`FPDFPath_GetPathSegment`) and descends into form XObjects with matrices composed. **PDFium reports path points in the object's own space**, so the object matrix must be applied — omit it and rules land wherever identity puts them. `IPdfTiledRenderService` is the other: `SkiaPdfService.RenderPageTiled` renders a page in bands, taking `PdfiumGate.Lock` per band, and `Viewport.UpdateRenderDpiIfNeeded` uses it for the background DPI upgrade so the next page change's low-DPI preview (`RenderDpiSettings.PreviewDpi`, issue #147) waits for one band rather than a whole page; `LoadPageBitmap` cancels the in-flight upgrade. `IPdfRegionRenderService` (#222) renders one page rectangle at a chosen scale (`SkiaPdfService`: one PDFium render into a region-sized bitmap, page transform shifted by the region's pixel offset); call it through `PdfRegionRendering.RenderRegionPixmap`, which falls back to render-and-crop on a backend without it. `IPdfRasterImageService` (both backends) reports where a page draws bitmaps; `ScreenshotCollapse` (first step of `BlockPostProcessor.PostProcess`) uses it to merge text-like blocks the model found inside a screenshot — ≥2 of them, no text-layer characters under the part inside the bitmap; never a bitmap holding code (terminal screenshots) or just one table plus its title — into one `Figure`, because V4 reads phone/app screenshots as pages of widgets (`tools/v4-probe/screenshots.py`). A decorator around a service **must forward these interfaces** or it silently hides the capability; `GatedPdfPigTextService` does.

**mathabx text repair (#230).** The mathabx maths fonts name every glyph after the T1 character at its slot and ship no ToUnicode, so they extract as placeholders (`“` for `=`). Both text backends hand each glyph of a `TeX-math[abx]<size>` font to `MathabxTextRepair` (Core, internal), which rewrites it one char for one via the generated `MathabxGlyphs.Table.g.cs`. Regenerate that with `scripts/gen-mathabx-table.py`; never hand-edit it. PDFium spells T1 ligature slots out as 2–3 letters sharing one origin and box, which PdfTextService.Mathabx.cs regroups. It also skips `FPDFText_IsGenerated` chars, because a synthesised space reports its neighbour's font. A font is repaired only if its text layer maps codes by glyph name (#231). `/ToUnicode` *presence* is the wrong test, because pdfTeX's `\pdfgentounicode` writes a name-derived one and arXiv has both kinds. PdfPig uses `MathabxGlyphs.MapsToSymbols` over `IFont.TryGetUnicode`: does any slot map to the symbol it draws? Requiring every code to match fails on subsets, whose missing codes fall back to WinAnsi. PDFium can't read the mapping, so it probes with `FPDFFont_GetGlyphPath` (ToUnicode reverse lookup first, encoding second): if the glyph for a drawn character equals the glyph for a slot's placeholder, the ToUnicode maps that slot. The probe can miss slot 0 and duplicate mappings. It compares outlines, not glyph identity, so two identically drawn slots would count as a match and leave the font unrepaired. Both checks only recognise a ToUnicode that maps a slot to exactly the table's symbol. So `MathabxTextRepair` also skips any font with a non-placeholder glyph on the page, which catches a real ToUnicode with other values (U+2223 for |, U+0338 negations, private use). Text mapped by glyph name never trips this, because every slot's placeholder was measured on both backends, with and without pdfTeX's ToUnicode.

### RailReader.Core.Pdfium (desktop PDFium + filesystem impls)

Everything that touches the local filesystem or the PDFium native binary lives here, behind the `Core` interfaces. Swap this project aside to retarget Core to a different runtime (web/mobile).

**Invariant:** every PDFium call must happen inside `lock (PdfiumGate.Lock)`. The P/Invoke surface (`PdfiumNative` / `PdfiumGate` / `PdfiumResolver`) enforces serialization across threads — there is no other way to get safe concurrent rendering.

`AppConfig` is the file-backed mutable config (`~/.config/railreader2/config.json`) and exposes `ToCoreSettings()` to bridge into Core. `RailReaderJsonContext` is the source-generated `JsonSerializerContext` for the types Core.Pdfium serialises (`AppConfig` and `AnnotationFile`, the latter covering the polymorphic `Annotation` hierarchy).

**Annotation storage.** `AnnotationService` is the JSON-sidecar `IAnnotationStore` (annotations in `~/.config/railreader2/annotations/`, keyed by PDF-path hash, or by `DocumentKeyResolver` when a host sets one). `DocumentIdentity` is the shared content-based key (SHA-256 of the bytes at first sight, path→id cache + rewrite aliases in `ConfigDir/document_ids.json`), so every host sharing the config dir finds the same sidecar: the app owns the map (`Resolve` at open, `Peek` as the resolver); every other host (CLI, RailMark) sets `DocumentKeyResolver = DocumentIdentity.ReadOnlyResolver` and must never call `Resolve`, which writes the map. Map keys are canonical paths (`CanonicalPath`: `GetFinalPathNameByHandle` on Windows, a symlink walk elsewhere; falls back to `GetFullPath` for a missing file), and older entries under another spelling are still found and moved on the next `Resolve`. The map is read once per process; a long-lived non-app host calls `DocumentIdentity.Refresh()` to pick up documents the app opened since (it keeps the old map on a read failure and throws in a process that has called `Resolve`, whose in-memory map may hold unsaved entries). For Acrobat-style interop, `CompositeAnnotationStore` instead makes the PDF's own `/Annots` the canonical store with the sidecar as a read-only/signed fallback: `PdfAnnotationReader` maps `/Annots` → Core models, `PdfAnnotationWriter` reconciles edits back in keyed by `/NM` (full `FPDF_SaveAsCopy` rewrite — *not* incremental, which corrupts the xref on linearised PDFs), and `PdfAnnotationStore` wraps both. Consumers opt in by injecting `CompositeAnnotationStore.Default` as their `IAnnotationStore` instead of `AnnotationService.Default`; the default `DocumentController` wiring is otherwise unchanged. **PDFium has no API to write bookmarks/named-destinations or generate appearance streams** — bookmarks stay in the sidecar, and written markup relies on viewer-side appearance synthesis (verified to render in Poppler/MuPDF). FreeText is authored by synthesising a minimal `/DA` (font/size/colour) on write so viewers can build its appearance from `/DA`+`/Contents` — no baked `/AP` (the reader parses `/DA` back for a lossless round-trip). Pictures (`ImageAnnotation`) are `/Stamp`s holding one image object (`PdfImageStamp`; `PngCodec` because this assembly has no imaging library): only stamps with the origin mark are surfaced, a stamp must get its `/Rect` before its image, and a moved one is deleted and recreated (PDFium drops the old image on save, so the file doesn't grow). Carets are created though PDFium can't: the writer adds a `/Square` placeholder (same `/Rect`, `/C`, metadata) and the post-pass retypes it to `/Caret`, drops the square-only keys (`/IC`, `/BS`, PDFium's `/AP`) and gives it its own appearance stream — a filled `^`, no font, turned against the page's `/Rotate` so it points up as displayed — because Poppler draws no caret without one (MuPDF synthesises from `/C`). PDFium then won't report `/C` (it never does for an annotation with an `/AP`), so the reader takes a caret's colour from its appearance's first `rg`/`g` fill (`FillColorOfAppearance`); without that every save saw a changed caret. A caret is recreated (so its appearance is redrawn) only when its colour or box changed, a post-pass runs, and it carries nothing a recreation would lose (`CaretIsPlain`: no `/RD`/`/RC`/`/Popup`, `/Sy` none) — an Acrobat caret is always edited in place, keeping every key; since PDFium won't set `/C` over an `/AP`, a colour/opacity change to it is applied by the post-pass instead (`CaretRetype.Recolor`: only `/C`, `/CA` and the appearance are replaced, drawn inside its `/RD`; `/Sy /P` pilcrow carets are left alone). In an **AES-256** file (handler revision 5/6) the post-pass recovers the file key from the open password (`PdfAes256Security`, Algorithm 2.A/2.B) and encrypts the appearance stream; if it can't recover the key it backs off, unless the only caret work is recolouring, which it drops instead — so the save's links and promotions still go in. No carets are created, or recoloured, under RC4/AES-128 (per-object keys: no appearance could be encrypted, no promotion) or without a post-pass (the no-links retry, `AnnotationExportService`); `WriteReconciled` then restores their `Source`/`NativeId`. PDFium Flate-compresses streams on save, so tests must inflate before searching appearance content. Reply threads: PDFium can't store an indirect reference, so `/IRT`+`/RT` (`/R`, or `/Group` from `Annotation.ReplyType` — Acrobat's Replace Text is a caret with a strikeout grouped to it; `AnnotationThreads` treats a group as one annotation, its *leader*: members are listed in `AnnotationThread.Grouped`, never threaded, a reply or `RootOf` on a member resolves to the leader, and deleting any member deletes the whole group) are written by `PdfReplyLinker`, a raw-PDF incremental-update post-pass run on `WriteReconciled`'s output (`PlanPostPass` tags involved annotations with a throw-away marker key so their objects can be found — a reply recreated by an edit has its link to a parent with no `/NM` carried over this way (`ReplyLinkPlan.Carried`), and an unmodelled parent is looked for on pages the model doesn't hold too; PDFium before 162 creates annotations as *direct* `/Annots` dicts (162 makes them indirect; the legacy shape is pinned by `tests/fixtures/legacy-annots`), so a direct parent is promoted to an indirect object — skipped for pre-AES-256 encryption, whose per-object keys it can't redo). The same post-pass promotes every annotation a save created, recreated or edited (`ReplyLinkPlan.Promote`), because ISO 32000 requires indirect `/Annots` entries and PyMuPDF's `page.annots()` ignores direct ones (MuPDF's own `mutool run` API lists them, so it can't serve as the oracle); so it runs on any save that writes something, and the file then holds PDFium's superseded direct copy too until the next rewrite. It also promotes **every other direct `/Annots` dictionary in the document** (#186: annotations an older version or another producer left direct), found by scanning page dictionaries' `/Annots` (inline or an indirect array object) rather than by marker — so a document repairs itself on its first save that changes any annotation (`ReplyLinkPlan.Sweep` — a deletion counts, though it tags nothing), while a save that changes nothing, or finds nothing direct, still appends nothing. Pages are accepted only where the cross-reference table points, so a page dictionary inside a stream is never taken for one. The reconciler treats a change of author/subject/state as an edit (`AnnotationEquivalence.MetadataEquivalent`), and the in-place path rewrites `/T` and `/Subj`. Annotations Core creates get a private `/RailReader` key (`Annotation.WrittenByRailReader`, #208), written by `ApplyCommonMetadata` (creation paths only) when `ShouldMark` holds — authored here, or already marked — so a reviewer's annotation the reader edits is never marked; it is a key rather than an `/NM` prefix because Core also mints `/NM` for other producers' annotations that lack one. Thread logic (flat threads, cycle-safe, delete cascades to the replies) is `AnnotationThreads` in Core. Authoring tools (`AnnotationInteractionHandler`/`AnnotationTool`): Highlight + Underline/StrikeOut/Squiggly share one selection→rects path (subtype chosen by `CreateTextMarkup`); FreeText drags a box then takes text via `CommitPendingFreeText`/`AddFreeText`.

### RailReader.Core.Analysis (ONNX-backed inference)

Four analyzers, each an `ILayoutAnalyzer`:

- **`LayoutAnalyzer`** wraps PP-DocLayoutV3 (25 classes, `ProvidesReadingOrder=true`). Pipeline: letterbox the rasterized page to 800×800 → CHW float tensor → ONNX → `[N,7]` detections `[classId, confidence, xmin, ymin, xmax, ymax, readingOrder]` → confidence filter → NMS. Class table + role mapping in `PPDocLayoutV3Roles`.
- **`PPDocLayoutSLayoutAnalyzer`** wraps PP-DocLayout-S, a PicoDet/GFL export (23 classes, `ProvidesReadingOrder=false`, ~4.7 MB). Pipeline: bilinear-resize the rasterized page to 480×480 float NCHW with ImageNet normalisation → ONNX (`image` + `scale_factor` inputs, **no `im_shape`**) → `[M,6]` detections `[classId, confidence, xmin, ymin, xmax, ymax]` + scalar `num_dets` (NMS baked in at score_threshold=0.3) → confidence filter → NMS. Class table + role mapping in `PPDocLayoutSRoles`. **Note the InputSize/ModelInputSize split**: the caller rasterises at 1920 longest-edge (advertised via `Capabilities.InputSize`) — going straight to 480 loses bibliography rows and small text on academic content, so the analyzer downsizes the 1920-edge pixmap to 480×480 internally before inference. This was a load-bearing lesson from the Python `raildla` prototype.
- **`HeronLayoutAnalyzer`** wraps Docling Heron, an RT-DETRv2 export (17 classes, `ProvidesReadingOrder=false`). Pipeline: bilinear-resize the rasterized page to 640×640 uint8 NCHW → ONNX (`images` + `orig_target_sizes` inputs) → `[B,300]` `labels` / `[B,300,4]` `boxes` / `[B,300]` `scores` (post-processing baked into the graph) → confidence filter → NMS. Class table + role mapping in `DoclingHeronRoles`.
- **`PPDocLayoutV4LayoutAnalyzer`** wraps PP-DocLayoutV4 (PaddleOCR-VL-1.8's layout model; V3's 25-class table, shared via `PPDocLayoutV4Roles`; `ProvidesReadingOrder=true`). Our own ONNX export of the HF safetensors (`tools/v4-probe/`, published as `stefanj0/PP-DocLayoutV4-ONNX` and `…-int8-onnx`; CPU resolves to the Conv-INT8 file, GPU to FP32). Pipeline: **stretch** the 800-px-longest-edge raster to 800×800 with `BilinearResampler` (float `[0,1]`, no mean/std) → ONNX (`pixel_values`) → `logits` `[1,300,25]` (sigmoid), `pred_boxes` `[1,300,10]` (centre + four corner offsets), `relative_order_logits`/`successor_order_logits` `[1,300,300]` → per-query argmax ≥ threshold → `D2RoDecoder` (reading order) → NMS. **Never letterbox V4** the way `LayoutAnalyzer` does V3: a letterboxed page is out of distribution and fragments reference lists into per-entry blocks. **Reading order is not in the graph**: `D2RoDecoder` ports transformers' `_decode_reading_order` exactly (row-major edges, weakest edge of the *first* DFS cycle, components by smallest node, Borda tie-break to the smaller index) and runs over every above-threshold query *before* NMS, as upstream does. Pinned by `D2RoDecoderTests` against upstream-generated fixtures (`tests/fixtures/d2ro/`, regenerate with `tools/v4-probe/gen_order_fixtures.py`); `tools/v4-probe/compare_csharp.py` checks the whole analyzer against the upstream pipeline on `layout-probe`'s dumped rasters. **Page geometry (`PageAnalysis.Geometry`).** The analyzer also reads `warp_params` `[1,5]` (roll °, quadrant confidence, shear °, kx, ky — defined on the 800×800 square) into a `PageGeometry`; `Capabilities.ProvidesPageGeometry` advertises it. Measured (`tools/v4-probe/rectify.py`): quarter turns are exact; roll/shear 75–85 % recovered (roll reads ~0.8×); keystone not recovered on digital pages. Three consumers: (1) `BlockPostProcessor.SeedPageTurns` seeds every block's `UprightTurns` from a confident quarter turn before `OrientationDetector`, which glyph evidence still overrides; (2) `AnalysisWorker` runs a page with no text layer **layout first** when the model provides geometry, then OCRs the pixmap turned upright (`RasterRotation`) and maps the result back with sideways glyph angles (`RasterRotation.UnrotateOcr`) — inference still runs once; (3) `PageRectifier` (a port of PaddleX's `page_rectify.py`: same composition, gate and degeneracy floor; scale-equivariant, so built in page points) gives Markdown export straightened VLM crops (`MarkdownExportOptions.RectifyPages`, off by default, `BlockCropRenderer`'s `pageRectification` + `quad`). The INT8 must keep the four geometry-head Convs (`/m/model/deform_head/body.{0,2,4,6}/Conv`) in FP32: the first published INT8 (`PP-DocLayoutV4-int8.onnx`, SHA `6aba7c07…`, now `LayoutModelDescriptor.SupersededSha256s`) quantized them and read roll/shear ≈ 0 on tilted pages. Its replacement is `PP-DocLayoutV4-int8-v2.onnx` on the hub, saved under the same local name — **never overwrite a published file**, released clients pin its hash at `resolve/main`. The live viewer is deliberately not straightened.

All four take an optional `LayoutDetectionTuning` constructor argument (Core) overriding the detection thresholds otherwise read from `LayoutConstants` — confidence, NMS IoU, minimum detection size. Its sibling `LineDetectionTuning` carries the raster thresholds of the pixel-projection line fallback and is accepted by `LineDetector.DetectLines` / `BlockPostProcessor.PostProcess` / `AnalysisWorker` / `DocumentController.InitializeWorker`. Two records, not one, because each seam ignores the other's values — a merged record would let a caller set a confidence threshold on the worker and have it silently do nothing. Both `.Default`s are byte-for-byte the old constant behaviour.

**Rotated block outlines (`LayoutBlock.Quad`, #125).** PP-DocLayoutV3's export has a third output, `fetch_name_2` — int32 `[N, 200, 200]` binary instance masks over the 800-px canvas at ¼ scale. `LayoutAnalyzer` reads each surviving detection's mask *in place* (the tensor is ~48 MB at N=300 — never `ToArray()` it) and `MaskQuadExtractor` fits a minimum-area rectangle with NetTopologySuite (`ConvexHull` then `MinimumAreaRectangle` — on the raw point set it is ~6× slower). A mask pixel is treated as a 4-px square, so the rect is one mask pixel larger than OpenCV's pixel-centre contour fit; a tilt below mask resolution snaps to `BBox`'s corners. A *resolvable* tilt still snaps unless ≥2 other blocks on the page lean within 1.5° of it (`SnapUncorroboratedTilts`, run after NMS so duplicates can't vote): ragged paragraph edges lean the rectangle up to ~0.75° on upright pages and no per-block threshold separates that from a real 1–2° tilt (tried: edge-drift ≥2–3 px loses most real ≤1.5° tilts and still leaks; an area-excess test fails because masks are clipped to the upright detection box). PP-S and Heron have no masks and no `Quad`. V4 regresses the four corners directly, so `PPDocLayoutV4LayoutAnalyzer` uses them as-is (upright-page tilt p90 0.05°, so no corroboration step) and only snaps a tilt under 0.2° to the box. It is informational: rail, line detection and NMS still use `BBox`.

All four share `LayoutAnalyzer.Nms` / `LayoutAnalyzer.SuppressNestedBlocks` (internal static helpers). None touches PDFium. The chosen analyzer is wired in by the consumer; reading order is then assigned downstream by Core's `IReadingOrderResolver` (`ModelOrderResolver` for PP-V3 and PP-V4, `XYCutPlusPlusResolver` for PP-S and Heron — picked automatically by `AnalysisWorker` based on `Capabilities.ProvidesReadingOrder`).

PP-DocLayout-S is the intended detector for the planned MAUI mobile build — V3 (~125 MB) and Heron (~164 MB) are too heavy for that target. The PP-S analyzer's I/O contract is mirrored from the working Python reference at `~/RailDLA/src/raildla/detector.py`.

### RailReader.Core.Vlm.OpenAI (OpenAI-compatible VLM client)

Single class: `OpenAIVlmClient` implements `IVlmService` against any endpoint that speaks the OpenAI chat-completions protocol (OpenAI proper, Ollama, vLLM, LightOnOCR, …). Stateless — endpoint config is passed per call via `VlmEndpointConfig`. Prompts, schemas, and routing are pulled from the static `VlmService` helper in Core, so this package is purely a transport layer.

### RailReader.Core.Vlm.Anthropic (Claude VLM client)

Single class: `AnthropicVlmClient` implements `IVlmService` against the Messages API with its own transport: a shared `HttpClient` and a source-generated `MessagesJsonContext` over minimal DTOs (`MessagesApi.cs`). **Not the official `Anthropic` SDK** — its reflection-based JSON fails every request under NativeAOT (#232), and the railreader2 CLI is AOT-published; don't reintroduce it, nor any reflection `JsonSerializer` call. `tools/vlm-aot-probe` (AOT publish with warnings as errors, run against `stub_server.py`; in CI on Linux) guards this. The transport mirrors the SDK's behaviour: 2 retries on 408/409/429/5xx, on a per-attempt timeout (10 min) and on a transient connection failure — before the headers or mid-body; not a DNS miss or TLS failure (`IsTransient`) — honouring `retry-after-ms`/`retry-after`/`x-should-retry`; sends a `User-Agent`; blank config falls back to `ANTHROPIC_API_KEY` (x-api-key) → `ANTHROPIC_AUTH_TOKEN` (bearer) and `ANTHROPIC_BASE_URL` (`ant auth login` profiles are not read). Same contract as the OpenAI client — stateless, prompts/schemas from `VlmService`, never throws for expected failures. Which client a host uses is chosen by `VlmEndpointConfig.Provider` (`VlmProvider.OpenAICompatible` default | `Anthropic`), carried from `CoreSettings.VlmProvider` / `AppConfig.VlmProvider` (`"vlm_provider": "anthropic"`); `MarkdownExportService.CreateVlmClient` is the switch in Export. For Anthropic the endpoint is an optional base URL (blank = `ANTHROPIC_BASE_URL`, then api.anthropic.com) and a blank key falls back to the environment variables above — hence `VlmEndpointConfig.IsConfigured` rather than an endpoint-non-empty check. Structured output uses `output_config.format` (json_schema). `max_tokens` is 16000 because current Claude models think by default and thinking tokens count against it; a 1024 cap (the OpenAI client's) would truncate. **Refusal fallback:** for models that accept it (`ServerFallbackModels`: Opus 5.5/5, Sonnet 5.5, Fable/Mythos 5.x — not Haiku, not 4.x) and only against Anthropic's own API (no configured endpoint, no `ANTHROPIC_BASE_URL`, since a gateway may not know the beta), the request goes to the beta endpoint with `fallbacks: "default"` (`server-side-fallback-2026-07-01`), so a declined crop is re-served by the model Anthropic recommends for the refusal category; categories with no fallback still return the "declined" error. Everything else uses the plain endpoint. A test-connection call is a tiny real Messages request, not a Models API lookup, so a Messages-only gateway passes. Tests build requests with `BuildDescribeRequest` and serialise them with `AnthropicVlmClient.Serialize`, and drive the transport through the internal constructor (stub `HttpClient`, environment lookup, retry clock).

### RailReader.Core.Ocr.RapidOcr (OCR for pages with no text layer)

Single class: `RapidOcrService` implements Core's `IOcrService` over `RapidOcrNet` (PaddleOCR
PP-OCR ONNX models). The point of the seam is that **everything text-driven in Core consumes a
`PageText`** — char-clustering line detection, the XY-Cut++ text tie-break, table row/cell
detection, search, Markdown export, VLM grounding — so a scanned page is repaired by
*synthesising* one rather than by special-casing any of those algorithms.

`AnalysisWorker` is the single integration point: when a request arrives with no char boxes and
`OcrMode != Off`, it runs OCR on the pixmap it already has, maps the result into page-point
space (`OcrPageMapper`), and feeds the recovered char boxes into `RunAnalysis` / `AssignOrder` /
`BlockPostProcessor` exactly as a real text layer would be. `OcrMode.Lines` skips recognition
and supplies line boxes only, which `LineDetector` uses in preference to pixel projection;
`OcrMode.Full` also returns a `PageText` that the controller caches for the page. OCR quality
tracks the layout model's input size (the pixmap is shared) — PP-DocLayout-S at 1920 is the one
to pair with `Full`. ORT session defaults mirror `Core.Analysis` (intra-op ≤4, arena off).

**Recognition is expensive enough to be a scheduling problem, not just a slow call** (#100).
`tools/ocr-cost-probe` measures it: on a 34-line page at 1920 px, the bundled v5-Latin set does a
full pass in ~1.8 s, PP-OCRv6 Small in ~4.4 s, and PP-OCRv6 **Medium in ~65 s** — a ~15× jump for
a 4.5× download, with the detector alone at ~16 s so `OcrMode.Lines` is no refuge at that tier.
The intra-op cap is not the bottleneck (4→16 threads: 71 s→63 s; detection gets *worse*), so do
not "fix" a slow page by loosening `OcrSessionOptions`. Four properties of the pipeline follow
from that cost and must be preserved: OCR runs on **its own worker thread** so it cannot stall
layout inference for other pages; a page is **recognised at most once**, with the result and its
measured skew handed back on later requests (`AnalysisRequest.OcrSkew`); **background read-ahead
never triggers OCR** — a speculative page with no text layer is left to the on-demand path; and a
request whose document closed is **abandoned** (`AnalysisRequest.Cancellation`, preemptive *inside*
an OCR inference since RapidOcrNet 4.0 sets ORT's `Terminate` flag — so even the ~15s detector pass
stops — and deliberately not wired to navigation, whose result is still wanted). The deskew gate is applied where the shear is consumed, not where it is
measured, so toggling `DeskewOcrLines` costs layout analysis only. `OcrModelDescriptor` publishes
the measured cost (`RelativeDetectionCost`/`RelativeRecognitionCost`, Tiny = 1) because download
size does not predict it — Medium is 23× Tiny's bytes but ~79× its recognition.

**Model sets / language coverage.** `RapidOcrService`'s `models` constructor parameter selects a
`RapidOcrModelSet`; `OcrModelLocator.LocateDefault()` resolves the bundled PP-OCRv5-Latin set with
no download (it ships via the RapidOcrNet package's own build target), but that set only
recognizes Latin-script text (issue railreader2#209 — a scanned CJK/Cyrillic/etc. page reads back
as garbage or empty even though the shared detector still finds the text regions). `OcrModelRegistry`
lists the additional PP-OCRv6 sets (Tiny/Small/Medium — multilingual, "Latin + CJK and more")
`scripts/download-ocr-model.sh` can fetch (hash-verified against RapidOCR's own manifest); pass
the resolved `OcrModelDescriptor.ModelSet` into `RapidOcrService`'s constructor to use one. A
GUI-side language picker is not implemented here — this is the seam it would sit on top of.

**Char-box tightening.** RapidOcrNet's per-character boxes (`ReturnSingleCharBox=true`, the
`_fullOptions` path) carry a genuine per-character X-centre from the recogniser's own CTC column
decode, but a shared line-level *average* character width for every box's size — a fair
approximation on clean rendered text, but visibly misaligned on a real scan (skew, noise, uneven
ink), where it reads as an oversized, offset selection/highlight rect (issue railreader2#209,
confirmed by overlaying boxes on a reporter-submitted scanned page). `CharBoxTightener.Tighten`
(called from `RapidOcrService.ToLine` after `CharBoxesFor` builds the estimate) snaps each box
to the ink it actually contains — both horizontally *and vertically* — using the same
dark-pixel-projection idiom `LineDetector.DetectColumnGrid` already uses for vertical-rule
detection (vertical scanning uses the just-tightened horizontal window, so a neighbour's ink
can't leak in). It can only shrink a box, never grow one — adjacent estimated boxes already tile
the line without overlapping (RapidOcrNet's own overlap adjustment), so confining the search to
a box's own extent is sufficient to guarantee no encroachment on a neighbour, with no
neighbour-midpoint bookkeeping needed. A window with no usable ink on an axis (or an implausibly
small result) is left untouched on that axis — strictly non-regressive by construction.

Vertical tightening exists because every character in a word originally inherited the *word's*
full Top/Bottom (`CharBoxesFor` has no intra-word glyph vertical extent to report), close to the
full line height. `LineDetector.DetectLinesFromChars`'s median-char-height split threshold and
`AnnotationInteractionHandler`'s vertical-overlap line grouping both assume a character's own
height is small relative to the gap between lines — true for real PDFium glyph boxes, false for
the pre-fix OCR ones whenever a scan's line spacing was tighter than its line height (common in
single-spaced book text): several real printed lines merged into one, both for rail navigation
and for a multi-line drag selection's highlight rects. Tightening Top/Bottom to each glyph's own
ink extent — exactly like a real PDFium char box — fixes both for free; neither consumer needed
to change. Verified against the same reporter's `test.pdf`: a 34-real-line paragraph that
detected as 2 rail lines pre-fix now detects ~31.

**Automatic deskew (0.56.0).** Tightening fixed the *glyph* boxes; the *grouping* built on them
was still an orthogonal projection onto page-Y (mid-Y sort + cluster, vertical-band merge), which
is exactly what skew breaks. `RapidOcrService.QuadMetrics` reads the baseline direction and the
true perpendicular height out of the detector's minimum-area rectangle — previously discarded by
`Bounds()` — and `SkewEstimator` (Core, public, pure geometry) aggregates them into one page
angle by **length-weighted median**, gated on ≥8 measured lines, ≤1.5° spread and ±5°, with a
0.15° dead band. The angle is applied as a **shear inside grouping only**: `DetectLinesFromChars`
and `NormalizeLines` decide in deskewed space, `OcrPageMapper` deflates each line box to its true
height. Nothing rotated escapes — every `LineInfo` is still an axis-aligned band, so rail,
highlight, blur and annotations are untouched, and at angle 0 the shear is the exact identity.

Three things to know before touching it. **`TrueHeight > 0`, not `Angle != 0`, is the
"was measured" marker** — an angle of 0 cannot distinguish upright from unmeasurable, and
counting the latter is a silent vote for uprightness. **The per-quad tilt cap (15°) is
deliberately looser than the page gate (5°)** — filtering samples at the threshold the page is
judged by discards most of a genuinely 6° page's evidence and then reports confidence in the
surviving tail. **Skew misgroups in two opposite directions**, and which one you see depends on
the page's proportions, not on the angle: once a line's drift across the column, `width × tan(θ)`,
passes the median glyph height that single line *fragments* into several bands; once it passes the
line *pitch*, neighbouring lines *merge*. Long lines hit the first and yield too many bands; short
tightly-set lines hit the second and yield too few (the form railreader2#209 took). Never assert a
direction — compare against the detector's own line count. Ordinary book text crosses below 1°
while large synthetic text needs several degrees, so do not tune thresholds against synthetic pages.
`tools/deskew-probe` reports all of this per page. Toggle: `CoreSettings.DeskewOcrLines`
(default on), `DocumentController.DeskewOcrLines`. Not deskewed: the pixel-projection fallback
(no estimator exists with `OcrMode.Off`) and table interiors (`AssignCells` row bucketing,
column bands, `DetectColumnGrid` — they move together or not at all).

**The OCR text cache is one-way.** OCR only ever runs inside an analysis request, and an
analysed page is never resubmitted, so recovered text has no second chance: `DocumentModel`
pins it against `EvictDistantPageCaches`, and `CacheExtractedText` refuses to let a later empty
re-extraction of the same scanned page overwrite it (`SetOcrText` guards the same collision from
the other side). For the same reason `DocumentController.OcrMode`'s setter is not just a flag
flip — it drops the cached analysis and OCR text of every page with no text layer of its own
(tracked as they are extracted) and resubmits the views sitting on them, so toggling the mode
reaches pages already read. Pages *with* a text layer never ran OCR, so a digital document pays
nothing for the toggle. Search closes the loop: where the backend can't measure a match (a
scanned page has no text layer for `GetTextRangeRects`), `SearchService` derives highlight rects
from the cached `PageText`'s own char boxes.

### RailReader.Renderer.Skia (SkiaSharp rasterisation)

The only project that imports both `Core` and `Core.Pdfium`. `SkiaPdfServiceFactory` is what desktop consumers wire into Core: it hands out a `SkiaPdfService` for rasterisation alongside the Core.Pdfium text/link/outline services. Also owns the Skia-side renderers (annotation, overlay, screenshot compositor, SkSL colour-effect shaders) and the 300-DPI block crop renderer used for VLM transcription. `BlockCropRenderer` renders each crop as a page region (`RenderRegionPixmap`, #228) rather than cutting it from a whole-page raster, falling back to one page render when a page's padded crops cover more than half of it; it takes a `viewRotation` because block boxes of a rotated view are in the rotated frame. Crops can differ from the old page+crop by a pixel per edge, and by a sub-pixel drift at DPIs where PDFtoImage truncates the page size (300 DPI on Letter: 3299 not 3300 px) — the region is the one at the exact scale.

### Wiring a consumer

- Set `RailReaderLogging.Logger` once at startup (or accept the `NullLogger` default).
- Construct `CoreSettings` from your config layer and pass it into `DocumentController`; on change, build a new `CoreSettings` and call `OnConfigChanged`.
- Supply `IPdfServiceFactory`, `IAnnotationStore`, `IRecentFilesStore`. Desktop wires `SkiaPdfServiceFactory` + `AppConfig` and either `AnnotationService` (sidecar) or `CompositeAnnotationStore.Default` (native PDF annotations); a mobile consumer would substitute its own.
- Optionally pass `ocrServiceFactory` / `ocrMode` to `InitializeWorker` to handle scanned PDFs (`new RapidOcrService()`). Off by default; `DocumentController.OcrMode` toggles it at runtime. Skew correction rides along with it (`CoreSettings.DeskewOcrLines`, default on) and needs no extra wiring — `InitializeWorker` seeds the worker from the settings snapshot, and `OnConfigChanged` keeps it current.

## Key Concepts

### Settings flow

```
[platform AppConfig (mutable, file-backed)]
       │   ToCoreSettings()
       ▼
[CoreSettings record (immutable snapshot)]
       │   constructor / OnConfigChanged
       ▼
[DocumentController, DocumentState, RailNav, AutoScrollController]
```

When the user changes a setting in the UI, the UI mutates `AppConfig` directly, rebuilds a fresh `CoreSettings` via `appConfig.ToCoreSettings()`, calls `controller.OnConfigChanged(newSettings)` to propagate, then `appConfig.Save()` to persist. Core never sees a mutable settings type and never writes anything.

### Line detection

`LineDetector.DetectLines(block, charBoxes, rgbBytes, …)` applies three strategies:

1. **Atomic-class collapse** — pure-visual blocks (`chart`, `image`, `header_image`, `footer_image`, `table`) become a single line spanning the full block. Equations and algorithms are deliberately *not* atomic — stepwise derivations read line-by-line.
2. **PDFium char-box clustering** — when `IPdfTextService.ExtractPageText` returned per-character bounding boxes, cluster them by mid-Y with a 1.0× median-char-height split threshold. Subscripts and superscripts stay on their parent line; line height spans from cluster `min-top` to `max-bottom` so ascenders/descenders aren't clipped. Spaces must not matter here: most have a box with no height, and `FPDFText_IsGenerated` can't tell typed ones apart since PDFium 162. Don't give them height back (on 2,857 corpus pages that changed 9× more blocks than PDFium 162 itself did, #259); `NormalizeLines` attaches split-off slivers instead.
3. **OCR line boxes** — when an `IOcrService` is wired and the page has no text layer, the
   detected text lines are used in preference to pixel projection (they are real detections,
   not density peaks). Lines are assigned to a block by centre-in-band plus ≥60% width overlap
   so a neighbouring column's lines stay out. In `OcrMode.Full` this path is not reached at
   all: OCR supplies char boxes and strategy 2 runs instead.
4. **Pixel projection** — last-resort fallback for scanned PDFs with no text layer and no OCR.

`DocumentState`'s three analysis-submission paths (`SubmitAnalysis`, `SubmitPendingLookahead`, `SubmitBackgroundAnalysis`) extract `PageText` alongside the page pixmap and pass `CharBoxes` to the worker — char clustering is the load-bearing strategy for math-heavy content.

Strategies 2 and 3, plus `NormalizeLines`' vertical-band merge, are all projections onto page-Y and so are blind to skew. On an OCR'd page they are corrected by a shear (`skewTan`, threaded from `AnalysisWorker` through `BlockPostProcessor.PostProcess` to `DetectLines`) — see **Automatic deskew** under `Core.Ocr.RapidOcr` above. Strategy 4 is not corrected: it is only reachable when no OCR ran, and OCR is the only estimator.

**Table cells.** When `CoreSettings.TableRowReading` is on, a `Table` block is un-collapsed and split into per-row lines (char clustering) so rail can step rows; with `CellNavigation` on, each row's `LineInfo.Cells` is populated so rail can step cell-by-cell. Cell strategies are tried in order, and any grid must then survive `GridMatchesGlyphs` (a tabula `isTabular`-style check that the table's own content actually populates the columns — a figure border or shaded block must not hand the reader columns that cut nothing; rows that contradict the boundaries are *counted* against the rows that straddle them, so one total or footnote row sitting in a single column can't veto a grid the rest of the table corroborates). First, **vector rules**: where the backend implements `IPdfRulingService` (PdfPig today), `DetectColumnGridFromRulings` reads the separators the producer actually drew — exact, resolution-independent, immune to a tall glyph masquerading as a rule. Failing that, for **ruled** tables `LineDetector.DetectColumnGrid` recovers the column grid from the page's vertical rules (longest continuous dark run per pixel column on the rasterised page — DPI-robust to 0.3pt hairlines at 800px) and snaps every row to the shared bands, giving a stable column index with empty cells for blanks (fixes right-aligned numerics, dash placeholders, ragged/missing cells, hierarchical headers — issue #67); for **unruled** tables `LineDetector.DetectColumnBands` recovers the same shared bands from glyph geometry instead, pooling every row's runs and merging those closer than one cell gap (tabula-java's stream-mode idea) — gated on ≥3 bands and >half the rows showing multiple runs, with block-spanning heading rows excluded so they can't collapse the grid; anything that fails both falls back to the per-row glyph-gap split with `RobustGapThreshold` (anchored on the 90th-percentile glyph height so a dash/dot-leader cluster can't collapse the threshold and shatter space-grouped numbers like `1 288 272`). **Rows** get the same treatment: `MergeRowsByRulings` fuses the char-clustered text lines sharing a band between two horizontal rules into one table row (a wrapped cell is one row, not two), decided band by band and capped at `MaxLinesPerRuledRow` (3) lines per row, so a booktabs table — rule above, below, under the header — keeps its body as text lines instead of collapsing it (an *average* over bands let the empty top/bottom bands buy budget for the one band holding every data row). Note the first two column strategies produce *contiguous* bands covering the block (gutters included) — that is what lets a blank cell exist at the right column index — while the fallback hugs each row's content.

### Rail Mode

Activates above `CoreSettings.RailZoomThreshold` when analysis is available. Locks to detected text blocks, advances line-by-line with cubic ease-out snap. Sub-features: auto-scroll, jump mode, line focus blur, line highlight, named bookmarks, table-row reading + cell navigation. Free pan (Ctrl+drag) temporarily exits rail mode for unrestricted pan/zoom, snapping back on Ctrl release. Rail state lives on each `Viewport` (`RailNav`), so multiple viewports of one document navigate independently.

### Thread Safety

- **UI thread**: All controller mutations, keyboard/mouse, state building, PDFium calls.
- **Analysis Worker**: **two** dedicated threads, chained by a channel (#100). `Submit` routes a request to the OCR stage only if it needs one (no char boxes, engine wired, mode on); everything else goes straight to the layout stage, so a page with a text layer never queues behind a recognition pass. The exception runs the other way: with a model that `ProvidesPageGeometry`, a page needing OCR goes to the layout stage first and is handed on to OCR (`OcrJob.Inferred` carries the analysis, so inference is not repeated) to be recognised turned upright. The layout stage runs `ILayoutAnalyzer.RunAnalysis`; the ONNX and OCR implementations never touch PDFium, and each stage owns its own engine instance (neither is thread-safe). Results are pushed back via the result channel and consumed by the UI thread — **not in submission order**, since the two stages progress independently. That is safe because every result carries its own `(file, page, params)` key and `_inFlight` admits one request per key; don't add anything that assumes ordering.
- **Thread pool**: `IPdfService.RenderPagePixmap()` can be called from `Task.Run()`. PDFium serialization is enforced by `lock (PdfiumGate.Lock)` inside every PDFium-touching call site.
- **Critical**: Never modify `DocumentState` or any `Viewport` from a background thread — use `IThreadMarshaller.Post()` to dispatch to the UI thread. (Per-viewport render/analysis-prep tasks run on the thread pool but marshal their results back; they also guard against the document or the view being disposed mid-flight.)
- **Headless marshallers**: `SynchronousThreadMarshaller` runs a "posted" callback inline on the posting (background) thread, so state touched by both a callback and the host must be thread-safe on its own (#167). `QueuedThreadMarshaller` gives a headless host or test the real guarantee: `Post` queues, `Pump()` runs callbacks on the owning thread (`PollAnalysisResults`, hence `PumpAnalysis`/`TickViewport`, pumps it automatically), and `AssertUIThread` throws off that thread. Test waits on it pump each pass (`TestWait.Until`).

**Concrete do's/don'ts**:
  - ❌ Call PDFium outside the render path without `lock (PdfiumGate.Lock)` — segfault.
  - ❌ Assign to `Viewport.Focus`, `Viewport.Page`, or `Viewport.RailNav` from a background thread — use `IThreadMarshaller.Post()`.
  - ❌ Clear/modify `DocumentState.Viewports` while a background task is running — check `IThreadMarshaller.IsUIThread` first or marshal the call.
  - ✓ Call `ILayoutAnalyzer.RunAnalysis` from the worker thread (it has no PDFium or state refs).
  - ✓ Read `DocumentState` and `Viewport` properties from render/analysis-prep tasks (reads are thread-safe; see footnote §5.6 for disposal guards).

## Reading guide (pointer-driven line/word focus, 0.65.0+)

`Services/WordIndex` + `Services/ReadingGuideHitTester` are the Core half of railreader2's pointer-driven reading guide for low-magnification readers (design: railreader2 `docs/reading-guide-design.md`; issue #136). The host resolves the pointer to page space and calls `Resolve(x, y, analysis, WordIndex.For(analysis, pageText))`; Core returns the line (and, over text, the word) to highlight as a `ReadingGuidePosition` with page-level indices. The tester is **stateful per view** — it owns the line hysteresis (`DeadZoneFraction`), so give each viewport its own and let a new `PageAnalysis` instance reset it. Pass `words: null` for line-only behaviour (no text layer, or a rotated view — `CharBoxes` are in the page's own frame while block lines follow the rotated analysis). Candidate blocks are filtered by `NavigableRoles` and by whether their column contains X; the margin (X outside the block ± `ColumnToleranceFraction`) yields a line with no word by design. Nothing in Core knows about the mouse or modifier keys.

**Steer mode (0.66.0+):** `ReadingGuideFlow` (static reading-order stepping: `StepWord`/`StepLine`/`First`/`Last`/`At`/`IsNextLine` over the `NavigableRoles` blocks in `Blocks` order; null at the page boundary so the host turns the page) and `ReadingGuideSteer` (the invisible joystick: `Engage` at the pointer on follow-key down, `SetPointer`, `Tick(dt, currentWordChars, sentenceEnd)` → at most one signed word or line step per frame; dead zone, quadratic ramp to `FullDeflectionPx`, horizontal pace in **characters per second** so long words dwell longer, `SentencePauseChars`, larger axis wins). The host maps the pace from its reading-pace settings and ticks the stick from its frame loop while `IsMoving` — no timers in Core. The hit-tester's point mode gained a **carriage return** (last word of a line → the next line in reading order lands on its first word).

**Steering the rail (0.67.0+, design §11):** the stick carries a virtual reading point (`SteerReadingPointPageX`) along the line; the camera eases to keep it centred within [line end at the window's right edge, the snap's line-start framing], so a line's head and tail are read with the camera pinned and no word is skipped; `SeatSteerReadingPoint` / `TrySeatSteerReadingPointAt` start from the word under the pointer. Mechanics: above the rail threshold the same stick drives the rail. `Services/RailNav.Steer.cs`: `SetSteerThrottle(t)` (host, every frame, −1…1), `TickSteer` inside `RailNav.Tick` (hold-to-scroll's speed curve over deflection instead of hold time — `SteerSpeed`; clamp + `SnapX`; feeds `CheckEdgeHoldAdvance`, so line ends / page turns use the existing `EdgeHoldStateMachine` → `HandleEdgeAdvance` path), `ParkSteer()`/`SteerParked` (set by `HandleEdgeAdvance` on entry to a stop unit via `ShouldParkOnLineAdvance`, cleared when the throttle returns to 0 — the "re-push"). Per-viewport controller entry points `SteerRail(vp, throttle)` (stops auto-scroll on engage) and `StepRailLine(vp, forward)` (↑/↓ equivalent, never parks) — the stick acts on the view under the pointer, not `FocusedViewport`. Steering, hold-scroll and auto-scroll are mutually exclusive: `StartScroll` / `StartAutoScroll` / `Deactivate` clear the stick, engaging the stick stops `_scroll`. A snap in flight holds the steered velocity. Tests: `RailNavSteerTests` (pure rail, injected edge-hold clock) + `RailSteerControllerTests` (controller path incl. the park; note figures are NOT in `DefaultRoleSets.Navigable`, use `DisplayMath` for a navigable stop block).

## Testing

Tests in `tests/RailReader.Core.Tests/` are xUnit. `TestFixtures.cs` generates synthetic PDFs at runtime via SkiaSharp's `SKDocument.CreatePdf` — that's why the test project references `Renderer.Skia` even though the tests themselves exercise Core, Core.Pdfium, and Core.Analysis surfaces.

**Flaky tests**: Use the loop command above to reproduce intermittently-failing tests. The suite already runs serially: `AssemblyInfo.cs` sets `DisableTestParallelization = true`, because PDFium and PdfPig parsing the same bytes concurrently can deadlock the test host. Don't re-enable parallelism or move to scoped `[Collection]`s — nearly every class touches PDFium.

**CI**: `.github/workflows/test.yml` runs the suite on `ubuntu-latest` and `windows-latest` for every PR and push to `main` (and via `workflow_dispatch` on any ref, for a release candidate). `build.yml` only publishes, on tags. Windows-only tests use `[WindowsFact]` (`DocumentIdentityWindowsTests`), which skips with a reason when the machine lacks 8.3 names, symlink rights or the `\\localhost\C$` admin share. CI sets `RAILREADER_REQUIRE_ADMIN_SHARE` so the share tests run and fail there instead of skipping.

**Cross-backend isolation**: PDFium and PdfPig tests share one process (`PdfPigServiceTests`) only because of the serial execution above; never run them concurrently. Parity checks across the two backends belong in golden-file comparisons, not in one test driving both at once.

## Debugging & Profiling

**ONNX model validation**: After upgrading a layout or OCR model, spot-check a corpus page end-to-end (e.g., `tools/layout-probe` for detector output, visual inspection of block assignments). ONNX quantization changes require re-validation — INT8 backbone quantization is proven safe, but MatMul/decoder quantization risks silent correctness loss.

**PDFium version**: `Renderer.Skia` pins `bblanchon.PDFium.*` directly, ahead of what PDFtoImage 5.2 asks for (later PDFtoImage needs SkiaSharp 4). A bump can change text extraction, and with it line detection and search: compare extracted text and rendering old against new on a set of real papers, and run the whole suite.

**INT8 without VNNI (#243)**: on x86-64 CPUs without VNNI, ONNX Runtime's U8×S8 convolutions saturate in 16 bits: Heron INT8 found no formulas, algorithms or titles, and V4 INT8 lost some blocks. `AnalyzerSessionOptions` sets `session.x64quantprecision` there (exact, about FP32's speed) and must not set it on VNNI CPUs (~1.5× slower, no gain). S8S8 quantization saturates just the same; only U8 or 7-bit weights avoid it. After changing the ORT version, the session options or an INT8 file, run `tools/int8-check/run-without-vnni.sh <modelDir>` (also a CI job): it boots the analyzers in QEMU on a CPU model without VNNI. `DOTNET_EnableAVX512=0 DOTNET_EnableAVXVNNI=0` is no substitute: it changes what .NET reports, not what ONNX Runtime uses.

**Performance profiling on Linux**: `perf` and `dotnet-trace`/`dotnet-counters` are unreliable in this sandbox. Fall back to:
  - `/usr/bin/time -v dotnet <command>` for wall-clock and peak RSS
  - `taskset -c 0-3 dotnet <command>` + manual CPU affinity to reproduce bench conditions (mimic quiet-box runs)
  - Read `/proc/[pid]/stat` + `/proc/[pid]/io` while running for per-thread/IO snapshots

**Intra-op thread scaling**: ONNX Runtime defaults to all logical cores (can saturate CPU/memory on hot machines). Constrain via `CoreSettings.ConfigureSession` if needed — the seam exists but is unwired.

**Line/block geometry debugging**: `tools/rail-frame-probe` measures rail-framing slack across a page (run on a quiet box, use paired interleaving to cancel frequency noise). Useful for validating KeepLineInFrame and FrameOnOwnBlock fixes.

**Skew debugging on scanned PDFs**: `tools/deskew-probe <pdf|dir>` reports, per page, the recovered skew angle, the raw ungated per-line angles behind it, and the line count grouping recovers with and without the correction. Needs only the OCR models (no layout model). Read the raw quartiles, not just the angle: a reported `0.00` with a *tight* spread is a genuinely square page correctly left alone, while `0.00` with a *wide* spread is a confidence-gate rejection — a different thing, and worth investigating. Exit code 2 on any regression.

**OCR cost per model tier**: `tools/ocr-cost-probe <pdf> [page|first-last]` times detection and recognition separately for each installed tier, on the page you actually care about. Run it before blaming the pipeline for a slow scanned page — the tier gap (~15× between PP-OCRv6 Small and Medium) usually is the answer, and `OCRCOST_THREADS` will show you that the intra-op cap is not.

**Layout + OCR on the GPU together (#193)**: `tools/gpu-pipeline-probe <pdf|dir> <v3|heron> <model> [pagesPerPdf] [--ocr=tier] [--device=N] [--stress=s]` runs both engines concurrently as `AnalysisWorker`'s stage threads do, compares each CPU/GPU placement against CPU (block IoU agreement, OCR text), times them, then stress-loops GPU+GPU; `--construct-race` (loop it from a shell, one process per attempt) builds both GPU engines at once to exercise the plugin's first-session context init. Supported on one GPU; only PP-OCRv6 Medium is faster on the GPU — lighter OCR tiers are slower there (see `WebGpuAccelerator`'s doc).

## Troubleshooting

**Scanned PDF freezes analysis in every open document**: fixed in the #100 work — OCR runs on its own worker thread, recovered text is reused rather than re-recognised, and background read-ahead no longer triggers OCR. If it recurs, check in this order: (1) is it a *second* scanned page waiting on the first (expected — the OCR stage is one thread); (2) did a change start routing text-layer pages through the OCR stage (`AnalysisWorker.Submit`'s `needsOcr`); (3) is `tools/ocr-cost-probe` simply reporting a tier that costs a minute a page, in which case the answer is Tiny/Small, not the scheduler.

**`DllNotFoundException: libSkiaSharp` on startup**: Missing Skia native binaries. Run in Release mode (`dotnet build -c Release`) and ensure the platform-specific runtime is installed. (For an Avalonia.Browser/WASM build, `WasmBuildNative=true` must be set in the project — but note RailReaderLite, the WASM build, is frozen; see Project Overview.)

**`PdfiumGate.Lock` segfault on PDFium call**: PDFium P/Invoke was called outside the lock. All PDFium (`FPDFPage_*`, `FPDFText_*`, etc.) calls must be wrapped in `lock (PdfiumGate.Lock)`. Exception: `PdfiumResolver.EnsureLibraryInitialized()` is lock-free and MUST be called before any other PDFium code (issue: early FPDF_* calls outside the render path fail silently if the library isn't initialized).

**Ubuntu `.dotnet workload install` fails silently**: The `apt` dotnet package's workload installer is broken on Ubuntu. Install via `dotnet-install.sh` (user-level) instead, or use a container/VM with the SDK pre-baked.

**Scanned PDF OCR returns garbage/empty**: The OCR model set only recognizes Latin script by default. Multilingual content needs `PP-OCRv6` (Tiny/Small/Medium, not Latin-only). Download via `./scripts/download-ocr-model.sh small` and pass the `OcrModelDescriptor` to `RapidOcrService` constructor.

**Layout model inference is slow (>1 sec/page)**: Likely causes: (1) Debug build — always use `-c Release`. (2) ONNX Runtime intra-op threads hitting CPU throttling — validate on a quiet machine. (3) Large pixmap (model input size mismatch) — PP-DocLayout-S expects 1920×1920 max; if you're rasterizing at higher DPI, downscale first.

**Char-box selection highlights misaligned on scanned PDFs**: OCR char boxes are oversized by default (line-level averaging). v0.54.0+ includes pixel-tightening (`CharBoxTightener`), which shrinks boxes to actual ink extent. Verify the OCR model set matches the rasterization DPI (PP-S at 1920 is the pairing).

**Several printed lines read as one rail line on a scanned PDF**: Two separate causes, both fixed but each with a precondition. (1) Oversized OCR char boxes — needs v0.54.0+ (`CharBoxTightener`). (2) Page skew — needs v0.56.0+ *and* `CoreSettings.DeskewOcrLines` on *and* `OcrMode != Off`, since the detector's quads are the only estimator. Run `tools/deskew-probe` on the file: if it reports an angle but `no change`, skew is not your cause; if it reports `0.00` with a wide raw spread, the confidence gate rejected the page. Note deskew never fires on a page with its own text layer.

**PDFium crashes on encrypted PDF**: Needs password supplied before any other operations. Call `IPdfService.ValidateAndGetPassword()` on open attempt (implements the handler contract); `PdfPasswordRequiredException` signals the need.

## Relationship to RailReader2 (the desktop app)

The desktop app's `src/RailReader2/` (Avalonia UI shell) and `src/RailReader2.Cli/` (headless CLI) consume these libraries as NuGet packages with pinned versions, as do `railmark` and `rail-narrator`. A change here reaches them only when they bump, and they must bump **every** `RailReader.*` package together: a fix can sit in a package a host left behind (#248 was `RailReader.Export` 0.101.0 beside Core 0.102.0).

Before a release with a breaking change to a public API in Core, Core.Pdfium, Core.Analysis or Renderer.Skia, build the desktop app against locally packed packages.
