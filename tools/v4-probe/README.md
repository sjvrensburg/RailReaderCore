# v4-probe — PP-DocLayoutV4 ONNX conversion study

Throwaway investigation tooling (not shipped, not in the solution). Answers
whether [PP-DocLayoutV4](https://huggingface.co/PaddlePaddle/PP-DocLayoutV4_safetensors)
(published 2026-12-03, safetensors only — no upstream ONNX) can be converted to
ONNX and run by `RailReader.Core.Analysis`, and how it compares with
PP-DocLayoutV3. Measured 2026-12-03 on the i7-12700H box (`avx_vnni` present),
ORT 1.32 CPU EP, 4 intra-op threads, arena off (the `AnalyzerSessionOptions`
defaults), real pages from `~/RailDLA/pdfs`.

## Verdict

**Viable.** `torch.onnx.export` of the transformers port gives a graph that
ORT (Python and .NET 1.32) runs with output identical to PyTorch after
post-processing. V4 is faster than V3, agrees with it on detections and reading
order on academic pages, regresses far more accurate rotated quads, and —
unlike V3 — quantizes to INT8.

| Measurement | Result | Script |
|---|---|---|
| Export (TorchScript, opset 17, static 1×3×800×800) | 130 MB, ~3 s; dynamo exporter also works (136 MB) | `export_v4.py` |
| ORT vs PyTorch, 40 pages, 1 097 dets | 0 label mismatches, 0 reading-order mismatches, min box IoU 0.99993 | `parity.py` |
| CPU time, paired interleaved | V4 FP32 = **0.74×** V3 | `v3v4.py` |
| V4 vs V3 detections (60 pages, conf 0.4 + NMS + nested suppression) | V3-block recall 0.981, precision 0.956 (class-agnostic) | `v3v4.py` |
| V4 vs V3 reading order on matched blocks | mean Kendall distance 0.003, 53/60 pages identical | `v3v4.py` |
| Letterbox (our V3 pipeline) vs stretch input | 0.953 / 0.936 — **letterbox is out of distribution** (fragments bibliographies) | `v3v4.py`, `lb_vs_stretch.py` |
| 800-px raster + bilinear stretch vs upstream bicubic | 0.969 / 0.981 | `v3v4.py` |
| Quad angle under synthetic rotation 1–20° | median error ~0.15°, p90 ≤ 0.57°; upright p90 0.05° | `skew.py` |
| `warp_params` roll | quadrant correct at 90°; under-estimates small residuals (0.87× at 10°) | `skew.py` |
| Static INT8, every Conv (per-channel) — first publish, `PP-DocLayoutV4-int8.onnx` | 62 MB, **1.86×** over V4 FP32; recall 0.990 / precision 0.988; order identical 40/40; 3/40 pages < 90 % recall. *Not* backbone-only as first documented: backbone, encoder, projections and the geometry head were all quantized | `quant_v4.py --with-deform` |
| …same minus the 4 geometry-head Convs — `PP-DocLayoutV4-int8-v2.onnx` (2026-12-04) | 63 MB, 1.73× (same session); detections and order **bit-identical** to the first; `warp_params` back to FP32 quality (first INT8 read roll/shear ≈ 0 on pages tilted 2–8° — calibration saw only upright pages) | `quant_v4.py`, `rectify.py` |
| Page rectification (PaddleX `page_rectify` port) from `warp_params`, 16 pages × synthetic distortion | quarter turns exact (16/16, conf 1.0); roll/shear 75–85 % removed (roll reads ~0.8×, leaks into shear); keystone not recovered on digital pages | `rectify.py` |
| `warp_params` vs quad median tilt on real PDFs | upright pages: roll within ±0.3° | `warp_real.py` |
| Official ONNX (`PaddlePaddle/PP-DocLayoutV4_onnx`, paddle2onnx) | FP32 only; no official quant exists — ours remain the INT8 | — |
| .NET ORT 1.32 load + run | FP32 and INT8 load; scores bit-identical to Python ORT | `dotnet-check/` |
| C# `PPDocLayoutV4LayoutAnalyzer` vs upstream pipeline, identical rasters, 88 pages | FP32 and INT8: same blocks and same reading order on 88/88 pages; min IoU 0.99997, max conf diff 1.2e-7 | `compare_csharp.py` |

Phase 3 (validation of the C# analyzer, 2026-12-03, quiet box):

| Measurement | Result | Script |
|---|---|---|
| transformers port vs **Paddle-native** model (`PaddlePaddle/PP-DocLayoutV4` @ d77d298, Paddle 3.3.1 CPU), identical input tensors, 30 pages | 762/762 detections matched, max score diff 4.7e-6, max corner diff 0.0003 px; warp params identical; order logits of kept queries within 0.001; **reading order identical 30/30** (at 0.4 and 0.5) | `paddle_dump.py` + `paddle_compare.py` |
| CPU time through the C# analyzers, paired, rotating order, 24 pages × 3 rounds × 3 processes | vs V3 = 1: Heron-INT8 **0.35×**, V4 FP32 **0.80×**, V4-INT8 **0.44×** (V4-INT8 ≈ 1.27× Heron-INT8) | `PerfHarness --analyzer multiduel` |
| GPU (RTX A2000, WebGPU EP), V4 FP32, 44 pages, layout + OCR concurrently | blocks vs CPU recall/precision 1.000/1.000; layout 6.7 s vs 32.9 s CPU (~4.9×); 60 s gpu+gpu stress: 377 layout runs, no crash | `gpu-pipeline-probe` |
| Model reading order, reference-free (`after-below`: blocks read after the block directly below them in their column), 344 pages | V3 16/4271 (0.37 %); V4 **5/4339** (0.12 %); V4-INT8 **2/4316** (0.05 %); XY-Cut++ on the same boxes 8–13 | `order-eval` (`ORDEREVAL_ARCH=v4`) + `model_order.py` |
| Robustness: each model vs its own clean result under rotate ±2/5°, keystone 8 %, scan noise, half-res, synthetic photo; 40 pages | own-block recall V4 ≥ V3 by 0–4 pts (rot +2° 0.973 vs 0.953, half-res 0.808 vs 0.766; scan 0.903 vs 0.910); order unchanged on 37–38/40 pages vs V3's 29–34; INT8 2–3 pts below FP32 under degradation | `degrade.py` |
| INT8 tail (the 3/40 pages < 90 % recall) | each is one block on an 8–9 block page, a granularity difference (multi-panel figure split vs whole, a column-straddling reference fragment, a trailing line merged into a list) — no content lost; all 5 misses have FP32 score ≥ 0.55 | `int8_tail.py` |
| Wider corpus (scan, bulletin, prospectus, programme, manual, 1979 typeset, proceedings), 14 pages | same blocks and order on typeset pages; V4 better on chart pages (finds figure title, splits panels); **V4 decomposes UI screenshots into widgets** (V3: one image) — worse for rail | `v3v4.py` |

Absolute ms/page in the scripts' output were taken on a loaded box — trust the
paired ratios only (see `reference-perf-measurement-caveats`).

## What the export contains

Input `pixel_values` `[1,3,800,800]` float32 in `[0,1]` (no mean/std),
**stretched** (aspect not preserved). Outputs:

| Name | Shape | Meaning |
|---|---|---|
| `logits` | `[1,300,25]` | class logits, sigmoid (not softmax); class table index-identical to V3 |
| `pred_boxes` | `[1,300,10]` | `[cx, cy, dx1, dy1, …, dx4, dy4]`, normalized; corner = centre + (offset − 0.5); TL, TR, BR, BL |
| `relative_order_logits` | `[1,300,300]` | `[i,j] > 0` ⇒ i read before j (antisymmetric) |
| `successor_order_logits` | `[1,300,300]` | `[i,j] > 0` ⇒ j directly follows i; diagonal −1e4 |
| `warp_params` | `[1,5]` | roll °, quadrant confidence, shear °, kx, ky |

The reading-order **decode is not in the graph** — it lives in transformers'
`image_processing_pp_doclayout_v4.py` (`_decode_reading_order`) and has to be
ported. Raw-tensor diffs between exporters/runtimes look large (logits up to
~3) because queries at the top-300 cut-off swap; none of it reaches a detection
above threshold — the same TopK instability seen on WebGPU with V3/Heron.

## Reproduce

```bash
cd tools/v4-probe
uv venv .venv --python 3.12
VIRTUAL_ENV=$PWD/.venv uv pip install -r requirements.txt
mkdir -p hf/v4 out overlays
for f in config.json preprocessor_config.json model.safetensors; do
  curl -L -o hf/v4/$f https://huggingface.co/PaddlePaddle/PP-DocLayoutV4_safetensors/resolve/main/$f
done
PY=".venv/bin/python -I"; PDFS=~/RailDLA/pdfs; V3=~/.config/railreader2/models/PP-DocLayoutV3.onnx

$PY export_v4.py hf/v4 out/v4_ts.onnx                 # add 'dynamo' for the torch.export path
$PY parity.py hf/v4 $PDFS 40 out/v4_ts.onnx
$PY v3v4.py $V3 out/v4_ts.onnx hf/v4 $PDFS 60 overlays # side-by-side PNGs + overlays/per_page.json
$PY lb_vs_stretch.py out/v4_ts.onnx hf/v4 $PDFS overlays 46 16 9
$PY skew.py out/v4_ts.onnx hf/v4 $PDFS 16
$PY quant_v4.py out/v4_ts.onnx hf/v4 $PDFS out         # -> out/v4_int8_conv_nodeform.onnx (--with-deform: the first publish)
$PY rectify.py $PDFS 16 out/PP-DocLayoutV4.onnx,out/v4_int8_conv_nodeform.onnx   # BG=dark for a dark surround
$PY warp_real.py $PDFS/MOMENT.pdf out/PP-DocLayoutV4.onnx,out/v4_int8_conv_nodeform.onnx

# .NET ORT check (dumps one page's input + Python reference logits first)
$PY dump_input.py $PDFS/MOMENT.pdf 3 out/in.f32 out/v4_ts.onnx out/ref_fp32.f32
dotnet run -c Release --project dotnet-check -- out/v4_ts.onnx out/in.f32 out/ref_fp32.f32

# Published models (needs `hf auth login`)
# Never overwrite a published file: released clients pin its SHA-256 at resolve/main.
$PY hf_publish.py --int8-only out/v4_int8_conv_nodeform.onnx   # -> PP-DocLayoutV4-int8-v2.onnx

# Golden fixtures for D2RoDecoderTests (expected ranks from upstream's own decoder)
$PY gen_order_fixtures.py ../../models/PP-DocLayoutV4.onnx hf/v4 $PDFS ../../tests/fixtures/d2ro/d2ro_cases.json

# Paddle-native reference: separate venv with paddlepaddle>=3 + pymupdf + pillow;
# model files from PaddlePaddle/PP-DocLayoutV4 (inference.json/.pdiparams/.yml)
paddle/bin/python -I paddle_dump.py paddle_v4 $PDFS 30 out/pdump
$PY paddle_compare.py out/pdump out/PP-DocLayoutV4.onnx hf/v4 [0.5]

# Robustness to degradation, and the INT8 tail
$PY degrade.py $V3 out/PP-DocLayoutV4.onnx,out/PP-DocLayoutV4-int8.onnx hf/v4 $PDFS 40 overlays
$PY int8_tail.py out/PP-DocLayoutV4.onnx out/PP-DocLayoutV4-int8.onnx hf/v4 $PDFS overlays

# C# analyzer vs upstream on the same rasters (layout-probe dumps what the analyzer saw)
LAYOUTPROBE_DUMP=$PWD/out/v4dump LAYOUTPROBE_MAXPAGES=2 dotnet run -c Release \
  --project ../layout-probe -- $PDFS ../../models/PP-DocLayoutV4.onnx v4 > /dev/null
$PY compare_csharp.py out/v4dump ../../models/PP-DocLayoutV4.onnx hf/v4
```

Page sampling is seeded (`parity.sample_pages`), so page indices passed to
`lb_vs_stretch.py` refer to the `v3v4.py` sample (seed 1).

## Not covered

- Real photographed / warped pages (only synthetic degradations, `degrade.py`), and
  newspapers.
- Other GPUs than one RTX A2000; FP16 (not exported — FP32 is the GPU model for the
  TopK reason V3/Heron FP16 document).
- PaddleX's own reading-order decoder (we compare the order logits with Paddle and
  run transformers' decoder on both; transformers states it mirrors PaddleX).
