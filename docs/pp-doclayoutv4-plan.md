# Plan: PP-DocLayoutV4 as a layout-analysis model

Status (2026-12-03): **phases 1–2 done** — models published (§5) and the Core
analyzer, decoder, wiring and model-free tests landed on `feat/pp-doclayoutv4`.
**Phase 3 (validation) done** the same day — every §6 model-dependent check ran;
results in `tools/v4-probe/README.md` (phase 3 table) and summarised in §12.
Release (phase 4) and the default-model decision (§8) wait on the user.

## 1. Goal and non-goals

Add PP-DocLayoutV4 as a fourth built-in `LayoutModelArchitecture`, runnable on
CPU (INT8 by default) and WebGPU (FP32), with model-supplied reading order and
regressed block quads.

Non-goals for v1:

- Changing `LayoutModelRegistry.Default` (Heron INT8). That is a product
  decision with a taxonomy change (17 → 25 classes) for default users; see §8.
- Page rectification. V4's deformation head is read but not acted on (§7).
- Replacing V3. V3 stays a supported architecture; users who picked it keep it.

## 2. Why

Measured on `~/RailDLA/pdfs` against V3 (the model whose class table and
reading order V4 inherits):

| | V4 FP32 | V4 INT8 (backbone) |
|---|---|---|
| CPU time vs V3 (paired) | 0.74× | ≈0.40× |
| Size | 130 MB | 62 MB |
| Agreement | V3-block recall 0.981 / precision 0.956; order identical 53/60 pages | vs V4 FP32: 0.990 / 0.988; order identical 40/40 |

Plus: quads regressed directly (rotation error median ~0.15°, upright p90 0.05°,
vs V3's mask-fitted rectangles that lean up to ~0.75° and need
`SnapUncorroboratedTilts`); trained on right-angle rotation and up to 45° skew;
upstream reports large reading-order gains on wild/photographed pages.

## 3. Model contract (what the analyzer consumes)

Produced by `tools/v4-probe/export_v4.py` from
`PaddlePaddle/PP-DocLayoutV4_safetensors` (transformers 5.25.1, TorchScript
exporter, opset 17, static shapes).

- **Input** `pixel_values` `[1,3,800,800]` float32, RGB in `[0,1]`, no mean/std,
  **stretched** to 800×800 (aspect not preserved). Letterboxing — what
  `LayoutAnalyzer` does for V3 — is out of distribution for V4: it fragments
  bibliographies into per-entry blocks and mislabels them (probe:
  `lb_vs_stretch.py`).
