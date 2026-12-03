"""Where does backbone-INT8 V4 lose blocks against FP32? (the quant_v4.py held-out pages)

For each page: FP32 and INT8 detections (C#-equivalent input: 800-px raster, bilinear
stretch). Every FP32 block INT8 misses (same class, IoU >= .5) is listed with its FP32
score, and with INT8's best score for an overlapping box of any class — so a miss can be
read as threshold jitter (FP32 near 0.4, INT8 just under), a class flip, or a real loss.

Usage: python -I int8_tail.py <V4.onnx> <V4-int8.onnx> <hf_model_dir> <pdf_dir> [overlay_dir]
"""
import sys
import numpy as np
from PIL import Image
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render, v4_dets, match, iou, draw, V3_CLASSES
import v3v4

NAMES = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
fp_p, q_p, src, pdf_dir = sys.argv[1:5]
ov = sys.argv[5] if len(sys.argv) > 5 else None
proc = AutoImageProcessor.from_pretrained(src)
sf, sq = session(fp_p), session(q_p)


def dets(s, img, conf):
    v3v4.CONF = conf
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    d, _ = v4_dets(proc, s.run(NAMES, {"pixel_values": x}), NAMES, img.width, img.height, 1, 1)
    return d


pages = sample_pages(pdf_dir, 40, seed=1)
rows, all_missed = [], []
tot = dict(fp=0, q=0, m=0, fp5=0, q5=0, m5=0)
for pi, (path, idx) in enumerate(pages):
    img, _ = render(path, idx, 800)
    f, q = dets(sf, img, 0.4), dets(sq, img, 0.4)
    pairs = match(f, q, True)
    f5, q5 = [d for d in f if d["score"] >= 0.5], [d for d in q if d["score"] >= 0.5]
    tot["fp"] += len(f); tot["q"] += len(q); tot["m"] += len(pairs)
    tot["fp5"] += len(f5); tot["q5"] += len(q5); tot["m5"] += len(match(f5, q5, True))
    hit = {i for i, _, _ in pairs}
    q_low = dets(sq, img, 0.05)
    missed = []
    for i, d in enumerate(f):
        if i in hit:
            continue
        best = max(((e["score"], V3_CLASSES[e["cls"]]) for e in q_low if iou(d["box"], e["box"]) >= 0.5),
                   default=(0.0, "-"))
        missed.append((V3_CLASSES[d["cls"]], round(d["score"], 3), round(best[0], 3), best[1]))
    all_missed += missed
    rec = len(pairs) / max(len(f), 1)
    rows.append((rec, f"{path.rsplit('/', 1)[1][:45]} p{idx + 1}", len(f), len(q), missed))
    if ov and rec < 0.9:
        a, b = draw(img, f, "FP32"), draw(img, q, "INT8")
        c = Image.new("RGB", (a.width * 2 + 10, a.height), "white"); c.paste(a, (0, 0)); c.paste(b, (a.width + 10, 0))
        c.save(f"{ov}/int8_tail_{pi:02d}.png")

print(f"threshold 0.4: FP32={tot['fp']} INT8={tot['q']} matched={tot['m']} "
      f"recall={tot['m'] / tot['fp']:.3f} precision={tot['m'] / tot['q']:.3f}")
print(f"threshold 0.5: FP32={tot['fp5']} INT8={tot['q5']} matched={tot['m5']} "
      f"recall={tot['m5'] / tot['fp5']:.3f} precision={tot['m5'] / tot['q5']:.3f}")
for rec, name, nf, nq, missed in sorted(rows)[:6]:
    print(f"{rec:.3f}  {name}  FP32={nf} INT8={nq}")
    for m in missed:
        print(f"     missed {m[0]:<16} fp32 score {m[1]:.3f}   int8 best overlapping: {m[2]:.3f} ({m[3]})")
fs = np.array([m[1] for m in all_missed])
print(f"all {len(all_missed)} misses: FP32 score median {np.median(fs):.3f}, <0.5: {np.sum(fs < 0.5)}, "
      f">=0.7: {np.sum(fs >= 0.7)}; INT8 has a same-place box >=0.3 for {sum(m[2] >= 0.3 for m in all_missed)}, "
      f"of which another class {sum(m[2] >= 0.4 and m[3] != m[0] for m in all_missed)}")
