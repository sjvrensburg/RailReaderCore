# Changelog

## 0.109.0 — pictures as annotations (2026-12-29)

- **New: pictures as annotations** — `ImageAnnotation` is a picture placed on the page. `AnnotationImage.Create`
  (Renderer.Skia) makes one from any image format Skia reads (EXIF orientation applied, scaled down to 8 megapixels),
  and `AnnotationInteractionHandler.AddImage` sizes, places and selects it. It can be moved, resized from its corners
  with its proportions kept, copied and pasted, and undone. It is drawn under the other annotations, and the eraser
  leaves it alone.
- In a PDF it is a `/Stamp` whose appearance is the picture (transparency included, upright on a page with
  `/Rotate`), so every viewer shows it. JPEGs are embedded as they are. Stamps other programs made are still neither
  read nor changed.
- `AnnotationGeometry.HitTestResizeHandle` takes any `Annotation`; `IsResizable` and `HasHandle` say which have
  handles.
- A sidecar or JSON export holding a picture can't be read by earlier versions, which don't know the `image` type.

## 0.108.0 — lines with formulas keep all their words, hats and superscripts (2026-12-28)

- **Fix: words beside an inline formula could be in no block (#268)** — for a short line such as "where
  Δ = πᵢⱼ and", the PP-DocLayout models may return a box for the formula only, so rail skipped the words and
  exports dropped them. Such a `BlockRole.InlineMath` block now becomes a `BlockRole.Text` block over the
  whole line, and the line's other formulas are merged into it. Formulas inside a paragraph, or with no words
  beside them, are unchanged.
- **Fix: in tightly set text, accents still went to the line above (#268)** — a hat level with the subscripts
  of that line was taken for one of its marks. An accent right over the letter next to it in the text now goes
  to that letter's line.
- **Fix: superscripts could form a line of their own (#268)** — when they stood clear of the letters, as the
  (t+1) of a μ̂ with a subscript too. They now join the line whose characters they stand beside in the text.
  This also brings back limits under "lim" and "max", parts of fractions, and subscripts in tables.

## 0.107.2 — a subscript's comma stays on its line in tight text too (2026-12-28)

- **Fix: in tightly set text, the comma of a low subscript still joined the line below (#266)** — a tall
  letter of the next line was close enough to take it. A low mark now goes to the line of the character
  next to it in the text, if the two are level. This also puts back decimal points in tight tables, and
  spaces that PDFium gives a thin box.

## 0.107.1 — a subscript's comma stays on its line (2026-12-28)

- **Fix: the comma of a subscript could join the line below (#264; since 0.107.0)** — when a tall letter
  stood under it, as in "θ̂₁,ₙ", the comma went to that letter's line, which then overlapped its own. A low
  mark now stays with a glyph it stands beside. Accents keep going to the letter below them.

## 0.107.0 — accents stay with their letters (2026-12-28)

- **Fix: hats, bars and other accents no longer become lines of their own (#262)** — an accent can stand
  clear of its line, and 0.106.0 left any band holding one alone. Such a mark now goes to the line of the
  letter nearest to it, above the first line of a paragraph too. This also covers accented capitals in
  names ("Štrumbelj") whose font draws the accent separately.

## 0.106.0 — Large subscripts stay on their line (2026-12-28)

- **Fix: paragraphs with large subscripts could still gain a line (#259)** — in tightly set text, the
  subscripts of subscripts, or the limits of an integral, were grouped with the raised glyphs of the
  line below into a band of their own. Each of those glyphs now goes back to the line it belongs to.
  Table rows with subscripts or fractions benefit too.

## 0.105.0 — Lines, highlights and exported text right again with PDFium 162 (2026-12-28)

- **Fix: three things PDFium 162 changed by giving spaces boxes with no height (#259; since 0.103.0)**
  - Subscripts, or just the comma in one, could split off their line of prose as a line of their own. A
    band under 60% of the height of a line it overlaps now joins that line. This also repairs many
    display equations that were split before 0.103.0 (numerators, sum limits), so their line counts drop.
  - A highlight over a line without descenders broke into one rectangle per word. PDFs whose spaces
    PDFium generates itself (most pdfTeX papers) had this before 0.103.0 too.
  - Block text, and so Markdown export, could join the last word of a line to the first of the next
    ("the" + "Bayesian" as "theBayesian").
- **Fix: lines with many dashes or dots** — in contents lists and dashed tables, letters and leaders
  came out as separate lines. The line-split threshold no longer uses the height of a dash.
- Rows holding nothing but spaces are no longer lines.

## 0.104.0 — INT8 layout models work without VNNI; other programs' ink survives a save (2026-12-28)

- **Fix: INT8 layout models are now correct on CPUs without VNNI (#243)** (Intel before Ice Lake, AMD
  before Zen 4). ONNX Runtime's fast 8-bit convolutions overflow there. The analyzers now turn on its
  exact mode (`session.x64quantprecision`) on those CPUs only. On an emulated EPYC Milan, 100
  held-out pages, agreement with FP32 Heron went from 0.588 recall and no formulas to 0.988 recall and
  all 258, the same as with VNNI. PP-DocLayoutV4 INT8 went from 0.956 to 0.987 on 50 pages. The model
  files are unchanged, and so is behaviour on VNNI CPUs.
  - Heron INT8 is the CPU default everywhere again. Without VNNI it runs at about FP32's speed (up to
    ~18% slower on AVX-512 without VNNI) from a file less than half the size. The FP32 file is still
    used when it is the only one installed.
  - `LayoutModelRegistry.IsDegradedOnThisCpu` is obsolete and always false, and `CpuCandidates` ignores
    its `int8Safe` parameter. Markdown export no longer warns about INT8.
  - Update `RailReader.Core` and `RailReader.Core.Analysis` together: the new Core picks INT8 on these
    CPUs, and only the new Analysis runs it correctly.
  - `scripts/download-model.sh` fetches Heron INT8 by default on every CPU.
- **Fix: saving could lose annotations made in other programs (#254)**
  - A dot drawn with a pen tool (ink of one point) was deleted by any save that touched its page, and a
    reply to it lost its link. Dots are now read, drawn and written like other ink.
  - Editing ink of several strokes joined them into one line in the file. The strokes now stay separate.
  - Editing a highlight, underline, squiggle or strikeout that has no `/QuadPoints` deleted it. It is now
    edited in place.
- **Ink keeps its strokes (#255)** — `FreehandAnnotation` held one run of points, so handwriting from
  other programs was drawn with a line from the end of each stroke to the start of the next, and ink
  restored by undo after a save was written back as one stroke. New `StrokeLengths` (optional; null in
  existing sidecars and for ink drawn here, meaning one stroke) and `Strokes()`, used by drawing, hit
  testing, copy and paste, the sidecar and the PDF. `Points` still holds every point, so existing code
  works, but a host that draws or exports `Points` itself should go through `Strokes()`. Hosts may now
  see ink of a single point, and resize handles are gone from ink too thin to scale, where they did
  nothing and got in the way of dragging.
  Known limit: a dot that is recoloured or moved is rewritten without its original appearance stream, and
  Poppler-based viewers don't draw one-point ink without it (MuPDF does). An untouched dot keeps its own.
- **PDFium load failures are logged (#252)** — the text, link, outline, ruling, image, metadata and
  annotation readers returned an empty result, without a word, for a document or page PDFium could not
  load. They now log a warning with the reason, once per document and kind of failure.
- New `tools/int8-check`: boots the analyzers in QEMU on a CPU model without VNNI and checks what they
  find on a known page. CI runs it.

## 0.103.0 — INT8-only installs export with layout again; PDFium 162 (2026-12-28)

- **Fix: an install with only Heron INT8 exported with no layout analysis on a CPU without VNNI**
  (regression in 0.102.0). #243 made those CPUs look for the FP32 file and nothing else, so an
  install that carries just the INT8 file (what railreader2 ships) found no model at all. The INT8
  file is now used when the FP32 one is missing, and export warns that it misses formulas,
  captions, algorithms and titles there. `LayoutModelLocator.FindModelPath()` had the same fault.
  - New `LayoutModelRegistry.CpuCandidates(architecture)`: every file worth loading on this CPU,
    best first. New `LayoutModelLocator.FindCpuModel(architecture)`: the first of those on disk, with
    its descriptor. Hosts should use it instead of probing for one file name. New
    `LayoutModelRegistry.IsDegradedOnThisCpu(descriptor)`, for telling the user.
  - AVX-512 VNNI is now read from CPUID, so Windows and Intel macOS recognise CPUs that have only
    that variant (Zen 4, Ice Lake) and keep the faster INT8 model. 0.102.0 could tell on Linux only.
  - `LayoutModelRegistry.Heron` now carries a SHA-256.

- **PDFium 162.0.8230** (was 147.0.7690, held back by PDFtoImage 5.2; #249). `Renderer.Skia` now
  references the `bblanchon.PDFium.*` packages itself. SkiaSharp stays at 3.119. Compared with 147 on
  177 pages of 60 papers: 138 extract identical text, 37 differ only in whitespace (mostly a space
  kept at a line end, or a thin space inside a formula dropped), 2 differ in characters. Rendering is
  the same apart from anti-aliasing. Two things a host may notice:
  - a glyph with no Unicode mapping can now extract as U+FFFF; Markdown export strips it;
  - annotations PDFium creates are now indirect objects from the start. Core still repairs files
    that older versions saved with direct ones.

- **Export joins a paragraph the layout model cut inside a word (#248)** — PP-DocLayoutV4 can box the
  two lines of a short paragraph separately, and "English-" / "to-German" then came out as two
  paragraphs without the hyphen. A text block that ends in a line-break hyphen is now joined to the
  next text block when the page's text runs straight on, which also covers a word broken across
  columns. (`Englishto-German` in a host on this version means its `RailReader.Export` package is
  older than 0.102.0.)

- `scripts/download-model.sh` verifies every model's SHA-256, never leaves a failed download behind
  under the model's name, takes PP-DocLayoutV3 from our own mirror (same file), and by default fetches
  Heron FP32 on a CPU without VNNI.

Additive API only.

## 0.102.0 — Heron INT8 guard for non-VNNI CPUs, compound hyphens in export (2026-12-10)

- **Export keeps the hyphen of a compound split at a line end (#244)** — "English-" / "to-German"
  came out as "Englishto-German". New public `HyphenJoin.Resolve` (Core) decides what a U+0002
  line-break marker stood for: the hyphen stays when the continuation is itself hyphenated
  ("to-German", "state-of-the-art"), otherwise the word is rejoined ("inter-pretable"). Markdown
  export uses it, and hosts that rejoin text (e.g. quote matching) can call the same rule.

- **Heron INT8 is no longer chosen on CPUs without VNNI (#243)** — on x86-64 without AVX-VNNI /
  AVX-512 VNNI (Intel before Ice Lake, AMD before Zen 4, many CI runners) the INT8 file finds no
  formulas, captions, algorithms or titles. `LayoutModelRegistry.Resolve(Heron, Cpu)`,
  `Default` and `DefaultFor(Cpu)` now return the FP32 `Heron` there (new
  `CpuSupportsInt8Safely`; non-x86 is unaffected). The 512-bit VNNI flag is read from
  `/proc/cpuinfo` on Linux, since .NET has no API for it; other platforms fall back to FP32 on
  such a CPU (slower, never wrong). Consumers must have the FP32 file on disk on those machines.
  A re-exported INT8 that survives non-VNNI CPUs is still to do.

## 0.101.0 — PP-DocLayoutV4 page geometry: upright OCR, straightened crops (2026-12-04)

- **Page geometry from PP-DocLayoutV4** — the model's `warp_params` output (page roll, quadrant
  confidence, shear, keystone) is now read into `PageAnalysis.Geometry` (new `PageGeometry`),
  advertised by `LayoutModelCapabilities.ProvidesPageGeometry`. Measured on synthetic distortions
  (`tools/v4-probe/rectify.py`): quarter turns are exact; 75–85 % of roll and shear is removed;
  keystone is not recovered on digital pages. Three consumers:
  - **Sideways pages** — `BlockPostProcessor` seeds every block's `UprightTurns` from a confident
    quarter turn before `OrientationDetector` runs. A block's own glyphs still decide it, and a
    text layer that reads another way overall vetoes the seed. A sideways scan's blocks are now
    marked to be read turned, with no text layer needed.
  - **Turned scans are OCR'd upright** — with a model that provides geometry, `AnalysisWorker`
    runs a page with no text layer through layout *first*, recognises it turned upright
    (`RasterRotation`) and maps the result back with sideways glyph angles. Layout inference
    still runs once. On the sideways-scan fixture the recovered text now comes out in reading
    order (the heading came last and two lines swapped before) and every glyph reports its angle.
  - **Straightened VLM crops in Markdown export** — `PageRectifier` ports PaddleX's
    `page_rectify.py` (PaddleOCR-VL-1.8): the same homography, gate (`RectificationGate`:
    confidence ≥ 0.9, ≥ 2° residual roll, shear or keystone) and degeneracy floor.
    `MarkdownExportOptions.RectifyPages` (off by default, as upstream) straightens each block's
    crop with it; `BlockCropRenderer` gains `pageRectification` and `quad` parameters (with one,
    `uprightTurns` is relative to the page's turn: `PageCorrection.TurnsAfter`). The live viewer
    is not straightened.
  - New public helpers: `Homography`, `PageRectifier`, `PageCorrection`, `RectificationGate`,
    `RasterRotation`.
- **PP-DocLayoutV4 INT8 v2** — the first published INT8 quantized every `Conv`, not only the
  backbone as documented, including the four of the page-geometry head, and read roll/shear as
  ≈ 0 on pages tilted 2–8°. `PP-DocLayoutV4-int8-v2.onnx` keeps those four in FP32: detections
  and reading order are bit-identical to the first file, geometry matches FP32. It is published
  beside the original (which earlier releases pin by hash and still download) and saved under
  the same local name. `LayoutModelRegistry.PPDocLayoutV4Int8` points at it (SHA-256
  `1fb0d383…`, ~64 MB); the old hash is listed in the new
  `LayoutModelDescriptor.SupersededSha256s` so a host can offer the update, and
  `download-model.sh v4-int8` replaces an old copy (verifying the new one first).
- A block trimmed by `ResolveVerticalOverlaps` now drops its `Quad`, which described the old box.
- `tools/v4-probe`: `rectify.py`, `warp_real.py`; `quant_v4.py` excludes the geometry head
  (`--with-deform` for the old recipe); `hf_publish.py` refuses to overwrite a published file.

Additive API only.

## 0.100.0 — Screenshots stay one figure; nested-block fix (2026-12-03)

- **A line detected twice inside its equation no longer reads twice** — `SuppressNestedBlocks`
  (shared by all four analyzers) dropped a block contained in a larger one only when every edge
  was within 2 pt of the outer box. That fails on wide boxes: PP-DocLayoutV4 (FP32) detected one
  display-math line again inside its enclosing equation block, 2.1 pt past the outer left edge
  across a 225 pt width (98.9 % inside), and rail read the line twice. A block now also counts as
  nested when at least 95 % of its area lies inside a larger block. A `layout-probe` run over
  25 PDFs × 6 pages (V4 and V3) is unchanged (#239).

- **Screenshots stay one figure** — a layout model can read a screenshot of an app (a phone's
  settings screen, a dialog) as a page of its own: each label a text block, the form a table, the
  keyboard another table, and rail mode stopped on every one. PP-DocLayoutV4 does this to phone
  screenshots (a 3-page Apple setup guide: 35 rail blocks with V4, 13 with Heron); V3 and Heron
  occasionally. Post-processing now merges them: when at least two text-carrying blocks lie
  (≥70 %) inside one embedded bitmap with no text-layer characters under them, those blocks become
  one `Figure` block covering the bitmap, in the place of the first (`ScreenshotCollapse`, run
  first in `BlockPostProcessor.PostProcess`). Left alone:
  - a bitmap holding one block, or one table plus one title/footer line: a table pasted in as a
    picture, which rail steps through by row;
  - a bitmap holding a code block: a terminal or editor screenshot, whose lines rail reads (every
    model classes terminal output as code);
  - blocks with real characters under the part inside the bitmap, and a bitmap with more than 20
    characters drawn over it;
  - bitmaps under 2 % or over 85 % of the page, and pages with no text layer (scans).

  Checked on 442 image pages of seven Manning books and 83 of a mixed folder, with all three
  models. What still merges is app and dashboard screenshots, diagram and panel labels drawn
  into raster figures, and bitmap letterhead footers. The exemptions were added after the first
  version of the rule swallowed terminal screenshots and raster tables.
  - New optional backend capability `IPdfRasterImageService` (bitmap bounds in the view-rotated
    display frame), implemented by both text services (PDFium walks image objects through form
    XObjects with matrices composed; PdfPig uses `page.GetImages()`) and forwarded by
    `GatedPdfPigTextService`. Discovered by casting the text service, like `IPdfRulingService`.
  - Additive parameters: `BlockPostProcessor.PostProcess(…, rasterImages, figureClassId)`,
    `AnalysisRequest.RasterImages`, `LayoutAnalysisPipeline.RunWithPixmap(…, rasterImages)`, and
    `BlockPostProcessor.FigureClassId(capabilities)`. `DocumentModel` (all three submission
    paths), `LayoutAnalysisPipeline.Run` and Markdown export pass the rects; a caller of
    `RunWithPixmap` that passes none sees no change.

## 0.99.0 — Markdown export chooses its layout model (2026-12-03)

- **Markdown export picks its layout model** — `MarkdownExportOptions.LayoutArchitecture`
  (`LayoutModelArchitecture?`, additive). Null, the default, picks the first model on disk in the
  order PP-DocLayoutV4 → PP-DocLayoutV3 → Docling Heron → PP-DocLayout-S. A named
  architecture is tried first, and if its model is missing the export warns and goes on in that
  order. `MarkdownExportService` logs the model it chose.
  - **Behaviour change for callers that set nothing:** export used to look for V3 only. It now
    uses V4 when V4 is installed, and still V3 when only V3 is.
  - **Fix:** an install with only Heron (what railreader2's packages ship) used to export with no
    layout analysis at all. It now exports with Heron.
  - A model whose only file on disk is its GPU file (V4's or Heron's FP32) runs that file on the
    CPU.
  - A model file that fails to load (corrupt, truncated, incompatible) is skipped with a warning
    and the next model tried, so one bad V4 file cannot break an export that V3 or Heron can run.
    An out-of-range `LayoutArchitecture` value is ignored with a warning.
  - With `Accelerator = Gpu`, each model's GPU file is tried before its CPU file, and the hook is
    only installed once that file is found. The model order still outranks the accelerator: a GPU
    request whose first installed model has no usable GPU file runs that model on the CPU, with
    one warning saying why, rather than moving on to a later model that could use the GPU.

## 0.98.0 — PP-DocLayoutV4 layout analysis (2026-12-03)

- **PP-DocLayoutV4 layout analysis** — PaddleOCR-VL-1.8's layout model, as a fourth built-in
  architecture. Opt-in: `LayoutModelRegistry.Default` is still Heron INT8. Additive only:
  - `LayoutModelArchitecture.PPDocLayoutV4` (appended), `PPDocLayoutV4LayoutAnalyzer`,
    `PPDocLayoutV4Roles` (PP-DocLayoutV3's 25-class table, unchanged ids), and arms in
    `LayoutAnalyzerFactory`, `WebGpuAccelerator` and `LayoutModelRegistry.Resolve`.
  - Two registry entries: `PPDocLayoutV4Int8` (`ppdoclayoutv4-int8`, 62 MB, the CPU choice) and
    `PPDocLayoutV4` (`ppdoclayoutv4`, FP32, 136 MB, the GPU choice — no FP16 export, for the
    TopK reason the V3/Heron FP16 descriptors document). Both are our own exports of
    `PaddlePaddle/PP-DocLayoutV4_safetensors`, published as `stefanj0/PP-DocLayoutV4-ONNX` and
    `stefanj0/PP-DocLayoutV4-int8-onnx` with SHA-256s; `download-model.sh v4-int8|v4` fetches
    and verifies them.
  - Reading order comes from the model (`ProvidesReadingOrder = true`, so `AnalysisWorker` picks
    `ModelOrderResolver`), decoded outside the graph by a port of upstream's decoder.
  - `LayoutBlock.Quad` comes from the model's regressed corners — no mask fitting.
  - Hosts rasterise at 800 px longest edge as for V3; the analyzer stretches the page to 800×800
    itself (V4 must not be letterboxed).
  - Measured on academic PDFs (`tools/v4-probe/`, `docs/pp-doclayoutv4-plan.md` §12): FP32
    V4 takes 0.80× V3's CPU time and INT8 0.44× (Heron INT8: 0.35×); on the GPU, FP32 is
    ~4.9× faster than on the CPU with identical blocks. V4 finds 98 % of V3's blocks, and its
    own reading order puts a block after the one below it a third as often as V3's does. The
    C# analyzer reproduces upstream's pipeline exactly on 88 pages, and our export matches
    Paddle's own model (identical blocks and order on 30 pages).
- `tools/layout-probe`, `rail-frame-probe` and `gpu-pipeline-probe` accept `v4`;
  `layout-probe` can dump rasters and blocks (`LAYOUTPROBE_DUMP`). `order-eval` can detect
  with V4 (`ORDEREVAL_ARCH=v4`) and score model orders without a reference
  (`model_order.py`); `PerfHarness --analyzer multiduel` times any set of analyzers paired.

## 0.97.0 — Markdown export reports failed VLM calls (2026-11-30)

- **Markdown export no longer drops failed VLM calls silently** (#234). A bad or missing API key,
  an unknown model or an exhausted retry used to leave every block on its text-layer fallback
  with nothing logged and nothing for the host to check. Now:
  - each failed block is logged through the service's `ILogger` at Warn (page, block index, role
    and error), with a summary Warn at the end of the export;
  - `ExportProgress` gains `VlmBlocksAttempted`, `VlmBlocksFailed`, `VlmBlocksSkipped`,
    `VlmFatalError` and `HasVlmFailures` (running totals; the final "Complete" report carries the
    export's totals), so a host can warn or exit non-zero;
  - `VlmService.VlmResult` gains `Fatal`, set by both clients for failures every later request
    would repeat (missing configuration, 401, 403, 404, a malformed endpoint URL). After the first
    one the export logs an Error and sends no more blocks; the rest fall back to text and are
    counted as skipped.
  - `VlmService.VlmResult` also gains `Unreachable`: no HTTP response came back (a connection
    failure or timeout, after the client's own retries). One is not fatal, but the export stops
    after three in a row, so a downed server or mistyped host no longer costs a request and a
    warning per block. The OpenAI-compatible client now recognises a connection failure at all:
    the SDK wraps it in an `AggregateException`, which used to be reported as a generic
    `VLM error: Retry failed after 4 tries…` and is now `Cannot reach VLM endpoint: …`.

  All additions are `init` properties, so existing callers are unaffected. A block-crop render
  failure is now logged at Warn (was Debug) and counted as failed.

## 0.96.0 — Claude VLM client works under NativeAOT (2026-11-30)

- **`RailReader.Core.Vlm.Anthropic` now works under NativeAOT** (#232). It dropped the official
  `Anthropic` .NET SDK, whose request/response models use reflection-based `System.Text.Json` and
  failed every request in an AOT host (the railreader2 CLI) despite the package's
  `IsAotCompatible`. `AnthropicVlmClient` now posts to `/v1/messages` itself over a shared
  `HttpClient` with a source-generated `JsonSerializerContext`; the requests it sends are
  unchanged (image + prompt, `output_config.format` json_schema, `fallbacks: "default"` with the
  `server-side-fallback-2026-07-01` beta on Anthropic's own API). It keeps the SDK's transport
  behaviour: two retries on 408/409/429/5xx, on a timed-out attempt (10 minutes each) and on a
  transient connection failure, including one that drops mid-reply (not a DNS or TLS failure),
  honouring `retry-after-ms` / `retry-after` / `x-should-retry`; it sends a `User-Agent`. Credentials and base URL with
  a blank config are read from `ANTHROPIC_API_KEY` (`x-api-key`), then `ANTHROPIC_AUTH_TOKEN`
  (bearer), and `ANTHROPIC_BASE_URL`. **Behaviour change:** profiles from `ant auth login` are no
  longer picked up; set a key or one of those variables instead. A generic API error now reads
  `API error (<status>): <message>`. The package has no NuGet dependencies beyond Core. A new
  `tools/vlm-aot-probe` publishes a NativeAOT console app against the package (warnings as
  errors) and runs it against `stub_server.py`; CI runs it on Linux.

## 0.95.0 — mathabx maths in the text layer (2026-11-30)

- **mathabx maths now extracts as its symbols** (#230). The mathabx fonts (`TeX-matha`,
  `TeX-mathb`, `TeX-mathx`) are Type 1 with a built-in encoding that names every slot after the
  T1 character at that position, and are embedded without a ToUnicode map (arXiv's pipeline does
  this). So `J = ⌈log2 min(N1, N2) − 3⌉` used to extract as `J “ rlog2 minpN1, N2q ´ 3s`. Both
  text backends (PDFium and PdfPig) now map each glyph of those fonts to the symbol mathabx draws
  there, including the larger size variants, so the page text, search, copy, Markdown export and
  VLM grounding all see the maths. The map is one character for one, so text offsets and
  `CharBox`es are unchanged. A glyph PDFium spells out as several letters (the T1 ligature slots,
  which hold ≉, ≄, ≇, ≭, ∤, ≖, ≜ and ≙) becomes its symbol followed by U+200B. A symbol with no
  single Unicode character becomes U+FFFD, and so does a negation Unicode only spells with a
  combining U+0338, such as ⊣̸. A mathabx font whose text layer already maps codes to the symbols
  they draw (a real ToUnicode) is left alone (#231). Whether a font has a `/ToUnicode` at all
  can't decide this: pdfTeX's `\pdfgentounicode` writes one from the same T1 glyph names, and
  arXiv papers carry both kinds. Each backend asks the font instead. PdfPig reads its code-to-Unicode
  mapping (`IFont.TryGetUnicode`). PDFium, which exposes neither, compares the glyph
  `FPDFFont_GetGlyphPath` finds for a character the font drew with the glyph found for that
  slot's placeholder: they match if the ToUnicode maps the slot to that character. (It compares
  outlines, so two identically drawn slots would also match and leave the font unrepaired.)
  Both checks recognise a ToUnicode only when it maps a slot to the symbol the table chose. So a
  font is also left alone if any of its glyphs on the page is not a placeholder, which catches a
  real ToUnicode that writes other values (U+2223 for `|`, a U+0338 negation, private use). PDFium
  judges a font from the characters it drew on the page and can't probe slot 0, so on a page
  where a correctly mapped font draws only `+`, the two backends can still disagree. The table is generated by
  `scripts/gen-mathabx-table.py`, from `mathabx.dcl`, the fonts' TFMs and the placeholders each
  backend was measured to return for every glyph of `tests/fixtures/mathabx/mathabx-codes.pdf`.

## 0.94.0 — Claude as a VLM provider; region-rendered block crops (2026-11-19)

- **New package `RailReader.Core.Vlm.Anthropic`**: `AnthropicVlmClient` implements `IVlmService`
  for Claude over the official Anthropic .NET SDK (Messages API; structured output via
  `output_config.format`). Choose it with the new **`VlmProvider`** enum (`OpenAICompatible`, the
  default, | `Anthropic`), carried by `VlmEndpointConfig.Provider` (init property; the positional
  constructor is unchanged), `CoreSettings.VlmProvider` and `AppConfig.VlmProvider`
  (`"vlm_provider": "anthropic"`). Existing configs keep the OpenAI-compatible client, and an
  unknown `vlm_provider` value reads as `OpenAICompatible` instead of failing the config load. For
  Anthropic the endpoint is an optional base URL (blank = `https://api.anthropic.com`) and a blank
  key leaves credential lookup to the SDK (`ANTHROPIC_API_KEY`, …). New
  `VlmEndpointConfig.IsConfigured` (a model, plus an endpoint unless the provider has a default)
  replaces `MarkdownExportService`'s endpoint-non-empty check, and Export picks the client by
  provider. For models that support it (Opus 5.5/5, Sonnet 5.5, Fable/Mythos 5.x), and only against
  Anthropic's own API, a declined block is re-served server-side by a fallback model
  (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`).
- **VLM block crops are rendered as page regions** (#228). `BlockCropRenderer.RenderBlockAsPng` /
  `RenderBlocksAsPng` render each crop with `RenderRegionPixmap` instead of rasterising the whole
  page at 300 DPI (~2550 × 3300 px) to cut out a few hundred pixels. `RenderBlocksAsPng` renders the
  page once instead when the padded crops cover more than half of it, or when the backend has no
  `IPdfRegionRenderService`. A block that fails to render is `null` without costing the page's other
  crops. New **`RenderBlockAsBitmap`** returns the crop undecoded for hosts that only display it.
  Crop edges can move by a pixel (the region snaps outward), and at DPIs where PDFtoImage truncates
  the page size (300 DPI on Letter: 3299 px, not 3300) the old crop sat a fraction of a pixel off;
  the region is the one at the exact scale.
- **Breaking (binary):** `RenderBlockAsPng` and `RenderBlocksAsPng` take a new optional trailing
  `viewRotation`. Callers compile unchanged but must be rebuilt. A rotated view's block boxes are in
  the rotated frame, so crops of a rotated document were of the wrong region; pass the view's
  rotation. Boxes are now measured against the backend's `GetPageSize(page, viewRotation)`, so the
  `pageWidth`/`pageHeight` parameters are unused (kept for compatibility).
- `PdfRegionRendering`'s render-and-crop fallback is split into internal `RenderPageForCropping` /
  `CropPagePixmap`, shared with the multi-block path.

## 0.93.0 — XYCut++ reading-order fixes; page-region rendering (2026-11-19)

- **Render a page region at a chosen scale** (#222). New optional capability
  `IPdfRegionRenderService.RenderRegionPixmap(page, regionInPagePoints, scale, viewRotation, ct)`
  rasterises only the rectangle (displayed page points, the space of `GetPageSize` and layout block
  boxes; clamped to the page; snapped outward to whole pixels) as packed RGB, like
  `RenderPagePixmap`. `SkiaPdfService` implements it with one PDFium render into a region-sized
  bitmap; its pixels match a crop of a whole-page render at the same scale. Most callers want the
  extension `PdfRegionRendering.RenderRegionPixmap(this IPdfService …)`, which uses the capability
  when the backend has it and falls back to render-and-crop otherwise (the PdfPig backend, a
  decorator that doesn't forward it). For an 80 × 20 pt equation at 11.7 px/pt (an 8192 px page)
  the region is 935 × 235 px — 0.66 MB instead of a 131 MB page raster, about 65× faster, and the
  PDFium gate is held for that long only.
- **`XYCutPlusPlusResolver` no longer orders a block after the block directly below it** (#223).
  Four independent causes, each reproduced from a reporter's Heron boxes:
  - Heading attachment moved a heading down past a block below it in its own column (a section
    heading past its subsection heading, a centred name past the wider affiliation line under it,
    a heading past a duplicate text box). A heading is now never carried across an x-overlapping
    block lying on the other side of it on the page.
  - Two blocks sharing an edge or overlapping by ~1 pt counted as a *clipping* overlap, so whole
    paragraphs were lifted out of the cut and re-inserted next to the wrong neighbour. Overlap must
    now exceed `SpannerOverlapTolerancePoints` (2 pt, new public constant) on both axes.
  - Re-inserted (masked) blocks are kept after every block above them in their column and before
    every block below; a block above (below) everything reads first (last), and blocks above
    everything keep their left-to-right order (a running-header pair).
  - A divider crossing a column split — a full-width title under a logo, spanning a side column
    and the main column, or a caption shared by side-by-side tables at a region's top or bottom —
    is now cut at horizontally instead of being assigned to one column by its centre.
    The bands above and below such a divider look for their own columns first and fall back to
    the enclosing region's split only when they find none — so a column merged into one
    super-block can't collapse its band into a single left-to-right row.

  Measured two ways against 0.92.0:
  - **Heron INT8 on CPU, with the text layer, through `AssignOrder` + `PostProcess`** (the
    reporter's pipeline) over 18 econometrics/forecasting papers, 359 pages: blocks ordered after
    the block below them fall 7 → 1 of 494 headings and 50 → 2 of 3,816 other blocks.
  - **PP-DocLayoutV3 boxes re-ordered without the text layer** (`tools/order-eval` reorder mode)
    over 487 pages, V3's own order as reference: mean body Kendall-τ 0.043 → 0.023, body
    exact-match pages 273 → 329, after-below 8 → 5 of 808 headings and 229 → 26 of 4,701 others.
    Six pages move away from V3's order — figure grids, a masthead now read row by row, furniture;
    the largest (+0.075, a grid of small charts) came from centroid-anchored re-insertion and is
    fixed by #225 below.
- **Re-inserted blocks follow their own column, and equation numbers their equation** (#225).
  Masked blocks were anchored next to the nearest block by centroid, inside the column clamp above.
  Two cases now anchor by structure instead:
  - When the neighbour above a re-inserted block spans other columns (more than
    `SpanningNeighbourWidthRatio` — 1.5, new public constant — times as wide as the block and its
    neighbour below) and another column's content sits beside the block, it reads just before its
    neighbour below: a right-column chart grid under a full-width caption no longer reads before
    the whole left column.
  - A masked `Decoration` (an equation number) reads right after the nearest block that overlaps
    it vertically and starts to its left — its equation, even when the page number above it, or
    the other column's equation, is nearer by centroid.

  With #223, on the same 487 reordered V3 pages against 0.92.0: body τ 0.043 → 0.021, body
  exact-match pages 273 → 361, after-below 8 → 5 headings and 229 → 25 others; five pages move away
  from V3's order, the largest +0.039 (a masthead read row by row). Against #223 alone, #225 improves
  54 pages and worsens 2, both chart grids with "(a)"-style panel labels whose order is ambiguous.
- **`tools/order-eval` reorder mode.** `reorder <dump.json> <out.json>` re-runs the resolver on a
  detect run's dumped boxes (seconds, no model or PDFs), and `compare.py` A/Bs two dumps by body-τ,
  exact matches and the reference-free after-below count, listing regressed pages first. Detect
  dumps now record page size. See `tools/order-eval/README.md`.

## 0.92.0 — Colour-category names in Markdown export; safer annotation text (2026-11-18)

- **Markdown export labels annotations with colour-category names** (#219). New optional
  `MarkdownExportOptions.ColourCategories` (hex colour → name, e.g. `#FFFF00` → "Definition") is
  host-supplied and read-only: Core never owns or persists the names. A named markup with recovered
  text renders `> **Definition:** covered text` and `<!-- highlight: #FFFF00 (Definition) -->`;
  without recovered text, `> [highlight: Definition (#FFFF00)]`; notes, FreeText, carets and
  commented drawings render `> **Note (Definition):** body`. Names are escaped so they can't open
  Markdown emphasis/links or close the HTML comment. With no map, or for a colour with no name,
  the output is byte-identical to before. New public `ColourKey.Normalise` (Core) is the matching
  rule (trim, upper-case, add `#`, expand `#RGB`, drop the alpha of `#AARRGGBB`; unparseable →
  null), so hosts can key their names the same way. `PageMarkdownBuilder.PageAnnotations` gains a
  matching `ColourCategories` init property.
- **Annotation text can no longer break the Markdown export's structure.** A multi-line comment
  (or covered text spanning lines) now continues its blockquote on every line; before, a blank
  line ended the quote and the rest of the note leaked into the page body, where `#`/`-` made
  headings or lists. A `<` that could open raw HTML in annotation text is escaped (an unclosed
  `<!--` in a comment hid the rest of the document); `x < y` is kept as is, and emphasis
  characters are left alone, as in the page body. An annotation colour that isn't valid hex
  (hand-edited or crafted sidecar) is sanitised so it can't close the `<!-- … -->` comment;
  valid colours are written exactly as before. A comment of only invisible characters no
  longer emits an empty `**Note:**` line.

## 0.91.0 — ONNX Runtime 1.32 with WebGPU plugin 0.6 (2026-11-18)

- ONNX Runtime 1.32: `RailReader.Core.Analysis` and `RailReader.Core.Ocr.RapidOcr` move from
  `Microsoft.ML.OnnxRuntime` 1.31.* to 1.32.* (resolves 1.32.0), and `RailReader.Core.Analysis.WebGpu` moves from
  `Microsoft.ML.OnnxRuntime.EP.WebGpu` 0.5.* to 0.6.*, the plugin ORT 1.32 is matched with (core and plugin must
  share contributed-operator schemas). On the FP32 GPU path, PP-DocLayoutV3 and Docling Heron blocks and OCR text
  matched CPU exactly on every CPU/GPU placement (12 pages, 6 documents), and 30 s of concurrent layout + OCR on
  one GPU raised no exception and no crash.
- Other dependencies: `OpenAI` 2.14.0 → 2.15.0 (`RailReader.Core.Vlm.OpenAI`); the `PdfPig.Rendering.Skia` floor
  0.1.16.7 → 0.1.16.8 (`RailReader.Renderer.PdfPigSkia`; still SkiaSharp 3.119). Not updated: PDFtoImage 5.3+ and
  SkiaSharp 4 (PDFtoImage 5.3+ requires SkiaSharp 4, which PdfPig.Rendering.Skia and RapidOcrNet don't support yet).
- GPU placement re-measured (`WebGpuAccelerator` docs). On an RTX A2000, run alone, layout is 4–8× faster on the GPU
  and OCR is faster there for every tier but PP-OCRv6 Tiny (Medium ~20×). With GPU layout running beside it, the
  light tiers lose that lead: v5-latin and Tiny are as fast or faster on CPU, PP-OCRv6 Small is now 1.1–1.55×
  faster on the GPU (it measured slower on 1.31 + 0.5), and Medium stays far ahead on the GPU. Recommended
  placement: layout on the GPU; v5-latin and Tiny OCR on CPU; Small and Medium OCR on the GPU.

## 0.90.0 — One block per region; date unsigned annotations (2026-11-17)

- **Markdown export no longer writes a region twice** (#214). Layout boxes can overlap heavily
  without either containing the other (a list box plus a box around its last item, a reference
  list plus one of its entries), which gets past NMS, nested-block suppression and
  `ResolveVerticalOverlaps` (it leaves a block alone when trimming would leave under 5pt). The
  export pulled each block's text separately, so the shared characters came out in both. It now
  gives each character to the first block in reading order whose box holds it. A later block
  keeps only text no earlier block covers, and is dropped when nothing is left. No text is lost.
  `HeadingLevelResolver.Resolve` uses the same extraction.
- **`PageText.ExtractBlockTexts(blocks)`** (new): every block's text in one pass, each
  character given to at most one block. Use it wherever block texts are joined into one
  document. An optional `claimsText` predicate lets blocks whose text the caller drops (the
  export passes figures, charts, running headers/footers, page numbers, decorations) read
  without claiming, so a figure box read first cannot swallow the caption it overlaps.
  `ExtractBlockText` per block is unchanged.
- **Analysis drops duplicate prose blocks** (#216). The same overlapping-box geometry behind #214
  also reached every consumer of `PageAnalysis.Blocks`: rail stepped the shared lines twice, and
  per-block text extraction (bibliography parsing, accessibility outlines, VLM) saw them twice.
  `BlockPostProcessor.PostProcess` now removes a prose block (Text, Reference, Footnote, Aside,
  InlineMath) when ≥90% of its characters also lie in another prose block that holds more. The
  bigger block wins whatever the reading order. If some of the dropped block's characters are in no
  other block, the survivor grows to cover it (losing its `Quad`), unless that would take in a
  third block's text, in which case both are kept. Headings, captions, equations, algorithms,
  tables and figures are never dropped. It needs a text layer, so a scanned page with OCR off is
  unchanged. Survivors are renumbered, so `blocks[i].Order == i` still holds; a host that stored a
  block index on an affected page should re-resolve it (railreader2's portal anchors already fall
  back by role and position). On the 150-page V3 probe corpus it fired once: an `InlineMath` box
  straddling two paragraphs whose text the lower one already held.
- **Unsigned annotations get a creation time** (#213). `AnnotationInteractionHandler` stamped
  `CreatedUtc` only when `Author` was set, so a new note by a reader with no name configured
  had no date until it was read back from the PDF. Every annotation the handler creates (all
  tools, paste, replies) now gets `CreatedUtc`; `Author` is still set only when a name is
  configured. The PDF writer already wrote `/CreationDate` as the save time when `CreatedUtc`
  was null, so saved files only change in carrying the true creation time.

## 0.89.0 — Progressive search: replace the match list without moving the view (2026-11-16)

- **`SearchService.UpdateMatches(doc, allMatches)`** (#211) installs a complete, page-ordered
  match list without navigating, so a host can finalise with the hit page's matches first
  (instant highlight and jump), search the rest of the document, then install the full list
  without pulling a reader who has moved on back to the hit. The active match stays the same
  match (same page and `CharStart`) when it is in the new list, otherwise the first match on or
  after its page, wrapping to the first; with no previous active match for the document it is
  seeded as `FinalizeSearch` seeds it, still without navigating. A confined (portal) view keeps
  its reachable-match rule. Rebuilds the per-page index and `CurrentPageSearchMatches`.
  `FinalizeSearch` is unchanged; both now share the code that installs the list.

## 0.88.0 — Tell the reader's saved notes from a reviewer's (2026-11-16)

- **`Annotation.WrittenByRailReader`** (#208): annotations RailReader Core creates in a PDF now
  carry a private `/RailReader` key in their annotation dictionary (other viewers ignore it), and
  read back with `WrittenByRailReader = true`. A host can tell the reader's own saved notes
  (`Source.InPdf` once saved) from a reviewer's when no author name is set to compare. The writer
  also sets the flag on the model when it writes a marked annotation.
- **Who gets the mark:** every annotation Core creates in the PDF (new, pasted, merged,
  migrated from the sidecar, and replies), and an annotation that already had it when an edit
  recreates it. A reviewer's annotation is never marked, whether the reader edits it in place
  or an edit recreates it. A key rather than an `/NM` prefix, because Core also mints `/NM` for
  other people's annotations that lack one so a reply can link to them.
- **It identifies the app, not the person:** two RailReader users exchanging a PDF see each
  other's notes as marked. With an author name set, comparing `Author` stays authoritative; use
  the mark only when there is none.
- Annotations written before 0.88.0 stay unmarked (unknown origin): nothing identifies them as
  RailReader's, so they can't be marked on a later edit either.
- The mark survives a qpdf rewrite, `mutool clean -gg`, a PyMuPDF edit-and-save with
  `garbage=4`, and the caret post-pass. It is not stored in the JSON sidecar.

## 0.87.1 — Layout and OCR both on WebGPU: validated and documented (2026-11-16)

- **Running the layout analyzer and OCR both on WebGPU is now a supported configuration**
  (#193). No Core code change was needed: `AnalysisWorker` already runs the two stages on
  concurrent threads with host-supplied factories. What was missing was validation, now done
  with the new `tools/gpu-pipeline-probe` on an NVIDIA RTX A2000 and an Intel Iris Xe (ORT
  1.31.1 + WebGPU plugin 0.5.0, Linux/Vulkan): with both engines on the GPU and running at once,
  layout blocks and OCR text matched CPU exactly on every page (PP-DocLayoutV3 and Heron; OCR
  v5-latin, PP-OCRv6 Small and Medium); sustained concurrent load raised no exception or crash;
  and building both engines at once in a fresh process succeeded every time (25 processes).
  Hosts can drop a "only one of the two on GPU" rule.
- **Both stages share the process's one GPU** (#182); use the no-argument `TryEnable` /
  `TryBuildSessionHook` for both, or the same index.
- **Only the heaviest OCR tier gains from the GPU.** v5-latin and PP-OCRv6 Small were slower on
  the GPU than on CPU (about 8 s against 5 s, and 11 s against 8 s, per 1920-px page), while
  PP-OCRv6 Medium was about 13× faster on the NVIDIA card and 10× on the iGPU. Layout gains 5–12×
  on the discrete card and little on the iGPU.
- **An OCR factory needs its own CPU fallback**: the worker treats a factory that throws as "no
  OCR", not "retry on CPU". `WebGpuAccelerator`'s doc shows the pattern.

## 0.87.0 — APIs for library search (2026-11-16)

Four additions requested by railreader2's library search; nothing existing changes behaviour.

- **`DocumentIdentity.KnownDocuments()`** (#202) lists every path in the identity map with the
  id it last resolved to, as a sorted `KnownDocument(Path, Id)` snapshot. Read-only (it never
  writes the map) and safe from any thread, so a host no longer parses `document_ids.json`
  itself. A long-lived read-only host should call `Refresh()` first; a listed path may no longer
  exist.
- **`IPdfMetadataService`** (#203), a new optional capability discovered by casting the text
  service (like `IPdfRulingService`): `GetMetadata(pdfBytes, password)` returns a `PdfMetadata`
  record (Title, Author, Subject, Keywords, Creator, Producer; null when absent or blank,
  `PdfMetadata.Empty` when the document can't be opened). The PDFium `PdfTextService` implements
  it via `FPDF_GetMetaText` under `PdfiumGate.Lock`. It reuses the document cached for text
  extraction when given those same bytes, and otherwise opens and closes its own copy, so reading
  other files' metadata doesn't evict the open document. Info dictionary only: PDFium doesn't parse XMP. The PdfPig backend doesn't
  implement it yet.
- **`AnnotationFileManager.Saved`** (#204) is raised after each successful write of a
  document's annotations (debounced auto-save, last `Release`, `FlushAll`, `Dispose`) with the
  path, the saved model and whether an emptied document's stored annotations were deleted. Not
  raised for a clean flush or a failed save. Synchronous on the saving thread (for auto-save,
  wherever the marshaller runs posted work: the UI thread, or a timer thread under
  `SynchronousThreadMarshaller`); flushes of one document are serialised, so a racing
  `Release`/`FlushAll` can't write it, or raise the event, twice. The model is the live shared one, so copy inside the handler. A throwing handler is
  logged and doesn't stop other documents flushing. Reach it via
  `DocumentController.AnnotationManager`.
- **`SearchService.FinalizeSearch(doc, matches, startPage)`** and
  **`ExecuteSearch(query, caseSensitive, useRegex, startPage)`** (#205) activate the first match
  on or after `startPage`, wrapping to the first, instead of the one after the focused view's
  current page. A host that opens a document at a result page and searches before the view has
  moved goes straight to that page's match. The existing overloads are unchanged.

## 0.86.0 — WebGPU runs on the GPU you pick (2026-11-16)

- **`WebGpuAccelerator`'s `deviceIndex` now selects the GPU** (#182). Before, the plugin ignored
  the device it was handed and Dawn chose: on a hybrid laptop every session ran on the discrete
  card, whichever index was passed. The index is now translated into the plugin's `adapterIndex`
  provider option (WebGPU EP 0.5.0+). Dawn ranks adapters discrete first, then integrated, while
  `AvailableDevices` keeps ORT's (OS) order, so the translation reorders by ORT's `Discrete`
  hardware metadata. Measured on an Intel Iris Xe + NVIDIA RTX A2000 laptop from each process's
  own counters: index 0 (Intel) now runs on the iGPU, index 1 on the NVIDIA card.
- **Explicit selection is verified on Linux/Vulkan only.** The translation relies on ORT's
  `Discrete` metadata. Where ORT doesn't report it (unconfirmed for Windows/D3D12 and
  macOS/Metal), the index passes through in ORT's order, so on a hybrid machine an explicit index
  may land on the other GPU; it still runs on a GPU. The Windows plugin binaries do support
  `adapterIndex` (a native-Dawn build).
- **The no-argument forms are unchanged in behaviour.** `TryEnable(architecture)` and
  `TryBuildSessionHook()` are now separate overloads that let Dawn choose (its high-performance
  pick), as before. They send no `adapterIndex`: the provider options are the ones every earlier
  release sent in effect (see `enableInt64` below), so they run where they always ran on every
  platform. A caller compiled against an older version that relied on the default
  `deviceIndex = 0` should recompile: the compiled call passes an explicit 0, which now means
  `AvailableDevices[0]` (an integrated GPU on a typical hybrid laptop).
- **`DeviceDescription` names the device inference actually runs on**, rather than
  `AvailableDevices[0]`: the active device once bound, otherwise Dawn's automatic pick. On the
  test laptop it used to say Intel while inference ran on the NVIDIA card. Where ORT reports no
  `Discrete` metadata it is a prediction that falls back to the old answer.
- **One GPU per process.** The plugin's default context binds one adapter for the life of the
  process; a second adapter needs native WebGPU handles that .NET can't supply. New
  `WebGpuAccelerator.ActiveDeviceIndex` reports the bound device. After binding, an explicit
  request for a different device returns `false`/`null` (an analyzer hook installed earlier stays;
  `Disable` forces CPU) instead of
  throwing at session construction; automatic requests join the bound device, and once an automatic
  request has bound it, an explicit request for the same device joins too. A settings UI that
  offers a GPU choice should say it applies after a restart. The layout analyzer and OCR cannot
  use two different GPUs in one process.
- **`enableInt64` is no longer passed.** `AppendExecutionProvider` prefixes every option key with
  `ep.webgpuexecutionprovider.` itself, so the already-prefixed key the 0.60.1 fix added arrived
  doubled and the plugin never saw it. Passed correctly on EP 0.5.0 it aborts the process when
  Heron runs (`OrtDevice: Invalid memory type: -1`). Heron and PP-DocLayoutV3 on WebGPU without it
  match CPU exactly at the production threshold (12 pages from 8 documents, recall and precision
  1.000), on the Intel iGPU, which no earlier validation had actually used.
- Earlier GPU results labelled as Intel iGPU runs (the WebGPU spike timings, the 0.60.x FP16/FP32
  corpus checks, the #121 OCR spot-check) ran on the NVIDIA card. `WebGpuAccelerator`'s doc
  comments now say so.
- `tools/gpu-threshold-probe` and `tools/ocr-cost-probe` default to the automatic device; pass
  `--device=N` / `OCRCOST_GPU_DEVICE=N` to pick one.

## 0.85.0 — Over-scroll margin and a configurable rail reading line (2026-11-11)

- **A pan can now move the page's top or bottom edge inward from the window edge, up to a limit**
  (#199). New setting `CoreSettings.VerticalOverscrollFraction` (persisted as
  `vertical_overscroll_fraction`), a fraction of the window height. Let `m` be that fraction times
  the window height. On a page taller than the window, `OffsetY` is now clamped to
  `[windowHeight − pageHeight − m, m]` instead of `[windowHeight − pageHeight, 0]`. A page no taller
  than the window (fit-page) is still centred, so fit-page arrow-key paging is unchanged. In continuous
  mode the margin applies only at the document's start and end. The fraction is capped at 0.5, so a
  page taller than the window always fills at least half of it. The margin is vertical only, and confined (portal) views ignore
  it. This lets a reader drag the page out from under a host overlay, and, in rail mode near a page's
  bottom, drag the line above the middle: `HandlePan` records the bias after the wider clamp. A page
  start (`GoToPage`, the page-edge-hold turn) still lands flush rather than inheriting a pan into the
  margin. On a tall page the page-edge hold now starts at the extended edge.
  **Defaults:** `CoreSettings` defaults to 0, which is exactly the old clamp. `AppConfig` defaults to
  1/3, so desktop hosts get the margin unless `config.json` sets it. Changing the setting re-clamps
  every browse-mode view.
- **The rail's reading line is configurable** (#200). New setting `CoreSettings.RailReadingLineFraction`
  (persisted as `rail_reading_line_fraction`) is the line's height as a fraction of the window from the
  top, clamped to 0.2–0.8. The default 0.5 is the old centre. Every rail framing now measures from this
  line instead of the window centre: snaps, line steps, jumps, zoom and position-preserving snaps,
  history restore, and the block chosen when rail mode switches on during a zoom-in. `VerticalBias`
  (a manual drag) is now relative to it, so its existing resets on a new page put the line back at the
  reader's chosen height. Changing the setting re-snaps every active rail.
  New public `RailNav.ReadingLineScreenY(windowHeight)`.
- `Viewport.ClampCamera` keeps its signature; an internal `overscroll: false` overload is the strict
  clamp. Additive.

## 0.84.0 — Hosts can pick a click's line the way the rail does (2026-11-11)

- **`RailNav.FindNearestLine(LayoutBlock, double pageY)` is now public** (#197). It is the rule a
  rail-mode click uses to seat its line: the line whose centre (`LineInfo.Y`) is nearest `pageY`, the
  first on a tie, or 0 when the block has no lines. Behaviour is unchanged. A host that has to choose a
  line before the rail is seated, such as the `line` argument of `DocumentController.SmoothlyFrameBlock`
  for a double-click, can call it instead of keeping its own copy that could drift from Core's rule.
  Additive; no existing API changes.

## 0.83.1 — Disposing the analysis worker waits for its threads (2026-11-10)

- **`AnalysisWorker.Dispose` now stops its stages and waits for them.** It used to cancel and return at
  once, so a host that exited right after disposing tore down native libraries while a thread-pool
  thread was still inside a GPU inference, or still held its ONNX Runtime session. The process then
  crashed at exit (railreader2#276: SIGSEGV in the NVIDIA driver, or a jump to a null address). Dispose
  now cancels the in-flight run, then waits up to `AnalysisWorker.ShutdownTimeout` (5 s) for the layout
  and OCR stages to finish, which is when they dispose the analyzer and the OCR service. It is now
  idempotent. `DocumentController.Dispose` stops the worker before disposing the documents.

## 0.83.0 — A rail-mode click keeps your place on the line (2026-11-10)

- **A rail-mode click keeps your place on the line.** A click seated the clicked line and snapped the
  camera back to the line's start, so on a line wider than the window the reader lost the spot they
  clicked. It showed most on the first click of a double-click that opens a highlight's comment: the
  view jumped to the line start before the dialog appeared. `HandleClick` now uses the new
  `RailNav.StartSnapKeepingX` (and `Viewport.StartSnapKeepingX`). The line still comes to the reading
  height, but the camera keeps its horizontal position, clamped into the line's scroll range. A line
  that fits the window is framed as before, and the other snaps (line advance, Home/End, zoom, search)
  are unchanged. Home still takes you to the line start.

## 0.82.2 — Old annotations become visible to PyMuPDF on the next save (2026-11-02)

- **Old annotations become visible to PyMuPDF on the next save (#186).** 0.79.1 moved the annotations a
  save writes into indirect objects, but annotations written before that, or by another producer, stayed
  direct dictionaries in `/Annots` until they were next edited — and PyMuPDF (`page.annots()`) skips
  those. A reviewed document opened and saved with one edit could show the reader 3 of its 141
  annotations. Now the same post-pass promotes every direct `/Annots` entry in the document, on every
  page, inline arrays and indirect array objects alike, on any save that changes an annotation —
  deleting one included. An unchanged re-save still appends nothing, nor does a change to a file with
  nothing left to promote; RC4/AES-128 files keep their direct entries, whose per-object keys a moved
  dictionary would break.

## 0.82.1 — A recolour no longer costs a save its reply links (2026-11-02)

- **A recolour no longer costs a save its reply links.** In an AES-256 file whose key the post-pass
  couldn't recover (an `/Encrypt` dictionary it misreads), a recolour of another producer's caret made it
  give up on the whole post-pass. All of that save's `/IRT` links, carried links and promotions to
  indirect objects were lost with it. Now only the recolour is dropped, and the caret keeps its old
  colour. Creating a caret there still backs off, since its placeholder would otherwise be left a
  `/Square`.
- The carried-link marker name comes from a counter instead of a fresh GUID.

## 0.82.0 — Carets on rotated pages and in AES-256 files; recolouring other producers' carets; groups act as one (2026-11-02)

- **Carets point up on rotated pages.** A caret's appearance was drawn in unrotated page space, so on a
  page with `/Rotate` 90/180/270 it pointed sideways or down. The post-pass now draws the "^" turned
  against the page's rotation (`CaretRetype.Rotation`), so it points up as the page is displayed. A caret flagged NoRotate, which viewers don't turn with
  the page, is drawn unturned. Carets
  written by 0.81.0 on rotated pages are redrawn the next time their colour or box changes.
- **Carets in AES-256 files.** `WriteReconciled` now creates carets in a file encrypted with AES-256
  (security handler revision 5 or 6). The post-pass recovers the file key from the password the
  document was opened with — user or owner (ISO 32000-2 Algorithm 2.A, with the 2.B hash for R6) — and
  writes the appearance stream encrypted (`/AESV3`), or in the clear when the stream crypt filter is
  `/Identity` or absent (`PdfAes256Security`). If the encryption dictionary can't be read or the key can't be
  recovered, the post-pass backs off and the save
  is retried without carets, so a caret is never left without an appearance. Files encrypted with
  RC4 or AES-128 still get no carets: there every object has its own key, which the post-pass doesn't
  derive, so it could neither encrypt the appearance nor promote the caret.
- **Another producer's caret can be recoloured.** PDFium won't set `/C` over an `/AP`, so a colour or
  opacity change to, say, an Acrobat caret was dropped (0.81.0 chose that over recreating it and losing
  its `/RC`, `/RD` and `/Popup`). The post-pass now rewrites only `/C`, `/CA` and the appearance — drawn
  inside the caret's `/RD` inset — and keeps every other key. A paragraph caret (`/Sy /P`, drawn as a
  pilcrow) is still left as it is. Not in RC4/AES-128 files, where no appearance can be written.
- **Groups act as one annotation** (`/RT /Group`, e.g. the strikeout of Acrobat's Replace Text, grouped to
  its caret). A group's *leader* is the first annotation up its chain of group links that is not itself
  grouped.
  - `AnnotationThreads.Build` lists members in the new `AnnotationThread.Grouped` of the thread their
    leader belongs to (as root or reply), and no longer returns a member as a thread root of its own. A reply to a member joins the
    leader's thread.
  - `RootOf` of a member is its leader's root, so `DocumentModel.AddReply` on the strikeout replies to
    the caret.
  - Deleting a member deletes the whole group with the replies to it, including replies made to that
    member directly (`Descendants`), as Acrobat does;
    before, deleting the strikeout left its caret behind. Undo restores all of it.
  - A grouped annotation whose group link dangles or forms a ring is ungrouped and, as before, not threaded.
- **Reply links survive more edits.**
  - A reply whose parent has **no `/NM`** (so the model can't name it) lost its `/IRT` when an edit
    recreated it. The link is now carried over from the old reply before it is deleted.
  - A reply to an unmodelled parent on a page the model does not hold (one with no annotation the reader
    models) lost its link the same way; the parent is now looked for on the document's other pages too —
    only for a reply that save recreated, so a reply naming a parent that is gone for good doesn't
    cost a pass over every page on every save.

## 0.81.0 — Carets; `/RT /Group`; replies to unmodelled annotations keep their links (2026-11-01)

- **Fix: replies to annotations the reader doesn't model lost their link on every save.** A reply
  (or any annotation with `/IRT`) whose parent is a Circle, Stamp, Line, Polygon, FileAttachment or other
  subtype `PdfAnnotationReader` doesn't model had its `/IRT` and `/RT` stripped by `WriteReconciled`, even
  on an unchanged save, because its parent wasn't in the model.
  - Now a link is cleared only when it points at an annotation the model owns that was deleted, or when
    the reply was unlinked.
  - A link to an unmodelled subtype, or to an annotation with no `/NM`, is left as it is.
  - When such a reply is recreated by an edit (which drops `/IRT`), the link is restored to the parent
    found on its page.
- **Carets can be written** (`CaretAnnotation`). PDFium cannot create a `/Caret`, so `WriteReconciled`
  creates a `/Square` placeholder carrying the caret's `/Rect`, colour and metadata, and the raw-PDF
  post-pass (`PdfReplyLinker`) retypes it: `/Subtype /Caret`, `/Sy /None`, the square-only keys (`/IC`,
  `/BS`, PDFium's `/AP`) removed, and an appearance stream of its own — a filled caret shape, no font.
  The appearance matters: Poppler draws no caret without one (MuPDF synthesises one from `/C`).
  - **When carets are not created:** in an **encrypted** file (the post-pass could neither add the
    appearance — Poppler would draw nothing — nor, under RC4/AES-128, promote the caret, which MuPDF would
    then not see), or when there is no post-pass at all (the no-links retry, `AnnotationExportService`).
    Either way `WriteReconciled` restores their `Source`/`NativeId`.
  - **Edits:** a caret is recreated, so its appearance is redrawn, only when its colour or box changed, a
    post-pass runs, and it carries nothing a recreation would lose (no `/RD`, `/RC` or `/Popup`, and `/Sy`
    none — the shape RailReader writes). Every other edit is in place and keeps all other keys, as before.
    So a colour change to another producer's caret (e.g. Acrobat's) does not reach its appearance, since
    PDFium won't set `/C` over an `/AP`; that is deliberate, because recreating it would drop its rich
    text, padding, symbol and pop-up.
  - Verified rendering in MuPDF and Poppler; `qpdf --check` clean.
  - Known limitation: on a `/Rotate`d page the caret is drawn in unrotated page space, so it points sideways.
- **Caret colour reads back.** PDFium never reports `/C` for an annotation with an appearance stream, so the
  reader takes a caret's colour from the stream's first fill (`r g b rg` / `g g`). Before this, carets other
  producers wrote read back in the default colour.
- **`Annotation.ReplyType`** (`Reply` | `Group`) is read from and written as `/RT`; it was always written
  `/R` before. Acrobat's "Replace Text" is a caret with a strikeout `/RT /Group`-linked to it.
  - The writer treats a change of type alone as a link to rewrite.
  - `AnnotationThreads.Build` does not thread a grouped annotation (it is part of its parent, not a reply),
    but `Descendants` still includes it, so it is deleted with its group.
- `PdfAnnotationFixesTests`: the "caret is never written" case is gone, since that premise no longer holds.

## 0.80.0 — Named destinations (2026-11-01)

- **`IPdfLinkService.ExtractNamedDestinations`** — the document's named-destination table (catalog `/Dests`
  and the `/Names /Dests` tree) as `NamedDestination { Name, Destination }`, each position resolved into the
  target page's page-point space like a link destination (`PageX`/`PageY`, top-left origin, `/Rotate`-aware;
  raw `PdfX`/`PdfY` alongside). Implemented on the PDFium backend (`FPDF_CountNamedDests`/`FPDF_GetNamedDest`);
  the interface default returns none, so other backends and decorators compile unchanged, and
  `GatedPdfPigLinkService` forwards it. Use: LibreOffice exports Word bookmarks as named destinations
  (`ExportBookmarksToPDFDestination`), which gives a converter the exact page position of any point in the
  source document without disturbing layout — RailMark's DOCX review import anchors comments and tracked
  changes this way. Additive; no breaking change.

## 0.79.1 — Annotation metadata edits; indirect `/Annots` entries (2026-10-31)

- **Re-attributing an annotation is now written** (RailMark #54). `WriteReconciled` decided whether a matched
  annotation had changed from its content, style and geometry only, so an edit to the author (`/T`), subject
  (`/Subj`) or review state alone looked unchanged and was skipped; and the in-place path for sticky notes,
  carets and FreeText rewrote `/Rect`, colour, `/Contents` and `/M` but never `/T` or `/Subj`, so a note kept
  its old author even when its comment changed in the same save. The reconciler now also compares author,
  subject and state (`AnnotationEquivalence.MetadataEquivalent`, a missing value equal to an empty one), and
  the in-place edit writes `/T` and `/Subj`. A cleared author, subject or state blanks the key, since PDFium
  cannot remove one; it reads back as null/`None`. The sidecar merge is unchanged.
- **Written annotations are indirect objects** (RailMark #55). PDFium's `FPDFPage_CreateAnnot` appends a
  *direct* dictionary to `/Annots`; ISO 32000-1 (Table 30) requires indirect references there, and MuPDF (so
  PyMuPDF) does not see direct ones at all. `PdfReplyLinker`, which already promoted a direct reply *parent*,
  now promotes every annotation the save created, recreated or edited in place (`ReplyLinkPlan.Promote`), in
  the same incremental-update post-pass. So the post-pass runs on any save that writes something, not only
  when replies are involved; an unchanged re-save is still a plain PDFium rewrite. Under RC4/AES-128
  encryption the annotations stay direct, as reply parents already did. Annotations an earlier version wrote
  stay direct until they are next edited.
- The linker can now rewrite an annotation inside an indirect `/Annots` *array* object (other producers often
  write one); it used to back off there, losing the reply links of such a page.
- Fix: a promoted dictionary is replaced by a space-padded reference. PDFium writes neighbouring dictionaries
  with no separator (`<<…>><<…>>`), so promoting two adjacent ones produced `[17 0 R16 0 R]`, which MuPDF
  rejects and a PDFium rewrite reduces to `[ 17 0]`. Promotion of reply parents only could already hit this.

## 0.79.0 — ONNX Runtime 1.31 with WebGPU plugin 0.5 (2026-10-31)

- ONNX Runtime 1.31 (#165): `RailReader.Core.Analysis` moves from `Microsoft.ML.OnnxRuntime` 1.29.* to 1.31.* (resolves
  1.31.1), and `RailReader.Core.Analysis.WebGpu` moves from `Microsoft.ML.OnnxRuntime.EP.WebGpu` 0.3.* to 0.5.*, as the
  matched pair ORT 1.31 requires (core and plugin must share contributed-operator schemas). `RailReader.Core.Ocr.RapidOcr`
  now pins the same ONNX Runtime instead of RapidOcrNet's 1.29.0 floor, so an OCR-only host runs the version the
  package is tested against. Layout detections are unchanged: identical output on CPU for PP-DocLayoutV3, Docling Heron
  and PP-DocLayout-S across a 53-page mixed corpus, and no GPU-versus-CPU misses or extras on the FP32 GPU path.
- With plugin 0.5.0 on ORT 1.31, two WebGPU sessions can run inference at the same time on one GPU; on 1.29 + 0.3 that
  crashed the process (microsoft/onnxruntime#32561). `AnalysisWorker` still doesn't put both its OCR and layout
  stages on WebGPU. Known issue: `WebGpuAccelerator`'s `deviceIndex` doesn't select the GPU (#182). On a hybrid laptop,
  every session runs on the discrete card.

## 0.78.0 — Queued marshaller for headless hosts (2026-10-31)

- `QueuedThreadMarshaller` (#174), an additive `IThreadMarshaller` for headless hosts and tests that can
  run their own loop. `Post` only queues, and `Pump()` runs the queued callbacks, FIFO, on the thread
  that constructed the marshaller, draining any that are posted during the pump too. Callbacks then never
  run concurrently with the host's own calls, which is the guarantee a desktop dispatcher gives and that
  `SynchronousThreadMarshaller` (callbacks run inline on the posting thread) cannot. `AssertUIThread()`
  throws off the owning thread, so contract violations surface instead of hiding. Use it for new headless
  code and tests. `SynchronousThreadMarshaller` is unchanged and stays supported.
- `DocumentController.PollAnalysisResults` (and so `PumpAnalysis` / `TickViewport`) pumps a
  `QueuedThreadMarshaller` before draining the worker, so a controller host needs no extra wiring. A
  host that drives the worker directly calls `Pump()` itself. A `Pump()` re-entered from a running
  callback returns 0; the outer pump runs the rest.
- Fix (#177): when the layout analyzer failed to load, the OCR stage still ran full recognition on every
  scanned page already queued for it (about 65 s a page with PP-OCRv6 Medium), and only then reported
  each request as an `AnalysisFailure`. Recognition already in progress is now interrupted, and requests
  still queued fail without reaching the engine. All of them carry the analyzer's startup exception as
  `AnalysisFailure.Error`.

## 0.77.0 — Analysis failure recovery (2026-10-31)

- Fix (#172): if the analysis worker failed a page that a view was waiting on (the analyzer threw), the
  view kept `PendingRailSetup` with nothing in flight. The page never got a rail, and background analysis
  stopped for the whole document until the reader turned the page. The worker now reports such requests:
  `AnalysisWorker.PollFailure()` returns an `AnalysisFailure` (file, page, params, view rotation, exception) for each
  request that ended without a result other than by cancellation. That covers an analyzer exception, and
  requests stranded or refused after a fatal analyzer startup failure, which previously also left their
  in-flight keys set for good. `PumpAnalysis` drains these failures. A waiting view is resubmitted once,
  and if the retry also fails it stops waiting. Its rail is cleared unless it already holds this page's
  analysis, so it can't navigate the previous page's blocks. Navigating back to the page tries again. The
  same give-up now also applies when analysis-prep fails or `Submit` refuses the request, and a failed
  prep no longer clears the flag of a view that has since moved to another page.
- **Behaviour change:** the worker's `onResultAvailable` callback (`DocumentController.ResultAvailable`)
  now also fires once per reported failure, so a host that pumps only on that signal still drains it.
  `Poll()` may then return null. A host that calls `AnalysisWorker` directly and waits on a page's result
  should drain `PollFailure()` too.

## 0.76.1 — Headless analysis race fix (2026-10-30)

- Fix (#167): headless hosts (`SynchronousThreadMarshaller`) could intermittently lose a page's analysis.
  Marshalled callbacks run inline on pool threads there, so two analysis-prep tasks called
  `AnalysisWorker.Submit` at once and corrupted its in-flight set; the exception was swallowed by the prep
  task, leaving the view with no rail. The worker's in-flight set and `DocumentModel`'s text caches are now
  thread-safe, and a failed worker request releases its key directly from the worker thread instead of
  posting the release. Desktop hosts with a real UI-thread marshaller see no behaviour change.
- **Behaviour change:** `SynchronousThreadMarshaller.Post` now serializes posts under a lock, so callbacks
  from different threads never overlap (as on a real UI thread). A callback must not block waiting on
  another thread that also posts. That would now deadlock. In particular, don't synchronously hand off
  to a UI thread from the worker's result-available callback.

## 0.76.0 — Annotation import that skips duplicates (2026-10-29)

- `AnnotationService.MergeInto(target, imported, skipEquivalent)` (#168), an additive overload for
  importing another copy of a document's annotations (railreader2's `.railreading` package). With
  `skipEquivalent` set, an imported annotation the target already has on the same page — same non-empty
  `/NM`, or content-equivalent with the same parent, review state and (where both record one) author —
  is skipped, each target annotation matching at most
  one import. A reply whose parent was skipped is attached to the target's counterpart, which gets a
  `/NM` minted if it has none (an in-PDF annotation without one can't take an id, so the reply is then
  added unthreaded). The rest are added as `RailReader` annotations, so the writer writes an in-PDF
  annotation the target lacks into the target PDF; a colliding `/NM` is cleared, or replaced if an added
  reply points at it. Bookmarks dedupe as before. The two-argument overload is unchanged. An annotation
  edited on both copies still comes back twice unless the two share a `/NM`, and one deleted from the
  target but still in the import is added back (the merge has no record of deletions).

## 0.75.2 — SourceLink security fix and dependency updates (2026-10-29)

- Build: `Microsoft.SourceLink.GitHub` 8.* → 10.0.* (resolves 10.0.403). 8.0.0's `Microsoft.Build.Tasks.Git`
  carries GHSA-23fw-v26w-5fgq (CVE-2026-62900, information disclosure), which upstream will not patch in 8.x.
  It is a build-time dependency only (`PrivateAssets="All"`), so no package's dependencies change, and Source
  Link still embeds the GitHub mapping.
- Dependencies:
  - `Microsoft.ML.OnnxRuntime` 1.24.* → 1.29.* (Core.Analysis). RapidOcrNet already requires ≥ 1.29.0, so any
    host with OCR resolved 1.29 anyway; Core.Analysis now builds against the version it runs on. A host that
    pins `Microsoft.ML.OnnxRuntime` below 1.29 directly must raise it (NU1605). This also matches
    Core.Analysis.WebGpu's plugin (0.3.*) with the ONNX Runtime it was released for; see #165 for 1.31.
  - `RapidOcrNet` 4.0.* → 4.2.* (Core.Ocr.RapidOcr). Same ONNX Runtime and SkiaSharp requirements.
  - `PdfPig.Rendering.Skia` floor 0.1.16.4 → 0.1.16.7 (Renderer.PdfPigSkia). NuGet takes a range's lowest
    version, so the newer image-filter packages were never picked up. Still PdfPig 0.1.16 and SkiaSharp 3.119.4.
  - `OpenAI` 2.10.0 → 2.14.0 (Core.Vlm.OpenAI).

## 0.75.1 — Windows CI and CanonicalPath fixes (2026-10-29)

### Tests run on Windows, on every PR (#161)

- New `.github/workflows/test.yml`: `dotnet test` on `ubuntu-latest` and `windows-latest` for every PR and
  push to `main`, plus a `workflow_dispatch` that tests any branch, tag or SHA (a release candidate) on either
  runner. `build.yml` (publish) is unchanged.
- `DocumentIdentityWindowsTests` covers the Windows spellings behind railreader2#279: casing (the on-disk
  casing is returned, not the input's), a lower-case drive letter, 8.3 short names, `subst`, the `\\localhost\C$`
  administrative share and a drive mapped to it, junctions, symlinks, migration of an entry under an old
  spelling, a file held open without sharing, and a path past 512 characters.
- `.gitattributes` pins LF line endings, so a Windows checkout doesn't put CRLF into the tests' string literals.

### `CanonicalPath` fixes (Windows)

- A path of 260 characters or more is now opened with the `\\?\` prefix, so canonicalisation no longer depends
  on the process being long-path aware; such a file used to fall back to its uncanonicalised full path.
- A file reached through this machine's own administrative share (`\\localhost\C$\…`, `\\<machine>\C$\…`, or a
  drive mapped to one) now keys as `C:\…`. `GetFinalPathNameByHandle` reports the share's path for such a handle.

## 0.75.0 — Shared document identity for the annotation sidecar (2026-10-29)

### `DocumentIdentity` moves into Core.Pdfium (#159)

- `RailReader.Core.Services.DocumentIdentity` is the content-based document id railreader2 has keyed the
  sidecar by since 0.72 (until now a private copy in `RailReader2.Shared`), so every host sharing the config
  directory finds the same `annotations/<id>.json`. The id is the SHA-256 of the PDF's bytes when first seen;
  a path's (size, mtime) → id is cached in `ConfigDir/document_ids.json`, and an in-place rewrite keeps its id
  and records the new hash as an alias. **The file format is unchanged** (snake_case, `version` 1), so existing
  maps load as they are.
- **Exactly one process owns the map:** the app calls `Resolve(path)` at open (it writes the map) and uses
  `Peek` as its `DocumentKeyResolver`. Every other host sets
  `AnnotationService.Default.DocumentKeyResolver = DocumentIdentity.ReadOnlyResolver` (= `Lookup`, which never
  writes) and never calls `Resolve`. `Lookup` remembers each hash per path, and an id it found by content for
  the rest of the process, so one session's calls key one sidecar even if the PDF's bytes change between a load
  and a save.
- `DocumentIdentity.Refresh()` re-reads the map for a long-lived read-only host (it is otherwise read once per
  process). It returns false and keeps the loaded map if the file can't be read, and throws in a process that
  has called `Resolve`.
- `KnownPaths(id)` lists the paths a document was opened from, most recent first.
- Test hook: `OverrideMapPathForTesting(path)` (null restores the default; it also drops the cached map, so
  calling it again with the same path simulates a restart).

### Map keys are canonical paths (railreader2#279)

- A file reached by another spelling — Windows casing, 8.3 names, junctions, `subst`, a mapped drive vs its
  UNC path; a symlink elsewhere — used to get its own entry, and if its bytes had changed outside the app it
  was given a **fresh id**, orphaning its sidecar, portals and rotation. Keys are now the file's real path
  (`GetFinalPathNameByHandle` on Windows, a symlink walk elsewhere; `GetFullPath` when the file is gone).
  Entries written under another spelling are still found, and the next `Resolve` moves them to the canonical
  key. `Peek` now touches the file system to canonicalise (no hashing).

### `JsonSidecar` is public

- `JsonSidecar.Load/TryLoad/Save` — load-or-default and atomic save for small config-dir JSON files.
  `TryLoad` tells an absent file (true) from an unreadable one (false). `Save` writes a per-writer
  `<path>.<guid>.tmp` and renames it over the target; reads open with delete sharing so they can't make
  another process's rename fail on Windows. Signatures match railreader2's copy.
- An unreadable `document_ids.json` is copied to `document_ids.json.unreadable` before the first save
  replaces it; if that copy fails, the save is skipped.

### Migrating

- **railreader2 and RailMark must delete their own `DocumentIdentity` (and railreader2 its `JsonSidecar`)
  when they move to 0.75.0**: a file importing both `RailReader.Core.Services` and their own namespace
  otherwise fails with an ambiguous reference. `MapPathOverride` + `ResetForTests` become
  `OverrideMapPathForTesting`. Otherwise purely additive.

## 0.74.1 — Lookahead analysis uses each page's own size (2026-10-28)

- `DocumentModel.SubmitPendingLookahead` mapped a lookahead page's blocks with the size of the page being read
  rather than its own, so on a document with mixed page sizes (e.g. a JSTOR cover page before smaller article
  pages) every block on those pages was scaled off its text for the rest of the session. It now asks the PDF for
  the page's own size, as background read-ahead already did. Present since the Core extraction.

## 0.74.0 — Precise annotation hit-testing, latched free pan, atomic config writes (2026-10-28)

### Annotations are hit where they are drawn

- `AnnotationGeometry.HitTest` no longer uses the union bounding box. Text markup hits its own line rects (a
  highlight wrapping from the end of one line to the start of the next no longer covers both whole rows),
  freehand within half its stroke width plus the tolerance of its path, and an unfilled `RectAnnotation` only
  its outline. Notes, free text, carets and filled rectangles keep their bounds. Selection, the eraser and the
  markup comment double-click all follow.
- A selected movable annotation is still grabbed anywhere inside its selection box, so moving a thin stroke
  doesn't need a pixel-exact press.
- New `AnnotationGeometry.DistanceToPolyline`.

### Free pan without a drag

- `DocumentController.BeginFreePan()` pauses the focused view's rail exactly as a Ctrl-drag does, for a host's
  latched free pan that outlives the key that started it. Ended by `ResumeRailFromPause`; returns false when no
  rail is engaged or it is already paused.

### Config

- `AppConfig.Save` writes through a temp file and a move, so a crash mid-write can't truncate `config.json`.

## 0.73.0 — Invisible OCR text layer written into a PDF copy (2026-10-27)

### Invisible OCR text layer written into a PDF copy (#155)

- `PdfTextLayerWriter.Write(IPdfService, IReadOnlyDictionary<int, OcrPage>, outputPath, …)` (plus byte-source
  and `WriteToBytes` overloads) writes recognised pages into a copy via `FPDF_SaveAsCopy` — never in place;
  annotations, AcroForm and outline are preserved and an encrypted source stays encrypted. Text is invisible
  (render mode 3), one object per word on a baseline shared by the whole line with a real space stretched to the
  next word (as Tesseract's renderer does), so PDFium, Poppler and MuPDF all read it back as whole words and
  lines. With `TextLayerOptions.UseCharBoxes` (default) each word spans its own OCR char boxes and the glyph band
  is the line's ink (robust to boxes that caught a neighbouring line); words the engine could not box are placed
  between their fitted neighbours rather than dropped. Honours line angle/skew, page `/Rotate` and CropBox/MediaBox
  origins. Signed sources are reported via `TextLayerWriteResult.SourceWasSigned` (a copy invalidates
  signatures). Pages with native text are skipped by default; re-running replaces the previous OCR layer instead
  of stacking (`TextLayerOptions`).
- Unicode beyond WinAnsi is carried by a synthesised glyphless CID font (`RailReaderGlyphless`, densely
  assigned CIDs with a `/ToUnicode` CMap), generated in memory sized to the distinct characters used
  (astral-plane characters become U+FFFD — a two-byte CID cannot address them); Helvetica is only a fallback.
- Provenance: every OCR object is tagged with the marked-content name `PdfTextLayerWriter.OcrMarkName`
  (`RailReaderOCR`). `PageText.FromOcr` (alias `IsOcrText`) is now set both for live-OCR text
  (`OcrPageMapper`) and for text read back from a marked layer, replacing host inference. Both text backends
  (PDFium and PdfPig) apply one rule, published as `OcrProvenance`: our marked-content tag, or invisible text in
  the glyphless font if a producer stripped the marks. Other producers' invisible text is not flagged.
- `OcrRecognizer.RecognizePage` / `RecognizeDocument` (Core) share the render → recognise → page-points
  mapping between the CLI and the app's background job.

## 0.72.0 — Sidecar annotations keyed by document identity (2026-10-26)

### Sidecar annotations can be keyed by document identity (#153)

- `AnnotationService.DocumentKeyResolver` (`Func<string, string?>`, pdfPath → key) lets the host name the
  sidecar `annotations/<key>.json` instead of by path hash, so it survives a move, rename or copy. A null or
  unusable key (empty, dots-only, path separators) falls back to path hashing. When the keyed file does not
  exist yet, the legacy path-hash file is read and the keyed one written on the next save; the legacy file
  is kept. `Delete` removes both. A resolver that throws fails the call (`Load` → null, `Save`/`Delete` → false, error logged, and `AnnotationService.OnResolverFailure(pdfPath, exception)` fires so the host can warn) rather than falling back to the path hash. New `GetStoragePath(pdfPath)` returns the resolved location. Set it on
  the instance handed to `CompositeAnnotationStore` (e.g. `AnnotationService.Default`). Purely additive.

## 0.71.0 — Annotation reply threads: `/IRT` written to the PDF, author stamping, thread API (2026-10-23)

### Reply linkage is written into the PDF (#149)

- `PdfAnnotationWriter.WriteReconciled` now persists `Annotation.InReplyTo` as `/IRT` + `/RT /R`; replies
  authored in RailReader survive save and reopen, and show nested in readers that support threads. PDFium
  cannot store an indirect reference (and creates annotations as *direct* dictionaries in `/Annots`), so a
  raw-PDF post-pass (`PdfReplyLinker`, internal) promotes a direct parent to an indirect object, sets the
  reply's `/IRT`, and appends the result as an incremental update. The bytes PDFium wrote are untouched.
- The links are reconciled, not just added: a re-parented reply is rewritten, a link to a deleted or
  recreated parent is cleared or re-pointed, an `InReplyTo` naming no annotation is dropped rather than left
  dangling, and an unchanged re-save appends nothing. Signed and read-only files still fall back to the
  sidecar (`GetSidecarFallbackReason` is unchanged).
- Encrypted sources stay encrypted. Promoting a direct annotation into its own object needs a file-wide key,
  so it is done for AES-256 (`/V` 5) and skipped for RC4/AES-128, where that reply is left unlinked.
- `AddAuthoredAnnotations` (the add-only path) does not write links; use `WriteReconciled`.

### Author and creation time on new annotations (#150)

- **`CoreSettings.AnnotationAuthor`** (and `AppConfig.AnnotationAuthor`), live through `OnConfigChanged`,
  feeds **`AnnotationInteractionHandler.Author`**. When non-empty, every annotation the handler creates —
  all tools, FreeText, paste (`CloneForPaste` keeps the source's author; paste now overrides it), replies —
  gets `Author` and `CreatedUtc`. A merge keeps the sources' author and only fills a gap. Moving or resizing
  sets `ModifiedUtc`. Annotations read from the PDF are never re-authored; empty author is today's behaviour.

### Reply / thread API (#151)

- **`DocumentModel.AddReply(parent, text, author)`** / `AnnotationInteractionHandler.CreateReply`: a
  `TextNoteAnnotation` anchored at the thread root, `InReplyTo` set, parent `NativeId` minted if absent — one
  undo step. **Threads are flat**: replying to a reply attaches to the root.
- **`DocumentModel.GetThreads(page?)`** / `AnnotationThreads.Build`: roots with all their replies ordered by
  `CreatedUtc` (undated first), then document order. Dangling, self and cyclic `InReplyTo` are treated as roots.
- **Deleting a comment deletes its thread** (as Acrobat does): `RemoveAnnotationAction` takes the annotation
  and every reply beneath it, on any page, as one undo step that restores them in place.
- **Merging text markup no longer refuses just because a source has replies**: they are re-pointed at the
  merged annotation (one undo step). `TextMarkupMerge.IsThreaded` is now true only when a source is itself a
  reply (`Refusal.Threaded` keeps that meaning).
- Editing another author's reply keeps its `Author`; add, edit and delete are all undoable.

## 0.70.0 — Progressive page loads at rail zoom: low-DPI preview, tiled background upgrade, background thumbnail (2026-10-20)

### Page changes at rail zoom no longer block on a full-resolution render (#147)

- A fresh single-page load (`Viewport.LoadPageBitmap` with no prefetch or render-window hit) whose full DPI
  is more than `PreviewMinRatio` (2×) above `PreviewDpi` (150) now rasterises a low-DPI preview
  synchronously and flags a forced re-render, so the existing async `UpdateRenderDpiIfNeeded` path brings
  the page to full DPI a frame or two later. At 5× under High this turns a ~0.8–1 s UI stall on every link
  click, Back/Forward, outline/search jump and PgUp/PgDn into a ~0.1 s preview render. Low-zoom page turns
  are unchanged, and so are loads made while scrolling or auto-scrolling, where re-renders are deferred and
  a preview would stay soft.
- **`RenderDpiSettings.PreviewDpi` / `PreviewMinRatio`** (new): set on every preset by `ForPreset`.
  `PreviewDpi <= 0` disables the preview, for a consumer that reads `CachedPage` right after a page change
  and needs it at full resolution. Page geometry (`PageWidth`/`PageHeight`) still comes from the page size,
  not the bitmap, so camera, rail and transition maths are unaffected.
- **Tiled background upgrade.** New optional capability **`IPdfTiledRenderService.RenderPageTiled(page,
  dpi, viewRotation, ct)`**, implemented by `SkiaPdfService`: renders the page in ~2 MP horizontal bands
  straight into one bitmap, taking `PdfiumGate.Lock` per band instead of for the whole page and checking
  the token between bands. The DPI upgrade uses it when the backend implements it (discovered by cast,
  like `IPdfRulingService`; the PdfPig backend keeps the whole-page render), and every `LoadPageBitmap`
  cancels the in-flight upgrade. A page change made while the previous page is still sharpening now waits
  for one band, not a whole page: measured at 525 DPI on *Attention is all you need*, the UI-thread wait
  behind an upgrade dropped from ~990 ms to ~340 ms (most of which is the new page's own preview). Bands
  match a whole-page render to within anti-aliasing noise; banding costs 4–20% more background time,
  depending on how much vector content the page has.
- **The minimap thumbnail renders in the background.** A fresh `LoadPageBitmap` no longer rasterises
  `MinimapPage` synchronously; that was up to ~160 ms on a figure-heavy page, on top of the preview. It is
  null until the background render lands, and a superseded thumbnail (the view moved on, a newer load, a
  rotation) is discarded. A host should draw the minimap from `CachedPage` while it's null; railreader2's
  minimap already does. A thumbnail failure now only logs instead of failing the page load. Prefetched
  pages still carry their own thumbnail.
- No host change needed: the frame loop already applies the async DPI swap.

## 0.69.0 — Full-state Back/Forward, host-controlled link clicks, focus-hinted block framing (2026-10-20)

### Navigation history keeps the view, and covers every jump (#143)

- **`HistoryEntry`** (new record struct): page, zoom, camera offsets and the seated rail block/line.
  `NavigateBack` / `NavigateForward` restore all of it — the camera exactly, the rail block/line now if the
  page's analysis is resident (vertical bias set so nothing re-centres), otherwise on the analysis's arrival.
  A page-only entry (`HistoryEntry.ForPage`, or the kept `Viewport.PushHistory(int)` overload) lands on the
  page with the default camera, as before. In continuous-scroll mode the anchor page + offsets already pin
  the document position, so there is no separate document offset.
- **`DocumentController.GoToPage(int)` now records history** when the page actually changes. New overload
  **`GoToPage(int page, bool recordHistory)`** — pass `false` for previous/next-page stepping so Back skips it.
  Search-match navigation onto another page, `NavigateToRole`, link clicks and bookmarks record too; rail
  advance, edge-hold page turns, auto-scroll and continuous-scroll re-anchoring don't.
- **`DocumentController.PushHistory()`** is now public, for host jumps that don't go through Core.
- **`Viewport.HistoryChanged`** fires when either stack changes. Also new: `Viewport.CaptureHistoryEntry()`,
  `Viewport.PeekBack()` / `PeekForward()` (return `HistoryEntry?`), `Viewport.MaxHistoryDepth` (100; oldest
  dropped). A push identical to the top of the back stack is coalesced.
- Back/Forward onto a page that fails to render now leaves both stacks untouched. Before, the entry was
  popped first, so it was lost and the current view was filed under Forward.
- **Breaking:** `Viewport.PopBack` / `PopForward` take and return `HistoryEntry` instead of `int`.
  `DocumentModel.PeekBack()` / `PeekForward()` still return the page (`int`).
- **Host follow-up (railreader2):** page-stepping commands that call `GoToPage(current ± 1)` should pass
  `recordHistory: false`; outline, index, go-to-page and first/last-page jumps get history with no change.

### Link click behaviour is the host's call (#142)

- **`HandleClick(x, y, bool followLinks = true)`** — with `false` the link hit-test is skipped and the click
  seats the rail as if no link were there.
- **`DocumentController.FollowLink(PdfLinkDestination)`** follows a `PageDestination` the way a link click
  does (history, page, scroll to the destination point). Returns false for a `UriDestination`, a confined
  view or a render failure. `HandleClick` now uses it, so there is one code path.
- **`DocumentController.ResolveDestinationPreview(PageDestination, bandHeight = 200)`** → `DestinationPreview?`
  (page, page-space rect, block index): the cached-analysis block containing the destination point, or a
  full-width band from the destination Y. For a "peek" popup.

### `SmoothlyFrameBlock` horizontal focus hint (#144)

- New optional **`focusPageX`** parameter on `SmoothlyFrameBlock`, and on **`RailNav.ComputeSnapTarget`**. On a
  unit wider than the window at the target zoom, the landing centres that page X (clamped to the line, then
  to the rail's scroll range) instead of aligning the line start, and the zoom tween's completion snap keeps
  that position. Centred units and non-navigable blocks ignore it; `null` changes nothing.

## 0.68.0 — Scroll speed is zoom-normalised (2026-10-15)

Hold-to-scroll, auto-scroll and the steered scroll all ran in **page units/s**, so the text's on-screen
velocity was `speed × zoom`: a pace that felt right at 7× was twice as fast at 14× and half as fast at 3.5×.
(Words per second were constant; what the reader perceives — and what a hand on a stick is calibrated against —
is the screen velocity.)

- **`CoreSettings.ScrollSpeedZoomReference`** (default **7**; `<= 0` disables) and **`ScrollSpeedZoomExponent`**
  (default **1**; 0 disables, values between trade constant screen velocity for constant words/s). New
  **`CoreSettings.ScrollSpeedZoomFactor(zoom)`** = `(reference / zoom) ^ exponent`, clamped to
  [`ScrollSpeedZoomFactorMin` 0.25, `ScrollSpeedZoomFactorMax` 3]. Both settings are also on `AppConfig`
  (`ScrollSpeedZoomReference` / `ScrollSpeedZoomExponent`) and flow through `ToCoreSettings()`.
- Applied in `RailNav`: hold-to-scroll's displacement, the auto-scroll state machine
  (`AutoScrollContext.SpeedZoomFactor`, now `required`) and the steered scroll's reading-point speed.
  `RailNav.ScrollSpeed` (the 0…1 value behind motion blur and the deferred-DPI gate) is **unchanged** — it is
  still the fraction of the speed range, not a screen velocity.
- Hosts with their own zoom-independent flow (railreader2's word-guide steer, in chars/s) should multiply by
  `ScrollSpeedZoomFactor(zoom)` too, so one setting governs both sides of the rail threshold.
- **Behaviour change**: at the default zoom reference the speed at zoom `z` is `7/z` of what it was — slower than
  before above 7×, faster below. Set `ScrollSpeedZoomReference = 0` for the old behaviour.

## 0.67.0 — Steer the rail: the reading guide's stick drives rail mode (2026-10-13)

### `RailNav` steered scroll, `DocumentController.SteerRail` / `StepRailLine`

0.66.0's steer mode (railreader2 `docs/reading-guide-design.md` §10) moved a word highlight below the
rail threshold. Above it the same invisible joystick now drives the rail (design §11), so a reader has
one gesture at every magnification:

- **`RailNav.SetSteerThrottle(t)`** — the host applies the stick's signed horizontal deflection
  (−1…1, 0 inside the dead zone) every frame; `Tick` turns it into a camera velocity along the line
  with **hold-to-scroll's speed range and quadratic shape** (`SteerSpeed(t, ScrollSpeedStart,
  ScrollSpeedMax)`: deflection replaces hold time), clamped and pixel-snapped like a held arrow key,
  and feeds the **same edge-hold state machine** — so line ends, snaps, snap-to-line-end when reading
  backwards and page turns reach the controller through the existing pending-edge-advance channel.
  `ScrollSpeed` reflects the steered speed (motion blur, deferred DPI re-render). Returning to 0
  stops the camera where it is. The stick carries a **virtual reading point** along the line
  (`SteerReadingPointPageX`); the camera **eases to keep it centred** (`SteerReadingPointFraction`,
  `SteerFollowTauSecs`) within the line's framing range — pinned at the snap's line-start framing while
  the head is read, pinned at the line's end while the tail is read — so every word passes the eye before
  the edge-hold beat begins (a fixed reading point advanced to the next line before the last words of a
  line were reached). `SeatSteerReadingPoint(pageX)` (a click: applied to the then-current line on the
  next tick) and `TrySeatSteerReadingPointAt(pageX, pageY)` (follow-key down on a word of the current
  line) let the host start reading from the word under the pointer. Mutually exclusive with hold-to-scroll and auto-scroll: engaging the
  stick stops a held arrow scroll; `StartScroll` / `StartAutoScroll` / deactivation clear the stick.
- **Park on stop units** — `RailNav.ParkSteer()` / `SteerParked`: the controller's edge-advance path
  parks the stick when a steered *forward* flow enters a stop unit (a new chunk, a block in
  `AutoScrollStopClasses`, or a new page — the same `ShouldParkOnLineAdvance` decision semi-auto
  scroll makes). While parked the throttle is ignored until it returns to 0 and is re-applied; that
  re-push is the steering reader's advance key. A snap in flight also holds the velocity, so a held
  deflection never pans the just-flipped line.
- **`DocumentController.SteerRail(vp, throttle)`** and **`StepRailLine(vp, forward)`** — per-viewport
  entry points (the stick acts on the view under the pointer, not `FocusedViewport`). `SteerRail`
  stops a running (semi-)auto-scroll on engage, as A/Left does; `StepRailLine` is ↑/↓ for the stick's
  vertical axis (advance + snap, page turn at the boundary, snap-to-end when stepping back onto a
  page) and never parks — a deliberate step onto a figure is not a flow.
- **`ReadingGuideSteer` vertical stepping is key-repeat shaped** — the first line step fires the moment
  the stick leaves the dead zone vertically, then `LineRepeatDelaySecs` (0.5 s) of nothing, then steps at
  the deflection's rate while held. A nudge that drifts down moves one line, not several (a line step
  is a camera snap when the stick drives the rail).
- `RailNav.EdgeHoldNowMsOverride` (internal) injects a clock into the line edge-hold machine for tests.

Additive; no behaviour change for hosts that never call `SetSteerThrottle`.

## 0.66.0 — Reading guide: steer mode (reading-order flow + virtual joystick) (2026-10-13)

### `ReadingGuideFlow`, `ReadingGuideSteer`; carriage return in `ReadingGuideHitTester`

0.65.0's guide mapped the pointer to a position, which made the reader track the text with the mouse
and sweep back at every line end. Steer mode (railreader2 `docs/reading-guide-design.md` §10) turns the
pointer into an invisible joystick instead; Core supplies the two pure pieces:

- **`ReadingGuideFlow`** (static) — reading-order stepping over the eligible blocks in
  `PageAnalysis.Blocks` order: `StepWord` / `StepLine` (next or previous, crossing lines and blocks;
  null at the page end / start so the host turns the page), `First` / `Last` (page entry points), `At`
  (rebuild a position's rects from page-level indices — a word index past the line degrades to
  line-only, a missing block / line returns null; this replaces the shell's own re-anchor), and
  `IsNextLine`. A line with no words is a line-only position and a word step over it moves by line.
- **`ReadingGuideSteer`** — the stick: `Engage(originX, originY)` plants the origin where the pointer
  is when the follow key goes down, `SetPointer` feeds positions, `Tick(dt, currentWordChars,
  sentenceEnd)` returns at most one signed word step or line step per frame. Inside `DeadZonePx`
  nothing moves; beyond it the larger axis wins, the rate ramps quadratically to `FullDeflectionPx`,
  and the horizontal pace is in **characters per second** (`Min/MaxCharsPerSecond`) so a long word
  dwells longer than a short one (`MinWordChars` floors a lone letter, `SentencePauseChars` adds a
  beat at a sentence end); vertical is `Min/MaxLinesPerSecond`. A direction or axis change resets the
  accumulator. No timers — the host ticks it from its frame loop while `IsMoving`.
- **`ReadingGuideHitTester` carriage return** — in point mode, when the guide rested on the last word
  of its line and the point moves to the line reading order reaches next
  (`ReadingGuideFlow.IsNextLine`), it lands on that line's *first* word rather than the word under the
  still-far-right pointer.

Additive; no existing API changes.

## 0.65.0 — Reading guide: word index + pointer hit-tester (2026-10-13)

### `WordIndex`, `ReadingGuideHitTester`, `ReadingGuidePosition`, `WordSpan`

Core half of a pointer-driven **reading guide** for readers at low magnification (1.25–2×), where rail
mode does not transfer (a forced below-threshold session dies on every new page's `SetAnalysis`, and
`SnapSuppressed` leaves the current line free to walk off-screen). The host lets the reader hold a
modifier and move the pointer; Core resolves the point to the **line** — and, over text, the **word** —
to highlight, with no camera motion. Nothing here knows about the mouse; additive, no existing API
changes. (railreader2 design: `docs/reading-guide-design.md`; issue #136.)

- **`WordIndex.For(analysis, text)`** — words of the page's text layer grouped by layout line, built
  once per `(PageAnalysis, PageText)` and cached against the analysis (rebuilt if the text instance
  changes, e.g. OCR landed). A word is a maximal run of glyphs in `CharBox.Index` order broken by any
  whitespace character between consecutive glyphs (boxed or not — that is how most producers emit the
  space between words), by a glyph outside the previous one's vertical band, or by a leftward jump of
  more than a glyph height (a line break with no whitespace emitted). Ligature glyphs stay inside
  their word; fake-bold duplicates are dropped via `DedupedCharBoxes`. Each word goes to the smallest
  block containing its centre, then to that block's line whose band contains it (else the nearest);
  a block with no detected lines is one synthetic line (index 0), as `RailNav.CurrentLineInfo` does;
  a word in no block is dropped. `WordsOf(block, line)` is sorted by `Left`; `TextOf(word)` reads
  the page string. `WordSpan(Start, Length, Rect)` spans the word's characters in `PageText.Text`.
- **`ReadingGuideHitTester`** — one per view, stateful: `Resolve(pageX, pageY, analysis, words?)`
  returns a `ReadingGuidePosition(BlockIndex, LineIndex, WordIndex?, LineRect, WordRect?)`
  (page-level indices, the same space as `CurrentNavigableArrayIndex`). Rules: candidate blocks are
  the `NavigableRoles` blocks whose horizontal extent (± `ColumnToleranceFraction` of their width)
  contains X — all of them when none does — so a two-column page never snaps to the other column's
  line at the same Y and page furniture never captures the guide; the current line is **kept while Y
  stays inside its band widened by `DeadZoneFraction` × height** (hysteresis — an unsteady hand never
  flickers between lines), else the nearest candidate line by centre; the word is the one containing
  X or the nearest on that line (so past a ragged line end the last word stays lit), and **null in the
  margin** (X outside the block's extent) or with no text layer (`words == null`, which a host also
  passes while the view is rotated, since the text layer is in the page's own frame). A different
  `PageAnalysis` instance resets the hysteresis; `Clear()` forgets it. Cost per call: linear in blocks
  and candidate lines plus a binary search over one line's words.

## 0.64.2 — Cheap, cached signature probe (2026-10-12)

### `CompositeAnnotationStore`'s signature probe no longer reads the whole file

The read-only/signed verdict behind `Save` and 0.64.1's `GetSidecarFallbackReason` checked for a
digital signature by reading the entire PDF into memory and parsing it with `FPDF_LoadMemDocument` —
a one-off multi-hundred-MB read on a scanned book, paid on whichever UI-thread call probed first
(a save, or a highlight merge decision), and paid *again on every call* for a document PDFium
failed to parse, because only a successful probe was cached. Now:

- The probe loads from the **path** (`FPDF_LoadDocument`): PDFium parses the header, xref and trailer
  and reads objects on demand, so the signature count costs a few KB of I/O. The handle is closed
  before the call returns, so no file lock outlives it. A whole-file memory load remains only as a
  fallback when the native layer cannot open the path itself (`FPDF_ERR_FILE`), not for malformed
  files — the parser is the same either way.
- **Every outcome is cached**, failures included, keyed by `(full path, password)`. A failed probe
  still reads as unsigned, as before. Keying on the password is what makes caching a failure safe:
  an encrypted document probed with a missing/wrong password is a different entry from the later
  probe with the right one, which the old path-only key could not express and so never cached a
  failure at all.
- `SignatureProbeCount` (internal) counts actual loads, for tests.

## 0.64.1 — Query the annotation store's save verdict (2026-10-12)

### `CompositeAnnotationStore.GetSidecarFallbackReason(path, password)`

The store already decided, at save time, whether a PDF's annotations are reconciled into the file or
written to the JSON sidecar (read-only or signed), and told the host afterwards via
`OnSidecarFallback`. A host that needs the verdict *before* the first save had no way to get it: the
file-writability and PDFium signature probes were private. 0.64.0's highlight merge made that matter —
merging away a reviewer's in-PDF highlight on a PDF the store won't write back into leaves the sources
in the PDF, so they return on reload beside the merged copy, and a host could only block that after the
fallback signal had fired once. The new query returns exactly what `Save` would decide now (`null` when
the PDF is canonical, else the reason), with no save and no signal; the once-per-path signal is left
intact for the real save. It probes the file (and, cached per path, the signature count), so it is a
per-decision call, not a per-frame one.

## 0.64.0 — Comments on text markup; merge overlapping highlights (2026-10-12)

### Comments on highlights (and any other annotation)

A comment body (`/Contents`) could already round-trip on every subtype, but only sticky notes had an
authoring path. Now any annotation can carry one:

- `DocumentModel.UpdateAnnotationContents(page, annotation, text)` sets the body of **any** annotation
  as **one undo step** (`EditContentsAction`); null/empty/whitespace-only clears it, an unchanged body is
  a no-op, and `ModifiedUtc` is stamped. `UpdateAnnotationText(page, note, text)` now routes through it, so **sticky-note
  edits are undoable for the first time** (they previously bypassed the undo stack). A note's legacy `Text`
  stays in sync with `Contents`.
- `AnnotationInteractionHandler.CompleteCommentEdit(vp, annotation, text)` is the handler-level
  counterpart; `CompleteTextNoteEdit` delegates to it.
- **`HandleBrowseClick` now returns `(bool Handled, Annotation? Edit)`** (was `TextNoteAnnotation? EditNote`).
  A double-click on a text markup (highlight/underline/strike-out/squiggly) selects it and returns it as
  `Edit` so the host can open its comment dialog; single-click on markup is unchanged (not handled — the
  pointer-down path already selected it and let the host pan). A note under the same point still wins.
  Hosts switching on the result's type keep working; hosts that assumed a note must pattern-match.
- `AnnotationRenderer` draws a small comment glyph (a miniature of the sticky-note icon, in the markup's
  colour) hanging off the top-right of a commented markup's topmost rect, and the note-style popup with
  the body when the annotation is selected or `expandAllNotes` is set. `GetMarkupCommentGlyphRect` exposes
  the glyph's page rect for host hit-testing. The popup layout cache is now keyed by `Annotation`.

### Merging overlapping same-style highlights

- New `RailReader.Core.Services.TextMarkupMerge` (pure geometry): `SameStyle` (same subtype, colour
  case-insensitive, opacity within 0.01), `Overlaps` (strict rect intersection — edge-touching rects do
  not count, so adjacent lines of separate highlights are not glued), `FindCluster` (transitive, page-list
  order), `UnionRects` (one rect per line band, horizontally overlapping intervals joined, disjoint ones
  kept), `TryBuildMerged` (fresh identity via `Annotation.CloneForPaste` — null `NativeId`,
  `Source.RailReader` — so the reconciling PDF writer deletes the sources by `/NM` and creates the merged
  one; refuses `ConflictingComments` when two sources carry different non-empty bodies, keeps the one they
  agree on), and `IsThreaded` (true when a member is a reply or has replies on the page).
- `DocumentModel.MergeOverlappingTextMarkup(page, seed, out refusal)` replaces the seed's cluster with one
  merged annotation as a single undo step (`MergeAnnotationsAction`, inserted where the first source was so
  z-order is kept; undo restores every source at its original index). The seed may be a not-yet-added
  annotation. A cluster that is part of a reply thread is refused with `Refusal.Threaded` — the sources
  would be deleted by `/NM` on save and PDFium cannot re-point a reply's `/IRT`, so merging would orphan
  the thread. `MergeOverlappingTextMarkup(page)` sweeps every cluster on a page (one undo step per cluster,
  refused clusters skipped) and returns how many sources were merged away.
- `DocumentModel.AddTextMarkupMerging(page, markup)` adds a freshly authored markup merged into whatever it
  overlaps, as one undo step (plain add when nothing overlaps).
- `AnnotationInteractionHandler.AutoMergeTextMarkup` (default **off**) makes the drag-over-text tools commit
  through `AddTextMarkupMerging`; `MergeSelectedTextMarkup(vp, out refusal)` merges the selection's cluster
  and selects the result.

**Known limit.** Merging markups that live in the PDF (`Source.InPdf`) of a **read-only or signed** document
cannot delete the originals (the composite store only writes RailReader-authored annotations to the sidecar
there), so they reappear beside the merged copy on reload — the same limitation deleting an in-PDF
annotation has in that fallback. Hosts should disable merging of in-PDF sources when the store reports the
sidecar fallback.

## 0.63.1 — Highlights blend with Multiply (2026-10-07)

### Highlights no longer hide text at `/CA 1` (#131)

`AnnotationRenderer.DrawHighlight` now composites with `SKBlendMode.Multiply`, as Acrobat/Okular/MuPDF
do, so a `/CA 1` highlight (common in review-markup PDFs without `/AP`) no longer paints an opaque block
over the text. Render-only: the stored `Opacity` and the written `/CA` are unchanged.

**Host integration.** `AnnotationRenderer.DrawAnnotations` / `DrawAnnotation` gain an optional
`bool darkBackdrop = false` (source-compatible). Multiply on a dark page is invisible, so hosts should pass
`darkBackdrop: AnnotationRenderer.IsDarkBackdrop(effect)` (true for HighContrast, HighVisibility, Invert),
which draws highlights `SrcOver` with alpha capped at 0.4. `ScreenshotCompositor` already does this.
Hosts that draw annotations on a separate layer must verify Multiply blends against the page pixels
there, not a transparent intermediate surface.

## 0.63.0 — Rotated block outlines, annotation copy/paste, locked text markup (2026-10-07)

### Annotation copy/paste API (#127)

Additive. `Annotation.IsCopyable` / `Annotation.CloneForPaste` (deep copy via the polymorphic JSON
contract; clears `NativeId`, `InReplyTo`, `Source`, timestamps — a copy keeping its source's `/NM`
is silently dropped on PDF write-back). `AnnotationInteractionHandler`: `HasAnnotationClipboard`,
`CopySelectedAnnotation(vp)`, `CutSelectedAnnotation(vp)`, `PasteAnnotation(vp, pageX?, pageY?)`
(clamped to the page, offset 10 pt per paste when pasting back onto the source page, refused
while `ViewRotation != 0` — check `IsPasteBlockedByRotation` to tell the user why). Markup and
carets are not copyable. `AnnotationService.MergeInto` now clears imported `NativeId`s that
collide with the target's (or earlier in the import), which previously collapsed on save.

### Text markup is select/delete only (#127)

**Behaviour change.** Highlight / Underline / StrikeOut / Squiggly can no longer be dragged in
browse mode. `HandleBrowsePointerDown` now selects a markup hit but returns `false` (the host
pans) and arms no drag, so grabbing the page over a highlight no longer moves it off its text.
New `AnnotationInteractionHandler.SelectionChanged` event fires when that path changes the
selection, since the return value no longer signals it. `PositionSnapshot` still handles markup
so undo of moves recorded by older builds keeps working.

### Rotated block outlines from PP-DocLayoutV3 masks (#125)

Additive, no breaking change. New dependency: `RailReader.Core.Analysis` now references
**NetTopologySuite** (BSD-3, pure managed, no native binaries).

- **`LayoutBlock.Quad`** (`BlockQuad?`, new in Core): the block's outline as four page-space
  corners, clockwise from the top-left, plus `AngleDegrees` (residual tilt in (-45°, 45°],
  clockwise-positive on screen). On a photographed or skewed page it follows the block
  instead of bounding it with a larger upright `BBox`.
- **Only PP-DocLayoutV3 fills it.** The V3 export already emits a per-detection instance mask
  (`[N, 200, 200]` int32, quarter of the 800-px input) that `LayoutAnalyzer` previously ignored;
  each surviving detection's mask is now fitted with a minimum-area rectangle (NTS
  `ConvexHull` → `MinimumAreaRectangle`). PP-DocLayout-S, Heron and `TextLayoutAnalyzer` have no
  mask output and leave `Quad` null.
- Upright unless the tilt is real: `Quad` is exactly `BBox`'s corners (angle 0) when the fitted
  tilt is below the mask's resolution (the long edge drifts less than one mask pixel) **or** when
  fewer than two other blocks on the page lean the same way to within 1.5°. A resolvable tilt alone
  is not proof — the ragged last line of an upright paragraph leans the minimum-area rectangle by
  up to ~0.75°, and thin or tiny blocks lean almost arbitrarily — but such noise is isolated, while
  a rotated or photographed page tilts every block alike. Measured: no false tilt across 72 upright
  pages (870 blocks); 88–99% of resolvable tilts kept on pages rotated 1–12°, with or without
  keystone, median angle within 0.1° of truth. Consequence: a lone tilted block on an otherwise
  upright page, or a page with fewer than three tilted blocks, reads as upright.
- Rotated rectangles only — a keystoned (perspective) block gets the minimum-area rectangle
  around its trapezoid, not the trapezoid's own corners.
- `BBox` is unchanged and remains what rail navigation, line detection, NMS and nested-block
  suppression use. Overlap resolution may trim a block's `BBox` but carries its `Quad` through
  as detected.
- Cost: the mask tensor is read in place (never copied); fitting is ~0.15 ms per block, ~2 ms per
  page — well under 1% of V3 inference. The model computes the masks whether or not they are read
  (dropping the output from the run saves nothing), so there is no hidden inference cost.
  NetTopologySuite publishes cleanly under Native AOT (no trim warnings).

## 0.62.2 — Auto-scroll frame-clock timing (2026-09-23)

Bug fix, no public API change. **The fix is complete in Core, but hosts need a small change to get
all of it** (see *Host changes* below).

### What was wrong

Rail-mode auto-scroll stuttered, and the stutter got worse with zoom, whatever the performance or
rendering settings. `AutoScrollStateMachine` placed the camera using a `Stopwatch` it read inside
`Tick`, and it ignored the `dt` passed to `TickViewport`. Frames are shown at a steady rate, but
the UI-thread callback that runs the tick starts at a slightly different point in each frame
(dispatcher latency, earlier work in the frame, GC). So each frame was stamped with the time the
tick ran rather than the time it was shown, and each displayed step was off by
`speed × zoom × jitter`. At the default speed (28 pt/s) and 8× zoom, 4 ms of jitter is about
±0.9 px on a 3.7 px step. The error grows with zoom, so the stutter is easier to see at higher
magnification.

### What changed in Core

- **Auto-scroll position now comes from the `dt` the host passes in.** It adds up the `dt` values
  given to `TickViewport` and no longer reads a timer. If the host derives `dt` from frame
  timestamps, the motion follows the frames actually shown. A dropped frame still lands in the
  right place in one jump, because it arrives as a longer `dt`.
- **Auto-scroll has its own `dt` cap of 250 ms** (the internal `DocumentController.MaxAutoScrollDt`).
  `TickViewport`'s 33 ms cap still applies to the snap, zoom and zoom-blur animations, but not to
  auto-scroll. Otherwise a host that stays below 30 fps would scroll slower than the configured
  speed (about two thirds of it at 20 fps). A real stall still moves the camera by at most a
  quarter-second of scrolling.
- **The first frame after scrolling starts or resumes moves by at most 1/30 s.** Before, that
  frame held the camera still, so there was a one-frame hitch at the start of every line. That
  covers starting auto-scroll, resuming after a line snap or the per-line pause, boost on or off,
  a speed change, and resuming from a park. The limit stops the idle time before a resume from
  being replayed as a jump.
- **Free pan pauses the auto-scroll clock.** While the rail is paused for free pan (Ctrl+drag),
  auto-scroll isn't ticked, so no time builds up. Before, the `Stopwatch` kept running, and the
  camera could jump forward when Ctrl was released.
- **Not changed:** the line-advance snap and the zoom animation still run on wall-clock timers.
  They have the same kind of tick-time jitter, but they're short and eased, so it's less visible.
  A small wobble during the jump to the next line would come from there.

### Host changes (RailReader2 / any GUI)

1. **Pass `dt` from frame timestamps, never from a timer read inside the frame callback.** In
   Avalonia that means the difference between successive `TimeSpan`s passed to the
   `RequestAnimationFrame` callback, which RailReader2 already does
   (`MainWindowViewModel.RunAnimationFrame`, `_lastFrameTime`). Computing `dt` from a `Stopwatch`
   inside the callback brings the stutter back, because auto-scroll now trusts `dt` exactly.
2. **Stop capping `dt` in the host.** `RunAnimationFrame` currently does
   `Math.Min((frameTime - last).TotalSeconds, 1.0 / 30.0)`. Pass the raw interval,
   `(frameTime - last).TotalSeconds`, instead. Core applies the right cap for each animation
   (33 ms for snap/zoom, 250 ms for auto-scroll, 1/30 s for the restart frame), so the host cap
   is redundant for everything except auto-scroll, where it causes the slow-scroll problem above
   at under 30 fps. Hosts that always run at 30 fps or more see no difference, so this matters
   mainly for software rendering, remote desktop and heavily loaded machines. Keep the existing
   `1.0 / 60.0` fallback for the first frame when there is no previous timestamp.
3. **Pass every viewport the same `dt` in a given frame.** Tick each view once per frame with
   that frame's `dt`. RailReader2's multi-surface loop already does this. Each viewport adds up
   its own time, so ticking a view twice in one frame would double its scroll speed for that
   frame.
4. **Pass a `dt` of zero or more.** A negative value is treated as zero (no motion).
5. **Update the comment in `RunAnimationFrame`** that says *"Autoscroll is wall-clock based and
   ignores this value"*. It is no longer true.

No host change is needed to get the stutter fix itself: points 1 and 3 already hold in
RailReader2. Point 2 fixes auto-scroll speed below 30 fps.

**How to check it:** at 6–8× zoom, run auto-scroll on a long line. Horizontal motion should be
even, with no periodic stepping, and each new line should start moving on the first frame after
the snap. To measure it, log `frameTime` and `vp.Camera.OffsetX` each frame: with a steady frame
interval, `ΔOffsetX` should be the same every frame (about `speed × zoom × interval`, allowing for
the pixel-snap grid of 1/max(4, zoom) px).

## 0.62.1 — Native sticky-note edits (2026-09-14)

Bug fix, no API change. No host change needed.

- **Editing a native PDF sticky note now takes effect.** `DocumentModel.UpdateAnnotationText`
  (reached from `AnnotationInteractionHandler.CompleteTextNoteEdit`) only wrote the legacy
  `TextNoteAnnotation.Text` field. A note read from a PDF's own `/Annots` (`Source = InPdf`) keeps
  its body in `Contents`, and `EffectiveContents` prefers `Contents`, so the edit was silently lost:
  the old text kept showing on the page, in the Comments pane and in PDF export. Both fields are now
  written. A host that worked around this by setting `Contents` itself can drop the workaround.
  (This release shipped without a changelog entry; this section was added in 0.62.2.)

## 0.62.0 — Generic WebGPU session hook + multi-GPU device selection (2026-09-11)

Additive change, no breaking API change.

- **`WebGpuAccelerator.TryBuildSessionHook()`** (`RailReader.Core.Analysis.WebGpu`) exposes an
  architecture-independent `Action<SessionOptions>` configurator so any ONNX consumer outside the
  layout-analyzer pipeline can opt into the WebGPU execution provider — starting with
  `RailReader.Core.Ocr.RapidOcr`'s `RapidOcrService`, whose existing `configureSession`
  constructor parameter needed no changes: `new RapidOcrService(modelSet, configureSession:
  WebGpuAccelerator.TryBuildSessionHook())`. Fixes #121.
- **`WebGpuAccelerator.AvailableDevices`** lists every WebGPU-capable device ORT's plugin EP
  reports (vendor, PCI device ID, a ready-to-display description); `TryEnable` and
  `TryBuildSessionHook` both take an optional `deviceIndex` (default `0`, the previous behaviour)
  so a multi-GPU host can route different models to different GPUs — e.g. layout analysis on a
  discrete card, OCR on an integrated one.
- Measured on a scanned page (Intel Iris Xe iGPU): PP-OCRv6 Medium drops from ~274 s/page (CPU)
  to ~21 s/page (GPU, ~13×) with byte-for-byte identical recognized text versus CPU; Small is a
  ~1.4× win, Tiny/v5-latin roughly a wash. `tools/ocr-cost-probe` gained `OCRCOST_BACKENDS=cpu,gpu`
  and `OCRCOST_GPU_DEVICE=<n>` to reproduce this.
- **⚠ Known limitation, not fixed in this release:** calling `Session.Run()` on two WebGPU-backed
  sessions from two threads *at the same time* segfaults the process — reproduced for both a
  cross-device pair and two sessions on the same device. Do not route both OCR and layout
  inference through WebGPU simultaneously inside `AnalysisWorker`'s two-thread pipeline until this
  is fixed (either upstream in ORT's WebGPU EP, or via a process-wide serializing lock touching all
  three layout analyzers plus `RapidOcrService`). Single-GPU-only use (layout OR OCR on GPU, never
  both at once) is unaffected. See `WebGpuAccelerator.cs`'s doc comments for detail.

## 0.61.5 — Build warning cleanup (2026-09-10)

Internal cleanup, no behavioral or public API change.

- **`PdfTextService.DisplayAngle`** now reads `Letter.BoundingBox.Rotation` instead of the
  obsolete `Letter.GlyphRectangle.Rotation` — verified byte-identical across the rotation fixture
  corpus (1598 glyphs, 0 mismatches); `BoundingBox` is PdfPig's non-deprecated name for the same
  rectangle.
- **`BilinearResampler.BuildFilter`** now allocates its per-tap scratch buffer once and reuses it
  across the per-output-pixel loop instead of `stackalloc`-ing fresh on every iteration (CA2014),
  removing a stack-overflow-risk warning on this hot resampling path (used by
  `PPDocLayoutSLayoutAnalyzer`/`HeronLayoutAnalyzer`).

## 0.61.4 — AnalysisWorker result-available signal (2026-09-10)

Additive change, no breaking API change.

- **`AnalysisWorker`** now takes an optional `onResultAvailable` callback (constructor parameter),
  invoked via `IThreadMarshaller.Post` exactly once per result written to the result channel —
  safe to call after `Dispose()` (no-op, guarded by a `_disposed` flag). **`DocumentController`**
  exposes this as a new `ResultAvailable` event, wired through `InitializeWorker`, so a host can
  request an animation frame (or call `PollAnalysisResults()` directly) from the signal instead of
  running a poll timer purely to notice when a result has arrived.
- Enables the shell-side fix for railreader2#224 (X11's `~100ms` poll timer, measured at ~19% of a
  core): the host no longer has to poll `IsIdle`/`Poll()` on an interval — it can react to the
  signal and stop the timer, or drive background read-ahead submission off result arrival rather
  than its own timer.
- Fixes #118.

## 0.61.3 — Lower-DPI continuous-scroll neighbours (2026-09-08)

Performance fix, no breaking API change (one additive `CoreSettings`/`AppConfig` field).

- **Continuous-scroll render window** (`Viewport.EnsureRenderWindow`) now rasterises neighbour
  pages one DPI tier below the anchor (`DocumentModel.CalculateNeighbourRenderDpi`) instead of at
  the anchor's own DPI — a neighbour is, by construction, only partially visible and never the
  rail page, so the reduction cuts its bitmap's pixel count (and memory) by roughly
  (lowerDpi/anchorDpi)² without touching what's actually being read. When a neighbour is promoted
  to anchor (`Viewport.TryTakeFromWindow`), `LoadPageBitmap` now flags a forced re-render so it's
  brought back up to full anchor quality on the very next tick instead of staying under-quality
  indefinitely.
- The render window's aggregate pixel-area budget is now a dedicated, host-configurable setting —
  **`CoreSettings.ContinuousRenderWindowMaxMegapixels`** / **`AppConfig.ContinuousRenderWindowMaxMegapixels`**
  (default 128 MP, matching the previous hardcoded `RenderDpi.MaxMegapixels × 2` effective value) —
  rather than a fixed multiple of the per-page cap, so a memory-constrained target (mobile) can set
  a much smaller window budget without touching per-page render quality.
- Fixes #115 (measured at ~1.25 GB RSS on a 15-page Letter document at 300% zoom before this fix).

## 0.61.2 — Cache SkiaPdfService page sizes (2026-09-08)

Performance fix, no API change.

- **`SkiaPdfService.GetPageSize`/`GetPageSizes`** now read from a page-size array built once on
  first access instead of re-opening and re-parsing the whole PDF on every call (~7.8 ms/call on
  a 15-page file, measured under `PdfiumGate.Lock` from `Viewport.LoadPageBitmap`, `PrefetchPage`,
  and `RenderPagePixmap`'s `FitPageToTarget`). The cache is built under `PdfiumGate.Lock` itself
  (reentrant, so already-gated callers re-enter it for free) rather than a separate lock, avoiding
  a lock-order inversion that a dedicated lock would have introduced against callers that acquire
  the gate first. Fixes #114.

## 0.61.1 — Immutable rendered-page bitmaps (2026-09-07)

Performance fix, no API change.

- **`SkiaRenderedPage` / `PdfPigSkiaRenderedPage`** now call `SKBitmap.SetImmutable()` on the
  bitmap they wrap. `SKImage.FromBitmap` copies the pixels of a *mutable* bitmap — for a Letter
  page that is ~90 ms at 300 DPI, ~209 ms at 450 DPI and ~370 ms at 600 DPI — and the desktop
  host performs that wrap on the UI thread every time a DPI tier or a continuous-scroll
  neighbour page lands. With the bitmap immutable the wrap shares the pixels (~0.01 ms).
  `ScreenshotCompositor` benefits the same way. No consumer draws into a rendered page after
  construction (viewport wraps, block crops, freeze panes, the CLI render command and the
  compositor are all read-only), so the semantics are unchanged.

## 0.61.0 — Continuous scrolling, page-anchored camera (2026-09-07)

Additive, opt-in: single-page behaviour is byte-for-byte unchanged for every consumer that does
not set `CoreSettings.ContinuousScroll` (default `false`). See `docs/continuous-scroll-plan.md`
for the full design.

- **`CoreSettings`**: `ContinuousScroll` (bool, default off), `ContinuousPageGapPts` (default 12pt),
  `ContinuousRenderWindowPages` (default 4).
- **`Models/PageLayout`** (new): immutable document-wide layout — prefix sums of page heights with
  a gap, pages centred in a column as wide as the widest page. `DocumentModel.PageLayout` /
  `EnsurePageLayout()`.
- **`IPdfService.GetPageSizes(int viewRotation)`**: new default interface method (existing
  implementations keep compiling); `SkiaPdfService` and `PdfPigSkiaPdfService` both override it —
  the former opens the document once instead of re-parsing per page, the latter reads it off the
  document already held open for the service's lifetime.
- **`Viewport`**: `ContinuousScroll`, `VisiblePages`, `PageOffset`, `DocumentOffsetX/Y`,
  `ComputeAnchorPage`, `ResolvePoint`, a per-view render window covering neighbouring pages
  (`ContinuousRenderWindowPages`-bounded), `OnScrollModeChanged` for a runtime toggle.
- **`Models/PageTransition`** (new enum: `Default`, `PreserveScreen`) and a `DocumentModel.GoToPage`
  overload taking it — `PreserveScreen` re-anchors the camera onto a new page without moving the
  screen (the "page-anchored camera" renaming), used by scroll re-anchoring and rail's page-advance
  transitions.
- **`DocumentController`**: `AnchorToPage`, `ResolvePoint`, and an internal `ReanchorIfNeeded`
  auto-re-anchor (gated on rail being inactive/unpaused, no zoom animation, unconfined) wired into
  `HandlePan`, `TickViewport`, and the non-rail `HandleVerticalNav` branch (which now pans through
  page boundaries instead of holding at the edge in continuous mode). `HandleClick` and
  `ActivateRailAt` resolve the clicked point to its page first and re-anchor before acting, so a
  click on a neighbouring page seats the rail there.
- **Continuous rail** (still page-local in v1 — see the plan's v2 section for cross-page chunks):
  `SkipToNavigablePage`'s page transition is `PreserveScreen` in continuous mode, so a rail line
  advance across a page boundary re-anchors instead of cutting, then the existing snap animates
  across the visible gap. Auto-scroll still parks on the page boundary.
- **`ScreenshotCompositor.RenderPageContinuous`** (new): composites every page in
  `Viewport.VisiblePages` at its own screen offset for the CLI/agent screenshot path, matching the
  GUI's per-page draw loop.
- **`PageChanged` semantics note**: in continuous mode it also fires when scrolling re-anchors (the
  page indicator follows the viewport centre), not only on explicit navigation.

### Follow-up fixes (same unreleased version)

- **Render window is now asynchronous.** `Viewport.EnsureRenderWindow` used to rasterise every
  missing/stale neighbour page synchronously on the UI thread; it now schedules each one on a
  background `Task.Run` (mirroring `PrefetchPage`/`UpdateRenderDpiIfNeeded`) and marshals the
  result back. A page whose render is in flight appears in `VisiblePages` immediately with
  `Bitmap: null` (geometry doesn't depend on the render completing) so a host can still reserve its
  slot. A stale-DPI entry keeps serving its old bitmap until the fresh one lands — never blanked
  mid-re-render.
- **Real blur on non-anchor pages.** `ScreenshotCompositor.RenderPageContinuous`'s line-focus-blur
  treatment of a non-anchor page was a flat semi-transparent-black overlay (documented v1
  shortcut); it is now a genuine Gaussian blur of the whole page, matching the anchor's own
  treatment of everything outside its current line.
- **Fixed: saved camera zoom/offset now actually restore on reopen.** `SaveReadingPosition` has
  always recorded the reader's zoom and pan, but `DocumentController.AddDocument` never reapplied
  them — `CenterPage`'s fresh fit silently won every time. A new `RecentFileEntry.HasSavedCamera`
  flag distinguishes a real saved position from an `AddRecentFile`-only placeholder (e.g. the app
  closed before ever reaching `CloseDocument`), so restoring the camera can't be confused with that
  placeholder's field defaults.

## 0.60.2 — GPU layout detection fixed: route to FP32 models, not FP16 (2026-08-28)

Resolves #109. The 0.60.1 entry below (2026-08-26) attributed the under-detection to a WebGPU EP
`GridSample` kernel bug — that diagnosis was wrong. Further layer-by-layer bisection (using a
local ONNX Runtime source checkout to compare the WGSL shader against the CPU kernel line by
line) found the WGSL math is identical to the CPU reference. The real cause: both Heron and
PP-DocLayoutV3's decoders select their initial ~300 queries via `TopK` over ~8400 candidate
scores, and on real pages many scores cluster within a single FP16 ULP of the cutoff. CPU's and
WebGPU's independently-implemented FP16 kernels accumulate ordinary rounding drift through the
backbone/encoder (~0.014 mean absolute disagreement) that exceeds the ~0.002 gap between
adjacent-ranked candidates at the cutoff — enough to select a genuinely different ~10% of the
query set between the two execution providers. This is architectural to running query selection
this close to a threshold in FP16, not a bug in either EP's kernel; two targeted FP32-promotion
graph-surgery mitigations were tried and both measured to make zero difference (see
`tools/onnx-fp16-export/README.md`).

**Fix:** `LayoutModelRegistry.Resolve` now routes GPU requests to the plain FP32 models (already
published, no re-export needed) instead of the FP16 exports. Validated on the same 42-page/11-doc
corpus that found 50 Heron misses: 0 misses / 0 extras for both models, cosine similarity
1.00000 at every checkpoint. Critically, **no speed cost**: FP32-on-GPU measured 9.85x (Heron) /
7.98x (PP-DocLayoutV3) faster than FP32-on-CPU, matching or exceeding what the FP16 exports
themselves claimed (~9.5x / ~7.3x) — GPU parallelism, not FP16's halved memory bandwidth, was
already the dominant speedup factor on the hardware tested. **GPU acceleration is recommended
again** for both layout models; the FP16 exports (`HeronFp16`/`PPDocLayoutV3Fp16`) remain
available for direct/manual use but are no longer the GPU default.

## ⚠ GPU layout detection under-detects; not recommended pending investigation (2026-08-26, superseded above)

Investigating #109 initially (and incorrectly) attributed the under-detection to a correctness
bug in ONNX Runtime's WebGPU EP `GridSample` kernel: everything upstream of the first
`GridSample` node matched the CPU EP at cosine similarity 0.9999–1.0, then collapsed to ~0.52 and
stayed broken through the rest of the decoder. Filed upstream:
[microsoft/onnxruntime#32275](https://github.com/microsoft/onnxruntime/issues/32275) (the real
root cause, found afterward, is documented in the 0.60.2 entry above — that upstream issue does
not describe an actual ORT bug).

GPU acceleration substantially under-detected relative to CPU at the time — recall on a real-page
corpus dropped to ~0.48 at the production confidence threshold. The feature stayed
additive/opt-in throughout (nothing changed for a consumer that never called
`WebGpuAccelerator.TryEnable`).

## 0.60.1 — Fix WebGPU EP crash on int64 ops (Heron FP16)

`WebGpuAccelerator.TryEnable` passed an empty options dictionary to
`AppendExecutionProvider`, so ONNX Runtime's WebGPU EP never got the
`ep.webgpuexecutionprovider.enableInt64` provider option it requires (off by
default; see upstream `microsoft/onnxruntime` #29392, #29844) to register
int64 kernels such as `Add`. On models whose graph carries an int64 node
through that op — Heron's RT-DETR postprocessing, driven by the int64
`orig_target_sizes` input — this failed kernel lookup at `Run()` time with
`GetElementType is not implemented`, silently producing zero detected
blocks for the affected page (the analysis worker's per-request catch kept
the worker alive, so it wasn't a crash, just a page with no layout).

Fix: pass `enableInt64=1` when appending the WebGPU execution provider.
WebGPU int64 arithmetic is backed by i32 (low 32 bits only) — safe here
since every int64 tensor these models pass is a page pixel dimension, far
inside int32 range. Verified no output regression: a full-page scan of the
reporting PDF against the Heron FP16 model produced identical block counts
per page with the option on vs off. Fixes #108.

## 0.60.0 — Native WebGPU GPU acceleration for layout models

Adds optional GPU inference for the layout-detection models via ONNX Runtime's native
WebGPU execution provider (Dawn → D3D12/Vulkan on Windows, Vulkan on Linux, Metal on
macOS — no vendor SDK required, shipped 2026-08-24). Everything here is additive: no
existing consumer's behaviour changes unless it opts in.

**New package — `RailReader.Core.Analysis.WebGpu`.** `WebGpuAccelerator.IsAvailable`/
`DeviceDescription` probe and cache the device once; `TryEnable(architecture)`/
`Disable(architecture)` point that architecture's analyzer at the GPU device for its
next construction, via the existing `ConfigureSession` hook — no other call site
changes. Desktop-only RIDs (win-x64, win-arm64, linux-x64, osx-arm64 — no Android), so
it's a separate package, not folded into `Core.Analysis`: a mobile consumer never sees
it or its native binary.

**Two new FP16 models.** Re-exported fresh from the PyTorch/HF Transformers source
checkpoints — not converted from the existing FP32 ONNX, which doesn't work for these
architectures (their detection-head postprocessing hits real bugs in post-hoc ONNX
FP16 conversion tooling; see `tools/onnx-fp16-export/README.md` for the full story).
Both are drop-in replacements for their FP32 counterparts, same tensor I/O contract:
[`stefanj0/docling-layout-heron-fp16-onnx`](https://huggingface.co/stefanj0/docling-layout-heron-fp16-onnx)
and
[`stefanj0/PP-DocLayoutV3-FP16-ONNX`](https://huggingface.co/stefanj0/PP-DocLayoutV3-FP16-ONNX).
Measured ~9.5× (Heron) / ~7.3× (PP-DocLayoutV3) speedup on a laptop-class GPU,
validated against the real analysis pipeline including reading order, not just box
positions. `PP-DocLayout-S` has no FP16 export — no PyTorch/HF source checkpoint
exists to re-export from.

**Accelerator-aware routing.** `LayoutModelRegistry.Resolve(architecture,
AcceleratorPreference)` / `.DefaultFor(accelerator)` route to the right descriptor —
CPU gets INT8/FP32, GPU gets FP16 where one exists, falling back to the CPU descriptor
for PP-DocLayout-S rather than failing. `download-model.sh` gets `heron-fp16`/
`ppdoc-fp16` targets, folded into `all`.

**Reference consumer — `MarkdownExportService`.** `MarkdownExportOptions.Accelerator`
(default `Cpu`, unchanged behaviour) is the working example of the fallback shape
below.

**For the railreader2 team — what changed and how to use it:**

If you just want GPU speed with no new UI, there's nothing to do — this ships
CPU-default everywhere.

To expose it as an app setting:

1. Reference `RailReader.Core.Analysis.WebGpu` from wherever you build the
   `Func<ILayoutAnalyzer> analyzerFactory` passed into `DocumentController`
   (`RailReader.Export` already references it unconditionally as the concrete in-repo
   example — see `MarkdownExportService.BuildAnalyzer`).
2. Add an `AcceleratorPreference Accelerator` to `AppConfig`, persisted like any other
   setting.
3. When building the analyzer:
   `var descriptor = LayoutModelRegistry.Resolve(architecture, appConfig.Accelerator);`
   then, if `Accelerator == Gpu`, call `WebGpuAccelerator.TryEnable(architecture)`
   *before* resolving the GPU descriptor's path — not after, since a request with no
   device present should never try to load the FP16 file. Fall back to
   `Resolve(architecture, AcceleratorPreference.Cpu)` if `TryEnable` returns `false`,
   the GPU model file isn't downloaded, or construction still throws. See
   `MarkdownExportService.BuildAnalyzer` for the exact shape.
4. **The execution provider is fixed at `InferenceSession` construction — no live
   hot-swap.** A settings-panel toggle means disposing and rebuilding the current
   analyzer/`AnalysisWorker` (same shape as swapping layout models or toggling OCR
   mode already does).
5. **Thread safety:** if your app can construct more than one analyzer at once (e.g.
   multiple documents open in parallel, each with its own `AnalysisWorker`), hold
   `WebGpuAccelerator.ConstructionLock` for the *entire* construction sequence on every
   thread that builds an analyzer — including CPU-only construction, since it depends
   on the shared static `ConfigureSession` hook being null too. See the type doc on
   `WebGpuAccelerator` for the exact pattern; a high-effort code review of this
   feature caught this race before release (a concurrent CPU export could load onto
   the WebGPU EP, or silently downgrade a concurrent GPU export to CPU).
6. Download the new models: `./scripts/download-model.sh heron-fp16` /
   `./scripts/download-model.sh ppdoc-fp16` (or `all`).

**Caveats to carry forward:**
- `Microsoft.ML.OnnxRuntime.EP.WebGpu` is a brand-new (0.3.x) package — treat as
  early/experimental, not battle-tested, before shipping broadly.
- Benchmarks are from one dev box; GPU adapter selection wasn't independently
  confirmed. Don't treat the speedup numbers as guaranteed across hardware.

Fully additive to the public API surface: new package, new enum, new descriptors, one
new optional field with a defaulted value. Nothing existing changed signature or
behaviour.

## 0.59.0 — Fixed five-colour annotation palette, persisted per tool

Annotation colour selection previously had three separate 3-entry preset arrays
(`HighlightColors`/`PenColors`/`RectColors`) covering only 3 of the 8 colour-capable
tools — `SetAnnotationColorIndex`/`GetAnnotationColorIndex` silently no-op'd for
Underline/StrikeOut/Squiggly/TextNote/FreeText. This release unifies colour selection
into one shared five-colour palette across every colour-capable tool, and makes the
selection persist through the platform's normal settings round-trip.

**For the GUI team — what changed and how to use it:**

- `AnnotationInteractionHandler.AnnotationColors` (Core, `RailReader.Core`) is now the
  *only* palette: `["#FFFF00" Yellow, "#00A000" Green, "#FF0000" Red, "#0066FF" Blue,
  "#000000" Black]`. The old `HighlightColors`/`PenColors`/`RectColors` static arrays are
  **removed** — a swatch picker referencing them by name won't compile; point it at
  `AnnotationColors` instead. It's the same 5-entry array for every tool, so one swatch
  UI component now serves all of them.
- `AnnotationInteractionHandler.ColorCapableTools` lists every tool that supports colour
  selection (Highlight, Underline, Squiggly, StrikeOut, Pen, Rectangle, TextNote,
  FreeText) — iterate this instead of hardcoding which tools get a swatch row.
  `SetAnnotationColorIndex`/`GetAnnotationColorIndex` now work for all eight (previously
  3); calling them for a non-colour tool (Eraser/None/TextSelect) is still a safe no-op.
- **Persistence is new and is opt-in wiring, not automatic** — Core never writes to disk,
  so the GUI must still do the save step:
  - After the user changes a colour (`SetAnnotationColorIndex`), snapshot the live
    selection into `AppConfig` and save it:
    `appConfig.SetAnnotationColorIndices(controller.Annotations.ColorIndices); appConfig.Save();`
    — the same shape as every other setting.
  - `AppConfig.ToCoreSettings()` now carries the saved selection through automatically
    (`CoreSettings.AnnotationColorIndices`); nothing else to wire for *loading* it back,
    since `DocumentController`'s constructor and `OnConfigChanged` already apply it to
    `Annotations` for you.
  - A config file with no saved selection (including every config written before this
    release) round-trips unchanged — each tool keeps its historical default hue
    (Highlight/TextNote → Yellow, Underline/Squiggly → Green, StrikeOut/Pen → Red,
    Rectangle → Blue, FreeText → Black), so no user-visible colour change on upgrade.
- `PdfAnnotationReader`'s fallback colours (used only when a PDF-native annotation has no
  readable `/C`) were reconciled to the same five values, so a re-displayed annotation
  without stored colour now matches something the palette can actually reproduce.
- Fully additive to the public API surface: new members only, no signature changes to
  anything that survived. The removed 3-wide arrays are the one breaking edit — grep for
  `HighlightColors`/`PenColors`/`RectColors` in the desktop app before upgrading.

## 0.58.0 — abandoning a scanned page now stops the inference, not just the queue

0.57.0 could abandon an analysis request, but only between stages: RapidOcrNet's `Detect` was one
monolithic ONNX run, so a page already inside it ran to completion. That limit was documented as
inherent. It no longer is — the upstream change that removes it
([BobLd/RapidOcrNet#35](https://github.com/BobLd/RapidOcrNet/pull/35), then #37) has shipped, and
this release takes it.

RapidOcrNet moves from 3.0 to **4.0.1**, and `RapidOcrService` hands its `CancellationToken`
straight to `Detect`/`DetectBoxes`. The engine sets ONNX Runtime's `Terminate` flag, which the
executor reads as it walks between kernels, so an inference already running stops rather than
having to be waited out. That reaches the detector pass too — ~15 s at the PP-OCRv6 Medium tier —
which no amount of between-lines checking could have touched.

Measured on the reporter's scan at the Medium tier, on a deliberately busy machine:

| | wall clock |
|---|---|
| full pass, uncancelled | 261 s |
| cancelled 2 s in | **4.9 s** |

Nothing else changed: the upgrade is source-compatible, and no in-tree call site needed an edit
beyond passing the token. Paired interleaved runs of `tools/ocr-cost-probe` against 3.0 show no
cost difference — within-branch variance exceeded the between-version difference on both tiers
measured.

Note the API this rests on is the sync one. Upstream also added `DetectAsync`, but its
cancellation is built on `Terminate` rather than `InferenceSession.RunAsync` precisely so it keeps
working on a single-threaded session — which `OcrSessionOptions` can produce, since it clamps
intra-op threads to the core count. Our synchronous `IOcrService` needs no async surface to get
full preemption.

## 0.57.0 — one OCR'd page no longer stalls analysis for every open document

Fixes [#100](https://github.com/sjvrensburg/RailReaderCore/issues/100).

With `OcrMode.Full` and the PP-OCRv6 Medium pack, opening a two-page scan alongside an unrelated
paper froze all layout analysis for over two minutes. `AnalysisWorker` ran one loop over one
queue with OCR inline ahead of inference, so the scanned page occupied the only worker for its
entire recognition and every other request — including 1 s layout analyses for a different
document — waited behind it.

The new `tools/ocr-cost-probe` measures where the time goes. On the reporter's own scan (a
34-line page at 1920 px, best of two passes, 20 cores):

| Model set | detect (`Lines`) | recognise | full (`Full`) |
|---|---|---|---|
| PP-OCRv5 Latin (bundled) | 0.8 s | 1.0 s | 1.8 s |
| PP-OCRv6 Tiny | 1.6 s | 0.7 s | 2.3 s |
| PP-OCRv6 Small | 2.6 s | 1.9 s | 4.5 s |
| PP-OCRv6 Medium | **15.3 s** | **52.2 s** | **67.5 s** |

Small → Medium is a ~15× wall-clock jump for a 4.5× download, and `OcrMode.Lines` is no refuge
at Medium — its detector alone is 15 s. The intra-op thread cap is not the bottleneck: 4 → 16
threads moves the full pass 71 s → 63 s, and makes detection worse.

Five changes. None makes recognition itself faster; they stop it blocking, repeating, happening
speculatively, or being invisible in the API.

- **OCR and layout inference now run on separate threads.** `AnalysisWorker.Submit` routes each
  request to the stage it needs: a page that arrives with char boxes goes straight to inference
  and never queues behind a recognition pass. Page N's OCR overlaps page M's layout analysis, so
  an unrelated document keeps analysing throughout. Results no longer arrive in submission order
  — nothing downstream depended on it, since every result carries its own (file, page, params)
  key. Two limits remain by design: a second scanned page still waits for the first (the OCR
  stage is one thread), and read-ahead is gated on `AnalysisWorker.IsIdle`, which covers both
  stages — so the layout stage does not speculatively fill in while a recognition runs.
- **Recovered OCR text is reused instead of re-recognised.** The submission paths hand back the
  char boxes an earlier pass produced, so a page is only ever recognised once. The measured skew
  rides along on the new `AnalysisRequest.OcrSkew` / `AnalysisResult.OcrSkew`, and the
  `DeskewOcrLines` gate moved to where the shear is *consumed* rather than where it is measured
  — so toggling deskew now re-runs layout analysis alone (~1 s/page) instead of full recognition.
  Toggling `OcrMode` still discards the text, because that changes what recognition would produce.
- **Background read-ahead no longer triggers OCR.** Read-ahead is speculative and recognition is
  not a speculative-sized cost — the window is `BackgroundAnalysisWindowPages` (12) on either
  side of the reader, so a scanned document would have committed the engine to two dozen pages of
  it. Such pages are left to the on-demand path. With OCR off, nothing is skipped and read-ahead
  behaves exactly as before.
- **Requests can be abandoned.** `AnalysisRequest.Cancellation` carries a token — the submitting
  document's own lifetime token, wired through all three submission paths — so closing one tab
  stops that tab's queued analysis instead of the worker grinding through minutes of recognition
  for a document that is gone (its result was discarded on arrival anyway). An abandoned request
  releases its in-flight key, so it can never strand `IsInFlight`/`IsIdle`. Two limits are
  inherent: cancellation is observed at **stage boundaries** — RapidOcrNet's `Detect` is one
  monolithic call, so a request already inside it runs to completion — and it is deliberately
  **not** wired to navigation, because analysis for a page the reader has left is still cached and
  still wanted.
- **Recognition cost is now advertised.** `OcrModelDescriptor` gains `RelativeDetectionCost` and
  `RelativeRecognitionCost` (PP-OCRv6 Tiny = 1), plus a derived `RelativeFullCost` blending them
  in the proportion a dense page actually spends in each stage. Download size was the only cost
  signal a picker had, and it is actively misleading: Medium is 23× Tiny's bytes but ~79× its
  recognition. The two components are split because they map onto `OcrMode.Lines` vs `Full`.

Alongside them, `OcrModelLocator` now finds downloaded model packs from a binary running out of
its own output directory. Its search climbed only three levels from the working directory, but a
build output sits at `bin/<config>/<tfm>` under a project under the source-tree root — five — so
anything launched from that directory (a test host, an IDE run, `dotnet <dll>`) could not see a
`models/` directory at the root. The failure was silent: the bundled PP-OCRv5 set resolves beside
the binary, so nothing looked broken, while every opt-in PP-OCRv6 pack was invisible. Its own
test had therefore never run. The search now climbs from the app's directory as well as the
working directory, and a root still only matches when the exact file is present under it.
`LayoutModelLocator` had the same shallow climb and is fixed to match — no test depended on it,
so nothing was visibly broken there, but a layout model at a source-tree root was equally
invisible. Its probe order is unchanged, so an app-local model still wins over a user-directory
or source-tree copy.

**Breaking:** `OcrModelDescriptor`'s constructor takes the two new cost parameters, with no
defaults — a plausible-looking default would let a third-party descriptor silently claim to be as
cheap as the baseline. Consumers that only read `OcrModelRegistry` are unaffected.

Otherwise additive: `AnalysisRequest`/`AnalysisResult` gained optional trailing parameters and no
existing signature changed, so a consumer that does nothing gets the fix.

## 0.56.1 — Markdown export no longer leaks PDFium's soft-hyphen marker

Fixes [#101](https://github.com/sjvrensburg/RailReaderCore/issues/101).

PDFium's text layer signals a soft-hyphen join in band: a word the producer split across a
line break (`inter-` / `pretable`) comes back as `inter` + **U+0002** + `pretable`, with no
hyphen. That is a useful signal on a *text-extraction* API — a consumer that wants the
distinction can act on it — and `IPdfTextService.ExtractPageText` still reports it unchanged.

`RailReader.Export` was passing it straight through to Markdown, which is output meant for
humans. Because U+0002 is unprintable, the export *looked* like it said `interpretable`
while containing no such string: neither `grep` nor a reader's Ctrl-F found the word, and
anything that quotes text back out of the export (RailMark's `--apply-markup` agent loop)
carried an invisible control character into the quote or dropped it and no longer matched.

Markdown generation now strips the invisible-control class — C0/C1 controls other than tab,
LF and CR, DEL, and the soft hyphen U+00AD — from every path that puts extracted text into
the document: block text, plain-text pages, outline headings, markup-covered text, and
annotation comments. Tab and the line breaks carry real layout and are untouched. No API
change; the fix is in the renderer, not the text-service contract.

## 0.56.0 — Automatic deskew for OCR'd scanned pages

0.54.0 and 0.55.0 fixed the *glyph* boxes on a skewed scan. This fixes the *grouping* built on
top of them, which was the other half of the same defect.

Every grouping step in line detection is an orthogonal projection onto page-Y — glyphs are
sorted and clustered by mid-Y, lines merge when their vertical bands overlap. Skew is exactly
the transformation those steps are blind to. On tightly-set body text (line pitch ~1.4× the
glyph height, ordinary for single-spaced book text), two degrees off square is enough for one
printed line's mid-Y to drift further across the column than the gap to its neighbour: the sort
interleaves glyphs from different lines and the greedy split can no longer find the boundaries
between them. A paragraph comes back as one or two enormous rail units.

- **The angle was already being measured and thrown away.** RapidOcrNet fits a minimum-area
  rectangle to every detected line; `RapidOcrService.Bounds()` collapsed it to an axis-aligned
  box on the spot. `QuadMetrics` now reads the baseline direction and the true perpendicular
  height out of that rectangle, ordering-independently, and `SkewEstimator` (new, public, in
  Core — pure geometry, no engine dependency) aggregates them by length-weighted median.
- **Correction is a shear applied inside grouping only.** No pixels are rotated, no coordinate
  round-trip. `DetectLinesFromChars` sorts and clusters on a deskewed mid-Y; `NormalizeLines`
  sorts and applies its 50%-overlap merge in the same space (without which it would immediately
  re-fuse what the clustering had just separated). Membership tests and the median-height
  threshold stay raw, since the block box is raw and heights are shear-invariant.
- **`OcrPageMapper` deflates each line box to its true rotated height**, removing the
  `width × sin(angle)` inflation — on a 400 pt line, 1° adds ~7 pt of phantom height, which is
  by itself enough to push adjacent bands past the merge threshold. The substitution is exact:
  the axis-aligned bound of a rotated rectangle is centred on that rectangle's own centre.
- Bounded at **±5°, one angle per page**, behind a confidence gate (≥8 measured lines, ≤1.5°
  spread) and a 0.15° dead band that snaps near-upright pages to exactly zero. The shear is the
  exact identity at zero, so an unconfident or square page follows precisely the code path it
  followed before this existed.

**Additive.** New `CoreSettings.DeskewOcrLines` (default on) and `DocumentController.DeskewOcrLines`;
`AnalysisWorker.DeskewEnabled`; trailing `skewTan` parameters on `BlockPostProcessor.PostProcess`
and `LineDetector.DetectLines`; `OcrLine.Angle`/`TrueHeight` and `OcrPage.SkewAngle`. No existing
signature or behaviour changes — the full suite passes unchanged, which is the zero-skew identity
claim under test. No `AppConfig` schema bump: a config written before this keeps the field's
initialiser, which is the intended value.

Verified against the reporter's own scanned `test.pdf` from railreader2#209 (two pages, no text
layer, rasterised at 1920 px):

| page | measured lines | raw median | IQR | estimate | lines corrected / uncorrected |
|------|---------------|-----------|-----|----------|------------------------------|
| 0 | 33 | 0.00° | 0.15° | 0.00° (dead band) | 33 / 33 — no change |
| 1 | 43 | 0.72° | 0.18° | 0.72° | 42 / 38 — **+4 recovered** |

Page 0 is genuinely square and correctly no-ops; page 1 carries a real rigid skew whose 0.18°
interquartile spread is exactly the tight agreement a rotated sheet produces.

Note 0.72° is enough to cost four lines. Misgrouping starts once a line's drift across the
column, `width × tan(θ)`, passes one of two thresholds — the median glyph height, past which a
single line *fragments* into several bands, or the line pitch, past which neighbouring lines
*merge*. Which one you meet depends on the page's proportions rather than on the angle: long
lines fragment, short tightly-set lines merge, and real book text (small glyphs, wide column)
crosses below 1° either way. Synthetic pages at larger text need several degrees, which is why
the real-scan case above is the one that matters.

Known limitations, all deliberate:

- **Needs OCR.** The only estimator is the detector's quads, so `OcrMode.Off` leaves the
  pixel-projection fallback uncorrected. A page with its own text layer was never skewed.
- **`LineInfo` stays axis-aligned.** A skewed line's ink at the two ends sits up to
  `width × tan / 2` outside its reported band, which line-focus blur and line highlight will
  show. Padding the band to cover it would reinstate exactly the inflation that fuses lines; a
  real fix needs an angle on `LineInfo` itself.
- **Table interiors are not deskewed.** `AssignCells` row bucketing, the column-band pooling and
  `DetectColumnGrid`'s vertical run walk all keep their axis-aligned assumptions. Correcting the
  columns without the rows is half a fix, so the three move together in a follow-up.
- **One angle per page.** A badly-bound book scan whose two columns are skewed differently gets
  the median of the two; more often the dispersion gate rejects it outright.

## 0.55.0 — OCR char-box vertical tightening (railreader2#209 follow-up)

A GUI smoke-test of 0.54.0 against the reporter's own `test.pdf` surfaced a second, more severe
symptom of the same root defect: rail mode's "Line" counter merged whole paragraphs (34 real
printed lines) into 1-2 giant rail lines, and a multi-line drag selection collapsed to a single
oversized highlight rect covering the merged span — this is very likely what earlier looked like
an unreproducible "multi-line selection collapses to one line" report.

- Root cause: every character in an OCR-recognised word inherited the *word's* full Top/Bottom
  as its own vertical extent (RapidOcrNet reports no intra-word glyph vertical position), close
  to the full line height. Two consumers cluster characters into lines by vertical position on
  the assumption that a character's own height is small relative to the gap between lines — true
  for real PDFium glyph boxes, false here: `LineDetector.DetectLinesFromChars`'s median-height
  split threshold and `AnnotationInteractionHandler`'s vertical-overlap line grouping both merge
  adjacent real lines whenever a scan's line spacing is tighter than its (inherited) line height
  — common in single-spaced book text.
- `CharBoxTightener` (0.54.0's horizontal-only fix) now also tightens `CharBox.Top`/`Bottom` to
  each glyph's own ink extent, scanning vertically within the already horizontally-tightened
  column window so a neighbour's ink can't leak in. Same non-regressive, shrink-only contract as
  the horizontal axis. Neither `LineDetector` nor `AnnotationInteractionHandler` needed to
  change — both were already built and tuned against real per-glyph vertical extents.
- Verified against the reporter's `test.pdf`: the FOREWORD paragraph's rail-line count went from
  2 (pre-fix) to 31 (of 34 real printed lines); a full-text `BuildHighlightRects` selection over
  4 tightly-spaced synthetic lines went from 1 merged rect to 4 separate ones. New
  `OcrLineSegmentationRegressionTests` (checked against the pre-fix code first, to confirm they
  actually catch the regression) plus 3 new `CharBoxTightenerTests` covering the vertical shrink,
  never-grow, and no-ink-fallback behaviours; 2 existing tests adjusted for the extended contract.

## 0.54.0 — OCR char-box pixel tightening (railreader2#209)

Follow-up to 0.53.0's investigation: OCR selection/highlight boxes visibly didn't hug individual
glyphs on real scanned pages (confirmed against the reporter's own attached scan) — traced to
RapidOcrNet's own per-character box-width estimate, a shared line-level average rather than a
per-glyph measurement, which clean rendered-text testing hadn't exposed.

- New internal `CharBoxTightener` (`RailReader.Core.Ocr.RapidOcr`) snaps each recognised
  character's box horizontally to the ink it actually contains, via the same column-wise
  dark-pixel-projection idiom `LineDetector.DetectColumnGrid` already uses for vertical-rule
  detection. Wired into `RapidOcrService.ToLine`, so every `OcrMode.Full` recognition benefits
  automatically — no consumer-visible API change.
- Strictly non-regressive by construction: a box can only shrink toward its own original
  estimate, never grow past it, and any window with no usable ink (or an implausibly small
  result) is left untouched.
- Verified against the reporter's attached scan (before/after box-overlay comparison, both a
  large heading and ordinary body-text paragraphs) and with deterministic synthetic-pixmap unit
  tests (`CharBoxTightenerTests`) covering the shrink, never-widen, no-ink-fallback, and
  degenerate-result-fallback behaviours.

## 0.53.0 — Stale text selection fix + multilingual OCR model registry (railreader2#209)

A user (railreader2#209) reported that selecting scanned-page text left a highlight box drawn
on screen after turning the page, and that OCR-based selection/highlighting only reads Latin
script well. Both addressed on the Core side.

- **Fix**: `AnnotationInteractionHandler.SelectedText`/`TextSelectionRects` are page-local
  geometry but were only cleared on a tool switch or a new selection drag — never when the
  page itself changed, so the UI kept redrawing the previous page's highlight rects. New
  `AnnotationInteractionHandler.ClearTextSelection()` is now called from
  `DocumentController.RaisePageChanged` whenever the *focused* viewport's page changes (every
  page-change path funnels through that one chokepoint, including auto-scroll/animation page
  turns). Additive method, no signature changes.
- **New**: `OcrModelDescriptor` / `OcrModelRegistry` (`RailReader.Core.Ocr.RapidOcr`) catalogue
  the PP-OCRv6 Tiny/Small/Medium recognition model sets — RapidOCR's multilingual recognizers
  ("Latin + CJK and more") — alongside a new `scripts/download-ocr-model.sh` to fetch them. The
  bundled default (PP-OCRv5-Latin, still what `RapidOcrService` uses with no arguments) only
  recognizes Latin-script text; a scanned CJK/Cyrillic/etc. page previously read back as
  garbage or empty even though the shared detector still finds the text regions. Pass a
  registry entry's `ModelSet` into `RapidOcrService`'s existing `RapidOcrModelSet?` constructor
  parameter to opt in — the seam already existed, this is the missing catalogue + fetch path
  for it. Download URLs and SHA-256 hashes are sourced from RapidOCR's own model manifest and
  were independently verified (downloaded and re-hashed, not trusted from the manifest text
  alone). Fully additive; no existing API changed.
- Also investigated and confirmed real (via a visual char-box overlay against the reporter's
  own attached scan): OCR selection boxes visibly don't hug individual glyphs on real scanned
  body text, traced to the underlying RapidOcrNet recognizer's own box-width estimate, not a
  Core bug. A proper pixel-level tightening fix is scoped and tracked separately (not in this
  release). Two further symptoms from the same report — a selection box surviving after
  deleting an annotation and re-adding one, and multi-line selection sometimes collapsing to a
  whole line — were root-caused to the `railreader2` GUI layer (a z-order render cache with a
  stale count-based invalidation check, and no reproducible cause found in Core's selection
  geometry respectively), not this repository; flagged here for the GUI-side follow-up rather
  than as separate issues on that repo.
- `.gitignore`: `models/*.onnx`/`models/*.model` were non-recursive globs that didn't cover the
  new `models/v6/` nesting the OCR download script writes to — widened to `models/**/*.onnx`
  etc. (also now excludes `models/**/*.txt` for the recognizer dictionary files).

## 0.52.1 — Per-page export failure isolation

A page-level exception during Markdown export (a malformed layout block, a transient VLM
error, a pdfium quirk specific to that page) aborted the entire document export with no
indication which page it stopped at. `MarkdownExportService.ExportAsync` now catches per-page
and inlines an error marker so the rest of the document still exports.

## 0.52.0 — Configurable layout tuning (#89)

The model-agnostic thresholds in `LayoutConstants` were compile-time `const`s, so a
consumer could not lower the detection confidence threshold (or any of the others)
without forking the library. They are now overridable per instance, through two records
split along the seam that consumes them.

- New `LayoutDetectionTuning` (Core, `RailReader.Core.Services`) — `ConfidenceThreshold`,
  `NmsIouThreshold`, `MinDetectionSizePx`. All three ONNX analyzers (`LayoutAnalyzer`,
  `PPDocLayoutSLayoutAnalyzer`, `HeronLayoutAnalyzer`) take one as an optional constructor
  parameter and apply it to confidence filtering, NMS, and the minimum-detection-size
  rejection.
- New `LineDetectionTuning` — `DarkLuminanceThreshold`, `DensityThresholdFraction`,
  `MinLineHeightPx`, the raster thresholds of the pixel-projection line fallback and the
  vertical-rule scan. Accepted as an optional parameter by `LineDetector.DetectLines`,
  `BlockPostProcessor.PostProcess`, the `AnalysisWorker` constructor, and
  `DocumentController.InitializeWorker`.
- They are separate types on purpose: each seam ignores the other's values, so a single
  record would let a caller set a detection threshold on the worker and have it silently
  do nothing.
- Each property defaults to the corresponding `LayoutConstants` constant, so
  `LayoutDetectionTuning.Default` / `LineDetectionTuning.Default` reproduce the built-in
  behaviour exactly; derive a variant with
  `LayoutDetectionTuning.Default with { ConfidenceThreshold = 0.25f }`.
- `LayoutConstants` is unchanged and remains the source of the defaults.
- Fully additive — every new parameter is optional and defaults to today's behaviour.

## 0.51.0 — Rail-mode camera stranding fix

Rail-mode camera snap (line advance, backward edge-hold, zoom-restore) could strand a
short/narrow line far outside the viewport when it was chunk-merged with a much wider
neighbouring block, forcing a long manual scroll to find the line.

- `RailNav`'s snap-target computation (`ComputeTargetCamera`, `StartSnapToCurrentEnd`,
  `StartSnapPreservingPosition`) derives its horizontal target from the chunk/block union
  rather than the current line, so a line whose own bounds diverge enough from that union
  could land off-screen. New `KeepLineInFrame` nudges the target back so the current line's
  own bounds stay within the viewport, correcting both a rightward strand (forward
  line-advance) and the mirror-image leftward strand (backward edge-hold).
- Behaviour-only fix, no public API change.

## 0.50.0 — Vector table rules, model-free layout, cached page rendering

The rest of the survey of BobLd's PDF ecosystem (see 0.49.0), plus a high-effort review pass over
both releases' code. Suite grew 979 → 1056 tests.

### Exact table column grids from the page's vector rules

`DetectColumnGrid` infers column separators from long dark pixel runs, which is bounded by the
analysis pixmap's resolution and can be fooled by anything else dark and tall. Where a backend
can read page paths, the separators are simply known.

- **New optional Core seam `IPdfRulingService`** (+ `PageRulings`, `RulingSegment`), implemented
  by `RailReader.Core.PdfPig`'s `PdfTextService`. Adapted from tabula-java's object extractor:
  stroked or filled subpaths made only of straight segments become rulings; curves and diagonals
  are ignored; near-duplicates merge, so a hairline drawn as a thin filled rectangle (which
  contributes both long edges) reads as one rule.
- **Discovered by cast, not by wiring.** Core tests whether the platform's `IPdfTextService`
  also implements `IPdfRulingService`, so a consumer gains exact grids with no factory or
  constructor change. `GatedPdfPigTextService` forwards it, which is what keeps the capability
  reaching the Skia/PdfPig backend.
- `LineDetector.DetectColumnGridFromRulings` takes precedence over the raster scan.
- **Both backends implement it.** `Core.Pdfium`'s `PdfTextService` reads the page's object list
  through new path P/Invokes (`FPDFPage_GetObject` / `FPDFPath_GetPathSegment` / …), descending
  into form XObjects with their matrices composed — a table drawn inside a form is invisible to
  `FPDFPage_GetObject` alone, which is common in LaTeX and Word output. PDFium reports path
  points in each object's own space, so the object matrix is applied before anything else;
  without it, rules land wherever the identity transform happens to put them.

### Table rows from horizontal rules

Char clustering finds *text lines*, which is right for prose and wrong for a table whose cells
wrap: a two-line cell became two rail rows, the second looking like a row with content in one
column only, and cell navigation stepped through the phantom. `LineDetector.MergeRowsByRulings`
now fuses the lines sharing a band between two horizontal rules into one row.

- Gated band by band on the rules being dense enough to delimit rows rather than sections: a
  band holding more than `MaxLinesPerRuledRow` (3) lines keeps its own text lines while the rest
  of the table still merges. A booktabs-style table (a rule above, below and under the header) is
  left exactly as it was rather than collapsing its body into one row.
- A rule must cross at least half the table's width to cut a row, so a single header cell's
  underline — or a neighbouring block's rule clipped into this one — cannot.
- Table blocks only; prose under a page rule keeps its per-line stepping.

### Grids are now checked against the content they claim to cut

`LineDetector.GridMatchesGlyphs` rejects a candidate grid unless most rows spread content across
more than one column, some row populates a fair share of them, and the rows that straddle the
boundaries outnumber the rows that contradict them (content the glyph-gap split would have
divided, landing entirely inside one column). A figure border or a shaded code block can no
longer hand the reader columns that cut nothing, while one total or footnote row sitting in a
single column no longer vetoes a grid the rest of the table corroborates. Applies to raster and
vector grids alike. Adapted from tabula-java's `isTabular` ratio test.

### `TextLayoutAnalyzer`: layout with no model at all

A pure-geometry `ILayoutAnalyzer` in Core — no ONNX Runtime, no weights, no native dependency —
that recovers blocks from the text layer by bottom-up grouping. Gives a web or low-end mobile
build a working rail pipeline out of the box, and any build a fallback when the model is missing.
Borrows Docstrum's central idea (via PdfPig's implementation and CalyPdf's optimised port):
thresholds come from the page's own nearest-neighbour spacing distribution, so the same code
handles a dense journal page and a large-print book.

Stated limits: every block is `BlockRole.Text` (no model, no classes), so role-keyed features —
table-row reading, cell navigation, figure framing, auto-scroll stop classes — do nothing; and it
needs a text layer, so a scan yields nothing unless OCR supplied one.

### Rendering: pages are recorded once, replayed per render

`PdfPigSkiaPdfService` now caches each page as an `SKPicture` (bounded, 8 pages, LRU) and
rasterises from it, instead of re-parsing the content stream on every render. Parsing is the
expensive half of rendering and does not depend on scale, so a rail reader — which re-renders one
page constantly through zoom steps, the DPI state machine, thumbnails and the analysis pixmap —
stops paying it repeatedly. Measured 1.34–1.49× on a text-heavy page (paired interleaved runs).
Output is pixel-equivalent to the previous path, verified against the direct renderer on both an
upright page and the `/Rotate` fixtures.

### PdfPig text extraction no longer parses the same page twice

`GetTextRangeRects` derives its rects from a full page extraction, and its caller has almost
always just read that page's text — so search highlighting paid ~0.4 s of extraction twice per
page. A single-entry memo (keyed by byte-array identity, page, rotation and password) removes the
repeat with no change to what either call returns.

### Review pass: ten fixes across the OCR and table work

A high-effort multi-agent review of everything in 0.49.0 and 0.50.0 (four finder angles, an
independent adversarial verifier per candidate location). All ten confirmed findings are fixed
here, with 14 regression tests.

**The OCR pipeline's cache had four holes, all of the same shape — text recovered at real cost
with no second chance to recover it.**

- **`DocumentController.OcrMode` is no longer a bare flag flip.** It only steered requests the
  worker had yet to receive, and an analysed page is never resubmitted — so a scanned document
  read with OCR off kept its textless blocks for the rest of the session no matter what the
  user changed. The setter now drops the cached analysis and OCR text of every page found to
  have no text layer of its own, and resubmits the views sitting on them. Pages *with* a text
  layer are untouched, so toggling on a digital document costs nothing.
- **An empty re-extraction no longer overwrites OCR text.** Re-prepping a scanned page (new
  analysis params, a second pane) extracted the same nothing it did the first time and cached
  it over what OCR had recovered. `SetOcrText` already guarded this collision from one side;
  the extraction side now guards it too.
- **OCR text is pinned against page-cache eviction.** Navigating away from a scanned page and
  back left it permanently blank for search, export and reading position: eviction dropped the
  text while the retained analysis cache prevented the only submission that would re-run OCR.
- **Search now finds OCR'd pages.** Highlight rects were resolved through
  `IPdfTextService.GetTextRangeRects` against the (empty) real text layer, and every match with
  no rects was discarded — so a page the app had just transcribed reported no matches at all.
  `SearchService` falls back to the cached `PageText`'s own char boxes, one rect per line-run.

**Analysis input**

- **`PageText.DedupedCharBoxes` no longer deletes real characters.** The duplicate tolerance was
  a third of the glyph box's *larger* extent, which for a tall narrow glyph exceeds the
  character's own advance: in 11 pt Helvetica the second 'l' of "all", "well", "will" was
  dropped as a fake-bold repeat. The tolerance is now applied per axis against that axis's
  extent. Since 0.49.0 these boxes are what feeds `RunAnalysis` / `AssignOrder` /
  `BlockPostProcessor`, so the loss was biasing every statistic derived from the glyph
  population, not just the extracted text.
- **The dedup pass is no longer quadratic in a character's page-wide frequency.** Candidates are
  bucketed by `(character, Y-band)` with the search span derived from the tolerance, instead of
  every 'e' on the page being compared against every other. It runs on the UI thread.

**Layout and tables**

- **`TextLayoutAnalyzer` no longer emits one block per line on multi-column pages.** Line pitch
  was the median delta between consecutive lines in Y order, which on two columns is half real
  leading and half the sub-point stagger between the two columns of one visual row — the median
  collapsed to ~1 pt and no two lines could ever join a block. Each line is now paired with the
  nearest line below it that shares its column.
- **A booktabs table with a top and bottom rule no longer fuses its body into one row**
  (see above — the guard is now per band, not an average over bands, so empty bands can't buy
  budget for an over-full one).
- **One atypical row no longer discards a correct ruled column grid** (see above).

**Backend cost**

- **Vector rulings are cached per (page, rotation).** All three analysis-submission paths called
  `ExtractRulings` for the same pages with nothing cached, and on the PdfPig backend that is a
  second full document open and content-stream parse on top of text extraction, holding the same
  gate that serialises rendering — and synchronously on the UI thread in the background path.

Measured, and deliberately *not* done: porting CalyPdf's text-only content parser. Extraction cost
divides roughly into glyph processing (~27%), PdfPig's word grouping (~38%) and our own
`BuildPageText` (~35%), with `PdfDocument.Open` at ~1.5%; doubling a page's vector content changed
letter-extraction time by less than measurement noise. The parser targets the one bucket that
turned out not to matter.

## 0.49.0 — OCR for scanned pages, unruled table columns, duplicate-glyph filtering

Three borrows from BobLd's PDF ecosystem ([RapidOcrNet](https://github.com/BobLd/RapidOcrNet),
[tabula-sharp](https://github.com/BobLd/tabula-sharp), [CalyPdf](https://github.com/CalyPdf/CalyPdf)),
each closing a gap in how RailReader handles real-world documents. Suite grew 937 → 979 tests.

### New package: `RailReader.Core.Ocr.RapidOcr`

RailReader had no OCR path, so a scanned PDF lost char-clustering line detection, the
reading-order text tie-break, table cells, search, Markdown export, and VLM grounding — five
separate degradations with one root cause. All of them consume a `PageText`, so recovering
one repairs all of them without touching any of those algorithms.

- **New Core seam `IOcrService`** (+ `OcrMode`, `OcrPage`, `OcrLine`). Core gains no
  dependency; the engine lives in the new sibling package, backed by PaddleOCR PP-OCR ONNX
  models via `RapidOcrNet` (Apache-2.0).
- **Three modes.** `Off` (default, unchanged behaviour); `Lines` — detection only, giving rail
  mode real line geometry instead of pixel projection, for the cost of the detection model
  alone; `Full` — adds per-line recognition, so a scanned page takes the same char-clustering,
  table-cell, search and export paths as a born-digital one.
- **Runs on the analysis worker**, reusing the pixmap already rendered for the layout model
  (no extra rasterisation) and only for pages that arrive with no char boxes. Accuracy tracks
  that pixmap's size — pair `Full` with PP-DocLayout-S (1920 px) rather than the 800 px models.
- **Wired via `DocumentController.InitializeWorker(…, ocrServiceFactory, ocrMode)`**; the mode
  is settable at runtime through `DocumentController.OcrMode` / `AnalysisWorker.OcrMode`.
  Recovered text is cached as the page's `PageText`, so search and export see it.
- **Failure is contained.** A model that will not load records `AnalysisWorker.OcrStartupError`
  and leaves layout analysis working; a page OCR cannot read still gets analysed.
- Conservative ORT defaults (intra-op ≤4 threads, arena off, sequential) mirror
  `Core.Analysis` rather than inheriting RapidOcrNet's all-cores/arena-on defaults.
- The PP-OCRv5 Latin models (~14 MB) ship with `RapidOcrNet` and are copied into consumers'
  build and publish output by a `buildTransitive` target in this package — RapidOcrNet's own
  copy target reaches direct references only.

### Unruled tables get shared column bands

`LineDetector` split each table row's glyphs independently, so a row with a blank cell, a
merged cell or a short entry produced a different cell count and different spans than its
neighbours — column *k* meant something different on every row and cell navigation drifted
sideways while stepping down. Rows' glyph runs are now pooled and merged into shared bands
(the same outcome `DetectColumnGrid` already got from ruling lines), so blanks become empty
navigable cells at the right index. Adapted from tabula-java's stream-mode column detection.

- Applies only when the evidence is there: ≥3 bands, and more than half the contributing rows
  showing multiple runs. Otherwise the per-row split runs exactly as before.
- Rows whose single run spans ≥80% of the block (headings set inside the table body) are
  excluded from band construction — they straddle every column and would collapse the grid.
- **Behavioural:** for an unruled table that qualifies, `LineInfo.Cells` are now contiguous
  column bands covering the block rather than boxes hugging each row's glyphs — matching what
  the ruled path has produced since 0.39.0. Cell *content* membership is unchanged; the
  geometry now includes the gutters, which is what gives a blank cell somewhere to live.

### Duplicate overlapping glyphs are filtered before analysis

Producers fake bold (and drop shadows) by stroking a glyph several times at sub-pixel offsets.
Those repeats are real text-layer entries, and they biased the median char height behind the
line-split threshold and the 90th-percentile anchor behind the table cell-gap threshold.

- **New `PageText.DedupedCharBoxes`** — same character, same orientation, within a third of a
  glyph of the same place ⇒ keep the first. Computed once per page and cached; returns the
  original list when there is nothing to drop. Adapted from CalyPdf's
  `CalyDuplicateOverlappingTextProcessor`.
- `PageText.Text` and every `CharBox.Index` are untouched, so text extraction is unaffected;
  the analysis pipeline now consumes the deduplicated boxes.

## 0.48.0 — Full-codebase audit: 52 verified fixes

A 63-agent audit (9 area finders + adversarial verification of every finding) surfaced 52
confirmed issues across bugs, concurrency, performance, and tech debt; all are fixed here.
Suite grew 856 → 937 tests (932 pass + 5 visible environment-gated skips that previously
passed vacuously).

### Breaking / migration notes

- **`DocumentModel.ViewportRemoved` is now a proper `event Action<Viewport>`** (was a public
  single-slot `Action` property that host assignment could silently clobber, breaking the
  controller's dangling-focus safety net). Hosts using `+=`/`-=` are source-compatible;
  hosts that assigned with `=` must switch to `+=`.
- **`LayoutAnalyzer` (PP-V3) now throws `ArgumentException`** when a pixmap edge exceeds the
  letterbox canvas instead of silently cropping (silently wrong analysis before).
- **PP-S and Heron detection outputs shift slightly**: preprocessing now matches
  `PIL.Image.BILINEAR` byte-exactly (half-pixel centres, area-averaging downscale, Pillow's
  fixed-point arithmetic), replacing point-sampled align-corners bilinear. Validated
  byte-exact against Pillow 12.3.0 and detection-compared against the live models: Heron
  boxes move ≤1pt; PP-S improves on the 1920→480 path (footnotes/small text previously
  aliased away are now detected — output moved toward the Python `raildla` reference).
- Behavioural (intentional): `SearchService.FindAllOccurrences` returns non-overlapping
  matches; no redundant `PageChanged` fires when rail navigation exhausts at a document
  boundary; `RailNav.ComputeLineStartX/EndX` are pure queries (no longer cancel a running
  snap); `AppConfig.Load` no longer overwrites an unreadable config with defaults — it backs
  the file up to `config.json.bad` and runs on in-memory defaults.

### Rotation race family (v0.47.0 hardening)

- In-flight DPI re-renders/prefetches no longer install stale-frame bitmaps after
  `SetViewRotation`/render-quality changes (new internal `Viewport.RenderGeneration` checked
  in every marshalled completion guard and prefetch consume).
- Analysis results now carry `ViewRotation`; stale-frame results are rejected by the poll
  loop and the page is automatically resubmitted (previously `IsInFlight` suppressed the
  corrective resubmission and old-frame geometry seated the rail).
- `ScreenshotCompositor` renders in the view-rotated frame, with the annotation layer
  transformed from its rotation-0 storage frame.

### Bug fixes

- Freehand (Ink) annotations rendered a stale path after move/resize — the `SKPath` cache
  keyed on point *count* only; now keyed on point content.
- PDFium first-init hardening: removed the ABBA lock-order inversion (init is now
  double-checked under `PdfiumGate.Lock` itself — no second lock exists), made
  `PdfiumResolver.Initialize` thread-safe, and `PdfOutlineService` now calls
  `EnsureLibraryInitialized` like its siblings.
- `FPDF_LoadMemDocument` password now marshals as UTF-8 (non-ASCII passwords failed on
  Windows); link URIs are decoded as UTF-8 (were ANSI).
- The analysis worker survives per-item analyzer exceptions (one throw used to kill layout
  analysis for the rest of the session, stranding in-flight entries).
- Rail: page-skip no longer lands navigation on the previous page's geometry when the target
  page's analysis is pending (the Deferred/PendingSkip path is now reachable); deactivating
  rail (zoom-out) tears down auto-scroll; click-to-block snap pauses auto-scroll instead of
  fighting it frame-by-frame.
- Undo/redo: removing an already-absent annotation no longer corrupts the undo stack
  (`List.Insert(-1)` crash or wrong-page duplication); erasing/undoing clears stale
  selection/drag references.
- Search: user regexes run with a 2s match timeout (catastrophic backtracking used to hang
  the UI thread permanently, partial results are kept); stale matches can no longer throw
  from `GetMatchSnippet`; `CloseDocument` of a background tab no longer closes the focused
  tab's search.
- `LineDetector.DetectLinesFromPixels` clamps negative crop origins (was
  `IndexOutOfRangeException`); `ColorUtils.ParseHexColor` falls back to yellow on malformed
  hex as documented; Rectangle/FreeText pointer-move without pointer-down no longer builds a
  preview from stale coordinates; `GoToPage`'s render-failure rollback works under focus
  confinement (`RetargetFocus` flow); `SavePng` truncates existing files; screenshot
  annotations draw in z-order; VLM `TestConnectionAsync` distinguishes caller cancellation
  from timeout; `SessionOptions` no longer leaks a native handle per analyzer construction;
  `ConsoleLogger` writes are synchronized.

### Performance

- `PdfTextService`/`PdfLinkService` cache the loaded PDFium document per service instance
  (MRU-of-1, all lifetime handling inside `PdfiumGate`) — a background text sweep over an
  N-page document no longer performs N full document parses serialized against rendering.
- Note-popup layout cache is per-annotation (was single-slot, thrashing with ≥2 open notes).

### Maintainability / tests

- PdfPig backend: text/link services are now actually gated (`GatedPdfPigServices`),
  matching the documented `PdfPigGate` invariant.
- `EdgeHoldStateMachine` has an injectable clock; its tests are deterministic (no sleeps).
- `CleanupService.RunCleanup` (recursive deletion + protection rules) gained real tests
  against temp dirs; real-Acrobat interop tests skip visibly with a `RAILREADER_ACROBAT_PDF`
  env-var override instead of passing vacuously; perf benchmarks carry a
  `Category=Perf` trait; duplicated bilinear-resize geometry unified in `BilinearResampler`
  with Pillow-golden tests; duplicated annotation test helpers unified; misleading
  "incremental save" docs corrected (the writer deliberately does a full `FPDF_SaveAsCopy`
  rewrite); stale `TopDownReadingOrderResolver` references removed from docs.

**railreader2 owes:** NuGet bump to 0.48.0 + the `ViewportRemoved` `=`→`+=` migration if
applicable.

## 0.47.0 — Rotated pages and sideways tables (Phases 0–2)

Three stacked pieces of rotation support, all empirically validated against LaTeX-generated
fixtures (`tests/fixtures/rotation/`, rebuilt via `build.sh`) using an ink-coverage probe
(`tools/rotation-probe`, `tools/rotation-probe-pdfpig`) and an independent Poppler render check.

### Phase 0 — page `/Rotate` correctness (bug fix, both backends)

PDFium's geometry APIs (char boxes, text-range rects, annotation rects/quads, link rects and
destinations) return **unrotated** PDF user space, while the rendered pixmap honours `/Rotate` —
so on `/Rotate 90/180/270` pages every overlay, search highlight, and annotation was in the wrong
frame (measured ink coverage of char boxes over rendered ink: **0.000**; now **1.000** on all four
rotations, both backends). Annotations authored on rotated pages also serialised to the wrong PDF
user-space quads — a Poppler render now shows 100% of authored-highlight pixels landing on the
highlighted text on all four rotations.

- New internal `PageTransform` (Core.Pdfium): CropBox offset + unrotated size + quarter-turns,
  replacing the crop-offset/Y-flip-only transform in `PdfTextService`, `PdfLinkService`,
  `PdfAnnotationReader`/`Writer`, and `AnnotationExportService`.
- `PageDestination` gains **additive** `PageX`/`PageY` (target position pre-resolved into the
  destination page's displayed frame); `DocumentController.ScrollToDestination` prefers them and
  keeps the legacy `PdfX`/`PdfY` fallback for third-party link providers.
- Core.PdfPig: letter/annotation rects are **oriented** rectangles that come back inverted
  (Left&gt;Right) for rotated glyphs — now corner-normalised to axis-aligned boxes.
- `PdfTextService`/`PdfLinkService` now call `PdfiumResolver.EnsureLibraryInitialized()`
  defensively (first-PDFium-touch segfault in headless/library use).

### Phase 1 — manual view rotation (additive API)

For sideways scans with no `/Rotate` attribute: rotate the whole displayed page in clockwise
quarter-turns, composed on top of each page's own `/Rotate`.

- `IPdfService`/`IPdfTextService`/`IPdfLinkService` gain `viewRotation` overloads as **default
  interface methods** — existing implementations keep compiling and ignore rotation.
  `SkiaPdfService` passes PDFtoImage's `RenderOptions.Rotation` (note: explicit `Width`/`Height`
  apply to the *pre-rotation* raster — fitting uses the unrotated page size);
  `PdfPigSkiaPdfService` rotates the rendered bitmap (PdfPig has no rotation input).
- New public `ViewRotationMath` (Core): quarter-turn size/point/rect mapping helpers, usable by
  hosts (e.g. to map sidecar-annotation geometry for display while rotated).
- **`DocumentModel.ViewRotation`** (document-level — analysis/text/link caches are shared by all
  viewports of a document): setting it drops all cached geometry + rasterised bitmaps, resets the
  background queue, re-renders every viewport (prefetch dropped, focus confinement released,
  camera re-clamped) and fires `StateChanged("ViewRotation")`.
- **`DocumentController.SetViewRotation` / `RotateViewClockwise` / `RotateViewCounterClockwise`**:
  the host entry point — also resubmits analysis + lookahead per view and closes any active
  search (match rects are geometry in the old frame). Persisting the rotation is the host's job.
- **Annotation authoring is refused while `ViewRotation != 0`** (guarded at
  `DocumentModel.AddAnnotation`, warn-logged): stored annotation geometry is the rotation-0 frame,
  and authoring while rotated would corrupt it. Hosts should disable annotation tools while
  rotated; annotation *display* under rotation is host-side via `ViewRotationMath.RotateRect`.

### Phase 2 — sideways-text detection, upright VLM crops, rotate-to-read

- `CharBox` gains **`Angle`** (positional, defaulted — source-compatible): the glyph's rotation
  in the **displayed** frame, clockwise degrees normalised to {0, 90, 180, 270}, composing the
  content-stream angle + page `/Rotate` + view rotation, so 0 always means "reads upright as
  displayed". PDFium backend binds `FPDFText_GetCharAngle`; PdfPig maps `TextOrientation`
  (`GlyphRectangle.Rotation` reads 0 for most rotated glyphs and is only the free-angle
  fallback). Both backends agree exactly on the fixtures.
- New `OrientationDetector` (Core) sets **`LayoutBlock.UprightTurns`** (clockwise quarter-turns
  to make the block read upright; `IsRotatedText` convenience): majority glyph-angle vote
  (≥60% of ≥4 in-block glyphs) with a conservative row/column projection-variance fallback for
  pages without a text layer. Runs in `BlockPostProcessor` before line detection.
- **Sideways blocks collapse to one atomic rail line** instead of the per-glyph shatter that
  mid-Y char clustering produced (rail frames the whole block; per-line reading goes through
  rotate-to-read).
- PP-DocLayoutV3's `vertical_text` class is no longer silently flattened to plain `Text`:
  `LayoutClassDescriptor.UprightTurnsSeed` (additive) seeds the flag for text-layer-less pages;
  glyph evidence overrides it.
- `BlockCropRenderer` rotates flagged crops upright before PNG encoding (additive
  `uprightTurns` parameters); `MarkdownExportService` passes each block's turns, so sideways
  tables reach the VLM readable.
- **`DocumentController.CurrentBlockUprightTurns`** (affordance query) and
  **`RotateViewToReadBlock()`**: rotate-to-read via the Phase-1 machinery — the whole page
  rotates and analysis re-runs in the new frame, where the now-upright block gets real per-line
  detection.

**Compatibility.** Additive API surface throughout (DIM overloads, defaulted parameters, new
members); the one nuance is `CharBox`'s new positional `Angle` parameter — source-compatible for
constructors, but a **binary** break for assemblies compiled against the old 5-parameter
constructor, and positional pattern matches/deconstruction of all five fields need updating.
railreader2 owes a NuGet bump + optional UI wiring (rotate keybindings, rotate-to-read
affordance via `CurrentBlockUprightTurns`, disabling annotation tools while
`doc.ViewRotation != 0`, and per-document rotation persistence).

## 0.46.0 — Per-viewport rail-pause / "draw rail visuals" predicates (#83)

Free-pan (Ctrl+drag) pauses the rail but deliberately leaves `Rail.Active == true` (so resume can
restore the prior block/line). Previously the only pause signal was `DocumentController.RailPaused`, a
**single focused-viewport flag** — a host drawing several panes had to recompute "is *this* view's rail
visually live" at render time and scope that global flag to the focused surface by object identity. Core
now owns the decision, per-viewport. **Additive and behaviour-preserving**: the pause snapshot simply
moved from an internal `Viewport` field onto the view's own `RailNav` (one source of truth), and
`DocumentController.RailPaused` is unchanged (still the focused view's pause).

- **New `RailNav.Paused`** (`public bool`) — true while *this* view's rail is paused by an in-progress
  free pan. Per-viewport, since each `Viewport` owns its `RailNav`, so a consumer reads the rail of the
  exact pane it is drawing (`viewport.Rail.Paused`) instead of `controller.RailPaused &&
  ReferenceEquals(view, controller.FocusedViewport)`. Distinct from `Active`: the rail stays engaged
  throughout the pause.
- **New `RailNav.VisualsVisible`** (`public bool`) — the canonical "should the host draw rail visuals
  (block dim / outline / line highlight / line-focus blur) for this view right now?" predicate:
  `Active && !Paused && HasAnalysis` (`HasAnalysis` already implies `NavigableCount > 0`). Lets a
  consumer collapse a duplicated multi-part render-time condition to one read on the view's own rail.

**Host note (railreader2):** the `IsFreePanningThisViewport(vm)` shell band-aid (controller-flag read +
`ReferenceEquals` focus scoping, PR sjvrensburg/railreader2#196) can be deleted — fold the free-pan term
into the per-viewport reads: `viewport.Rail.Paused` for the page line-focus-blur gate, and
`viewport.Rail is { VisualsVisible: true } rail` for the overlay build. `VisualsVisible` additionally
gates the page dim on `NavigableCount > 0` (slightly stricter than the old plain `!free-pan`), which is
fine — the renderer already further gates on line height.

## 0.45.2 — FocusBlock: deferred minor review items (D/E/F/G)

Clears the four low-priority items the `/code-review xhigh` passes surfaced on the FocusBlock confinement
work (#81) and v0.45.1 deliberately deferred. Each is gated entirely behind a `Focus`-confined (portal)
viewport — **unconfined viewports are byte-for-byte unchanged**, so a single-viewport consumer is
unaffected. The additive surfaces are a `RailNav.ReapplyFocus` overload, a `floorAtZoomMin` parameter on
`ComputeBlockFitZoom`/`ComputeCenteredFrame`, and `SearchResult.HasActiveMatch` (all default/backward-compatible).

- **D — confined search no longer desyncs the counter from the camera.** In a confined view the search
  seed and direct jumps now only target a match the block clamp can actually show. `SearchService.GoToMatch`
  resolves an off-block request to the nearest reachable match (or no-ops when none are reachable), and the
  `FinalizeSearch` seed lands on the first reachable match — or `ActiveMatchIndex = -1` ("no active match")
  when none are reachable, rather than a page-order match the camera never scrolls to. `NextMatch`/
  `PreviousMatch` already skipped off-block matches; this closes the direct-jump / seed gap.
  **Host note:** in a confined view `ActiveMatchIndex` may now be `-1`; render that as "0 reachable". An
  unconfined view never yields `-1`. `SearchResult` exposes this as a first-class `HasActiveMatch`
  predicate — guard on it before a 1-based `ActiveIndex + 1` display so the counter never reads "match 0
  of N" (see review fixes below).
- **E — `MatchWithinFocus` tests rect intersection, not centre containment.** A match whose rect straddles
  the focus-block edge (e.g. a first-baseline hit poking just above the block top) is now reachable, matching
  what the block camera clamp can surface. Centre-containment was stricter than the clamp it mirrored and
  skipped reachable matches. Trade-off: a barely-overlapping, mostly-off-block match now counts as reachable.
- **F — `CenterPage`'s confined fit routes through `ComputeBlockFitZoom`.** The confined branch no longer
  hand-rolls a no-margin `Math.Min(...)` fit; it uses the shared 8%-margin helper (`ComputeBlockFitZoom` +
  `ComputeCenteredFrame`), so `FitPage` frames a portal block identically to the host framing animation and
  the post-fit `ClampCameraToBlock` finds it already at the floor. The margin/clamp rules now live in one
  place, and the `ZoomMax` cap is preserved by the helper's clamp. (An oversized-block clipping regression
  this introduced is corrected in the review fixes below.)
- **G — pinning `Focus` reseats the rail against a stale same-page analysis.** When the rail was seated on a
  *different* analysis instance for the *same* page (a re-analysis replaced the cache entry, or a stale
  table/cell-nav params variant), pinning `Focus` left the navigable set un-collapsed (rail stepping other
  on-page blocks while the camera stayed pinned — highlight off-screen, arrows looked dead). The `Focus`
  setter now reseats onto the resident analysis before collapsing, via a new
  `RailNav.ReapplyFocus(int?, PageAnalysis?)` overload (additive). Page-escape was always blocked, so this
  was a visual glitch, not a confinement breach.

**Follow-up review fixes** (`/code-review xhigh` on this branch):

- **Crash: pinning `Focus` on a block with no detected lines.** Item G made the `Focus` setter
  unconditionally reseat+collapse the rail and snap to the current line; if the focus block carried zero
  `Lines` (a directly-built `PageAnalysis`, or a visual/atomic block line detection found nothing in —
  confinement force-includes the focus block even when its role isn't navigable), `RailNav.CurrentLineInfo`
  indexed `Lines[-1]` and threw `ArgumentOutOfRangeException` on the UI thread. It now synthesises a
  span-the-block line (the same fallback `BlockPostProcessor` applies), so framing/snap is safe for any
  block. (The real analysis pipeline already guarantees ≥1 line; this hardens Core against analyses that
  bypass that fallback.)
- **Oversized confined block shown whole (item F regression).** A focus block larger than the viewport —
  whose 8%-margin fit falls below `Camera.ZoomMin` — was raised to `ZoomMin` by the new `CenterPage` fit
  and rendered cropped. `CenterPage`, `ConfinedZoomFloor`, and `ClampCameraToBlock` now floor confined
  framing at the block's true (possibly sub-`ZoomMin`) fit via a `floorAtZoomMin` parameter on
  `ComputeBlockFitZoom`/`ComputeCenteredFrame` (additive, default `true` — non-confined and single-view
  framing unchanged), so the whole block shows with no rebound. `ZoomMax` is still enforced.
- **`SearchResult.HasActiveMatch` (item D host contract).** The `-1` "no active match" value (confined view,
  no reachable match) now reaches hosts as an explicit `SearchResult.HasActiveMatch` predicate with a
  documented `ActiveIndex` contract, so a 1-based counter can't accidentally render "match 0 of N".
  Additive; unconfined views always report `HasActiveMatch == true` when matches exist.

## 0.45.1 — FocusBlock: seal the confinement escapes

Closes every way a `Focus`-confined (portal) viewport could escape its block, consolidated onto one
consistent predicate after three rounds of code review. Non-confined viewports are unchanged throughout.

**One predicate, all sites.** Confinement is governed by `Viewport.CurrentFocusBlockIndex` — non-null iff
`Focus` is set, on the view's current page, **and** its block index is in range for the seated analysis.
The camera clamp, `GetFitRect`, the rail-set collapse, and every page-leaving guard gate on it, so
confinement is all-or-nothing: a stale off-page or out-of-range focus is fully inert (never a
half-confined "paged-locked but rail roaming" state).

- **Page-change chokepoints.** `Viewport.CurrentPage`'s setter refuses to move a confined viewport (the
  deepest funnel, catching the Primary facade), backed by `DocumentModel.GoToPage`; the mutating callers
  (back/forward history, `GoToPage(int)`, link clicks) are guarded at their entry points so nothing is
  half-applied before the refusal. Confinement holds for ALL page changes — rail boundary, deferred skip,
  internal links, bookmarks, history, restore-position, role jumps — not just the reading paths. To MOVE
  a portal a host re-aims it without `GoToPage`: set Focus for the new page first, then CurrentPage +
  LoadPageBitmap + SubmitAnalysis.
- **No page advance at a rail boundary.** The rail boundary (`AdvanceLine` → a distinct `ConfinedHold`
  result), the deferred-skip resume, and the non-rail page-edge hold all hold at the edge for a confined
  view; any pending skip is dropped.
- **Setting `Focus` reseats the rail.** Assigning `Viewport.Focus` immediately (re)collapses the rail's
  navigable set to the focus block (or restores the full set when cleared) via `RailNav.ReapplyFocus`, so
  a host needn't follow it with a reseat and the camera/rail confinement can't drift apart.
- **Auto-scroll stops at the block end** instead of pinning the animation flag forever (a repaint spin).
- **`GetFitRect` fits the focus block.** Reset-zoom / fit-page, `FitWidth`, and margin-crop toggles
  re-frame the block instead of the whole page (the controller re-clamps after, so the block's zoom floor
  / pan bound apply). For a confined view `CenterPage` caps the fit zoom at `ZoomMax` so a tiny block
  can't overshoot; unconfined whole-page fit is left exactly as before. `FitWidth`'s margin-crop
  rail-threshold cap is skipped for a confined view (page-width-derived, it would under-magnify the block).
- **Camera clamp owns both axes during rail** (no rail-active manual-pan / zoom escape); its bound
  arithmetic derives from the same scaled extent the branch tests, so the offset range is always valid
  (no float-ULP `min > max`).
- **Camera-leaving callers outside the page chokepoint are guarded too.** Bookmark navigation no longer
  mutates the focused view's history before the (refused) page change; `SmoothlyFrameBlock`/`SmoothlyFrameRole`
  refuse to frame any block other than the pinned one (which would deactivate the rail and fly the camera
  off); search match-navigation no longer jiggles the pinned block chasing an off-page match; and free-pan
  resume re-clamps to the block on Ctrl release.
- **Pinning `Focus` refreshes the rail's zoom state.** Assigning `Focus` may raise the camera to the
  block's fit-zoom (possibly across the rail threshold); the setter now calls `UpdateRailZoom` so a
  below-threshold view doesn't leave the rail reporting stale (un-engaged) state.
- **A negative `FocusBlock.BlockIndex` is unconfined regardless of analysis residency** — closing the one
  asymmetry where a negative index could read as confined-but-not-collapsed when the analysis wasn't cached.
- **Unconfined fit-page/fit-width regression fixed.** The block re-clamp added to `FitPage`/`FitWidth` now
  runs only for confined views — an unconfined margin-cropped fit centers its content region exactly as
  before (the whole-page clamp no longer overrides `CenterPage`).

Follow-up review pass (sealing regressions the consolidation introduced):

- **Search still navigates on-page matches in a confined view.** The confinement guard in
  `NavigateToActiveMatch` was too broad — it bailed for *every* match while confined, so Find-Next/Prev
  went dead in a portal even for a match inside the pinned block. It now bails only for **off-page**
  matches; an on-page hit (including one in the focus block) is centered as before.
- **Pinning `Focus` keeps the reader's line.** When the auto-fit raised the zoom across the rail threshold,
  the resulting rail activation reset `CurrentLine` to 0, discarding the position `ReapplyFocus` had just
  preserved. The reseat now pins the restored block/line so the activation honours it.
- **Un-pinning resolves the cursor by page position.** When the focused block isn't in the restored
  navigable set (e.g. a figure), `ReapplyFocus` now lands on the navigable block nearest it in page order
  rather than reusing a stale subset ordinal that indexed an unrelated block.
- **A deferred page-skip is dropped when `Focus` is pinned**, so a late analysis arrival can't jump the
  rail cursor to the block end.
- **Confined arrow keys are intentionally inert when the whole block fits** instead of churning the camera
  through a clamp that re-centers it; they still pan when the reader has zoomed in past the block-fit floor.
- **The `Focus` setter asserts the UI thread**, like every other `Viewport` mutation, since it mutates rail
  and camera state.

Second review pass (xhigh code review — sealing the remaining confinement escapes):

- **Find-Next works inside a portal.** Confined search now navigates only to matches *inside* the focus
  block: `NextMatch`/`PreviousMatch` skip off-block matches in the cycle (and the initial seed picks the
  first in-block match), so the active match is always one the block clamp can show. Previously an on-page
  but off-block match was centered and then yanked back, so the term was never displayed.
- **Pinning `Focus` while auto-scrolling stops it cleanly** (state machine + controller flag in lockstep)
  instead of letting auto-scroll burst into the freshly-collapsed block.
- **Pinning `Focus` frames the active line.** When the auto-fit activates rail, the setter now snaps to the
  seated line rather than leaving the camera centered on the block.
- **Re-pinning the same block is a true no-op.** The setter's idempotency check compares the *logical* block
  (page + index), not bit-exact `BBox` floats, so a re-pin with re-computed bounds no longer tears down the
  in-flight snap/scroll (it still stores the refined bounds for the live camera clamp).
- **`Focus` collapses against the right page's analysis.** The immediate rail re-collapse runs only when the
  rail is already seated with the current page's analysis; otherwise the pending reseat handles it, so a
  focus pinned in the window after a page change can't collapse against the previous page.
- **A forced ("start rail here") session no longer leaks across a confine/un-confine cycle** —
  `ReapplyFocus` clears it, mirroring `SetAnalysis`.
- **Confined edge-hold no longer spins repaints.** The manual edge-hold path (not just auto-scroll) now
  recognises the `ConfinedHold` result and bails without flagging a frame.
- **Analysis landing un-confines the camera too.** When async analysis proves a pending focus index
  out-of-range, the view un-confines its rail *and* re-fits the camera to the page, instead of stranding it
  on the stale guessed-block region until the next pan/zoom.
- **Zoom-out can't breach confinement mid-tween.** Wheel- and key-zoom floor their target at the block's
  fit-zoom for a confined view, so the tween can't animate past the whole block (the clamp is inert while
  the tween runs).
- **Margin-crop toggle no longer jumps a confined view.** `FitWidthPreservingTop` re-asserts the block
  clamp for a confined view instead of re-fitting width to the block against a page-space top anchor.

**New public API.**

- `DocumentController.RetargetFocus(int page, int blockIndex, BBox bounds)` — relocate the focused portal to
  a block on another page in the only bitmap/analysis-correct order (set `Focus` for the destination, then
  navigate). Use it instead of setting `Viewport.CurrentPage` directly, which a confined view refuses.
- `RailNav.ReapplyFocus(int?)` — (re)collapse or restore the navigable set against the already-seated
  analysis when a host pins/clears `Viewport.Focus`. New public method this release (previously listed only
  as the mechanism behind the `Focus` setter).

**Behaviour change for hosts.** `Viewport.Focus` is now a **UI-thread-only** setter (`AssertUIThread`) — it
mutates rail and camera state, so a host assigning `Focus` off the UI thread (e.g. from an async
analysis-completion continuation) must marshal onto the UI thread first.

Third review pass (hardening the second pass):

- **`RetargetFocus` frames the destination block.** It now finishes with a block fit, so relocating from a
  small block (high zoom) to a larger one lands the portal fitting the new block instead of over-magnified
  on a corner (the confinement clamp alone only ever raises zoom, so it can't fit a bigger block).
- **Re-pinning the same block with *moved* bounds re-clamps the camera.** The same-logical-block no-op
  short-circuit still skips the rail/auto-scroll teardown (no lurch on ULP jitter), but the camera is now
  re-clamped on every re-pin so it tracks a block whose bounds shifted materially after a re-analysis.
- **Confined zoom floor can't make `Math.Clamp` throw.** A degenerate (zero/negative-area) `FocusBlock`
  makes the block-fit zoom fall back to the raw uncapped camera zoom; `ConfinedZoomFloor` now caps it at
  `ZoomMax` so the zoom handlers' `Math.Clamp(target, floor, ZoomMax)` can never hit `min > max`.

## 0.45.0 — Viewport block confinement (`FocusBlock`) for portal views

Adds an opt-in per-`Viewport` confinement primitive so a host can pin a viewport to a single layout
block — a "portal" view that keeps one figure/table/equation in view while the rest of the document
reads on elsewhere. All **additive / non-breaking** — `Viewport.Focus` defaults to `null`, which leaves
every existing camera/rail path byte-for-byte unchanged.

### Note for the railreader2 team / external consumers

To pin a viewport to a block, set **`Viewport.Focus = new FocusBlock(page, blockIndex, bounds)`**; assign
`null` to release it back to normal whole-page navigation. While a focus targets the view's current page:

- **Camera is clamped to the block** — `ClampCamera` bounds pan to `bounds` (PDF points) and floors zoom
  at the block's fit-zoom, so the view can neither pan to reveal neighbouring page content nor zoom out
  past the whole block. It stays inert while a zoom animation runs, so it won't fight a framing tween
  (e.g. `SmoothlyFrameBlock`) — it re-asserts the instant motion settles.
- **Rail is restricted to the block** — the navigable set collapses to that one block, so block-advance,
  edge-hold, and semantic role jumps all clamp to it (line stepping within the block is unaffected). The
  block is force-included even if its role isn't in the navigable set, so a focused figure/table/equation
  is still seatable. A stale (out-of-range) `BlockIndex` is ignored, leaving the normal navigable set.

Both clamps gate on `FocusBlock.Page` matching the view's current page, so a confinement authored for
page N is inert while the viewport sits elsewhere. Set `Focus` **before** the rail seats (the host's
re-aim already re-seats) for it to take effect.

### Added

- **`FocusBlock(int Page, int BlockIndex, BBox Bounds)`** record and **`Viewport.Focus`** property.

### Changed

- `Viewport.ClampCamera` clamps to the focus block's rectangle (pan + zoom floor) when `Focus` targets
  the current page; unchanged (whole-page clamp) otherwise.
- `RailNav.SetAnalysis` gained an optional `int? focusBlockIndex` that collapses the navigable set to the
  given block; the per-view rail seat sites pass it from `Viewport.Focus`.

## 0.44.0 — Multi-viewport Phase 4: per-view history, IsLive-honoring eviction, primary promotion

Completes the per-view lifecycle layer (issue #77). All **additive / non-breaking** — single-viewport
hosts are unaffected (the focused view is the primary, `IsLive` defaults true).

### Note for the railreader2 team / external consumers

New capabilities for hosts that drive N viewports per `DocumentModel` (split panes, tear-off windows,
duplicate tabs):

- **`DocumentModel.PromotePrimary(Viewport)`** — make a chosen surviving surface the primary, so closing
  the surface that shows the current primary needn't leave an orphan. **`RemoveViewport` now promotes a
  sibling instead of throwing** when the current primary is removed (it throws only on the *last*
  remaining view — the message changed from "Cannot remove the primary viewport" to "Cannot remove the
  last viewport"). `Primary` is now whichever view sits at `Viewports[0]`, not a fixed embedded view; a
  host that **caches** a `doc.Primary` reference should read it live instead, since promotion/removal can
  change its identity.
- **Back/Forward is per-view** — `NavigateBack`/`NavigateForward`/`CanGoBack`/`CanGoForward` act on the
  focused view's own history. (The `DocumentModel.BackStackCount`/`PeekBack`/… read facades remain
  Primary-scoped for the single-view query surface.)
- **Parked views cost nothing** — set `Viewport.IsLive = false` on a hidden/orphaned view and its page
  caches are now evictable; reading-position persistence skips it (persists the focused/first-live view).

### Added

- `DocumentModel.PromotePrimary(Viewport)`; per-view navigation history on `Viewport`
  (`PushHistory`/`PopBack`/`PopForward`/`BackStackCount`/`ForwardStackCount`).

### Changed

- `RemoveViewport` promotes a sibling when the current primary is removed; throws only on the last view.
- `AnyViewportNeeds` (cache eviction) and reading-position persistence honor `Viewport.IsLive`.
- `PromotePrimary` / primary-removal fire `DocumentModel.StateChanged` for the `CurrentPage`/`PageWidth`/
  `PageHeight` facade so a facade-bound UI re-reads after the swap.

## 0.43.0 — Multi-viewport routing fixes (focused-view correctness)

A correctness pass over the multi-viewport surface built up across 0.37–0.42. A multi-agent review
found a cluster of operations that still resolved against the document's `Primary` facade instead of
the focused viewport, plus a couple of newly-introduced side-effects. All are fixed here with
regression tests; the headline fix also affects single-viewport hosts.

### ⚠ Note for the railreader2 team / external consumers

The "where am I" pull-queries now follow the **focused viewport**, not the document's `Primary`:
**`GetReadingPosition()`**, **`GetDocumentInfo()`**, and **`GetPageDescription()`** (the no-index
forms) describe the focused view's page / camera / rail, resolved through a shared `ResolveViewport`
seam (matching the push event `Viewport.ReadingPositionChanged`). In a single-viewport host the
focused view *is* the primary, so these are **byte-identical today** — no action needed for the
current desktop build. But once split-pane / detached panes ship, any automation-peer or agent code
that gates on the primary's state (e.g. `tab.Rail.Active`) and then reads these queries should read
the focused view consistently; mixing the two will report a different page than the user is on.
`GetDocumentInfo` previously mixed the primary's page/camera/rail with the focused view's
auto-scroll/jump flags — it is now coherent for one viewport.

### Fixed

- **Toggling table-row reading / cell-navigation while rail-reading no longer jumps to the top of the
  page** — the reseat under the new analysis variant preserves the reader's block/line position (top-
  level block indices are param-invariant). This affected single-viewport hosts too.
- **Auto-scroll**, the rail **reading-position event**, **link / bookmark / search / annotation** page
  resolution, and **`ToggleAutoScroll`/jump** now all act on the **focused** viewport's own rail and
  page rather than the document's primary facade.
- **Equations / algorithms** set between paragraphs **centre on their own bounds** again instead of
  left-aligning to the column run they share a navigation chunk with (a regression from the 0.30-era
  chunk-framing change). Self-framing is gated on the role being in `CenteringRoles`, so the
  framing/centering role sets can't diverge.
- **Background analysis** defers while *any* viewport awaits its rail seat (not just the primary), and
  `IsPdfiumBusy` accounts for all viewports — so a background page can't jump the worker queue ahead of
  the page a focused secondary pane is waiting to read.
- **Focus changes publish `StateChanged`** (`AutoScrollActive`/`JumpMode`) so an event-bound UI
  re-reads the now-focused view's state instead of showing the previous view's.

### Added

- **`ScreenshotCompositor.RenderPage`** takes an optional `Viewport?` (defaults to the primary, so
  existing calls are unchanged): pass a viewport to composite that pane's page / camera / rail /
  annotations / search highlights instead of the primary's.
- **`DocumentModel.HitTestLink(int page, double x, double y)`** overload for per-page link hit-testing.

### Breaking

- **`DocumentModel.PendingAnalysis` removed** (a `Primary`-facade property; no known external callers).
  Per-view eager lookahead lives on `Viewport.PendingAnalysis`.

## 0.42.0 — Multi-viewport Phase 3: DocumentModel rename, facade removal, per-viewport analysis params (breaking)

The one documented breaking release that completes the multi-viewport arc (railreader2#180 Phase 3).
After this, the public surface is multi-viewport-only — no single-viewport facades — and a few
long-standing open decisions are resolved.

### `DocumentState` renamed to `DocumentModel`

Pure rename of the per-document type (PDF handle, identity, caches, annotations, background queue,
analysis params). Update all `DocumentState` references to `DocumentModel`. `CreateDocument` now
returns `DocumentModel`.

### Single-viewport facades removed

A host drives each on-screen viewport explicitly; the single-window shims are gone:

- **`controller.Tick(double)` removed** — call `controller.TickViewport(vp, dt)` per visible viewport
  (it pumps analysis), or `PumpAnalysis()` once + `TickViewport(vp, dt, pumpAnalysis: false)` for the rest.
- **`controller.IsAnimating` removed** — replaced by **`Viewport.IsAnimating`** (each view reports its
  own zoom/rail-snap/auto-scroll motion; parked auto-scroll excluded). A host's "settled" signal reads
  `FocusedViewport.IsAnimating`.
- **`controller.SetViewportSize` / `GetViewportSize` removed** along with the controller's ambient size.
  Every viewport is sized by the host via `Viewport.SetSize(w, h)`; size a new document's primary
  before `AddDocument` (which now seeds initial centre/restore from the primary's own size).
- **Controller-level `PageChanged` / `ReadingPositionChanged` events removed** — subscribe per-viewport
  via `Viewport.PageChanged` / `Viewport.ReadingPositionChanged` (the focused view plus any detached
  panes the host shows). `AnalysisPageReady` (genuinely model-level) stays.
- `ActiveDocument` / `ActiveDocumentIndex` are now **internal** (focused-view derivation kept for Core
  internals); external hosts read `FocusedViewport?.Owner` / set `FocusedViewport`.

### Decision #2 — display preferences are document-level (were per-viewport)

`DebugOverlay`, `ColourEffect`, `LineFocusBlur`, `LineHighlightEnabled`, and `MarginCropping` now live
on `DocumentModel` and are inherited by every viewport (the 0.39.0 per-view divergence is reverted).
`Viewport`'s same-named accessors delegate to `Owner`, so setting through any view changes the whole
document and fires the **doc-level** `StateChanged`.

### Decision #3 — per-viewport analysis params + `(page, params)` cache

`TableRowReading` / `CellNavigation` move onto **`Viewport.AnalysisParams`** (new
`readonly record struct AnalysisParams(bool TableRowReading, bool CellNavigation)`), so two viewports
can post-process the same page differently (e.g. one splits a table into navigable rows/cells while
another keeps it whole). The analysis cache is re-keyed `(page, AnalysisParams)`:

- **`DocumentModel.AnalysisCache` (the `IReadOnlyDictionary` property) removed.** Use
  `TryGetAnalysis(page, params, out a)` for a per-view variant, `TryGetAnalysis(page, out a)` for the
  canonical variant (document-wide index / portals / content-fraction — top-level blocks are
  param-invariant), `IsPageAnalysed(page)`, `IsAnalysed(page, params)`, `AnalysedPages`,
  `AnalysedPageCount`, `DefaultAnalysisParams`.
- **`AnalysisRequest`** now carries `AnalysisParams Params` (replacing the two trailing bools);
  **`AnalysisResult`** carries `AnalysisParams Params`; **`AnalysisWorker.IsInFlight`** takes the params
  (so the same page can be in flight under two variants). `SetAnalysis` takes the params.
- The background scan produces the document-default variant; per-viewport non-default variants are
  produced on demand when a view navigates. A live config change to the global table/cell-nav default
  re-applies to every viewport (unrelated config changes leave per-view divergence intact).

`BackgroundAnalysisQueue.TryGetNext` now takes an `isAnalysed` predicate instead of the cache dict.

### Tests

`MultiViewportTests` extended; the per-viewport display-prefs test is re-expressed to assert the new
document-level contract. Full suite green (740 tests).

## 0.41.0 — Multi-viewport: complete per-viewport page + size routing (#74) (breaking)

Completes the multi-viewport migration (railreader2#180 / #69): the last two pieces of per-viewport
state that Core still resolved against the **primary** view / a single **ambient** size now route
through the focused / target viewport. These only bit a host showing **multiple live viewports on
different pages or of different widths** (split panes, tear-off windows over one document).

### Finding 1 — annotations & search now resolve the focused view's page (was always primary)

`DocumentState.CurrentPage` is the *primary* view's page, so a focused **non-primary** pane edited /
searched the **primary's** page even though it rendered and took clicks against its own page.

- **`AnnotationInteractionHandler` is now keyed to a `Viewport`** (its `CurrentPage` + `Owner`)
  instead of a `DocumentState`. **Breaking:** every interaction method and the two static helpers
  (`GetCurrentPageAnnotations`, `FindTextNoteAtPoint`) take a `Viewport` — pass
  `controller.FocusedViewport` (or the pane being rendered/hit-tested) where you passed
  `controller.ActiveDocument` before. Single-viewport: pass `doc.Primary` — byte-identical.
- **`SearchService` resolves the focused viewport's page/camera/size.** "Current page" matches,
  rail-framed match navigation, and match-centring all use the focused view. New
  **`SearchService.MatchesForPage(int page)`** lets a host render each pane's own search highlights by
  its `CurrentPage` (whereas `CurrentPageSearchMatches` tracks the focused view's page). The
  constructor now takes `Func<Viewport?>` instead of `Func<DocumentState?>` + a viewport-size getter
  (Core wires this; external callers don't construct it). `ScreenshotCompositor` draws highlights for
  the composited page via `MatchesForPage`.

### Finding 2 — per-viewport size for tick / clamp / async rail seat (was ambient)

A cache-miss analysis result arriving **asynchronously** seated a waiting pane's rail zoom / centring
/ snap using the controller's single ambient size (the last-ticked surface), so a pane of a different
width opened at the wrong rail zoom / line position until a later resize re-clamped. More broadly the
per-frame tick and the input/camera methods also read the ambient size.

- **`ApplyAnalysisToViewport`** (the §5.4 async seat) now seats each view against its own
  `Viewport.Width`/`Height`.
- **`TickViewport`** and the controller **input/camera methods** (`GoToPage`, `FitPage`/`FitWidth`,
  `HandleZoom`/`HandleZoomKey`/`HandlePan`, rail/jump/cell/line nav, `HandleClick`, `ActivateRailAt`,
  `SmoothlyFrameBlock`, `NavigateToRole`, `ScrollToDestination`, free-pan resume, …) read the target
  view's own size rather than the ambient `GetViewportSize()`. A host no longer has to swap the
  controller's ambient size per surface every frame (the railreader2 v1 frame-loop workaround).

Single-window is **byte-identical**: the primary's size mirrors the ambient (`SetViewportSize`), and
the focused view is the primary. `GetViewportSize()` stays as the public ambient accessor (still used
to seed a new document's primary). New `MultiViewportTests`: focused-secondary annotate/hit-test on
its own page; focused-view current-page search + `MatchesForPage`; async seat frames two
different-width panes to different camera offsets.

**Migration (railreader2):** update `controller.Annotations.*` call sites to pass
`controller.FocusedViewport` (single-pane: `controller.ActiveDocument!.Primary`); optionally drop the
per-frame ambient-size swap and render each pane's search highlights via `Search.MatchesForPage(pane.CurrentPage)`.

## 0.40.0 — Multi-viewport: horizontal nav + click routing through FocusedViewport (additive)

The 0.39.0 input-routing pass moved vertical navigation, zoom, and pan onto `FocusedViewport`, but
the **horizontal** and **click/frame/role** families were missed — they still operated on
`ActiveDocument` + `doc.Camera`/`doc.Rail`, i.e. the document's **primary** view facades. So in a
multi-viewport host (railreader2#180 split panes / tear-off windows), left/right rail movement,
line Home/End, click-to-snap, double-click framing, semantic role jumps, and the auto-scroll park
all acted on the primary view even when a secondary view was focused.

Now routed through `FocusedViewport` (reaching the owning document via `Viewport.Owner` for the
genuinely document-level bits — analysis cache, navigable-role reapply, link hit-test):

- `HandleArrowRight`/`HandleArrowLeft`, `HandleHorizontalArrow`, `TryJump`, `SnapToLineEdge`
  (line Home/End), `HandleArrowRelease`, `HandleCellNav` (cell left/right)
- `HandleClick` (rail-snap on click), `ActivateRailAt`, `ForcedRailActive`, `ExitForcedRail`
- `SmoothlyFrameBlock` / `SmoothlyFrameRole` / `CenterBlockGeometric` (double-click / frame-role)
- `NavigateToRole` (semantic jumps), `AutoScrollParked`, `ResumeAutoScrollFromPark`

Byte-identical for the single-viewport path (focused == primary). Left document-level by design:
reading-position persistence, the D-Bus `IsAnimating` "settled" signal, and the `GetDocumentInfo`
automation snapshot. Link hit-testing remains document-level (uses the document's current page);
precise per-view link clicking on a detached pane sitting on a different page is a later increment.

New `MultiViewportTests` regression: a horizontal arrow pans the focused secondary view and leaves
the primary untouched.

## 0.39.0 — Ruled-table cells + multi-viewport input/display last-mile (additive)

Two threads: better table cell detection (#67), and the Core last-mile that makes a focused
**detached pane** fully interactive (railreader2#180). All additive/behavioural — no public API
removed, single-viewport behaviour unchanged.

### Table cell detection (#67)

Dense central-bank statistical tables (SARB Quarterly Bulletin) defeated the glyph-gap cell
splitter — a space means both thousands-separator and column break; dash/dot-leader-heavy rows
collapsed the median-height threshold so `1 288 272` shattered; right-aligned numerics and missing
cells went ragged.

- **Robust gap threshold** (`LineDetector.RobustGapThreshold`): anchor on the 90th-percentile glyph
  height and median only the "real" glyphs, so a punctuation cluster can't collapse the threshold.
  Identical to the old median for fully-populated tables; fixes the unruled fallback.
- **Ruled column grid** (`LineDetector.DetectColumnGrid`): these tables are drawn with vertical
  rules — recover that grid from the rasterised page (longest continuous dark run per column) and
  snap every row to the shared bands, so column index `k` is the same span on every row (empty
  bands → empty cells). Structurally fixes right-alignment, ragged/missing cells, and hierarchical
  headers. Falls back to the gap split when no rules are found (purely additive). DPI-robust:
  hairline 0.3pt rules survive at 800px analysis resolution.

### Multi-viewport: focused-pane interactivity (railreader2#180)

- **Input routing through `FocusedViewport`:** `GoToPage`, `FitPage`/`FitWidth`, `HandleZoom`/
  `HandleZoomKey`/`HandlePan`, `ScrollToDestination`, `AnimateCameraTo`, `HandleVerticalNav`,
  rail-pause, and back/forward history now target the focused view, not the document's primary — so
  a focused secondary/detached pane can be zoomed/panned/page-jumped/outline-clicked. Byte-identical
  for the single-view path; `RaisePageChanged` now also fires the controller-level `PageChanged`
  facade for a focused non-primary view.
- **Public per-viewport display prefs:** `Viewport.DebugOverlay`, `ColourEffect`, `LineFocusBlur`,
  `LineHighlightEnabled`, `MarginCropping` are now public get/set per view (each fires the view's
  `StateChanged`); a detached pane can carry its own. The `DocumentState` facades delegate to the
  primary's, unchanged.
- **Per-view `ReadingPosition.HorizontalFraction`:** computed against the view's own
  `Viewport.Width` (set via `Viewport.SetSize`) instead of the controller's ambient size, so a
  detached pane's AT-SPI / portal line-anchoring is correct. Single-view path unchanged.

### Notes

- Broader per-view geometry (tick/clamp via `GetViewportSize`) still uses the ambient size; a pane
  that must also animate against its own bounds is a further increment.
- Phase 3 (the breaking `DocumentState` → `DocumentModel` rename) remains the only breaking release
  ahead — coordinated on railreader2#180 first.

## 0.38.0 — Multi-viewport analysis fan-out (additive)

Phase 1's second half: with the `Viewport` foundation in place (0.37.0), this wires **analysis,
navigation, configuration, and the per-frame tick** to address an arbitrary viewport rather than
only the document's primary. It is the Core-side work the railreader2 GUI team flagged as a
prerequisite for the Phase 2 split-pane / tear-off UI (railreader2#180). **Additive and
backward-compatible** — every new entry point is a viewport-addressed overload alongside an
unchanged primary-delegating facade, so a single-viewport consumer compiles and behaves identically
(the one exception is the `ActiveDocumentIndex` empty-list value — see Notes).

### New public surface

- **Per-viewport events** — `Viewport.PageChanged` (`Action<int>?`) and
  `Viewport.ReadingPositionChanged` (`Action<ReadingPosition>?`) fire for *that* view. The
  controller-level `PageChanged` / `ReadingPositionChanged` facades now follow the focused view and
  re-point on focus change, so existing single-view consumers see no difference.
- **`Viewport.IsLive`** (`bool`, default `true`) and **`Viewport.RequestAnimation`** (`Action?`) —
  a host marks a view live (focused, the active-document pane, or a shown detached pane) so the
  analysis fan-out fires its visual side effects and wakes it; a background view is seated silently.
- **`DocumentController.FocusedViewport`** (`Viewport?`, settable) is now the single source of
  truth: `ActiveDocument` and `ActiveDocumentIndex` derive from `FocusedViewport.Owner`, and setting
  either re-points focus. Setting a viewport whose document isn't open is rejected.
- **Viewport-addressed model overloads** on `DocumentState`: `SubmitAnalysis(vp, …)`,
  `ReapplyNavigableRoles(vp, …)`, `QueueLookahead(vp, …)`, `SubmitPendingLookahead(vp, …)`,
  `GoToPage(vp, …)` (plus the existing no-`vp` facades, which delegate to `Primary`).
- **`DocumentController.TickViewport(Viewport vp, double dt, bool pumpAnalysis)`** — the document-
  global analysis pump (worker drain + read-ahead) is now separable from the per-view tick. A host
  driving *N* views per frame ticks the focused view with `pumpAnalysis: true` (or calls
  `PumpAnalysis` once itself) and the rest with `false`, instead of pumping redundantly per view.
  The 2-arg `TickViewport` and single-viewport `Tick(double)` always pump — behaviour unchanged.

### Behaviour

- **Analysis fan-out (§5.4):** a completed page analysis is cached once at the model level and then
  seats the rail of *every* view of that document sitting on the analysed page and awaiting setup —
  two views on the same page each get their own rail seated independently. Visual side effects
  (reading-position/page events, deferred-skip resume, wake) fire only for live views.
- **Config fan-out (§8):** `OnConfigChanged` / `OnSliderChanged` now propagate rail, auto-scroll,
  render-DPI, and navigable-role settings to **every** viewport of each document, so a detached pane
  responds to a live settings change too. Document-level caches/queue update once per document.

### Notes

- **Behaviour change:** `ActiveDocumentIndex` now returns `-1` when no document is open (it derives
  from `FocusedViewport`); it previously defaulted to `0`. This is the only non-additive change —
  `-1` matches `ActiveDocument == null`, and no in-tree consumer indexes with it.
- **Phase-2 boundary (input routing):** the controller-level input/camera methods (`GoToPage`,
  `FitPage`/`FitWidth`, `HandleZoom`/`HandlePan`, `ScrollToDestination`, `HandleVerticalNav`) still
  target the document's **primary** view, not an arbitrary focused secondary. The per-frame tick,
  analysis fan-out, auto-scroll/free-pan teardown, and read-ahead are now focus-/viewport-aware;
  routing keyboard/mouse input to a focused detached pane is the railreader2 GUI wiring (Phase 2).
- **Phase-2 boundary (per-view size):** `ReadingPosition.HorizontalFraction` is still computed from
  the controller's ambient viewport size; a detached pane with its own width needs the Phase-2
  per-view size plumbing before its horizontal fraction is exact.
- Phase 2 (railreader2 split-pane / tear-off GUI) and Phase 3 (the breaking
  `DocumentState` → `DocumentModel` rename) remain downstream — tracked in railreader2#180.

## 0.37.0 — Multi-viewport foundation (additive)

Introduces the foundation for **independent, detachable viewports** — *N* cameras over one open
document (split-pane / tear-off reading). This is Phase 1 of the multi-viewport design
(`docs/multi-viewport-design.md`) and is **entirely additive and backward-compatible**: a
single-viewport consumer compiles and behaves identically, because `DocumentState` keeps its full
public surface as a thin facade over one primary `Viewport`.

### New public surface

- **`Viewport`** — owns a view's `Camera`, `RailNav`, current page + dimensions, rasterised-page
  cache (`CachedPage`/`CachedDpi`/`MinimapPage`), render-DPI state machine, zoom/auto-scroll/edge-hold
  animation, a per-view `StateChanged`, and the camera-geometry + render methods (`CenterPage`,
  `FitWidth`, `ClampCamera`, `ApplyZoom`, `StartSnap*`, `LoadPageBitmap`, `UpdateRenderDpiIfNeeded`, …).
  Now `IDisposable`.
- **`DocumentState.Primary`** (the embedded primary view) and **`DocumentState.Viewports`** (always
  ≥ 1, `[0] == Primary`).
- **`DocumentState.AddViewport()` / `RemoveViewport(vp)`** — attach/detach additional views, each with
  its own camera and render cache, sharing the document's PDF / analysis / annotations.
- **`Viewport.IsLive`** (focus-tracking flag) and **`Viewport.RequestAnimation`** (host frame hook).
- **`DocumentController.TickViewport(Viewport vp, double dt)`** — advance one animation frame for a
  specific viewport; `Tick(double)` is now a facade over it for the focused viewport.
- **`DocumentController.FocusedViewport`** and **`PumpAnalysis(quiescent)`** — the global analysis pump,
  now separable from per-view camera animation.

### Behaviour

Unchanged for the single-viewport path (718 tests green; identical camera/rail/render behaviour). A
second viewport renders and ticks its camera / zoom / rail / auto-scroll independently of the first.

**Known boundary (deferred):** a non-primary view's *cross-page* navigation still routes through the
document-level `GoToPage` / analysis fan-out (primary-targeted), and `TickViewport` runs the analysis
pump once per ticked view. Both are documented on the API and harmless for the single focused viewport
that ships today; full per-view navigation and a pump-once-globally split land with the GUI work. No
public API is removed or changed — the only breaking release will be the eventual `DocumentState` →
`DocumentModel` rename (a later phase).

## 0.36.0 — Low-zoom rail activation + table cell navigation

> CHANGELOG entry backfilled: 0.36.0 was tagged without one.

- **"Start rail here" at any magnification.** `RailNav.ForceActivateAt` / `ClearForceActive` plus a
  force gate let rail engage below the zoom threshold; the force flag is consumed once zoom reaches the
  threshold and cleared on page change, so a forced session can't get stuck or leak onto later pages.
  Snap is suppressed below the threshold so forced low-zoom rail guides the eye line-by-line without
  yanking the camera off to a corner. Exposed via `DocumentController.ActivateRailAt` / `ExitForcedRail`
  / `ForcedRailActive`.
- **Cell-by-cell table navigation.** `DocumentController.HandleCellRight` / `HandleCellLeft` wrap
  `RailNav.NextCell` / `PrevCell` + `StartSnapToCell`, with reading-position announcements and table-edge
  boundary handling.

## 0.35.0 — Table rows and cells are navigable in rail mode

### Table rows are read row-by-row in rail mode

Rail mode can now step through a **table's rows**. Previously every `Table` block was
an *atomic* line — the whole table collapsed to one full-block line and rail mode either
framed it as a single opaque unit or (with Core's default navigable set) skipped it
entirely. For a low-vision reader working through a financial statement at high
magnification that made tables unreadable: there was no way to advance line-by-line down
the rows.

`LineDetector` now detects `Table` blocks **per row** via the same char-box clustering
used for prose (one line per row baseline), gated by the new
`CoreSettings.TableRowReading` (default **true**). The vertical-overlap merge in
`NormalizeLines` is skipped for tables so tightly-spaced rows — common in dense
statements — don't fuse. `BlockRole.Table` is also added to `DefaultRoleSets.Navigable`
so the rail actually enters the table; it remains in `AutoScrollStop`, giving a coherent
flow: auto-scroll runs through prose, **parks** on the table, and the reader steps its
rows by hand.

Set `TableRowReading = false` to restore the legacy whole-table-as-one-line behaviour,
or drop `BlockRole.Table` from `CoreSettings.NavigableRoles` to have rail skip tables.

Validated against the [SynFinTabs](https://huggingface.co/datasets/ethanbradley/synfintabs)
financial-table dataset (new `tools/table-row-eval` harness, which scores `LineDetector`
directly against the dataset's ground-truth rows): on 300 real tables / 6,158 rows,
**100 % of rows are reachable**, **98.3 % get exactly one steppable line**, and no line
lands outside a row (split ratio 1.02). The ~1.7 % residual is genuinely wrapped
multi-line cells — the known limitation a later cell-aware pass will address.

Additive only — no breaking signatures. New: `CoreSettings.TableRowReading`,
`AnalysisRequest.TableRowReading`, and trailing optional `tableRowReading` parameters on
`LineDetector.DetectLines` / `BlockPostProcessor.PostProcess`. The reference file-backed
config (`RailReader.Core.Pdfium.AppConfig`) gains a `TableRowReading` field and maps it
through `ToCoreSettings()`; its schema bumps to **v3** with a one-time migration that adds
`Table` to a persisted `NavigableRoles` set, so existing users pick up table navigability
on upgrade while remaining free to remove it afterwards. Downstream consumers (railreader2)
pick up the new behaviour on the next NuGet bump; no source changes required, though wiring
a settings toggle is recommended.

### Cell-level horizontal navigation within table rows

Building on row reading, a table row can now be stepped **cell-by-cell**, so a reader with
tunnel vision can follow "Account label …… $1,234" across the whitespace gap at high
magnification instead of panning blindly across the page. Each row's cells are detected by
splitting its glyphs at horizontal whitespace gaps wider than ~1× the median glyph height
(the borderless-table rule borrowed, reimplemented MIT-clean, from run-llama/liteparse).
This is a pure **overlay** on the already-validated row geometry — row positions are
byte-for-byte unchanged whether or not cells are computed, so row reading is unaffected.

A line now carries optional `LineInfo.Cells` (a `CellInfo` list of `X`/`Width`/`CenterX`,
listed left-to-right). `RailNav` gains `CurrentCell`, `CurrentCells`, `HasCells`,
`CurrentCellInfo`, `NextCell()`, `PrevCell()`, and a `StartSnapToCell()` that centres the
active cell. `NextCell`/`PrevCell` wrap to the adjacent row at the row ends (propagating
page boundaries) and return the new `NavResult.NotApplicable` on a line with no cells, so a
consumer can fall back to its pan/jump path. Assigning `CurrentLine` re-seats the cursor at
the row's first cell. (Column identity and per-cell text are intentionally not modelled yet
— they can be added without breaking the read-only `CellInfo` contract when a consumer
needs them.)

Off by default behind `CoreSettings.CellNavigation` (requires `TableRowReading`): row
reading alone already lets the reader step rows; cell stepping is the opt-in next level.
Cell detection requires a text layer (the pixel-projection fallback produces no cells) and
runs only for `Table` blocks.

Validated against SynFinTabs' cell-level ground truth (the `tools/table-row-eval` harness
now scores cells as well as rows): on 300 real tables / 15,642 word-bearing cells, **cell
coverage is 1.000** (every column value reachable), **97.4 % are cleanly 1:1**, and **cell
precision is 0.996** (no spurious cells). The residual is **2.3 % of cells merged** with a
neighbour — adjacent columns whose whitespace gap is narrower than the ~1× glyph-height
split threshold — and 0.3 % over-split.

Additive only — no breaking signatures. New: `CoreSettings.CellNavigation`,
`AnalysisRequest.CellNavigation`, `NavResult.NotApplicable`, the `CellInfo` model,
`LineInfo.Cells` (optional 5th positional, defaulted), trailing optional `cellNavigation`
parameters on `LineDetector.DetectLines` / `BlockPostProcessor.PostProcess`, and the
`RailNav` cell members above. The reference `AppConfig` gains a `CellNavigation` field
(default off) mapped through `ToCoreSettings()`; **no schema migration** — it is purely
additive and absent keys deserialize to the off default. Desktop wiring (an A/D → cell-step
handler gated on `HasCells`, a settings toggle, a "stepping cells" affordance) is
railreader2 work.

## 0.33.0 — Parked auto-scroll is no longer reported as "animating"

`DocumentController.IsAnimating` now treats a **parked** semi-auto-scroll as settled.
Previously it OR-ed in `AutoScrollActive` unconditionally, so a park — an indefinite,
motionless wait for an explicit advance keypress — kept `IsAnimating == true` for the
entire park even though `Tick` correctly returns `StillAnimating == false` and the
code intends the render loop to idle (`TickAutoScroll` returns early when parked). A
consumer that drives its render loop (or derives a D-Bus "Settled" signal) from the
`IsAnimating` property would therefore never quiesce while parked — a stuck-busy state
that matches the intermittent 100 % CPU X11 dispatcher spin investigated in
[#62](https://github.com/sjvrensburg/RailReaderCore/issues/62) (the spin persists
"after the user stops interacting", and a park *is* a stop).

`IsAnimating` now excludes a parked auto-scroll (`AutoScrollActive && !AutoScrollParked`),
aligning the property with the existing `StillAnimating` tick result. Resuming flow
(`ResumeAutoScrollFromPark`) re-engages it. Behaviour-only; no public API change.

Note: this is the surgical, platform-agnostic half of the #62 mitigation. Whether it
resolves the desktop spin depends on whether the consumer's loop keys off the
`IsAnimating` property versus `TickResult.StillAnimating`; the AT-SPI callback-cadence
hypothesis in #62 was investigated and **ruled out** — `ReadingPositionChanged` /
`PageChanged` fire only on real line/block/page transitions, never at frame cadence.

## 0.32.1 — Semi-auto: per-line reading beat on every line

Follow-up to 0.32.0. The intra-flow per-line beat (`AutoScrollLinePauseMs`) is now
held at **every** line end before advancing, wide lines included — not only on
fit-in-window lines. Previously a wide line (common at high magnification) reached
its right extent and snapped straight back to the next line's start with no rest, a
full-width carriage-return that read as abrupt and which `AutoScrollLinePauseMs`
could not soften (the beat was gated on the line fitting the viewport). Now the beat
gives a brief rest between "done reading this line" and the carriage-return on all
lines. Set `AutoScrollLinePauseMs = 0` to advance immediately as before. Removed the
now-unused `AutoScrollContext.LineFitsWindow`. No public API change.

Also raised the default `SnapDurationMs` 300 → 450 ms: the line-to-line (and
rail-mode zoom) snap at 300 ms arrived too fast, so the pixel-snapping settle at the
tail read as an abrupt "pop". 450 ms lands more gently. Affects fresh configs only;
existing persisted values are untouched and the value stays user-tunable.

## 0.32.0 — Semi-automatic auto-scroll (park at non-prose units)

Replaces rail-mode **fully-automatic** auto-scroll (the timer-driven "dwell" mode)
with **semi-automatic** scroll: prose flows line-by-line on a single speed knob,
and auto-scroll **parks** (waits for an explicit advance keypress) on arrival at a
non-prose unit (equation, table, figure, heading) and at column/page boundaries.
This deletes the dwell guess-subsystem — the five-plus millisecond knobs that tried
to guess reading speed and never felt trustworthy on dense math/stats PDFs — and
hands the high-variance "am I done with this unit?" decision back to the reader.
Same `P` toggle and `D`/`S` advance keys; full UX rationale lives in
`railreader2/docs/semi-auto-scroll-design.md`.

### Behaviour

- **Flow** advances line-by-line through prose, **across paragraph/block breaks within
  a column**, on `AutoScrollLinePauseMs`. Intra-flow pacing is the two honest cases: a
  wide line earns its time by scrolling (beat `0`); a fit-in-window line holds a flat
  `AutoScrollLinePauseMs` beat.
- **Park** (indefinite, no timer) on a line advance that enters a stop unit: a
  **stop-role block** (`AutoScrollStopClasses`), a **new chunk** (column/section break),
  or a **new page**. **One stop per unit, on entry** — within a multi-line stop block the
  remaining lines flow after resume, and leaving a stop block into prose does not park.
- `DocumentController.AutoScrollParked` reports the parked state; `ResumeAutoScrollFromPark()`
  resumes flow (the consumer routes the advance keys to it and shows a "parked — press D"
  affordance). Pan/zoom/inspect stay live while parked.

### ⚠ Breaking — `CoreSettings`

- **Removed:** `AutoScrollBlockPauseMs`, `AutoScrollEquationPauseMs`, `AutoScrollHeaderPauseMs`
  (and the internal `LineReadBudgetMs` / `MinLineReadMs` / `MaxLineReadMs` reading-budget
  tuning, which also drove the manual edge-hold short-line gate — manual edge-hold now
  advances purely on its hold timer).
- **Added:** `AutoScrollStopClasses` (`IReadOnlySet<BlockRole>`; default `Heading`, `Title`,
  `DisplayMath`, `Algorithm`, `Table`, `Figure`, `Chart` — see `DefaultRoleSets.AutoScrollStop`).
  `AppConfig` persists it; old configs silently drop the removed keys and pick up the default.
- **Kept:** `AutoScrollLinePauseMs` (now the sole intra-flow cadence knob),
  `AutoScrollTriggerEnabled`/`AutoScrollTriggerDelayMs`, `ScrollSpeedStart`/`Max`,
  `ScrollRampTime`, `SnapDurationMs`, `DefaultAutoScrollSpeed`.

Coordinate the bump with the railreader2 desktop update (config + key routing + the
parked affordance); test against the unreleased Core via the local-pack flow first.

## 0.31.0 — Encrypted (password-protected) PDF support

Lets consumers open, render, extract from, and **annotate** password-protected
PDFs — the exam-moderation case where exams are distributed as encrypted PDFs.
The native PDFium/PdfPig load functions always accepted a password; this threads
one through the Core interfaces so a consumer can supply it and detect when one
is needed. All additions are source-compatible (new parameters are optional).

### Added

- **`PdfPasswordRequiredException`** — thrown at the document-open boundary when a
  PDF is encrypted and the supplied password is missing or incorrect.
  `WrongPassword` distinguishes "needs a password" from "password was wrong" so
  the UI can prompt appropriately, then retry the open with the password.
- **Password parameters threaded through the platform-boundary surface:**
  - `IPdfServiceFactory.CreatePdfService(string filePath, string? password = null)`
  - `IPdfService.Password { get; }` (carried so the stateless text/link services
    can reopen the same encrypted document)
  - `IPdfTextService.ExtractPageText` / `GetTextRangeRects`,
    `IPdfLinkService.ExtractPageLinks`, `IPdfOutlineService.Extract` each take an
    optional `string? password`.
  - `IAnnotationStore.Load` / `Save` / `Delete` each take an optional
    `string? password`; `AnnotationFileManager.Checkout` accepts and retains it
    for the debounced auto-save flush.
  - `DocumentController.CreateDocument(string path, string? password = null)`.
  - `IMarkdownExportService.ExportAsync(..., string? password = null, ...)` — the
    Markdown export pipeline (text, annotations, and VLM figure crops) now opens
    and extracts from encrypted PDFs when given the password.

### Behaviour

- The PDFium open path (`SkiaPdfService` construction) now validates the password
  up front and surfaces `PdfPasswordRequiredException`; the PdfPig backend
  translates its `PdfDocumentEncryptedException` the same way.
- Saving annotations back into an encrypted PDF **preserves the encryption** (the
  moderated copy stays password-protected) — verified by test.
- `AnnotationExportService.Export` (flatten-to-new-document) **refuses** an encrypted
  source rather than emitting a plaintext copy, since a fresh PDFium document carries
  no `/Encrypt`. Annotate in place to keep encryption.
- **Markdown export now surfaces all reader-visible annotation types**, not just
  highlights and sticky notes: underline / strikeout / squiggly (with the text they
  cover), FreeText (typewriter) comments, carets, and rect/freehand drawings that
  carry a comment — emitted in document order. Text-markup annotations now also
  include the reviewer's attached `/Contents` comment (previously dropped), which is
  the substance of a moderation note.

### Changed (Markdown export internals)

- `PageMarkdownBuilder.PageAnnotations` now wraps a single ordered
  `IReadOnlyList<Annotation>` instead of separate `Highlights`/`Notes` lists, so
  adding annotation types needs no shape change. Source-breaking only for direct
  constructors of that type (the export test project); `IMarkdownExportService`
  consumers are unaffected.

## 0.30.0 — Staggered-column detection for rail-mode chunking

Resolves the harmful half of the column-block heuristic limitation documented in
`0.29.0`. Behaviour-only — no public API change (`BlockGeom` is internal).

### Fixed

- **A full-width spanner no longer frames a *staggered* column across the
  gutter.** The `0.29.0` spanner barrier classified a block as a "column" only
  when *some* other navigable block sat directly beside it (y-overlapping,
  x-disjoint). A column whose body sits higher or lower than the other column —
  so it vertically overlaps nothing across the gutter — was missed, letting a
  full-width caption/figure/text above or beside it merge into its chunk and
  frame the camera across the gutter. `BlockGeom.MarkColumnBlocks` now augments
  the pairwise test with **column-band detection**: it drops near-full-width
  straddlers, sweeps the rest for whitespace gutters, validates each band
  (absolute width, width-balance vs. the widest band, and height coverage), and
  flags a block when it sits in one of two or more genuine bands — recognising a
  staggered column by its X-band rather than a pairwise overlap. Validated on a
  119-PDF corpus (44 RailDLA + 75 ScienceDirect two-column papers, Heron INT8):
  5 pages improved (2 of them removed a real across-the-gutter frame), 0
  regressed, block detection and line detection byte-identical.

  The band signal is **OR-ed onto** the pairwise floor — it can only *add* a
  chunk boundary, never remove one — so it cannot regress the across-the-gutter
  framing the barrier exists to prevent (only *removing* a boundary can do that).

  **Known limitation (intentional):** an incidental narrow side-float (a caption
  / footnote beside the body on an otherwise single-column page) still flags the
  body via the pairwise floor, so a title above it is split into a separate
  chunk. This is a benign over-segmentation (both framed at single-column width,
  nothing framed across a gutter); it is left as-is because clearing the flag is
  the same "remove a barrier" move that would risk the across-the-gutter
  regression, and telling the two cases apart needs region-level column analysis.

### Changed

- **`BlockGeom.MarkColumnBlocks` now takes the page width** (needed to drop
  full-width straddlers before gutter detection). Internal API; nothing
  downstream sees it. The pairwise `IsSideBySide` / `AnySideBySide` predicates
  are unchanged and still back the XY-cut density guard.
- **Shared the column-geometry primitives into `BlockGeom`.** `BlockGeom` now
  owns `UnionLength` (1-D interval union) and `NonStraddledGutters` (the
  running-max-right gutter sweep); `XYCutPlusPlusResolver` (`UnionHeight`,
  `CoverageAtX`, `FindColumnSplit`) and the chunk band detector both route through
  them, collapsing three duplicate copies of the interval union and two of the
  gutter sweep so the reading-order resolver and rail chunking cannot drift on
  what a column gutter — or its height coverage — is. Behaviour-preserving:
  verified byte-identical (block detection, line detection, reading order, and
  chunking) across the 119-PDF corpus.

### Fixed (tests)

- **Stabilised the timing-dependent `AutoScrollStateMachineTests.Tick_WhenScrolling_MovesCameraLeft`.**
  It started a real `Stopwatch` and read it on the same line, so the elapsed could
  round to zero and leave the camera at `0` — a spurious failure that also ran in
  the tag-publish job. It now injects a fixed elapsed-time source, like the other
  scroll-positioning tests.

### Migration (railreader2)

- No API changes; bump the NuGet reference to `0.30.0` to pick up the chunking
  fix.

## 0.29.1 — Shared side-by-side geometry helper

Internal refactor only — no behaviour change and no public API change.

### Changed

- **Promoted the side-by-side / overlap geometry into a shared `BlockGeom`
  helper.** `XYCutPlusPlusResolver` (the XY-cut density guard) and `RailNav`
  (rail-mode chunking) each carried their own copy of the same
  y-overlap/x-disjoint "column" scan — including duplicate `XOverlap`/`YOverlap`
  predicates and two separate O(n²) double-loops. Both now consume one internal
  `BlockGeom` utility (`XOverlap`, `YOverlap`, `IsSideBySide`, `AnySideBySide`,
  `MarkColumnBlocks`), so the single definition of "side-by-side" can no longer
  drift between rail chunking and reading-order. Behaviour is identical (the
  extracted predicates and loops match the originals verbatim).

### Migration (railreader2)

- No API changes; the bump to `0.29.1` is optional (no behaviour change).

## 0.29.0 — Drop-cap line detection & rail-mode column framing

Two reading-experience fixes for two-column / drop-cap layouts, plus the
code-review follow-ups. Behaviour-only — no breaking public API (one additive
`public const`).

### Fixed

- **Drop caps no longer collapse the lines they span.** In char-box line
  detection a drop cap is one oversize glyph 2–3 lines tall; it was clustered by
  mid-Y into a neighbouring line and then inflated that line's band to the full
  glyph height, so the overlap-merge in `NormalizeLines` swallowed every line the
  cap spanned into one. Oversize glyphs (taller than `OversizeGlyphFactor`× the
  block's median char height) are now lifted out before clustering and
  re-attached: a multi-line spanner widens only the topmost line's horizontal
  extent (never a line's height); a single-line glyph (tall operator / raised
  cap) folds back in. Left off for math, where a tall bracket should still merge
  stacked rows.
- **Rail mode no longer frames a single column across both columns.** A
  full-width block (abstract, title, full-width figure) sitting above a column
  was merged into that column's navigation chunk — `SameChunk` merged on overlap
  ≥ 50% of the *narrower* block, which a full-width block always satisfies — so
  the camera framed the column across the gutter even though the line highlight
  stayed in the column. `SameChunk` now refuses to merge a near-full-width
  spanner (≥ `ChunkSpannerWidthFraction` of the page) with a block that belongs
  to a real column (one with a side-by-side neighbour); a full-width body still
  chunks with its narrow heading in a single-column region.

### Added

- **`RailNav.ChunkSpannerWidthFraction`** — public tuning constant for the
  chunk-spanner barrier.

### Migration (railreader2)

- No API changes; bump the NuGet reference to `0.29.0` to pick up the fixes.

## 0.28.0 — RailReader.Export is now a published package

Relocates the PDF→Markdown export pipeline into this solution as a new,
separately published NuGet package (`RailReader.Export`). It previously lived in
the `railreader2` repo as an internal `ProjectReference` of `RailReader2.Cli`,
which made the pipeline impossible to consume directly. No source-level API
changes — the four types move verbatim.

### Added

- **`RailReader.Export` package.** Composes the Core primitives (layout
  analysis, rendering, per-block VLM transcription) into a Markdown document,
  applying heading-level heuristics and per-block formatting policy. Public
  surface: `MarkdownExportService`, `PageMarkdownBuilder`, `HeadingLevelResolver`,
  `LayoutAnalysisPipeline`. Depends on `RailReader.Core`, `Core.Pdfium`,
  `Core.Analysis`, `Renderer.Skia`, and `Core.Vlm.OpenAI`.

### Migration (railreader2)

- Switch `RailReader2.Cli` and `RailReader.Export.Tests` from the
  `ProjectReference` to `PackageReference RailReader.Export` (0.28.0), and remove
  the in-repo `src/RailReader.Export/` copy.

## 0.27.0 — seat a specific line when framing a block

Additive, backward-compatible extension to the smooth "frame a detected block"
gesture. Callers that use the existing signatures are unaffected.

### Added

- **`SmoothlyFrameBlock` can seat a specific line.** A new optional
  `int line = 0` parameter on `DocumentController.SmoothlyFrameBlock` (and on the
  underlying `RailNav.TrySetCurrentByPageIndex(int, int)`) lands the rail on an
  arbitrary line of the target block in a single smooth motion, instead of always
  seating line 0. The line is clamped to the block's line range, and — crucially —
  is now honoured through the rail-**activation** reset that fires when the zoom
  crosses the rail threshold mid-flight (previously that reset forced the line
  back to 0, so a post-framing line set was clobbered). Non-navigable blocks
  (figures/tables) still fall back to a geometric centred frame and ignore the
  line argument. The parameter is appended last (`SmoothlyFrameBlock(int,
  double?, double?, int)`) so all existing positional calls keep compiling; pass
  it by name (`SmoothlyFrameBlock(block, line: n)`) for clarity. Unblocks the
  railreader2 Portals "Go to source" path, which can now land on the referencing
  line directly and drop its deferred-timer workaround. (#52)

## 0.26.0 — per-animation zoom duration

### Added

- **Per-animation zoom duration.** `ZoomAnimation` gains an optional `DurationMs`
  (defaults to the native `CoreTuning.ZoomAnimationDurationMs`, 180 ms);
  `ZoomAnimationController.StartTo` / `StartCameraOnly` and
  `DocumentController.SmoothlyFrameBlock` take an optional `durationMs` so a
  deliberate framing gesture can request a gentler ease while wheel/keyboard
  zooms stay native. Backward-compatible: omitting `durationMs` keeps 180 ms.

## 0.25.0 — natural line-end pacing in rail mode

Forward advancing in rail mode (manual edge-hold and auto-scroll) no longer
flashes past lines that earn little or no horizontal scroll travel. This is a
behaviour-only release — no public API changes — but rail-navigation pacing
changes, and the previously-inert `AutoScrollBlockPauseMs` setting now takes
effect.

### Changed

- **Short-line reading beat.** The forward line-advance fires at a line's right
  *extent*, so a line narrower than the viewport reaches the edge the instant it
  is framed and earns almost no reading time — worst at a paragraph's short
  final line, which flashed straight into the next chunk. Such lines now hold a
  reading beat first, sized in **page space** (zoom-independent) from the line's
  text width over the reading pace, then floored and capped
  (`CoreTuning.MinLineReadMs` 350 ms / `MaxLineReadMs` 1200 ms). Whether a line
  is "short" is judged in screen pixels (`lineWidthPx ≤ windowWidth`), so the
  gate is correctly zoom-aware. Applies to both auto-scroll and the manual
  edge-hold; wide lines and backward navigation are unaffected.
- **Uniform end-of-block settling dwell.** Auto-scroll now holds a settling
  dwell at the end of *every* block before advancing, independent of the final
  line's width, so short / medium / long paragraph ends pace alike. Previously a
  medium final line — too wide for the reading beat, too short to earn scroll
  time — advanced immediately.
- **`AutoScrollBlockPauseMs` is now consumed.** This setting (default 600 ms,
  already present in `CoreSettings` / `AppConfig`) drives the end-of-block dwell
  above. It previously had no effect on Core behaviour.

## 0.24.0 — configurable render-quality presets

Render DPI tuning is now driven by a 7-preset schema instead of hardcoded
constants. Additive and backward-compatible: the new `Quality` default
reproduces the previous behaviour (DPI cap 600, tier step 75) exactly, so
existing configs and output are unchanged.

### Added

- **`RenderQuality` enum** (`RailReader.Core.Models`) with presets `Ultra`
  (800 DPI / 50 step), `Quality` (600 / 75, default), `High` (525 / 85),
  `Balanced` (450 / 100), `Medium` (400 / 125), `Performance` (350 / 150), and
  `Custom` (user-defined max-DPI / tier-step). Persisted as an integer in
  `AppConfig`, so member order is part of the on-disk contract — append, never
  reorder.
- **`RenderDpiSettings` record struct** (`RailReader.Core.Models`) carrying the
  resolved DPI cap, tier step, floor, pixel-area ceiling, and hysteresis
  factors. `RenderDpiSettings.ForPreset(quality, customMaxDpi, customTierStep)`
  maps a preset to concrete parameters; `RenderDpiSettings.Default` equals the
  `Quality` preset.
- **`CoreSettings.RenderDpi`** carries the resolved `RenderDpiSettings` into
  Core. **`AppConfig.RenderQuality` / `CustomMaxRenderDpi` /
  `CustomRenderTierStep`** are the persisted user choice; `ToCoreSettings()`
  resolves them into `RenderDpi`.
- **Pixel-area ceiling** in `DocumentState.CalculateRenderDpi`: a full-page
  bitmap is capped at `RenderDpiSettings.MaxMegapixels` (default 64 MP) by
  lowering the effective DPI on large-format pages, never below the readability
  floor. Guards high presets (e.g. Ultra @ 800 DPI) from runaway allocations.

### Changed

- **`DocumentState.CalculateRenderDpi` signature** is now
  `CalculateRenderDpi(double zoom, double pageWidthPts, double pageHeightPts, in RenderDpiSettings settings)`
  (was `CalculateRenderDpi(double zoom)`). The DPI cap, tier step, floor, and
  hysteresis factors — previously hardcoded literals — are read from the passed
  settings. Breaking for direct callers of this static method (there were none
  in-tree). The method defensively normalises the bounds (step ≥ 1, a positive
  floor, `MaxDpi ≥ MinDpi`) so a degenerate/`default` settings struct can never
  return a 0 DPI or throw from `Math.Clamp`; valid presets are unaffected.
- **Changing the render-quality preset invalidates the page cache at runtime.**
  Both config paths (`OnConfigChanged` and `OnSliderChanged`) propagate the new
  settings to each open document, which drops its prefetched bitmap and forces
  the current page to re-render at the new DPI — no application restart required.
  The invalidation is gated on the resolved DPI tuning actually changing
  (`RenderDpiSettings` value equality), so unrelated settings that funnel through
  these paths (dark mode, scroll speed, …) don't drop the prefetch buffer. The
  forced re-render respects the scroll-skip guard: it is deferred (kept dirty)
  while scrolling and applied from the animation tick — which polls the pending
  flag every frame — the moment the PDFium gate and scroll allow. If the
  background re-render fails, the pending flag is re-armed so the change is
  retried rather than silently lost.

> Note: display-scale-factor DPI scaling was deliberately **not** implemented.
> The desktop consumer's compositor already applies the display scale to the
> rendered bitmap, and the renderer carries ~2× oversampling headroom plus
> adaptive mipmaps for HiDPI; multiplying DPI by the display scale in Core would
> double-count and risk OOM with no fidelity gain.

## 0.23.0 — faster page text queries

Performance pass over `PageText` geometric extraction. No public API or
behavioural changes.

### Changed

- **Y-band spatial index for `PageText` geometric queries.**
  `ExtractTextInRect` / `ExtractBlockText` previously scanned every `CharBox`
  on the page per call, making `GetPageDescription` O(blocks × chars)
  (~4.6 ms for a 50-block / 5000-char page). They now use a lazily-built,
  cached index of char boxes sorted by vertical midpoint (built once per
  `PageText`, which is cached per page) and binary-search the relevant Y-band,
  with an index-order linear fallback when the rect covers most of the page so
  large-rect extraction never regresses. Measured ~2.4× faster on
  `GetPageDescription`; small-rect (per-line) queries ~7× faster. Output is
  identical to the previous implementation.
- **`PdfPigSkiaPdfService.RenderAtPixelSize`** now takes `PdfPigGate.Lock` once
  and resolves the page once per render, instead of locking and resolving twice
  (via a separate `GetPageSize` call).

## 0.20.0 — smooth zoom-to-block primitives; line-end advance; PdfPig spacing

Adds Core primitives for smoothly framing a specific detected layout block —
intended for scripted, faithful control of the real GUI (e.g. demonstration
videos) — reusing the existing eased zoom controller and rail's exact framing.
Also fixes the rail line-advance trigger and PdfPig text reconstruction.

### Added

- **Smooth, identity-addressed zoom-to-block.** `DocumentController.SmoothlyFrameBlock`
  / `SmoothlyFrameRole` animate an eased zoom+pan onto a page-level block (auto-fit
  or explicit zoom, floored at the rail threshold so rail framing applies);
  `AnimateCameraTo` moves the camera to an explicit target; `IsAnimating` reports
  whether any camera animation is in flight. Backed by `ZoomAnimationController.StartTo`
  (explicit-target start, native 180 ms cubic ease-out), `RailNav.TrySetCurrentByPageIndex`
  / `ComputeSnapTarget` / `PinCurrentBlockForActivation`, and
  `DocumentState.ComputeBlockFitZoom`.

### Fixed

- **Rail line advance fired at the block edge, not the line end.** Holding forward
  scroll on a short line inside a wide block forced scrolling through trailing empty
  space before advancing. `IsAtHardEdge` (and the auto-scroll line-end check) now use
  the current line's right extent. Horizontal panning of wide content is unchanged
  (`ClampX` still bounds by the column/chunk).
- **PdfPig fragmented same-line words into separate lines.** Same-line detection used
  a word-midpoint heuristic that mis-classified zero-height baseline-anchored space
  glyphs (emitted by some producers, e.g. SkiaSharp) as line breaks — yielding
  `Page\n \n1\n of 3`. It now uses vertical-range overlap. PdfPig backend only.

## 0.19.1 — reading-order: two-column pages with full-width top matter

Fixes column **interleaving** in `XYCutPlusPlusResolver` (the resolver used for
model-less detectors — Heron, PP-DocLayout-S) on two-column pages that carry a
tall full-width figure + caption above the columns (e.g. an academic page whose
"Fig. N" block and its caption sit above the body). No public API change; the
reading order these detectors produce simply improves. Behavioural only —
no consumer code changes required.

### Fixed

- **Columns interleaved when a tall full-width figure + caption sat atop the
  page.** The stacked top matter spans the column gutter, so its vertical
  coverage at the gutter exceeds the projection-split threshold and no column
  gutter is found for the whole page. `IsDenseSingleColumn` then suppressed the
  horizontal cut that would have peeled the top matter off, because its density
  metric (`Σ block heights / region height`) double-counts stacked columns — it
  is always ≳1.3 on a dense two-column region, so the guard fired on every such
  page. The page fell through to leaf row-banding, which reads left-pair,
  right-pair, left-pair … instead of whole-left-then-whole-right. The guard is
  now restricted to an actual single column: it bails out when any two blocks sit
  side by side (vertically overlapping but horizontally disjoint).
- **Figure caption stranded between the columns.** Once the columns were
  recovered, a full-width caption straddling the gutter was still assigned to a
  column by its centre, landing mid-stream between left and right. Before a column
  split, a full-width horizontal divider (≥55% of the region width, overlapping
  nothing vertically) at the top extreme is now peeled into the reading stream by
  its Y position first, so a caption stays with the figure above it.

Validated with `tools/order-eval` (PP-DocLayout-V3 reading order as reference,
732 corpus pages): column-interleaving pages 15 → 1, mean body Kendall-τ distance
0.0546 → 0.0489, perfectly-ordered pages 155 → 161.

## 0.19.0 — agent / automation API surface

Adds a headless, agent-drivable surface to `DocumentController`: structured query
methods, observable navigation events, and an accessible page description. Mostly
**additive**, with one breaking signature change called out below.

### Added

- **Query methods** for agents / screen readers: `GetReadingPosition(int? index)`
  → `ReadingPosition` (page, block index, line index, role, block/line text,
  geometry), `GetPageDescription(int? index, int? page)` → `PageDescription` (all
  blocks with roles, text previews, reading order), and the supporting records
  `ReadingPosition` / `BlockSummary` / `PageDescription` in `RailReader.Core.Commands`.
  `ReadingPosition.BlockIndex` is the page-level block index, so it correlates
  directly with `BlockSummary.Index`.
- **`NavigateToRole(BlockRole, bool forward = true)`** — jumps the rail cursor to the
  next/previous navigable block of a given role on the current page, landing on the
  block's first line. Backed by the new `RailNav.TryNavigateToRole`.
- **Observable events** `PageChanged` (`Action<int>`), `ReadingPositionChanged`
  (`Action<ReadingPosition>`, payload carries position/geometry only — text fields
  are empty by design; call `GetReadingPosition()` for text), and `AnalysisPageReady`
  (`Action<int>`, fires once per completed page of an open document).
- **`PageText.ExtractBlockText(LayoutBlock, int maxChars, out bool truncated)`** — a
  bounded preview extractor; `truncated` reflects the real content length, not the
  trimmed preview length.
- `docs/agent-api.md` documents the surface.

### Breaking

- **`DocumentController.PollAnalysisResults()`** return type changed from
  `(bool GotResults, bool NeedsAnimation)` to
  `(bool GotResults, bool NeedsAnimation, bool PageChanged)`. Consumers that
  destructured the 2-tuple must add the third element.

## 0.18.1 — straight markup baselines

### Fixed

- **Authored Underline/StrikeOut/Squiggly rendered with a ragged baseline (#37).**
  `AnnotationInteractionHandler.MergeCharBoxesIntoLines` grouped selected characters
  into lines by character *top* with a 4px threshold. Ascenders and capitals (`l`, `h`,
  `T`) sit several px above x-height letters, routinely exceeding 4px, so a single visual
  line fragmented into multiple rects of differing top/bottom — and the markup renderer
  drew the line at each rect's own y, producing a jumping baseline. Highlights hid it
  (abutting filled boxes); the line-style markups exposed it. The merge now groups by
  **vertical overlap** with the running line band, so one rect spans the whole line
  (top = min, bottom = max) regardless of ascenders/descenders, and the markups draw
  straight. Highlight rects authored over a line are tidier as a side effect. Native
  reviewer markups (read from `/Annots` quad-points) were never affected.

  *Deferred (per #37, lower priority):* nudging an underline up to the text baseline
  (above descenders) rather than the line-band bottom — needs the renderer to carry the
  x-height band, a larger change than the straightness fix.

## 0.18.0 — markup + FreeText authoring

Closes the authoring gap for annotation types the model already read and wrote but
could not be *created*: the drag-over-text markup tools (Underline / StrikeOut /
Squiggly) and the FreeText ("typewriter") tool. Purely **additive** — existing public
signatures are unchanged; consumers opt in via the new `AnnotationTool` values and the
new `AnnotationInteractionHandler` members.

### Added

- **Drag-over-text markup tools.** `AnnotationTool` gains `Underline`, `StrikeOut`, and
  `Squiggly`. In `AnnotationInteractionHandler` they follow the exact Highlight path
  (`SetAnnotationTool` → pointer down/move/up → preview → commit), reusing the same
  text-selection→rects pipeline (`BuildHighlightRects`) and differing only in the
  committed `TextMarkupAnnotation` subtype. The commit is now routed through a
  subtype-parameterised helper, `CreateTextMarkup(tool, rects, color, opacity)`, instead
  of four copies; `IsTextMarkupTool(tool)` classifies the markup tools.
- **FreeText authoring.** `AnnotationTool.FreeText` plus a creation path:
  - the drag gesture builds a box preview and, on pointer-up, stashes a
    `PendingFreeText` box for the UI to fill (`CommitPendingFreeText(doc, text)` /
    `CancelPendingFreeText()`); a plain click falls back to a default-sized box;
  - `AddFreeText(doc, x, y, w, h, text, fontSize)` creates one directly (headless /
    text-collected-up-front consumers).
- **`FreeTextAnnotation.FontSize`** (defaults to 12) — the point size synthesised into
  the PDF `/DA`.

### Fixed / changed

- **FreeText now renders when authored.** PDFium creates the `/FreeText` object but never
  generates the `/DA` (default appearance) it needs, which is why an authored FreeText was
  previously invisible (it was the one subtype not covered by viewer-side appearance
  synthesis). `PdfAnnotationWriter` now synthesises a minimal `/DA`
  (`/Helv <size> Tf <r g b> rg`, the colour from `Color`/`FontSize`); viewers
  (Poppler, MuPDF, Acrobat) synthesise the appearance from `/DA` + `/Contents` — the same
  contract the markup subtypes already rely on, verified for FreeText in
  `AnnotationApFidelityTests`. **No baked `/AP` is needed** (and PDFium's `FPDFAnnot_SetAP`
  can't attach a font `/Resources` dict, so a hand-rolled `/AP` would render *less*
  reliably than viewer synthesis). The text colour lives in `/DA`, not `/C`, so no opaque
  background box is painted.
- **Faithful FreeText round-trip.** `PdfAnnotationReader` parses the text colour and font
  size back out of `/DA`, and `AnnotationEquivalence` compares `FontSize`, so an authored
  FreeText survives read→edit→write losslessly. A subtype-resolved colour (FreeText `/DA`)
  now takes precedence over PDFium's `FPDFAnnot_GetColor`, which reports a bogus black for a
  FreeText that carries no `/C`. In-place FreeText edits update `/DA` (not `/C`).

## 0.17.1 — sticky-note popup fix

### Fixed

- **Native PDF sticky notes rendered an empty popup (#34).** A `Text`
  (sticky-note) annotation read from a PDF carries its comment in
  `Annotation.Contents`, but `AnnotationRenderer.DrawTextNote` keyed entirely off
  the legacy `TextNoteAnnotation.Text` field — empty for `Source.InPdf` notes — so
  the on-canvas popup drew nothing even though the data was present. The render path
  now uses the same effective-contents notion as the writer and equivalence checks.

### Added

- **`Annotation.EffectiveContents`** (virtual, `[JsonIgnore]`) — the single
  cross-assembly definition of an annotation's display/round-trip body:
  `Contents`, with `TextNoteAnnotation` falling back to its legacy `Text` field.
  `AnnotationEquivalence.EffectiveContents` now delegates to it.

## 0.17.0 — native PDF annotations

Annotations can now live **inside the PDF** (the document's own `/Annots`), so
RailReader interoperates with Acrobat Pro review workflows: it reads the
reviewer's comments, and writes/edits/deletes annotations back into the file as
if they were created natively. This is **opt-in** — the default
`DocumentController` wiring (a consumer-supplied `AnnotationService`) is unchanged;
a consumer activates it by injecting `CompositeAnnotationStore.Default` as its
`IAnnotationStore`.

### Added

- **In-PDF annotation store.** `CompositeAnnotationStore` (an `IAnnotationStore`)
  makes the PDF's `/Annots` the canonical store and keeps the JSON sidecar as a
  fallback. `Load` reads native annotations (via `PdfAnnotationReader`) and merges
  the sidecar; `Save` routes by writability — **writable + unsigned** PDFs are
  reconciled in place (`PdfAnnotationStore` → `PdfAnnotationWriter`, full
  `FPDF_SaveAsCopy` rewrite preserving `/Annots`/AcroForm), while
  **read-only / signed** PDFs fall back to the sidecar. Reconciliation is keyed by
  `/NM`: idempotent add, delete, and value-based edit (unchanged annotations are
  left byte-for-byte untouched).
- **New annotation subtypes:** `UnderlineAnnotation`, `StrikeOutAnnotation`,
  `SquigglyAnnotation` (under a shared `TextMarkupAnnotation` base), plus
  `CaretAnnotation` and `FreeTextAnnotation`. Carets are read-only (PDFium can't
  create them). Rendered and hit-testable via `AnnotationRenderer` /
  `AnnotationGeometry`.
- **Round-trip metadata on `Annotation`:** `Author`, `Contents`, `Subject`,
  `NativeId` (`/NM`), `CreatedUtc`, `ModifiedUtc`, `State` (`ReviewState`),
  `InReplyTo` (`/IRT`, read-only), `Source` (`AnnotationSource`), `Flags` (`/F`),
  and faithful `ColorComponents` (`/C`).
- **Consumer signals:** `CompositeAnnotationStore.OnSidecarFallback` (a save was
  stored separately because the PDF is read-only/signed) and `OnSidecarMigration`
  (a writable PDF's existing sidecar annotations will be baked into the file on the
  next save — a heads-up before notes enter a shareable document).
- PDFium read/write bindings for the `FPDFAnnot_*` annotation surface and
  `FPDF_GetSignatureCount` / `FPDF_GetPageCount`.

### Changed

- **Breaking (minor source impact):** `HighlightAnnotation` now derives from
  `TextMarkupAnnotation` rather than `Annotation` directly; an exhaustive
  pattern-match over annotation types should add cases for the new subtypes.
- `AnnotationFile.Pages` / `Bookmarks` are now `{ get; set; }` (were get-only) —
  see Fixed.
- `AnnotationExportService` delegates per-annotation writing to the shared
  `PdfAnnotationWriter` and writes only RailReader-authored annotations
  (`Source != InPdf`); native ones already arrive via `FPDF_ImportPages`, so this
  removes the double-write that duplicated every native annotation in an export.

### Fixed

- **Sidecar reload data loss:** `AnnotationFile.Pages` / `Bookmarks` were get-only,
  which the source-generated serializer does not repopulate on deserialize — so
  `AnnotationService.Load` returned them **empty** and saved annotations/bookmarks
  silently vanished on reload. Adding setters fixes the round-trip.
- Reconciliation no longer duplicates in-PDF annotations that lack a `/NM`, and no
  longer marks empty-geometry annotations as persisted (which lost them from both
  the PDF and the sidecar).
- Colour / opacity / fill / stroke-width edits now persist (annotation equivalence
  compares style), and `RectAnnotation.Filled` + stroke widths round-trip.
- `CompositeAnnotationStore.Default`'s caches are thread-safe and path-normalised
  (case-sensitive `Ordinal`), and `MoveAnnotation` handles the new markup subtypes.

## 0.16.0 — analysis-tuning knobs in AppConfig

Surfaces the 0.15.0 `CoreSettings.BackgroundAnalysisWindowPages` and
`CoreSettings.PageCacheRadius` through the file-backed `AppConfig` so desktop /
consumer apps can persist and expose them as user settings (unblocks
railreader2#133 Part B).

### Added

- **`AppConfig.BackgroundAnalysisWindowPages`** (default `12`) and
  **`AppConfig.PageCacheRadius`** (default `24`), both mapped into
  `ToCoreSettings()`. Purely additive — no `SchemaVersion` bump and no
  migration: configs written before these keys existed deserialize to the
  defaults (covered by a regression test).

## 0.15.1 — internal cleanup

No behaviour or API change — a quality pass over the 0.15.0 analysis code.

### Changed

- `BackgroundAnalysisQueue.Reset` computes its window bounds with a single
  clamp expression instead of a whole-document/windowed `if`/`else` (the
  `<= 0` whole-document case now falls out of the same `Math.Min`/`Math.Max`).
- Dropped a redundant empty-check in the per-page cache eviction helper.

## 0.15.0 — bounded background analysis + per-page cache eviction

Follow-up to the 0.14.0 profiling work. Two changes that stop sustained CPU
and unbounded memory growth on long reading sessions over large documents.

### Added

- **`CoreSettings.BackgroundAnalysisWindowPages`** (default `12`): the
  background analysis sweep now covers only ±N pages around the current page
  instead of eagerly analysing every page of the document up front. The window
  re-centres on the current page as the reader navigates, so the whole document
  is still analysed page-by-page while reading — but opening a file no longer
  pins every core for the length of the document (and, with multiple tabs open,
  for every tab). `<= 0` restores the legacy whole-document sweep. Once the
  window is covered the queue reports exhausted, letting the consumer's
  background poll timer stop.
- **`CoreSettings.PageCacheRadius`** (default `24`): pages farther than this
  from the current page are evicted from the per-page **text** and **link**
  caches (they re-extract cheaply on revisit), bounding the previously
  monotonic managed-heap growth of reading a large PDF end-to-end. `<= 0`
  disables eviction. The analysis-geometry cache is intentionally **not**
  evicted — it is cheap to retain and expensive (an ONNX inference) to recompute.

### Changed

- `BackgroundAnalysisQueue` now takes a window size and bounds its
  forward/backward scan to that window (recomputed on each `Reset`).
- `DocumentState.CurrentPage` evicts distant text/link cache entries on change;
  `DocumentController.OnConfigChanged` propagates the new tuning to open
  documents via `DocumentState.UpdateBackgroundSettings`.

Both settings flow through to consumers as defaults without any config-layer
change; a consumer can override them in its `CoreSettings` snapshot.

## 0.14.0 — conservative ONNX session defaults

Profiling the RailReader2 Linux AppImage traced its CPU/RAM appetite to the
layout analyzers' ONNX Runtime session: a bare `new SessionOptions()` let ORT
default `IntraOpNumThreads` to the physical-core count (a single page inference
fanned across every core — ~13× CPU on a 14-core box) and left the CPU memory
arena enabled (a sticky, never-returned native-RSS floor of ~420 MB). Neither
was tunable from outside the process — the managed `Microsoft.ML.OnnxRuntime`
build ignores `OMP_NUM_THREADS`/`ORT_INTRA_OP_NUM_THREADS` and ORT sets its own
per-thread affinity, so `taskset` is partly defeated. The only effective lever
is `SessionOptions` itself.

### Changed

- **All three layout analyzers (`LayoutAnalyzer`, `HeronLayoutAnalyzer`,
  `PPDocLayoutSLayoutAnalyzer`) now build their `SessionOptions` with
  conservative CPU defaults** via the shared `AnalyzerSessionOptions` helper:
  `IntraOpNumThreads = clamp(ProcessorCount, 1, 4)`, `InterOpNumThreads = 1`,
  `ExecutionMode = ORT_SEQUENTIAL`, and `EnableCpuMemArena = false`. This caps
  inference to at most 4 cores and removes the retained-arena RSS floor. The
  per-analyzer `ConfigureSession` hook still runs **after** these defaults, so a
  consumer can restore the previous all-cores behaviour or raise the cap.

  *Behavioural change:* consumers that relied on inference saturating all cores
  for minimum per-page latency will see slightly higher per-page wall time in
  exchange for a machine that no longer pins every core. Override via
  `ConfigureSession` if the old behaviour is wanted.

## 0.13.2 — review-driven fixes

Fixes from a repo-wide multi-agent review of the 0.10–0.13 reading-order /
line-detection / rail-navigation work.

### Fixed

- **Auto-scroll: fit-in-window blocks within a chunk now keep their dwell.** A
  within-chunk block crossing carried `PauseAutoScroll(0)`, which didn't reset
  the per-block dwell flag, so the second short block in a column flashed past
  without its settling pause. Dwell now resets on any block change, independent
  of the (chunk-gated) heavy entry pause.
- **Rail framing: no snap-then-jump for centering-role content of width
  0.75–1.0× window.** The snap target and the per-frame clamp used different
  centering thresholds (0.75 vs 1.0); both now share one predicate.
- **`LineDetector.NormalizeLines`: a line whose horizontal extent doesn't overlap
  its block no longer lands outside the block** (it now spans the block, anchored
  at its left), preserving the inside-block invariant the renderers rely on.

### Changed

- Pre-mask medians are computed from the original blocks, not the (inflated)
  super-block unions, so margin-note/spanner thresholds aren't skewed.
- Heading attachment is bounded to a short local nudge (`HeadingAttachMaxShift`),
  so a distant geometric match can't reorder many intervening blocks.
- Projection-split flank scan is restricted to the validated interior band.
- Multi-member super-block expansion uses the shared leaf ordering (content-stream
  tie-break for same-row blocks) instead of bare left-to-right.
- The line-focus indicator bar anchors to the block's left edge (stable rail)
  rather than the per-line tight extent.
- Per-page reading-order char-index lookup scans only the row's Y band.

## 0.13.1 — fix auto-scroll line-advance jitter

### Fixed

- **Auto-scroll no longer overshoots left then snaps back on each line advance.**
  The carriage-return snap target (a 5% line-start inset) sat *outside* the
  scrollable range for content wider than the window, so `ClampX`'s soft-ease
  treated it as over-scroll and pulled the camera left frame-by-frame after the
  snap before scrolling resumed. `ComputeTargetCamera` now hard-clamps the target
  into the scrollable range, so the snap lands exactly where the camera is held
  and the per-frame soft clamp is a no-op. (Pre-existing; most visible at high
  zoom where lines are wider than the window.)

## 0.13.0 — rail navigation chunks

Rail mode now reads a column as one continuous unit instead of stepping
block-by-block, building on the self-describing lines from 0.12.0.

### Added

- **`RailNav` navigation chunks.** Consecutive navigable blocks that read
  continuously down one column (overlapping horizontally, small vertical gap ≤
  `RailNav.ChunkMaxGapPoints`) are grouped into a "chunk". New public surface:
  `RailNav.CurrentChunk`, `RailNav.ChunkCount`, `RailNav.ChunkMaxGapPoints`.
  A column change or a section-sized gap starts a new chunk.

### Changed

- **Camera framing is per-chunk, not per-block.** Horizontal clamping, centering,
  edge-hold and snap targets now frame the whole chunk, so crossing a block
  boundary within a column (e.g. a narrow heading into a wide paragraph) no
  longer shifts the view sideways. For single-block chunks this is identical to
  the previous behaviour.
- **Auto-scroll pacing is per-chunk.** The heavier role-based entry pause fires
  only when auto-scroll crosses into a *new* chunk (a new column/section);
  block boundaries within a column read straight through without the previous
  stutter. Per-line read pacing is unchanged.

## 0.12.0 — self-describing lines + line-detection fixes

Foundation for navigation chunks: each detected line now carries its own
horizontal extent and the line set is contract-guaranteed. Also fixes the
dominant line-detection error found by the Surya oracle (see `tools/line-eval`).

### ⚠ Breaking (source-compatible for readers)

- **`LineInfo` gained `X` and `Width`:** `LineInfo(float Y, float Height, float X, float Width)`.
  `Y` (centre) and `Height` (span) keep their meaning, so code that reads
  `.Y`/`.Height` is unaffected; only code that *constructs* `LineInfo` must pass
  the two new fields. Populated from char extents (tight) or block width (pixel/
  atomic/fallback).

### Changed

- **`LineDetector` normalizes its output** (`NormalizeLines`): positive height,
  geometry clamped inside the block, sorted top-to-bottom, overlapping lines
  merged — making the invariants every consumer (rail stepping, snap, line
  focus/highlight, chunk concatenation) assumed actually guaranteed.
- **DisplayMath over-segmentation fixed:** math blocks now use a larger cluster
  split threshold (`MathSplitMultiplier` 1.3×) so a single display equation's
  stacked parts don't fragment into 3–4 lines, while genuine multi-line
  derivations still split. Validated against the Surya line oracle: overall line
  F1 0.964 → **0.973** (precision 0.962 → 0.980), DisplayMath line-count error
  −31%.
- **Renderers use per-line horizontal extent:** `OverlayRenderer` line highlight
  and `ScreenshotCompositor` line-focus blur now track the line's own `X`/`Width`
  instead of the full parent-block / page width — tighter focus today, and the
  prerequisite for navigation chunks spanning blocks of differing widths.

## 0.11.0 — super-block merge-then-order

Adds a merge pre-pass to `XYCutPlusPlusResolver` that substantially improves
reading order on multi-column scientific layouts, validated against
PP-DocLayout-V3 on a 1,195-page real-PDF corpus.

### Changed

- **`XYCutPlusPlusResolver` now orders via transient "super-blocks".** Before
  cutting, vertically-adjacent, horizontally-overlapping, same-class blocks are
  grouped into column-run super-blocks (gap ≤ `MergeGapPoints` = 6pt; merge
  classes: body / {Footnote,Reference} / {DisplayMath,Algorithm,InlineMath};
  Figure/Table/Chart/furniture and full-width blocks ≥ `MergeBarrierWidthFraction`
  are barriers). The super-blocks are ordered by the existing cut/projection
  machinery, then expanded top-to-bottom. The super-blocks are a **transient
  scaffold** — the output is still the original fine-grained blocks, only their
  `Order` changes, so VLM crops, Markdown export, PeekIndex, line detection and
  the `structure` CLI are unaffected.
- Corpus result vs the 0.10.1 resolver (V3 reading order as reference): column
  interleaving **108 → 48 pages (−56%)**, body-only mean Kendall-τ **0.073 →
  0.062 (−15%)**, near-perfect pages **~33% → 48%**, body exact-match **31.9% →
  39.3%**. The gain is in the distribution (far more pages perfectly ordered,
  far fewer catastrophic interleaves) — the profile that matters for rail-mode
  navigation. Isolating math as its own merge class was the key refinement
  (over-merges 14% → 8.6%).
- New `XYCutPlusPlusResolver(mergeAdjacent: false)` constructor flag restores the
  pre-merge behaviour.

## 0.10.1 — reading-order fixes for heading-heavy layouts

Fixes a 0.10.0 regression and hardens column detection for pages with many
headings and short paragraphs (e.g. contribution bullet lists followed by a
section heading).

### Fixed

- **`XYCutPlusPlusResolver` no longer orders a heading ahead of a paragraph that
  visually precedes it.** In 0.10.0 the density guard could collapse a dense
  column into a single leaf, which was then sorted purely by PDF content-stream
  index — and PDFs routinely draw headings out of visual order. Leaf ordering is
  now **Y-primary**: blocks are grouped top-down into rows and the text-stream
  index only breaks ties *within* a row. Regression covered by a test using the
  real geometry that exposed it.

### Changed

- **Column-split validation (phantom-gutter rejection).** A candidate column
  gutter is now accepted only if both sides carry content over a minimum fraction
  of the region height (`MinColumnCoverageFraction`) and both sides are at least
  `MinColumnWidthFraction` of the region width — rejecting sliver/phantom columns
  produced by ragged short paragraphs or narrow headings.
- **Heading attachment.** A final pass keeps each `Heading`/`Title` immediately
  ahead of the body block directly beneath it (`HeadingAttachGapPoints`), so a
  heading is never stranded from the text it introduces.
- **Furniture pre-masking + lower gutter floor — fewer two-column interleaves.**
  Running headers, footers and page numbers are now lifted out before the cut
  (and re-anchored at their spatial position afterward), so a page number or
  header crossing the column boundary no longer suppresses the gutter and forces
  the whole page to read as a single interleaved column. `MinColumnGutterPoints`
  is lowered 12 → 7pt to catch the tight gutters (8–11pt) common in journals,
  now safe because of the coverage/width validation above. Measured on a
  1,195-page real-PDF corpus (vs PP-DocLayout-V3's own reading order as
  reference): two-column interleaving dropped from ~40% to ~27% of two-column
  pages and mean body reading-order disagreement fell ~19%.
- **Projection-profile column-split fallback — hybrid detector.** When the
  straddler sweep finds no clean gutter (a block crosses the column boundary), a
  vertical-coverage projection profile is tried: it locates a low-coverage valley
  (≤`ProjectionValleyCoverage` of region height) flanked by two real column bands
  (≥`ProjectionFlankCoverage`), requiring ≥2 stacked blocks per side. This
  survives a thin/short block (stray figure, equation, wide caption) crossing the
  gutter — the case pure XY-cut cannot resolve — while the stack requirement and
  flank test prevent splitting genuine single columns. On the same 1,195-page
  corpus this halved residual interleaving again (~27% → ~13.5% of two-column
  pages) and lowered body reading-order disagreement a further ~11% (cumulative
  ~28% reduction vs the prior release).

## 0.10.0 — XY-Cut++ reading order for model-less detectors

Reworks `XYCutPlusPlusResolver` (the default reading-order resolver for layout
models that don't emit their own order — Docling Heron, PP-DocLayout-S) from the
geometric XY-cut kernel into the full three-stage XY-Cut++ pipeline
(arXiv:2504.10258): pre-masking of floating blocks, density-aware cutting, and
role-aware re-insertion, plus an optional PDF-text-layer tie-break. Targets the
cases that broke in practice — margin/side notes and footnotes embedded in
complex multi-column layouts.

### ⚠ Breaking (source-compatible)

- **`IReadingOrderResolver.AssignOrder` gained an optional
  `IReadOnlyList<CharBox>? charBoxes = null` parameter.** Existing callers compile
  unchanged (defaulted). Custom `IReadingOrderResolver` implementations must add
  the parameter to their method signature.

### Changed

- **`XYCutPlusPlusResolver`** now lifts out margin notes / asides and column-
  clipping spanners before cutting and re-inserts them by geometry + `BlockRole`
  priority; full-width dividers (titles, full-width figures, footnote bands) are
  still handled inline by the cut. When the caller passes the page's `CharBox`
  list, geometrically-ambiguous leaf regions are ordered by content-stream index.
  `AnalysisWorker` now forwards `request.CharBoxes` into the resolver.

## 0.9.1 — SearchService stale-cache fix

### Fixed

- **`SearchService`** (`RailReader.Core`) — search results from a previously-opened
  document were kept alive after the active document changed. Any call to
  `NextMatch`, `PreviousMatch`, `GoToMatch`, or `GetMatchSnippet` could then serve
  phantom highlights from the old document on the newly-opened one. The service now
  tracks which `DocumentState` the last search ran against and auto-clears its state
  when the active document changes.

## 0.9.0 — model selection + INT8 Heron default

Adds first-class model selection and makes a quantized Docling Heron the
recommended default. The headline is a **2.6–3× faster** layout-analysis
inference path (backbone-only INT8 Heron) at ~0.99 detection agreement with
FP32 Heron on held-out academic pages.

### ⚠ Breaking

- **`LayoutModelLocator.FindModelPath()` now probes for the default model
  (`docling-layout-heron-int8.onnx`), not `PP-DocLayoutV3.onnx`.** The returned
  file is a **Heron** model and can only be run by `HeronLayoutAnalyzer` — code
  that previously fed this path into the V3 `LayoutAnalyzer` will break at
  runtime. Migrate to `LayoutAnalyzerFactory.Create(...)`, or pass an explicit
  descriptor: `LayoutModelLocator.FindModelPath(LayoutModelRegistry.PPDocLayoutV3)`.
  New filename-/descriptor-taking overloads of `FindModelPath` are available.

### Added

- **`LayoutModelArchitecture`** (Core) — enum of the ONNX architecture families
  (`PPDocLayoutV3`, `PPDocLayoutS`, `Heron`).
- **`LayoutModelDescriptor`** (Core) — self-describing model entry: id, display
  name, architecture, on-disk filename, download URL, raster input size,
  reading-order flag, quantized flag.
- **`LayoutModelRegistry`** (Core) — canonical model set with `Default` =
  backbone-INT8 Heron (`heron-int8`), plus `Heron`, `PPDocLayoutV3`,
  `PPDocLayoutS`, `All`, and `ById(...)`.
- **`LayoutAnalyzerFactory`** (Core.Analysis) — maps an architecture/descriptor
  to the correct `ILayoutAnalyzer` and exposes `CapabilitiesFor(...)` for eager
  `AnalysisWorker` wiring.
- **`ConfigureSession`** static hook on all three analyzers (null by default) —
  customise ONNX `SessionOptions` (thread count, execution provider) before the
  inference session is created.
- **`scripts/download-model.sh`** now defaults to `heron-int8` and supports the
  `heron-int8` target (model published at
  `stefanj0/docling-layout-heron-int8-onnx` on HuggingFace, ~69 MB).

### Notes

- The INT8 Heron model is a separate download; it is not embedded in any NuGet
  package. Quantization recipe, validation harness, and results are in
  `tools/quant-probe/README.md` (backbone-only QDQ; decoder kept FP32;
  validated at recall=0.990 / IoU=0.984 vs FP32 Heron on 88 held-out pages).
- CI/release pipeline is unchanged — build, test, pack, publish only; no model.
- Note: `v0.8.0` code reached `main` but was never tagged; `0.9.0` is the
  successor to the last published release (`0.7.3`).

## 0.8.0 — surface cleanup

Pure cleanup pass. No new functionality. Public-API change: one
type's access modifier widened (additive), one type removed
(subtractive).

### Removed

- **`TopDownReadingOrderResolver`** + its tests. Never wired into
  `AnalysisWorker`; the production resolver pair has always been
  `ModelOrderResolver` (for model-supplied order) and
  `XYCutPlusPlusResolver` (for unsupervised column-aware ordering).
  The top-down resolver was a reference implementation kept around
  for comparison and is no longer useful.
- **`RailReader.Core.Analysis.LightGbm`** package + the
  `LineTokenizer` / `LineToken` / `DocLayNetRoles` /
  `ITextLayoutAnalyzer` / `LightGbmLayoutAnalyzer` scaffolding.
  Held back from NuGet via `IsPackable=false` throughout and never
  carried a real feature-engineering implementation. The intended
  path (huridocs-style text-only DLA via two LightGBM models) is
  superseded by the strategic move to native-mobile + ONNX
  PP-DocLayoutV3, where the model size constraint that motivated
  the LightGBM path no longer applies. Removed the corresponding
  `lightgbm` target from `scripts/download-model.sh`.

### Changed

- **`LineDetector` is now `public`** (was `internal`). Lite v0.8.0
  had to re-port the char-cluster line-detection algorithm because
  the type was inaccessible from outside the assembly; the planned
  .NET MAUI mobile build will hit the same problem against the
  same algorithm. Promoting to `public` removes the duplication
  for any downstream consumer that needs in-block line detection.
  Pure additive surface change.

## 0.7.3

### Fixed

- **PdfPig word-gap detection failed on tightly-typeset academic PDFs.**
  The 0.7.2 fix used a geometry-based threshold (gap > 25 % of the
  local font size) which worked for the SkiaSharp synthetic test
  fixture but mis-fired on real journal text where inter-word gaps
  can be smaller than the threshold. Result: drag-to-copy from a
  Frontiers paper still produced
  `"Inrecentyears,timeseriesanalysisbasedondeeplearning…"`. Now uses
  PdfPig's purpose-built
  [`NearestNeighbourWordExtractor`](https://github.com/UglyToad/PdfPig/wiki/Document-Layout-Analysis#word-extraction)
  to identify word boundaries — clusters glyphs by mutual baseline
  distance with a sophisticated algorithm that handles justified
  typesetting, mixed fonts, and rotated text. Synthetic `' '` /
  `'\n'` chars are inserted between consecutive words; the boundary
  is checked on both sides to avoid duplicating whitespace that the
  underlying PDF already encodes (some PDFs emit explicit space
  characters in their content streams; the extractor preserves them
  inside `Word.Letters`).

## 0.7.2

### Fixed

- **PdfPig text extraction had no word spaces or line breaks.** PdfPig's
  `Page.Letters` collection contains only the visible glyphs from the
  content stream — PDF doesn't emit explicit space tokens, just
  horizontal gaps — so `PdfTextService.BuildPageText` was concatenating
  letters directly. Result: search for "hello world" never matched
  anything ("hello world" never appeared in the extracted text), and
  drag-to-copy produced glued-together gibberish like `"Besides,each
  typeofmethodisconstracks…"`. Now reconstructs word boundaries from
  geometry: a horizontal gap greater than 25 % of the local font size
  emits a synthetic `' '`; a mid-Y change between consecutive letters
  emits a synthetic `'\n'`. The synthetic chars get `CharBox`es
  positioned in the actual physical gap so
  `PageText.ExtractTextInRect` picks them up when a drag rect spans
  the surrounding glyphs. The threshold uses `Letter.PointSize` rather
  than glyph width because narrow chars (`i`, `r`, `t`) confused the
  width-based version, mis-firing word breaks inside words like
  "This" and "paragraph".

### Tests

- Two new regression tests: synthetic fixture extraction now contains
  `"Page 1 of 3"` (with spaces) and at least 2 `'\n'`s between the
  three lines. Total 378 → **380 / 380** pass.

## 0.7.1

Two perf/ergonomics patches for the PdfPig-backed renderer surfaced by
the first working RailReaderLite prototype.

### Changed (`RailReader.Renderer.PdfPigSkia`)

- **Cached `PdfDocument` instance.** `PdfPigSkiaPdfService` now opens
  the PDF once in its constructor and holds the parsed document for the
  lifetime of the instance. Previously each `RenderPage` /
  `RenderThumbnail` / `RenderPagePixmap` call re-opened the byte[] and
  re-parsed the entire file under the gate — visible in RailReaderLite
  as a multi-hundred-ms cost on every Next-page click. Now the
  per-render path is just `GetPageAsSKBitmap` against the cached
  `PdfDocument`, much cheaper.
- **`PdfPigSkiaPdfService(byte[])` constructor.** New overload that
  takes the PDF bytes directly. The file-path constructor now forwards
  to it. Lets web consumers feed picker-supplied bytes straight in
  without a temp-file round-trip — important for Avalonia.Browser where
  the picked file lives in the browser sandbox.
- **`IDisposable` on `PdfPigSkiaPdfService`.** The cached document is a
  managed resource; consumers swapping documents in a single process
  (e.g. the Lite "Open another PDF" flow) should `Dispose()` the
  previous instance to release it deterministically. `Dispose()` is
  idempotent.

### Changed (`RailReader.Core.PdfPig`)

- **`PdfOutlineService.Extract(PdfDocument)` overload.** Lets callers
  that already keep a parsed `PdfDocument` alive (like the renderer
  above) avoid re-parsing just to pull bookmarks. The existing
  `Extract(byte[])` overload forwards to it.

### Tests

- 3 new tests in `PdfPigSkiaPdfServiceTests`: byte[] and path
  constructors agree on every observable surface; multi-page rendering
  reuses the cached document without blowing up; `Dispose()` is
  idempotent. Total suite 375 → **378 / 378** pass.

## 0.105.0 — Lines, highlights and exported text right again with PDFium 162 (2026-12-28)

Scaffolding for [#14](https://github.com/sjvrensburg/RailReaderCore/issues/14) — a pure-managed text-only layout analyzer for Lite/web/mobile, modelled on
huridocs's fast pipeline (`pdftohtml` → tabular features → two LightGBM
models). **Held back from nuget.org** until the feature-engineering port
lands and is validated; tracking issue [#16](https://github.com/sjvrensburg/RailReaderCore/issues/16).

### Added (not yet published)

- **`RailReader.Core.Analysis.LightGbm`** — new project. `IsPackable=false`
  until the FE port resolves. Contains:
  - `ITextLayoutAnalyzer` — sibling interface to `ILayoutAnalyzer` for
    analyzers that work on the PDF text layer rather than a rasterised
    pixmap. Capabilities advertise `InputSize=0` to signal "skip
    rasterisation".
  - `DocLayNetRoles` — 11-class DocLayNet → `BlockRole` mapping. Same
    shape as the existing role classes in `Core.Analysis` for the ONNX
    analyzers.
  - `LineTokenizer.Tokenize(Page)` — clusters PdfPig `Letter`s into
    baseline lines via mid-Y clustering with a 1×-median-letter-height
    threshold; flips Y-up→Y-down to match Core's coordinate convention.
    Functional and tested.
  - `LightGbmLayoutAnalyzer(tokenTypeModelPath, paragraphModelPath)` —
    constructor loads both models via `LightGBMNet.Tree`
    (`OvaPredictor.FromFile` / `BinaryPredictor.FromFile`). `RunAnalysis`
    throws `NotImplementedException` until the FE port lands.
- **`scripts/download-model.sh lightgbm`** — pulls
  `token_type_lightgbm.model` and `paragraph_extraction_lightgbm.model`
  from `HURIDOCS/pdf-document-layout-analysis` on HuggingFace.
  **Model sizes are 106 MB + 17 MB ≈ 123 MB combined** — much heavier
  than initially estimated; honest sizing baseline before the FE port
  invests in WASM-load engineering.

### Shape assertions (load-bearing for the future FE port)

- token-type model `NumInputs == 1968` (context_size 4 × 8 pairs ×
  246 features/pair)
- paragraph model `NumInputs == 536`

### Tests

- 10 new tests across `LineTokenizerTests.cs` (5) and
  `LightGbmAnalyzerSmokeTests.cs` (5). Model-loading tests pass
  trivially when model files aren't downloaded — keeps CI green on a
  clean checkout. Suite total: 365 → **375 / 375**.

### Dependency

- `LightGBMNet.Tree` 1.0.* (MIT, netstandard2.0, zero NuGet deps,
  pure-managed). Parses LightGBM's text-dump format directly. Last
  release 2025-11-28. Not bound to native `lib_lightgbm`.

## 0.7.0

Adds the rasterisation half of the Lite/web/mobile story. Pairs the
parser-only `RailReader.Core.PdfPig` (0.6.0) with a new managed renderer
so a non-PDFium consumer now has the full `IPdfServiceFactory` surface.
Closes [#13](https://github.com/sjvrensburg/RailReaderCore/issues/13).

### Added

- **`RailReader.Renderer.PdfPigSkia`** — new project. Implements
  `IPdfService` (`PdfPigSkiaPdfService`) and `IPdfServiceFactory`
  (`PdfPigSkiaPdfServiceFactory`) by composing `Core.PdfPig`'s
  text/link/outline services with rasterisation through
  [`PdfPig.Rendering.Skia`](https://github.com/BobLd/PdfPig.Rendering.Skia)
  (BobLd, Apache-2.0). Mirrors `RailReader.Renderer.Skia`'s shape — same
  `IRenderedPage` (`SKBitmap` wrapper), same `RenderPage / RenderThumbnail
  / RenderPagePixmap` triple, same BGRA→RGB conversion outside the gate
  for the ONNX analyzer feed.
- **`PdfPigGate.Lock`** — internal serialisation gate for PdfPig calls,
  mirroring the discipline of `PdfiumGate.Lock` in `Core.Pdfium`.
  `PdfDocument` is not documented thread-safe, and `PdfPig.Rendering.Skia`
  may hold global state, so every code path that opens a document goes
  through the gate.
- **DPI handling.** `RenderPage(dpi)` maps the caller's DPI request to
  the renderer's scale factor (`dpi / 72`). `RenderThumbnail` and
  `RenderPagePixmap` use the existing FitPageToTarget convention so
  callers swap factories without touching call sites.

### Tests

- `tests/RailReader.Core.Tests/PdfPigSkiaPdfServiceTests.cs` — 6 new
  smoke tests covering page count, size, full-page render, thumbnail
  bounds, RGB pixmap shape + brightness sanity, and factory surface.
  Total suite: **365/365** pass (359 prior + 6 new).
- Same in-process isolation discipline as the parser tests — renderer
  tests don't mix PDFium and PdfPig in one test method (the test host
  crashes; see `PdfPigServiceTests` class summary).

### Known limitation

- `PdfPig.Rendering.Skia` 0.1.14.2 is self-declared pre-1.0. Pixel
  fidelity vs PDFium is not yet measured side-by-side; the desktop hot
  path keeps `Renderer.Skia`. Treat this renderer as the Lite/web/mobile
  path until validated otherwise.

## 0.6.0

Adds a fifth NuGet package — `RailReader.Core.PdfPig` — providing pure-
managed implementations of the three PDF parsing services
(`IPdfTextService`, `IPdfLinkService`, `IPdfOutlineService`) backed by
[UglyToad.PdfPig](https://github.com/UglyToad/PdfPig). This is the
unblock for the planned `RailReaderLite` (Avalonia.Browser) and future
mobile targets — neither can ship PDFium. Rasterisation (`IPdfService`)
stays out of scope for this package; it lives in a sibling renderer just
as PDFium's parsing (`Core.Pdfium`) sits next to `Renderer.Skia`.

### Added

- **`RailReader.Core.PdfPig`** — new project with three services:
  - `PdfTextService` — wraps `Page.Letters`, flips Y-up → Y-down using
    page height, emits one `CharBox` per character in the concatenated
    text (ligature glyphs whose `Letter.Value` is multi-char get one box
    per char, all pointing at the same `BoundingBox` — matches PDFium's
    per-codepoint behaviour so downstream indexing is identical).
  - `PdfLinkService` — walks `Page.GetAnnotations()`, filters to
    `AnnotationType.Link`, resolves `PdfAction` into `UriDestination` /
    `PageDestination(PageIndex = PageNumber - 1, …)`. Single pass covers
    both URI and internal-document links.
  - `PdfOutlineService` — walks `PdfDocument.TryGetBookmarks(...)`, maps
    `DocumentBookmarkNode.PageNumber` (1-indexed) to Core's
    `OutlineEntry.Page` (0-indexed). `ContainerBookmarkNode` (group-only)
    yields entries with null page, matching PDFium's output shape.
- **Cross-backend invariant.** Page indexes are 0-based on the Core
  interface; both PDFium and PdfPig implementations handle the conversion
  internally so consumers swap backends without index drift.

### Tests

- `tests/RailReader.Core.Tests/PdfPigServiceTests.cs` — 8 standalone
  tests against the synthetic `TestFixtures.GetTestPdfPath()` PDF.
  351 prior + 8 new = **359/359** pass.
- **Documented limitation:** in-process cross-backend tests
  (PDFium and PdfPig on the same byte[] in one xUnit test method) crash
  the test host — almost certainly a native/managed allocator interaction
  via PDFium's loaded shared library. Each backend works fine on its own;
  real consumers only pick one factory anyway. Convergence-style asserts
  should use golden files or separate test assemblies in the future.

## 0.5.1

Pure internal refactor of `RailReader.Core.Analysis` to remove duplication
introduced as the third `ILayoutAnalyzer` (PP-DocLayout-S) landed alongside
PP-DocLayoutV3 and Docling Heron in 0.5.0. No behavioural change; 351/351
tests pass; downstream consumers (railreader2) need no changes.

### Changed

- **`OnnxRuntimeInitializer`** (`RailReader.Core.Analysis`, internal) —
  extracts the ~40-line OnnxRuntime native-library preload that was copy-
  pasted into all three analyzers' static constructors. Each analyzer's
  static ctor is now a one-liner. Behaviour is byte-identical; the helper
  is idempotent via an `Interlocked` guard so the filesystem probes only
  run once per process.
- **`LayoutModelCapabilities.RoleForName(string)`** — promoted the
  class-name → `BlockRole` lookup from three identical static methods
  (`PPDocLayoutV3Roles`, `PPDocLayoutSRoles`, `DoclingHeronRoles`) to a
  single method on the capabilities record. The three per-class static
  `RoleForName` methods remain as one-line forwards for back-compat — no
  consumer-visible signature change.
- **`LayoutAnalyzer.TryBuildBlock(...)`** (internal) — extracts the
  bounds-clamp + min-size check + `LayoutBlock` construction shared by all
  three analyzers' detection-extraction loops. The 5-px minimum is now
  named `LayoutConstants.MinDetectionSizePx` instead of a literal.
- **`NormalizationConstants`** (`RailReader.Core.Analysis`, internal) —
  hoists `ImageNetMean`/`ImageNetStd` out of `PPDocLayoutSLayoutAnalyzer`
  so a future analyzer reusing those statistics doesn't redefine them.

## 0.5.0

Adds a third `ILayoutAnalyzer` implementation — PP-DocLayout-S — alongside the
existing PP-DocLayoutV3 and Docling Heron. PP-S is the lightweight option
(~4.7 MB ONNX vs V3's ~50 MB / Heron's ~164 MB), intended as the detector for
any future web (WASM/ORT-Web via `Avalonia.Browser`) or mobile build.

### Added

- **`PPDocLayoutSLayoutAnalyzer`** (`RailReader.Core.Analysis`) — third
  `ILayoutAnalyzer` implementation against PaddleOCR's PP-DocLayout-S
  (PicoDet/GFL, 23 classes, 480×480 model input). Lives alongside
  `LayoutAnalyzer` and `HeronLayoutAnalyzer`. ONNX I/O: **two** inputs
  (`image` float NCHW + `scale_factor` float [H/origH, W/origW] — note no
  `im_shape`, unlike V3) → `[M, 6]` detection tensor + scalar `num_dets`
  with NMS already baked into the graph at score_threshold=0.3. Boxes come
  back already in caller-pixmap coordinates because `scale_factor` makes the
  detection head un-resize them internally.
- **`PPDocLayoutSRoles`** (`RailReader.Core.Analysis`) — PP-DocLayout-S's
  23-class label list (from PP-S's `inference.yml`) with role mapping,
  exposed as `LayoutModelCapabilities` for callers wiring
  `PPDocLayoutSLayoutAnalyzer`. `ProvidesReadingOrder: false` — defaults
  pair PP-S with `XYCutPlusPlusResolver` (same path as Heron).
- **Decoupled InputSize / ModelInputSize** for PP-S: the analyzer advertises
  `Capabilities.InputSize = 1920` (rasterisation hint to the consumer) while
  internally running the model at 480×480. Rasterising straight to 480 loses
  bibliography rows and small text on academic content; downsizing from
  1920 inside the analyzer preserves recall without bloating the ONNX. This
  is the load-bearing lesson from the Python `raildla` prototype that ports
  the same detector.
- **`scripts/download-model.sh pps`** — PP-DocLayout-S download block, lands
  the model at `models/pp_doclayout_s.onnx`. Sourced from
  [`stefanj0/PP-DocLayout-S-ONNX`](https://huggingface.co/stefanj0/PP-DocLayout-S-ONNX),
  a `paddle2onnx` export of the upstream Paddle-native checkpoint
  ([`PaddlePaddle/PP-DocLayout-S`](https://huggingface.co/PaddlePaddle/PP-DocLayout-S);
  no official ONNX exists upstream). The source URL is overridable via
  `PP_S_ONNX_URL`. `download-model.sh all` now downloads all three
  analyzers' models.

## 0.4.1

### Fixed

- **`HeronLayoutAnalyzer`** passed `orig_target_sizes` to the ONNX session as
  `[pxH, pxW]` (the PyTorch `RTDetrImageProcessor` convention), but this
  Heron ONNX export expects `[pxW, pxH]` — the baked-in post-processor
  multiplies normalised box coords by the tensor as `[W, H, W, H]`. The
  mismatch transposed the model's output: x-coords were scaled by the
  height target and clamped to pixmap width, while y-coords were scaled by
  the width target — producing detections only in roughly the top
  `pageW/pageH × 100%` of the page on portrait inputs (e.g. ~75% on A4, so
  the bottom of every academic-style page was silently dropped). Now passes
  `[pxW, pxH]`, matching the ONNX export's expectation. Verified end-to-end
  against the published 0.4.0 model on a two-column Pattern Recognition
  paper: detections now reach within ~30 pt of the page bottom on portrait
  pages, vs. ~240 pt short in 0.4.0.

## 0.4.0

Adds an algorithmic, column-aware reading-order resolver and an alternative
ONNX layout analyzer (Docling Heron) alongside the existing PP-DocLayoutV3.
Heron is downloadable separately via `scripts/download-model.sh heron` — it
is not bundled with the desktop installer.

### Added

- **`XYCutPlusPlusResolver`** (`RailReader.Core.Services`) — column-aware
  recursive XY-cut reading-order resolver. Pure geometry (no model, no IO).
  Inspired by Liu, Li & Wei (2025), *"XY-Cut++: Advanced Layout Ordering via
  Hierarchical Mask Mechanism"* ([arXiv:2504.10258](https://arxiv.org/abs/2504.10258));
  this implementation adopts the paper's geometric kernel only — column-gutter
  preference over horizontal cuts, with full-width spanning blocks (titles,
  full-width figures, page-bottom footnotes) handled implicitly via the
  straddler check. Designed for the two- and three-column academic layouts
  that `TopDownReadingOrderResolver` mis-orders.
- **`ReadingDirection` enum** (`RailReader.Core.Services`) — placeholder for
  future CJK / Arabic support. Only `LeftToRightTopToBottom` is implemented;
  other values throw `NotSupportedException` from the resolver ctor.
- **`HeronLayoutAnalyzer`** (`RailReader.Core.Analysis`) — second
  `ILayoutAnalyzer` implementation, against Docling's Heron model
  (RT-DETRv2, 17 classes, 640×640 input). Lives alongside `LayoutAnalyzer`;
  consumers pick which to instantiate. ONNX I/O: `images` (uint8 NCHW) +
  `orig_target_sizes` (int64) → `labels` / `boxes` / `scores`, with
  post-processing baked into the model graph.
- **`DoclingHeronRoles`** (`RailReader.Core.Analysis`) — Heron's 17-class
  label list with role mapping, exposed as `LayoutModelCapabilities` for
  callers wiring `HeronLayoutAnalyzer`. `ProvidesReadingOrder: false`.
- **`scripts/download-model.sh heron`** — Heron download block, model lands
  at `models/docling-layout-heron.onnx` (~164 MB, Apache-2.0 license).
  `download-model.sh ppdoc` and `download-model.sh all` are also accepted;
  the no-arg invocation still downloads PP-DocLayoutV3 (unchanged default).

### Changed

- **Behaviour change (non-breaking API):** `AnalysisWorker`'s default
  reading-order resolver for models that do *not* provide reading order is
  now `XYCutPlusPlusResolver` (was `TopDownReadingOrderResolver`). Callers
  that construct `AnalysisWorker` without an explicit `IReadingOrderResolver`
  against a non-ordering model will see a different read order on
  multi-column pages. Models that emit reading order (e.g. PP-DocLayoutV3)
  are unaffected — they still default to `ModelOrderResolver`.
  `TopDownReadingOrderResolver` is retained as a debug/fallback baseline.

## 0.3.1

### Added

- **`LayoutAnalyzer` constructor overload** accepting an optional `LayoutModelCapabilities` — lets consumers load a custom ONNX model with a different class table / role mapping (e.g. a PP-DocLayoutV3 variant fine-tuned on a domain-specific label space). The model must still follow PP-DocLayoutV3's I/O contract (`im_shape`/`image`/`scale_factor` inputs, `[N, 6+]` detection tensor with optional 7th reading-order column). Defaults to `PPDocLayoutV3Roles.Capabilities` so existing callers are unaffected.

## 0.3.0

Makes `RailReaderCore` document-layout-model agnostic. Apps can now bring any layout-detection model (PP-DocLayoutV3 is the only one shipped today, but YOLO-style detectors, DocLayout-YOLO, ORT-Web models, etc. all slot in) by implementing `ILayoutAnalyzer` and declaring a `LayoutModelCapabilities` that maps the model's native classes onto a portable `BlockRole` enum. Reading order is now a separately injectable concern — apps that pair a detection-only model with an algorithmic resolver (XY-cut, LayoutReader, …) supply an `IReadingOrderResolver` instead of relying on the model.

### Added

- **`BlockRole` enum** (`RailReader.Core.Models`) — semantic role of a layout block (`Text`, `Heading`, `Title`, `Caption`, `Aside`, `DisplayMath`, `InlineMath`, `Algorithm`, `Table`, `Figure`, `Chart`, `Header`, `Footer`, `PageNumber`, `Footnote`, `Reference`, `Decoration`, `Unknown`). Core branches on this instead of the model-specific `ClassId`.
- **`LayoutModelCapabilities` + `LayoutClassDescriptor` records** — each `ILayoutAnalyzer` declares its `InputSize`, full class table (id → name → `BlockRole`), and whether the model provides reading order.
- **`IReadingOrderResolver` interface** with two built-in implementations: `ModelOrderResolver` (trusts the analyzer's order hints) and `TopDownReadingOrderResolver` (Y-then-X fallback). Apps can supply their own resolver (e.g. XY-cut) via the new optional ctor arg on `AnalysisWorker` / `DocumentController.InitializeWorker`.
- **`BlockPostProcessor`** (Core) — vertical-overlap trimming + line detection, moved out of `LayoutAnalyzer` so the same pipeline runs regardless of model.
- **`DefaultRoleSets`** (Core) — default `Navigable` and `Centering` role sets used by `CoreSettings`.
- **`PPDocLayoutV3Roles`** (Core.Analysis) — PP-DocLayoutV3's 25-class label list with role mapping, exposed as `LayoutModelCapabilities` for callers wiring `LayoutAnalyzer`.

### Changed

- **Breaking:** `ILayoutAnalyzer` gains a required `LayoutModelCapabilities Capabilities { get; }`. Each `RunAnalysis` call must stamp `LayoutBlock.Role` on every returned block.
- **Breaking:** `LayoutBlock` gains `BlockRole Role`. `ClassId` is retained for diagnostics only — Core no longer branches on it.
- **Breaking:** `CoreSettings.NavigableClasses` / `CenteringClasses` (`IReadOnlySet<int>`) → `NavigableRoles` / `CenteringRoles` (`IReadOnlySet<BlockRole>`).
- **Breaking:** `DocumentController.InitializeWorker(Func<ILayoutAnalyzer>)` → `InitializeWorker(LayoutModelCapabilities, Func<ILayoutAnalyzer>, IReadingOrderResolver?)`. Capabilities must be passed eagerly so `AnalysisWorker.InputSize` is readable before the analyzer finishes loading.
- **Breaking:** `AnalysisWorker` ctor takes `(LayoutModelCapabilities, Func<ILayoutAnalyzer>, IThreadMarshaller, IReadingOrderResolver?, ILogger?)`. New `Capabilities` and `InputSize` properties. The worker pipeline is now `analyzer → reading-order resolver → BlockPostProcessor`.
- **Breaking:** `DocumentState.SubmitAnalysis` / `GoToPage` / `ReapplyNavigableClasses` rename their `IReadOnlySet<int> navigableClasses` parameter to `IReadOnlySet<BlockRole> navigableRoles` (and `ReapplyNavigableClasses` → `ReapplyNavigableRoles`).
- **Breaking:** `PeekEntry.ClassId` → `Role` (`BlockRole`).
- **Breaking:** `VlmService.GetBlockAction(int classId)` → `GetBlockAction(BlockRole role)`.
- **Breaking:** `RailNav.SetAnalysis(PageAnalysis, IReadOnlySet<int>)` → `SetAnalysis(PageAnalysis, IReadOnlySet<BlockRole>)`.
- `AppConfig` settings rename to `NavigableRoles` / `CenteringRoles` and persist `BlockRole` enum names (`"Text"`, `"DisplayMath"`, …) instead of PP-DocLayoutV3 class names. The schema version bumps from 1 to 2; on first load any v0/v1 config is migrated automatically and re-saved (PP-DocLayoutV3 names translated via the built-in table) so user customisations are preserved.
- `OverlayRenderer.DrawDebugOverlay` labels blocks with `block.Role` instead of looking up a model-specific class name table.

### Removed

- **Breaking:** `LayoutConstants.InputSize` (moved to `LayoutModelCapabilities.InputSize`).
- **Breaking:** All PP-DocLayoutV3-specific constants from `LayoutConstants`: `LayoutClasses`, `ClassAlgorithm`, `ClassChart`, `ClassDisplayFormula`, `ClassDocTitle`, `ClassFooterImage`, `ClassFormulaNumber`, `ClassHeaderImage`, `ClassImage`, `ClassInlineFormula`, `ClassParagraphTitle`, `ClassTable`, `FigureClasses`, `TableClasses`, `EquationClasses`, `DefaultNavigableClasses()`, `DefaultCenteringClasses()`, `ClassNameToIndex`, `GetClassName`. `LayoutConstants` now holds only model-agnostic tuning (`ConfidenceThreshold`, `NmsIouThreshold`, `DarkLuminanceThreshold`, `DensityThresholdFraction`, `MinLineHeightPx`).
- **Breaking:** `PeekIndexBuilder.EquationClasses` static field (was a transitional public surface; bucketing now happens internally via `BlockRole`).

## 0.2.0

### Added

- **New package `RailReader.Core.Vlm.OpenAI`** containing the OpenAI-compatible `IVlmService` implementation (`OpenAIVlmClient`). Works against OpenAI proper and any compatible endpoint (Ollama, vLLM, LightOnOCR, …).
- **`IVlmService` interface** in `RailReader.Core` for VLM transcription. Slots into the existing provider-abstraction pattern; future Anthropic / Gemini backends would arrive as additional `RailReader.Core.Vlm.*` sibling packages.

### Changed

- **Breaking:** `RailReader.Core` no longer depends on the `OpenAI` NuGet package. Consumers that called `VlmService.DescribeBlockAsync(...)` or `VlmService.TestConnectionAsync(...)` must:
  1. Add a `PackageReference` to `RailReader.Core.Vlm.OpenAI`.
  2. Construct an `OpenAIVlmClient` (stateless — singleton-safe) and call the same-named instance methods on `IVlmService`.
- **Breaking:** `VlmService.Schemas` is no longer a dictionary of `BinaryData`. Replaced with `VlmService.GetSchema(BlockAction)` returning `(string FieldName, string Schema)`. Callers building OpenAI requests should wrap the schema in `BinaryData.FromString(...)` at the call site (already done inside `OpenAIVlmClient`).
- **Breaking:** `IVlmService.TestConnectionAsync` takes `VlmEndpointConfig` instead of `CoreSettings` (the former static `VlmService.TestConnectionAsync(CoreSettings, …)` shape). Call sites can adapt with `VlmEndpointConfig.FromCoreSettings(settings)`, matching `DescribeBlockAsync`'s existing parameter shape.
- Pure helpers on `VlmService` (`GetPrompt`, `GetBlockAction`, `ExtractSchemaField`) and the nested `BlockAction` / `PromptStyle` enums and `VlmEndpointConfig` / `VlmResult` records remain in Core, unchanged. Source references like `VlmService.PromptStyle.Instruction` still compile.

### Removed

- `VlmService.DescribeBlockAsync` and `VlmService.TestConnectionAsync` static methods. The corresponding `IVlmService` methods on `OpenAIVlmClient` replace them.
- `OpenAI` package reference from `RailReader.Core`. Core's runtime closure is now `Microsoft.NET.ILLink.Tasks` only (auto-referenced for AOT).

## 0.1.3

### Added

- Shared package README for `RailReader.Core.Pdfium`, `RailReader.Core.Analysis`, and `RailReader.Renderer.Skia` (previously only `RailReader.Core` had one).

## 0.1.2

### Changed

- Removed `InternalsVisibleTo` entries for downstream consumer assemblies (`RailReader2`, `RailReader2.Cli`, `RailReader.Export`, `RailReader.Export.Tests`) from all four packages. These were a transitional measure in 0.1.1 — the public API promotions in that release are sufficient now that railreader2 has been verified against the published packages.

### Added

- `CHANGELOG.md`.

## 0.1.1

### Added

- `InternalsVisibleTo` entries for downstream consumer assemblies (`RailReader2`, `RailReader2.Cli`, `RailReader.Export`, `RailReader.Export.Tests`) in all four packages, enabling the switch from `ProjectReference` to NuGet `PackageReference` in the railreader2 desktop app.

### Changed

- **Breaking:** Removed per-service `static ILogger Logger` properties from `AppConfig`, `AnnotationService`, `CleanupService`, `PdfTextService`, `PdfOutlineService`, `PdfLinkService`, `LayoutAnalyzer`, and `SkiaPdfService`. All logging now routes through `RailReaderLogging.Logger` directly. Downstream consumers that previously wired individual loggers must replace those assignments with a single `RailReaderLogging.Logger = logger;` call.

### Public API promotions

The following previously `internal` types and members are now `public`:

- `RadialMenuGeometry` (RailReader.Core)
- `ColorUtils` (RailReader.Core)
- `OutlineBreadcrumb` (RailReader.Core)
- `PeekIndexBuilder` + `PeekIndexBuilder.EquationClasses` (RailReader.Core)
- `AnnotationGeometry` (RailReader.Core)
- `OverlayRenderer` paint factory methods: `GetDimPaint`, `GetRevealPaint`, `GetOutlinePaint`, `GetLinePaint`, `GetHighlightPaint`, `GetActivePaint`, `GetDebugFillPaint`, `GetDebugStrokePaint`, `GetDebugBgPaint`, `GetDebugTextPaint`, `GetDebugFont` (RailReader.Renderer.Skia)