- **Outputs**
  - `logits` `[1,300,25]` — per-class logits, **sigmoid** each; class table
    index-identical to V3 → reuse `PPDocLayoutV3Roles` entries.
  - `pred_boxes` `[1,300,10]` — `[cx, cy, dx1, dy1 … dx4, dy4]` normalized to the
    canvas; corner *k* = `(cx + dxk − 0.5, cy + dyk − 0.5)`, order TL, TR, BR, BL
    (= `BlockQuad`'s order).
  - `relative_order_logits` `[1,300,300]` — antisymmetric; `[i,j] > 0` ⇒ i before j.
  - `successor_order_logits` `[1,300,300]` — `[i,j] > 0` ⇒ j directly follows i.
  - `warp_params` `[1,5]` — roll °, quadrant confidence, shear °, kx, ky.

The analyzer finds outputs **by name**, not by shape (unlike V3's
`ExtractDetections`), and fails fast at construction if any is missing — a
wrong file (e.g. a V3 ONNX picked as V4) then errors with a clear message
instead of producing garbage.

## 4. Core.Analysis changes

### 4.1 `PPDocLayoutV4LayoutAnalyzer : ILayoutAnalyzer` (new)

Shape mirrors `PPDocLayoutSLayoutAnalyzer` (internal resize) rather than
`LayoutAnalyzer` (letterbox):

1. **Preprocess** — `BilinearResampler.Resize` (Pillow-exact BILINEAR) of the
   caller's pixmap to 800×800 with a sink writing CHW `/255f`; reuse a
   `_chwBuffer`. `Capabilities.InputSize = 800`, so callers keep rasterising
   at 800 longest edge exactly as for V3 (this is the configuration the probe
   measured at 0.969 / 0.981 against upstream bicubic). No
   `ValidateLetterboxInput`: any pixmap size is legal.
2. **Run** — single named input, five named outputs.
3. **Candidates** — for each query: `score = max_c sigmoid(logit[c])`,
   `class = argmax`. Keep `score ≥ tuning.ConfidenceThreshold`. (Upstream does a
   flattened query×class top-k, so one query can appear under two labels; after
   NMS at IoU 0.5 that is equivalent to argmax — the duplicate has IoU 1.)
4. **Geometry** — corners × `(pxW, pxH)` undoes the stretch (per-axis affine, so
   page-space angles are correct), then `mapScaleX/Y` to page points. `BBox` =
   corners' enclosing box, clamped and size-filtered through the existing
   `LayoutAnalyzer.TryBuildBlock`. `Quad` = the corners, with a dead band:
   `|AngleDegrees| < 0.2°` ⇒ `BlockQuad.FromBBox` (keeps "upright page ⇒
   axis-aligned quads", the V3 contract, without `SnapUncorroboratedTilts`;
   tune the band with `skew.py`).
5. **Reading order** — `D2RoDecoder.Decode` (4.2) over **all candidates above
   threshold, before NMS** (matches upstream: a suppressed duplicate can carry a
   successor edge that links two chains). Each surviving block's `Order` = its
   candidate's rank. `Capabilities.ProvidesReadingOrder = true`, so
   `AnalysisWorker` already picks `ModelOrderResolver`, which renumbers densely.
6. **Post** — `LayoutAnalyzer.Nms`, `LayoutAnalyzer.SuppressNestedBlocks`
   (shared internals). **Not** `MaskQuadExtractor.SnapUncorroboratedTilts`.
7. `public static Action<SessionOptions>? ConfigureSession` + `AnalyzerSessionOptions`,
   as the other three analyzers.

### 4.2 `D2RoDecoder` (new, internal static, pure)

Port of `PPDocLayoutV4ImageProcessor._decode_reading_order` and helpers
(transformers 5.25.1, `image_processing_pp_doclayout_v4.py`). Input: the two
`[n,n]` submatrices for the kept candidates. Steps, all of which must match
upstream exactly — tie-breaks included — because order differences are what
users see:

1. Edges `(i,j)`, `i≠j`, where `successor[i,j] > 0`, weighted by the logit,
   **in row-major insertion order**.
2. Repeatedly find the *first* DFS cycle (nodes by index, neighbours in
   insertion order) and delete its weakest edge (ties → first in cycle order).
   Not SCC-based — upstream documents why.
3. Undirected connected components of the DAG.
4. `relative_scores = sigmoid(relative)` (numerically stable form), diagonal 0;
   `votes[j] = Σ_i relative_scores[i,j]`.
5. Per component: Kahn topological sort; among ready nodes pick the max Borda
   score `Σ_{other ready} relative_scores[c, other]`, ties → smaller index;
   append stranded nodes by index.
6. Components sorted by mean vote ascending (stable), concatenated → ranks.

n is the kept-candidate count (tens), so the quadratic cycle search is fine.
Copy the two order matrices out of the ORT result before disposing it (2 ×
360 KB at n = 300; slice only the kept rows/cols).

### 4.3 Wiring

- `LayoutModelArchitecture.PPDocLayoutV4` (Core) — new enum member, appended
  (persisted ints elsewhere must not shift).
- `PPDocLayoutV4Roles.Capabilities` — `InputSize: 800`, V3's class list,
  `ProvidesReadingOrder: true`. Separate type so the two can diverge later; a
  test asserts the class tables are equal today.
- `LayoutAnalyzerFactory.Create` / `CapabilitiesFor` — new arm.
- `WebGpuAccelerator.SetHook` — new arm.
- `LayoutModelRegistry` — `PPDocLayoutV4Int8` (CPU) and `PPDocLayoutV4`
  (FP32, GPU and fallback); `Resolve`: `(V4, Gpu) ⇒ FP32`, `(V4, _) ⇒ INT8`
  (Heron's pattern, for the same TopK-instability reason: no FP16 export).
  Append both to `All`; `Default` unchanged.
- `scripts/download-model.sh` — `v4` and `v4-int8` targets.
- `MarkdownExportService` hard-codes V3; leave it (Export default is §8).

## 5. Model publishing (needs the user)

Publish two files under `stefanj0` on HF, as was done for V3/PP-S/Heron INT8,
then put URLs + SHA-256 in the descriptors:

- `stefanj0/PP-DocLayoutV4-ONNX` → `PP-DocLayoutV4.onnx` (FP32, `export_v4.py`)
- `stefanj0/PP-DocLayoutV4-int8-onnx` → `PP-DocLayoutV4-int8.onnx` (`quant_v4.py`,
  backbone Conv, per-channel)

Apache-2.0 upstream: carry the licence and a model card naming the source
checkpoint, transformers version, exporter and quant recipe.
`tools/quant-probe/hf_publish.py` is the template. Pin the export: rebuild
from the same upstream commit (`129c3f7a…`) and record its SHA in the card.

## 6. Tests

Model-free (run in CI):

- `D2RoDecoderTests` — golden fixtures generated by a new
  `tools/v4-probe/gen_order_fixtures.py` that runs upstream
  `_decode_reading_order` on (a) kept-candidate submatrices captured from ~20
  real pages and (b) synthetic cases: empty, one node, pure chain, two chains,
  a 3-cycle, overlapping cycles (the SCC-vs-first-cycle trap), equal-weight
  ties, a stranded node. Fixture size stays small (n ≤ ~80).
- `PPDocLayoutV4LayoutAnalyzerTests` — quad decode (offset −0.5), stretch
  undo for a non-square pixmap, page-space angle preserved, dead-band snap,
  argmax/threshold, preprocess buffer size/reuse (as `HeronLayoutAnalyzerTests`).
- `PPDocLayoutV4RolesTests` — class table equals V3's.
- `LayoutModelRegistryTests` — new `Resolve` rows, `ById`.

Model-dependent (manual, before release; not CI — no model in CI today):

- **C# vs upstream golden**: extend `tools/layout-probe` (or add a `--json`
  mode) to dump the V4 analyzer's blocks for N pages; a `v4-probe` script
  compares them with the HF pipeline run on the same rasters. Acceptance:
  every page's reading order identical, matched box IoU ≥ 0.99, ≤ 1 % extra or
  missing blocks (differences attributable to our 0.4 vs upstream 0.5
  threshold are reported separately).
- **Perf**: `tools/PerfHarness --analyzer duel` V4-INT8 vs Heron-INT8 vs V3 on a
  quiet box.
- **GPU**: `tools/gpu-pipeline-probe` / `webgpu-probe` with V4 FP32: block IoU
  agreement CPU vs WebGPU, and the concurrent layout+OCR stress loop.
- **Wider corpus**: the probe only covered digital academic PDFs. Add scanned
  pages (railreader2#209's `test.pdf`), a rotated page set (`tools/rotation-probe`
  inputs) and a multi-column newspaper/magazine page — V4's claimed gains, and
  the likeliest place for regressions in rail behaviour.
- `tools/order-eval` against V4 (it already measures resolvers vs V3 order).

## 7. Deferred — `warp_params` and page geometry

V4 predicts a page roll quadrant (correct at 90° in the probe), residual roll,
shear and keystone. Candidate consumers, each its own change with a measured
case:

- `UprightTurns` seeding for pages **without** a text layer (today only the
  `vertical_text` class seed exists there; `OrientationDetector` needs glyphs).
- A skew estimate for scanned pages that does not require OCR: the median of
  the V4 quads' angles was more accurate than `roll` in the probe (roll
  under-reads small angles, ~0.87× at 10°). Would complement `SkewEstimator`.

