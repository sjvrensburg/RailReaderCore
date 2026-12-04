#!/bin/bash
# Download layout-analysis models from HuggingFace
#
# Usage:
#   ./download-model.sh             # download default model (Heron INT8, recommended)
#   ./download-model.sh heron-int8  # Docling Heron, backbone-only INT8 (~69 MB) — default
#   ./download-model.sh heron       # Docling Heron FP32 (~164 MB)
#   ./download-model.sh heron-fp16  # Docling Heron FP16, for GPU/WebGPU (~86 MB)
#   ./download-model.sh ppdoc       # PP-DocLayoutV3 FP32 (~125 MB)
#   ./download-model.sh ppdoc-fp16  # PP-DocLayoutV3 FP16, for GPU/WebGPU (~68 MB)
#   ./download-model.sh pps         # PP-DocLayout-S only (lightweight, ~4.7 MB)
#   ./download-model.sh v4-int8     # PP-DocLayoutV4, Conv INT8 (~64 MB)
#   ./download-model.sh v4          # PP-DocLayoutV4 FP32, also the GPU model (~136 MB)
#   ./download-model.sh all         # all of the above
set -e

MODEL_DIR="$(dirname "$0")/../models"
mkdir -p "$MODEL_DIR"

WHICH="${1:-heron-int8}"

