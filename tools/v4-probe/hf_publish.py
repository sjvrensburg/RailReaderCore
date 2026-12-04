#!/usr/bin/env python3
"""Publish the PP-DocLayoutV4 ONNX exports used by RailReaderCore:
  stefanj0/PP-DocLayoutV4-ONNX       -> PP-DocLayoutV4.onnx          (FP32, export_v4.py)
  stefanj0/PP-DocLayoutV4-int8-onnx  -> PP-DocLayoutV4-int8-v2.onnx  (Conv INT8 minus the geometry head, quant_v4.py)

The first INT8 file (PP-DocLayoutV4-int8.onnx, which also quantized the geometry head and so lost
warp_params' fine geometry) stays in the repo untouched: released RailReaderCore versions download it
from resolve/main and pin its SHA-256, so it must never be overwritten.

Usage: python -I hf_publish.py out/PP-DocLayoutV4.onnx out/v4_int8_conv_nodeform.onnx
       python -I hf_publish.py --int8-only out/v4_int8_conv_nodeform.onnx
"""
import hashlib, os, sys
from huggingface_hub import HfApi, create_repo, upload_file

BASE = "PaddlePaddle/PP-DocLayoutV4_safetensors"
BASE_REV = "129c3f7aa406953441d56d443ac6883733d69f24"
BASE_WEIGHTS_SHA256 = "93a2f6c7a0bdfe5c1d362d8494f042529fe62418967adeaa9126450a48cc38ee"
TOOLS = "https://github.com/sjvrensburg/RailReaderCore/tree/main/tools/v4-probe"

def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()

IO = """## I/O contract

- **Input** `pixel_values` float32 `[1, 3, 800, 800]`, RGB in `[0, 1]`, no mean/std
  normalisation. **Resize the page to 800×800 without preserving aspect ratio**
  (upstream uses bicubic; bilinear from an 800-px-longest-edge raster agrees ~97–98 %).
  Letterboxing is out of distribution — it fragments reference lists into per-entry blocks.
- **Outputs**

| name | shape | meaning |
|---|---|---|
| `logits` | `[1, 300, 25]` | per-class logits — apply **sigmoid** |
| `pred_boxes` | `[1, 300, 10]` | `[cx, cy, dx1, dy1, …, dx4, dy4]` normalised; corner k = `(cx + dxk − 0.5, cy + dyk − 0.5)`, order TL, TR, BR, BL |
| `relative_order_logits` | `[1, 300, 300]` | antisymmetric; `[i, j] > 0` ⇒ i is read before j |
| `successor_order_logits` | `[1, 300, 300]` | `[i, j] > 0` ⇒ j directly follows i (diagonal masked to −1e4) |
| `warp_params` | `[1, 5]` | page roll (°), roll-quadrant confidence, shear (°), kx, ky |

The **reading-order decode is not in the graph**: run
`PPDocLayoutV4ImageProcessor._decode_reading_order` (transformers ≥ 5.25,
`image_processing_pp_doclayout_v4.py`) — or a faithful port — over the two order matrices
restricted to the queries you keep.

25 classes (same table and ids as PP-DocLayoutV3): abstract, algorithm, aside_text, chart,
content, display_formula, doc_title, figure_title, footer, footer_image, footnote,
formula_number, header, header_image, image, inline_formula, number, paragraph_title,
reference, reference_content, seal, table, text, vertical_text, vision_footnote.
"""

SOURCE = f"""## Source

Exported from [`{BASE}`](https://huggingface.co/{BASE}) at revision `{BASE_REV}`
(`model.safetensors` sha256 `{BASE_WEIGHTS_SHA256}`) with transformers 5.25.1,
torch 2.15.0, `torch.onnx.export` (TorchScript exporter, opset 17, static shapes).
Produced for [RailReaderCore](https://github.com/sjvrensburg/RailReaderCore); reproducible
tooling and the full measurements are in [`tools/v4-probe`]({TOOLS}).

## License

Apache-2.0, inherited from the upstream PaddlePaddle checkpoint. If you use the model, cite
the upstream technical report (arXiv:2612.04209).
"""

def card(title, tags, body, sha, size):
    return f"""---
license: apache-2.0
base_model: {BASE}
pipeline_tag: object-detection
library_name: onnxruntime
tags:
{chr(10).join('- ' + t for t in tags)}
---

# {title}

{body}

File sha256: `{sha}` ({size / 1e6:.0f} MB)

{IO}
{SOURCE}"""

FP32_BODY = """FP32 ONNX export of PaddlePaddle's **PP-DocLayoutV4** — the layout-analysis model of
PaddleOCR-VL-1.8: 25-class document layout detection with quadrilateral boxes, model-predicted
reading order (D²RO) and page-geometry (roll / shear / keystone) estimation.

## Validation

- **ONNX vs PyTorch** (onnxruntime 1.32 CPU, 40 real academic pages, 1 097 detections): after
  post-processing, identical labels and identical reading order on every page; minimum box IoU
  0.99993. Raw logits of queries at the top-300 selection cut-off can differ; none reach a
  detection above threshold.
- Runs in onnxruntime 1.32 (Python and .NET) with bit-identical scores between the two.
- CPU time ≈ 0.74× PP-DocLayoutV3's ONNX on the same pages (paired, 4 intra-op threads).
- Use this FP32 file, not an FP16 conversion, on GPU execution providers: the query selection
  is a TopK over near-tied encoder scores, which FP16 rounding reorders."""