Exposing it means a nullable `PageGeometry` on `PageAnalysis` (additive). Not
in v1 — no consumer yet.

## 8. Later decisions

- **Default model.** If V4-INT8 holds up in §6 (quiet-box speed vs Heron-INT8,
  wider-corpus quality, GPU), propose it as `Default` / `DefaultFor`. That
  changes the class taxonomy for default users (role-based settings since
  config v2 make this survivable, but rail behaviour on charts/references
  shifts) — needs its own changelog entry and a railreader2 release note.
- **Export default** (`MarkdownExportService`): V4 order is the reason to
  switch; decide together with the default.
- **Retire `LayoutAnalyzer`'s V3-only letterbox path?** No — V3 stays.

## 9. railreader2 follow-up (separate repo, after a Core release)

- `BuiltinAnalyzer.PpDocLayoutV4` + `CustomLayoutModelLoader.ResolveBuiltin`
  arm (INT8 locate, fall back to V3 like the others).
- `TryResolveGpu` / `CanConfigShapeUseGpu`: allow V4.
- `LayoutModelDownloader` + Settings → Models: offer the two files.
- `IsLayoutFp32V3OnCpu` advisory: suggest V4-INT8 as well as Heron.
- Test against a local pack + NuGet.config override (railreader2 consumes
  NuGet, not project refs).