download_heron_int8() {
    # Docling Heron, backbone-only INT8 quantization (RT-DETRv2, 17-class,
    # 640x640). The recommended default: ~2.6-3x faster than FP32 PP-DocLayoutV3
    # on a VNNI-capable CPU, validated at ~0.99 detection agreement with FP32
    # Heron on held-out academic pages. Only the CNN backbone is quantized; the
    # RT-DETR decoder stays FP32 (full-graph quantization corrupts its anchor
    # scales). Quantized + published for RailReader; see tools/quant-probe.
    local path="$MODEL_DIR/docling-layout-heron-int8.onnx"
    if [ -f "$path" ]; then
        echo "Docling Heron INT8 already exists at $path"
        return
    fi
    local url="${HERON_INT8_ONNX_URL:-https://huggingface.co/stefanj0/docling-layout-heron-int8-onnx/resolve/main/docling-layout-heron-int8.onnx}"
    echo "Downloading docling-layout-heron-int8.onnx (~69 MB)..."
    curl -L -o "$path" "$url"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_ppdoc() {
    local path="$MODEL_DIR/PP-DocLayoutV3.onnx"
    if [ -f "$path" ]; then
        echo "PP-DocLayoutV3 already exists at $path"
        return
    fi
    echo "Downloading PP-DocLayoutV3.onnx..."
    curl -L -o "$path" \
        "https://huggingface.co/alex-dinh/PP-DocLayoutV3-ONNX/resolve/main/PP-DocLayoutV3.onnx"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_pps() {
    # PP-DocLayout-S (PicoDet/GFL, 23-class, 480x480 model input) — lightweight
    # ILayoutAnalyzer intended for web (WASM/ORT-Web) and mobile builds where
    # the 50 MB V3 model is too heavy. Hosted at stefanj0/PP-DocLayout-S-ONNX
    # since PaddlePaddle ship the checkpoint only in Paddle-native format
    # (.pdiparams + inference.json) — the .onnx there was produced locally via
    # paddle2onnx from that upstream checkpoint.
    local path="$MODEL_DIR/pp_doclayout_s.onnx"
    if [ -f "$path" ]; then
        echo "PP-DocLayout-S already exists at $path"
        return
    fi

    local url="${PP_S_ONNX_URL:-https://huggingface.co/stefanj0/PP-DocLayout-S-ONNX/resolve/main/pp_doclayout_s.onnx}"
    echo "Downloading pp_doclayout_s.onnx (~4.7 MB) ..."
    curl -L -o "$path" "$url"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_heron() {
    # Docling Heron FP32 (RT-DETRv2, 17-class, 640x640). The INT8 variant
    # (download_heron_int8) is preferred for desktop; this FP32 export is the
    # upstream reference / for accuracy comparison.
    local path="$MODEL_DIR/docling-layout-heron.onnx"
    if [ -f "$path" ]; then
        echo "Docling Heron already exists at $path"
        return
    fi
    echo "Downloading Docling Heron ONNX (~164 MB)..."
    curl -L -o "$path" \
        "https://huggingface.co/docling-project/docling-layout-heron-onnx/resolve/main/model.onnx"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_heron_fp16() {
    # Docling Heron FP16 (RT-DETRv2, 17-class, 640x640) — re-exported from the
    # PyTorch/HF Transformers checkpoint (not converted from the FP32 ONNX;
    # see tools/onnx-fp16-export/) for GPU inference via the native WebGPU
    # execution provider (RailReader.Core.Analysis.WebGpu). Same I/O contract
    # as download_heron's FP32 export.
    local path="$MODEL_DIR/docling-layout-heron-fp16.onnx"
    if [ -f "$path" ]; then
        echo "Docling Heron FP16 already exists at $path"
        return
    fi
    local url="${HERON_FP16_ONNX_URL:-https://huggingface.co/stefanj0/docling-layout-heron-fp16-onnx/resolve/main/docling-layout-heron-fp16.onnx}"
    echo "Downloading docling-layout-heron-fp16.onnx (~86 MB)..."
    curl -L -o "$path" "$url"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_ppdoc_fp16() {
    # PP-DocLayoutV3 FP16 — re-exported from the PaddlePaddle/PP-DocLayoutV3_safetensors
    # PyTorch/HF Transformers port (not converted from the FP32 ONNX; see
    # tools/onnx-fp16-export/) for GPU inference via the native WebGPU
    # execution provider (RailReader.Core.Analysis.WebGpu). Same [N,7]
    # detection-tensor contract (including model-supplied reading order) as
    # download_ppdoc's FP32 export.
    local path="$MODEL_DIR/PP-DocLayoutV3-fp16.onnx"
    if [ -f "$path" ]; then
        echo "PP-DocLayoutV3 FP16 already exists at $path"
        return
    fi
    local url="${PPDOC_FP16_ONNX_URL:-https://huggingface.co/stefanj0/PP-DocLayoutV3-FP16-ONNX/resolve/main/PP-DocLayoutV3-fp16.onnx}"
    echo "Downloading PP-DocLayoutV3-fp16.onnx (~68 MB)..."
    curl -L -o "$path" "$url"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

# Verifies a downloaded file against the SHA-256 in LayoutModelRegistry and
# deletes it on a mismatch, so a truncated or substituted file never sits in
# models/ under the canonical name.
verify_sha256() {
    local path="$1" expected="$2" actual
    actual="$(sha256sum "$path" | cut -d' ' -f1)"
    if [ "$actual" != "$expected" ]; then
        echo "SHA-256 mismatch for $path: expected $expected, got $actual — removed." >&2
        rm -f "$path"
        exit 1
    fi
}

download_v4_int8() {
    # PP-DocLayoutV4 (PaddleOCR-VL-1.8's layout model; 25-class, quad boxes,
    # model-supplied reading order, page geometry), static INT8 Convs: every
    # Conv except the page-geometry head's is quantized, attention, decoder and
    # reading-order heads stay FP32. Exported from
    # PaddlePaddle/PP-DocLayoutV4_safetensors and quantized for RailReader; see
    # tools/v4-probe. Hub file PP-DocLayoutV4-int8-v2.onnx, saved under the
    # same local name as the first INT8 (6aba7c07…), which it replaces: that one
    # also quantized the geometry head and lost roll/shear below a quarter turn.
    local path="$MODEL_DIR/PP-DocLayoutV4-int8.onnx"
    if [ -f "$path" ]; then
        if [ "$(sha256sum "$path" | cut -d' ' -f1)" = "6aba7c07184817d66abe2677ee0f59b67751a8da5ff9b41acc075f19719f9b07" ]; then
            echo "Replacing the first PP-DocLayoutV4 INT8 at $path (its page geometry was quantized away)..."
        else
            echo "PP-DocLayoutV4 INT8 already exists at $path"
            return
        fi
    fi
    local url="${V4_INT8_ONNX_URL:-https://huggingface.co/stefanj0/PP-DocLayoutV4-int8-onnx/resolve/main/PP-DocLayoutV4-int8-v2.onnx}"
    echo "Downloading PP-DocLayoutV4-int8.onnx (~64 MB)..."
    # Into a temporary name first, so a failed download never costs a working (first) INT8.
    curl -fL -o "$path.part" "$url"
    verify_sha256 "$path.part" 1fb0d383267d168e4ce2d7970ad56264517d5538d149d24440f27cdbe01bd186
    mv -f "$path.part" "$path"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

download_v4() {
    # PP-DocLayoutV4 FP32 — the GPU (WebGPU) model for this architecture, and
    # the reference the INT8 export was validated against.
    local path="$MODEL_DIR/PP-DocLayoutV4.onnx"
    if [ -f "$path" ]; then
        echo "PP-DocLayoutV4 already exists at $path"
        return
    fi
    local url="${V4_ONNX_URL:-https://huggingface.co/stefanj0/PP-DocLayoutV4-ONNX/resolve/main/PP-DocLayoutV4.onnx}"
    echo "Downloading PP-DocLayoutV4.onnx (~136 MB)..."
    curl -fL -o "$path" "$url"
    verify_sha256 "$path" 16474a93e29625c039920b2b07dee8ec5c1690fbde42b491582a45c664e2705b
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

case "$WHICH" in
    heron-int8|heronint8|int8|default)
        download_heron_int8
        ;;
    ppdoc|pp|ppdoclayoutv3)
        download_ppdoc
        ;;
    ppdoc-fp16|ppdoclayoutv3-fp16)
        download_ppdoc_fp16
        ;;
    pps|pp-s|ppdocs|ppdoclayouts)
        download_pps
        ;;
    heron|docling)
        download_heron
        ;;
    heron-fp16|heronfp16)
        download_heron_fp16
        ;;
    v4-int8|ppdoclayoutv4-int8)
        download_v4_int8
        ;;
    v4|ppdoclayoutv4)
        download_v4
        ;;
    all)
        download_heron_int8
        download_ppdoc
        download_ppdoc_fp16
        download_pps
        download_heron
        download_heron_fp16
        download_v4_int8
        download_v4
        ;;
    both)
        download_ppdoc
        download_heron
        ;;
    *)
        echo "Unknown model: $WHICH" >&2
        echo "Usage: $0 [heron-int8|heron|heron-fp16|ppdoc|ppdoc-fp16|pps|v4-int8|v4|all]" >&2
        exit 1
        ;;
esac