INT8_BODY = """Static **INT8** ONNX quantization of PP-DocLayoutV4 (PaddleOCR-VL-1.8's layout model):
every `Conv` is quantized (backbone, encoder and the input projections; QDQ, per-channel weights
QInt8, activations QUInt8, MinMax calibration on 24 real academic pages) **except the four of the
page-geometry head**; attention, the transformer decoder and the reading-order heads (MatMul)
stay FP32. FP32 export:
[stefanj0/PP-DocLayoutV4-ONNX](https://huggingface.co/stefanj0/PP-DocLayoutV4-ONNX).

## Files

| file | use |
|---|---|
| `PP-DocLayoutV4-int8-v2.onnx` | **current.** Geometry head left in FP32: `warp_params` matches FP32. |
| `PP-DocLayoutV4-int8.onnx` | first release (2026-12-03), kept for clients pinned to its hash. Also quantized the geometry head, which calibration (upright pages only) collapsed: roll/shear read ~0 for pages tilted 2–8° (quarter turns survive). Every other output is **bit-identical** to v2. |

## Validation

Versus the FP32 export on **40 held-out** real academic pages (FP32 as reference — agreement,
not labelled mAP):

| metric | value |
|---|---|
| recall (class-aware, IoU ≥ 0.5) | 0.990 |
| precision | 0.988 |
| pages with < 90 % recall | 3 / 40 |
| reading order identical to FP32 | 40 / 40 pages |
| non-finite outputs | 0 |
| speed-up vs FP32 (AVX-VNNI CPU, i7-12700H, 4 threads) | 1.7–1.9× |
| `warp_params` vs FP32, upright pages, max abs diff | roll 0.14°, shear 0.56°, kx/ky 0.003 |

Page rectification with PaddleX's `page_rectify` from the predicted `warp_params` (16 pages,
synthetic distortion, worst grid-line tilt left after correction, median):

| distortion | none | FP32 | this INT8 (v2) | first INT8 |
|---|---|---|---|---|
| rotated 3° / 8° | 3.0° / 8.0° | 0.63° / 0.98° | 0.75° / 1.29° | 3.13° / 7.52° |
| shear 8° | 8.0° | 2.46° | 2.77° | 5.65° |
| tilt + shear + keystone | 7.5° | 1.51° | 1.67° | 5.01° |
| quarter turns | — | 16/16 | 16/16 | 16/16 |

Keystone on these digital pages is barely recovered by any of them (the head was trained on
photographs).

## Recipe

```python
quantize_static(pre_processed_fp32, out, calibration_reader,
    quant_format=QuantFormat.QDQ, per_channel=True,
    activation_type=QuantType.QUInt8, weight_type=QuantType.QInt8,
    calibrate_method=CalibrationMethod.MinMax, op_types_to_quantize=["Conv"],
    nodes_to_exclude=[f"/m/model/deform_head/body.{i}/Conv" for i in (0, 2, 4, 6)])
```"""

def publish(repo, src, dst, title, tags, body):
    sha, size = sha256(src), os.path.getsize(src)
    print(f"{repo}: {dst} {size/1e6:.0f} MB sha256 {sha}")
    create_repo(repo, repo_type="model", exist_ok=True, private=False)
    # Released clients download from resolve/main and pin the SHA-256, so a published file is
    # never overwritten with different bytes: publish a new file name instead.
    published = [f for f in HfApi().get_paths_info(repo, [dst], repo_type="model") if getattr(f, "lfs", None)]
    if published and published[0].lfs.sha256 != sha:
        sys.exit(f"{repo}/{dst} is already published with sha256 {published[0].lfs.sha256}; "
                 "refusing to overwrite it (released clients pin that hash). Use a new file name.")
    upload_file(path_or_fileobj=card(title, tags, body, sha, size).encode(), path_in_repo="README.md",
                repo_id=repo, repo_type="model", commit_message="Model card")
    upload_file(path_or_fileobj=src, path_in_repo=dst, repo_id=repo, repo_type="model",
                commit_message=f"Add {dst}")
    print(f"  https://huggingface.co/{repo}/resolve/main/{dst}")

if __name__ == "__main__":
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    common = ["document-layout-analysis", "object-detection", "reading-order", "onnx", "pp-doclayout", "PaddleOCR"]
    if "--int8-only" not in sys.argv:
        publish("stefanj0/PP-DocLayoutV4-ONNX", args.pop(0), "PP-DocLayoutV4.onnx",
                "PP-DocLayoutV4 (ONNX, FP32)", common, FP32_BODY)
    publish("stefanj0/PP-DocLayoutV4-int8-onnx", args[0], "PP-DocLayoutV4-int8-v2.onnx",
            "PP-DocLayoutV4 — Conv INT8 (ONNX)", common + ["int8", "quantized"], INT8_BODY)