## 10. Phases

1. **Publish models** (§5) — user. Blocks descriptor URLs/SHAs only; code can
   start with local files.
2. **Core** (§4, §6 model-free tests), docs: CLAUDE.md architecture section
   (fourth analyzer + the stretch-not-letterbox rule), CHANGELOG (minor bump,
   additive: new enum member, analyzer, registry entries).
3. **Validation** (§6 model-dependent). Gate for release.
4. **Release** — on explicit instruction only.
5. **railreader2** (§9).
6. **§7 / §8** — separately, each on evidence.

## 11. Risks

- ~~**HF port vs Paddle reference** unverified.~~ Retired: the Paddle-native
  model (Paddle 3.3.1, no paddle2onnx needed) and our export agree on 30 pages —
  identical detections and reading order (§12).
- **TopK at the 300 cut-off** — already seen for V3/Heron in FP16 on GPU; V4
  uses the same selection. FP32-only on GPU (§4.3) is the known fix.
- **Rail behaviour shifts with granularity.** V4 splits multi-panel charts into
  panels and some front-matter text more finely than V3. Atomic classes keep
  this mostly harmless, but rail stop counts change.
- **Threshold calibration.** All agreement numbers used our 0.4; upstream
  uses 0.5. Report both in the validation run before fixing a V4 default in
  `LayoutDetectionTuning` (it is shared across analyzers today).
- ~~**INT8 tail**~~: inspected — granularity differences on few-block pages,
  no lost content (§12). INT8 is, however, 2–3 points less robust than FP32
  under scan/photo degradation.
- **UI screenshots.** V4 parses an embedded app screenshot into its widgets
  (labels, toggles) where V3 returns one image — rail would stop on each.
  Seen on a device manual; matters for manuals/how-to documents, not papers.

## 12. Phase 3 results (2026-12-03)

| Check | Result |
|---|---|
| C# analyzer vs upstream pipeline (88 pages, FP32 + INT8) | identical blocks and order on 88/88 |
| Port vs Paddle-native (30 pages) | 762/762 detections, scores ±5e-6; order identical 30/30 at 0.4 and 0.5 |
| CPU time vs V3 (paired) | Heron-INT8 0.35×, V4 FP32 0.80×, **V4-INT8 0.44×** (≈1.27× Heron-INT8) |
| GPU (RTX A2000, FP32) | parity 1.000/1.000 vs CPU; ~4.9× faster than CPU; 60 s concurrent stress clean |
| Model reading order, after-below errors (344 pages) | V3 0.37 %, V4 0.12 %, V4-INT8 0.05 % (XY-Cut++ 0.2–0.4 %) |
| Robustness (synthetic rotate/keystone/scan/half-res/photo) | V4 own-block recall ≥ V3 by 0–4 pts; order stable on far more pages (37–38/40 vs 29–34) |
| Threshold 0.4 vs 0.5 | INT8-vs-FP32 recall 0.990 vs 0.988; port-vs-Paddle identical at both — keep the shared 0.4 |
| Wider corpus | equal on typeset pages, better on charts, worse on UI screenshots |

Reading for §8: V4-INT8 is the most accurate reading order we have at 0.44× V3's
CPU time, but 1.27× Heron-INT8's, and Heron's order comes from XY-Cut++, which is
already within a few tenths of a percent on this measure. The default question is
whether that order gain (and V4's model order for Markdown export) is worth ~27 %
more CPU than the current default.
