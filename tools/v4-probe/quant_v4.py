"""Conv-only (per-channel) static INT8 for the V4 export — the recipe that worked for Heron.

Every Conv is quantized (backbone, encoder input projections, encoder, decoder input
projections) EXCEPT the page-geometry head's four Convs (DEFORM_HEAD below). Quantizing
those — as the first published INT8 did — kills warp_params' fine geometry: calibration
only sees upright pages, and roll/shear come back ~0 for pages tilted 2-8 deg (quarter
turns survive). Excluding them leaves every other output bit-identical and costs ~1.7 MB.
Pass --with-deform to reproduce the first published file.

Calibrate on pages from seed=7, evaluate on the held-out seed=1 set used by v3v4.py.
Validity first: finite outputs, detection agreement + reading-order agreement vs FP32, then speed.
"""
import sys, os, time, collections
import numpy as np, onnx, onnxruntime as ort
from PIL import Image
from onnxruntime.quantization import quantize_static, CalibrationDataReader, QuantFormat, QuantType, CalibrationMethod
from onnxruntime.quantization.shape_inference import quant_pre_process
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render, v4_dets, match, kendall_dist

args = [a for a in sys.argv[1:] if not a.startswith("--")]
with_deform = "--with-deform" in sys.argv
fp32, src, pdf_dir, out_dir = args[:4]
ops = args[4].split(",") if len(args) > 4 else ["Conv"]
tag = "_".join(o.lower() for o in ops) + ("" if with_deform else "_nodeform")
DEFORM_HEAD = [f"/m/model/deform_head/body.{i}/Conv" for i in (0, 2, 4, 6)]
pre, int8 = f"{out_dir}/v4_pre.onnx", f"{out_dir}/v4_int8_{tag}.onnx"
names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]

def feed(path, idx):
    img, _ = render(path, idx, 800)
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    return img, x

eval_pages = sample_pages(pdf_dir, 40, seed=1)
calib_pages = [p for p in sample_pages(pdf_dir, 60, seed=7) if p not in eval_pages][:24]

class Reader(CalibrationDataReader):
    def __init__(self):
        self.it = iter(calib_pages)
    def get_next(self):
        p = next(self.it, None)
        return None if p is None else {"pixel_values": feed(*p)[1]}

if not os.path.exists(pre):
    try:
        quant_pre_process(fp32, pre, skip_symbolic_shape=False)
    except Exception as e:
        print("symbolic shape inference failed, falling back:", repr(e)[:200])
        quant_pre_process(fp32, pre, skip_symbolic_shape=True)
t = time.time()
quantize_static(pre, int8, Reader(), quant_format=QuantFormat.QDQ, per_channel=True,
                activation_type=QuantType.QUInt8, weight_type=QuantType.QInt8,
                calibrate_method=CalibrationMethod.MinMax, op_types_to_quantize=ops,
                nodes_to_exclude=[] if with_deform else DEFORM_HEAD)
print(f"quantized {ops} in {time.time()-t:.0f}s -> {os.path.getsize(int8)/1e6:.0f} MB (FP32 {os.path.getsize(fp32)/1e6:.0f} MB)")
qc = collections.Counter(n.op_type for n in onnx.load(int8).graph.node)
print(f"  QuantizeLinear={qc['QuantizeLinear']} DequantizeLinear={qc['DequantizeLinear']} Conv={qc['Conv']} MatMul={qc['MatMul']}")

proc = AutoImageProcessor.from_pretrained(src)
sf, sq = session(fp32), session(int8)
for s in (sf, sq):
    s.run(names, {"pixel_values": np.zeros((1, 3, 800, 800), np.float32)})
agg = collections.Counter(); taus = []; tf, tq = [], []; low = 0; nonfinite = 0; warp_d = []
for i, (path, idx) in enumerate(eval_pages):
    img, x = feed(path, idx)
    runs = {}
    for which in ([0, 1] if i % 2 == 0 else [1, 0]):
        s = sf if which == 0 else sq
        t0 = time.perf_counter(); runs[which] = s.run(names, {"pixel_values": x}); dt = time.perf_counter() - t0
        (tf if which == 0 else tq).append(dt)
    nonfinite += sum(int(~np.isfinite(o).all()) for o in runs[1])
    df, wf = v4_dets(proc, runs[0], names, img.width, img.height, 1, 1)
    dq, wq = v4_dets(proc, runs[1], names, img.width, img.height, 1, 1)
    warp_d.append(np.abs(np.array(wf) - np.array(wq)))
    m = match(df, dq, True)
    agg["fp"] += len(df); agg["q"] += len(dq); agg["m"] += len(m)
    if df and len(m) / len(df) < 0.9: low += 1
    taus.append(kendall_dist(m, df, dq))
print(f"EVAL {len(eval_pages)} held-out pages: FP32={agg['fp']} INT8={agg['q']} matched(class,IoU>=.5)={agg['m']}")
print(f"  recall={agg['m']/agg['fp']:.3f} precision={agg['m']/max(agg['q'],1):.3f}  pages<90% recall: {low}  non-finite outputs: {nonfinite}")
print(f"  reading order Kendall dist vs FP32: mean {np.mean(taus):.4f}, identical pages {sum(t == 0 for t in taus)}/{len(taus)}")
print(f"  warp |diff| max per param: {np.max(warp_d, axis=0).round(3).tolist()}")
print(f"  speed median ms (4 threads, interleaved): FP32 {np.median(tf)*1000:.0f}  INT8 {np.median(tq)*1000:.0f}  "
      f"paired speedup {np.median(np.array(tf)/np.array(tq)):.2f}x")
