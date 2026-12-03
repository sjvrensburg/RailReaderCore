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
| Backbone-only (Conv, per-channel) static INT8 | 62 MB, **1.86×** over V4 FP32; recall 0.990 / precision 0.988; order identical 40/40; 3/40 pages < 90 % recall | `quant_v4.py` |
| .NET ORT 1.32 load + run | FP32 and INT8 load; scores bit-identical to Python ORT | `dotnet-check/` |
| C# `PPDocLayoutV4LayoutAnalyzer` vs upstream pipeline, identical rasters, 88 pages | FP32 and INT8: same blocks and same reading order on 88/88 pages; min IoU 0.99997, max conf diff 1.2e-7 | `compare_csharp.py` |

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
$PY quant_v4.py out/v4_ts.onnx hf/v4 $PDFS out         # -> out/v4_int8_conv.onnx

# .NET ORT check (dumps one page's input + Python reference logits first)
$PY dump_input.py $PDFS/MOMENT.pdf 3 out/in.f32 out/v4_ts.onnx out/ref_fp32.f32
dotnet run -c Release --project dotnet-check -- out/v4_ts.onnx out/in.f32 out/ref_fp32.f32

# Published models (needs `hf auth login`)
$PY hf_publish.py out/PP-DocLayoutV4.onnx out/PP-DocLayoutV4-int8.onnx

# Golden fixtures for D2RoDecoderTests (expected ranks from upstream's own decoder)
$PY gen_order_fixtures.py ../../models/PP-DocLayoutV4.onnx hf/v4 $PDFS ../../tests/fixtures/d2ro/d2ro_cases.json

# C# analyzer vs upstream on the same rasters (layout-probe dumps what the analyzer saw)
LAYOUTPROBE_DUMP=$PWD/out/v4dump LAYOUTPROBE_MAXPAGES=2 dotnet run -c Release \
  --project ../layout-probe -- $PDFS ../../models/PP-DocLayoutV4.onnx v4 > /dev/null
$PY compare_csharp.py out/v4dump ../../models/PP-DocLayoutV4.onnx hf/v4
```

Page sampling is seeded (`parity.sample_pages`), so page indices passed to
`lb_vs_stretch.py` refer to the `v3v4.py` sample (seed 1).

## Not covered

- GPU / WebGPU EP (expect FP32-only, as for V3/Heron).
- transformers port vs the Paddle-native reference
  (`PaddlePaddle/PP-DocLayoutV4`: `inference.json` + `.pdiparams`; `paddle2onnx`
  is the fallback conversion route).
- Photographed / skewed / newspaper pages — V4's headline gains are there; this
  corpus is digital academic PDFs.
