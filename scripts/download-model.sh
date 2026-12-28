#!/bin/bash
# Download layout-analysis models from HuggingFace
#
# Usage:
#   ./download-model.sh             # the default model for this CPU: Heron INT8, or Heron FP32
#                                   # on an x86-64 CPU without VNNI (see below)
#   ./download-model.sh heron-int8  # Docling Heron, backbone-only INT8 (~69 MB)
#   ./download-model.sh heron       # Docling Heron FP32, also the GPU model (~164 MB)
#   ./download-model.sh heron-fp16  # Docling Heron FP16 (~86 MB; kept for reference, not the GPU default)
#   ./download-model.sh ppdoc       # PP-DocLayoutV3 FP32 (~125 MB)
#   ./download-model.sh ppdoc-fp16  # PP-DocLayoutV3 FP16 (~68 MB; kept for reference, not the GPU default)
#   ./download-model.sh pps         # PP-DocLayout-S only (lightweight, ~4.7 MB)
#   ./download-model.sh v4-int8     # PP-DocLayoutV4, Conv INT8 (~64 MB)
#   ./download-model.sh v4          # PP-DocLayoutV4 FP32, also the GPU model (~136 MB)
#   ./download-model.sh all         # all of the above
#
# Every file is verified against the SHA-256 in LayoutModelRegistry (keep the two in step;
# LayoutModelRegistryTests checks). Overriding a URL with one of the *_ONNX_URL variables does not
# skip the check: the override is for a mirror of the same file.
set -e

MODEL_DIR="$(dirname "$0")/../models"
mkdir -p "$MODEL_DIR"

HF="https://huggingface.co"

sha256_of() {
    if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1
    else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

# fetch <label> <file name> <url> <sha256> [superseded sha256]
# Downloads to a temporary name and moves it into place only once verified, so an error page or a
# truncated file never sits in models/ under the canonical name. A file already there is kept,
# unless it is the superseded build.
fetch() {
    local label="$1" path="$MODEL_DIR/$2" url="$3" expected="$4" superseded="${5:-}" actual
    if [ -f "$path" ]; then
        if [ -n "$superseded" ] && [ "$(sha256_of "$path")" = "$superseded" ]; then
            echo "Replacing the superseded $label at $path..."
        else
            echo "$label already exists at $path"
            return
        fi
    fi
    echo "Downloading $label..."
    if ! curl -fL -o "$path.part" "$url"; then
        rm -f "$path.part"
        echo "Download failed: $url" >&2
        exit 1
    fi
    actual="$(sha256_of "$path.part")"
    if [ "$actual" != "$expected" ]; then
        rm -f "$path.part"
        echo "SHA-256 mismatch for $label: expected $expected, got $actual — removed." >&2
        exit 1
    fi
    mv -f "$path.part" "$path"
    echo "Downloaded to $path ($(du -h "$path" | cut -f1))"
}

# Docling Heron, backbone-only INT8 (RT-DETRv2, 17-class, 640x640): ~2.6-3x faster than FP32
# PP-DocLayoutV3 on a VNNI-capable CPU, ~0.99 detection agreement with FP32 Heron. See
# tools/quant-probe.
download_heron_int8() {
    fetch "Docling Heron INT8 (~69 MB)" docling-layout-heron-int8.onnx \
        "${HERON_INT8_ONNX_URL:-$HF/stefanj0/docling-layout-heron-int8-onnx/resolve/main/docling-layout-heron-int8.onnx}" \
        087ed4fa1ae3ee03003d8f02f8e5c4d1497cb45e4122e62dfa531acbbe841364
}

# Docling Heron FP32: the upstream export; the GPU model, and the CPU one without VNNI.
download_heron() {
    fetch "Docling Heron FP32 (~164 MB)" docling-layout-heron.onnx \
        "${HERON_ONNX_URL:-$HF/docling-project/docling-layout-heron-onnx/resolve/main/model.onnx}" \
        59c81a3a2923042d85034ffc487f8f47e4854117e879aef89b2b9f728fb4922a
}

# FP16 re-exports from the PyTorch checkpoints (tools/onnx-fp16-export). Not what the GPU path
# loads: they lose detections there (see LayoutModelRegistry.HeronFp16).
download_heron_fp16() {
    fetch "Docling Heron FP16 (~86 MB)" docling-layout-heron-fp16.onnx \
        "${HERON_FP16_ONNX_URL:-$HF/stefanj0/docling-layout-heron-fp16-onnx/resolve/main/docling-layout-heron-fp16.onnx}" \
        2289730c3b83d1b6ba19b1b59d035da3c3867f6bafcdc19cb982bcd940445ed8
}

download_ppdoc_fp16() {
    fetch "PP-DocLayoutV3 FP16 (~68 MB)" PP-DocLayoutV3-fp16.onnx \
        "${PPDOC_FP16_ONNX_URL:-$HF/stefanj0/PP-DocLayoutV3-FP16-ONNX/resolve/main/PP-DocLayoutV3-fp16.onnx}" \
        8bb693ed3b5dcc1cf926b15d89dfe6abf62bc11cdd0afd33c8ffe039db6f8209
}

# PP-DocLayoutV3 (25-class, model-supplied reading order), from our own mirror.
download_ppdoc() {
    fetch "PP-DocLayoutV3 FP32 (~125 MB)" PP-DocLayoutV3.onnx \
        "${PPDOC_ONNX_URL:-$HF/stefanj0/PP-DocLayoutV3-ONNX/resolve/main/PP-DocLayoutV3.onnx}" \
        d24809294b2f9f1a9a2767043a64df2714b66e5be056887be2233d1117d784f6
}

# PP-DocLayout-S (PicoDet/GFL, 23-class): lightweight, intended for mobile. Our paddle2onnx export
# of the upstream checkpoint, which PaddlePaddle ship only in Paddle's own format.
download_pps() {
    fetch "PP-DocLayout-S (~4.7 MB)" pp_doclayout_s.onnx \
        "${PP_S_ONNX_URL:-$HF/stefanj0/PP-DocLayout-S-ONNX/resolve/main/pp_doclayout_s.onnx}" \
        33688dbee1c23e34b81777e97cb428eb40f24b242c02b5f623484959e830aec8
}

# PP-DocLayoutV4 (25-class, quad boxes, model-supplied reading order, page geometry), static INT8
# Convs; see tools/v4-probe. Hub file -v2, saved under the first INT8's local name: that one
# (6aba7c07…) also quantized the geometry head and lost roll/shear below a quarter turn.
download_v4_int8() {
    fetch "PP-DocLayoutV4 INT8 (~64 MB)" PP-DocLayoutV4-int8.onnx \
        "${V4_INT8_ONNX_URL:-$HF/stefanj0/PP-DocLayoutV4-int8-onnx/resolve/main/PP-DocLayoutV4-int8-v2.onnx}" \
        1fb0d383267d168e4ce2d7970ad56264517d5538d149d24440f27cdbe01bd186 \
        6aba7c07184817d66abe2677ee0f59b67751a8da5ff9b41acc075f19719f9b07
}

# PP-DocLayoutV4 FP32: the GPU model, and the reference the INT8 was validated against.
download_v4() {
    fetch "PP-DocLayoutV4 FP32 (~136 MB)" PP-DocLayoutV4.onnx \
        "${V4_ONNX_URL:-$HF/stefanj0/PP-DocLayoutV4-ONNX/resolve/main/PP-DocLayoutV4.onnx}" \
        16474a93e29625c039920b2b07dee8ec5c1690fbde42b491582a45c664e2705b
}

# Heron INT8 finds no formulas, captions, algorithms or titles on x86-64 without VNNI (#243), so
# the default there is FP32, as LayoutModelRegistry.Default is. Only Linux says which it is; other
# systems get INT8, which Core still loads, with a warning, when it is the only file.
download_default() {
    if [ -r /proc/cpuinfo ] && [ "$(uname -m)" = x86_64 ] \
        && ! grep -qE 'avx512_vnni|avx_vnni' /proc/cpuinfo; then
        echo "This CPU has no VNNI instructions: using Docling Heron FP32."
        download_heron
    else
        download_heron_int8
    fi
}

case "${1:-default}" in
    default)                      download_default ;;
    heron-int8|heronint8|int8)    download_heron_int8 ;;
    ppdoc|pp|ppdoclayoutv3)       download_ppdoc ;;
    ppdoc-fp16|ppdoclayoutv3-fp16) download_ppdoc_fp16 ;;
    pps|pp-s|ppdocs|ppdoclayouts) download_pps ;;
    heron|docling)                download_heron ;;
    heron-fp16|heronfp16)         download_heron_fp16 ;;
    v4-int8|ppdoclayoutv4-int8)   download_v4_int8 ;;
    v4|ppdoclayoutv4)             download_v4 ;;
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
        echo "Unknown model: $1" >&2
        echo "Usage: $0 [heron-int8|heron|heron-fp16|ppdoc|ppdoc-fp16|pps|v4-int8|v4|all]" >&2
        exit 1
        ;;
esac
