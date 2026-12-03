"""Compare the Paddle-native PP-DocLayoutV4 (dumps from paddle_dump.py) with our ONNX
export of the transformers port, on identical input tensors.

Reports: max |diff| of the relative/successor order logits and the warp params (rows
aligned by query index), and the detections above threshold — Paddle's own
post-processed rows (fetch_name_0: class, score, 4 corners in raster pixels) against
transformers' post_process_object_detection on the ONNX outputs (same class, IoU >= .5,
score and corner deltas), plus the reading order each yields through upstream's decoder.

Usage: python -I paddle_compare.py <dump_dir> <PP-DocLayoutV4.onnx> <hf_model_dir> [threshold=0.4]
"""
import sys, glob, types
import numpy as np, torch
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from v3v4 import session, iou

dump, onnx_path, src = sys.argv[1:4]
thr = float(sys.argv[4]) if len(sys.argv) > 4 else 0.4
proc = AutoImageProcessor.from_pretrained(src)
s = session(onnx_path)
NAMES = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
agg = dict(pages=0, pd=0, hf=0, m=0, same_order=0, rel=0.0, succ=0.0, warp=0.0, dscore=0.0, dcorner=0.0)
bad = []
for f in sorted(glob.glob(f"{dump}/*.npz")):
    z = np.load(f)
    w, h = int(z["w"]), int(z["h"])
    outs = s.run(NAMES, {"pixel_values": z["x"]})
    o = dict(zip(NAMES, outs))
    q = z["fetch_name_2"][0]          # query of each Paddle detection row (repeats if a query scores 2 classes)
    # Both sides' order matrices are indexed by query.
    rel_hf, succ_hf = o["relative_order_logits"][0], o["successor_order_logits"][0]
    rel_pd, succ_pd = z["fetch_name_3"][0], z["fetch_name_4"][0]
    off = ~np.eye(rel_pd.shape[0], dtype=bool)
    agg["rel"] = max(agg["rel"], float(np.abs(rel_hf - rel_pd)[off].max()))
    agg["succ"] = max(agg["succ"], float(np.abs(succ_hf - succ_pd)[off].max()))
    agg["warp"] = max(agg["warp"], float(np.abs(o["warp_params"][0] - z["fetch_name_5"][0]).max()))

    det = z["fetch_name_0"]
    keep = det[:, 1] >= thr
    pd = [dict(cls=int(r[0]), score=float(r[1]), quad=r[2:10].reshape(4, 2), qi=int(qq))
          for r, qq, k in zip(det, q, keep) if k]
    ns = types.SimpleNamespace(**{k: torch.from_numpy(v) for k, v in o.items()})
    post = proc.post_process_object_detection(ns, threshold=thr, target_sizes=[(h, w)])[0]
    hf = [dict(cls=l, score=sc, quad=np.array(pp), order=od) for sc, l, pp, od in
          zip(post["scores"].tolist(), post["labels"].tolist(), post["polygon_points"].tolist(), post["order_seq"].tolist())]
    for d in pd + hf:
        d["box"] = [*d["quad"].min(0), *d["quad"].max(0)]
    used, pairs = set(), []
    for i, a in enumerate(pd):
        best, bj = 0.5, -1
        for j, b in enumerate(hf):
            if j in used or a["cls"] != b["cls"]: continue
            v = iou(a["box"], b["box"])
            if v >= best: best, bj = v, j
        if bj >= 0:
            used.add(bj); pairs.append((i, bj))
            agg["dscore"] = max(agg["dscore"], abs(a["score"] - hf[bj]["score"]))
            agg["dcorner"] = max(agg["dcorner"], float(np.abs(a["quad"] - hf[bj]["quad"]).max()))
    # Paddle-side order: upstream's decoder on Paddle's own matrices over the kept queries,
    # ascending query index (as the port orders them)
    kq = sorted({d["qi"] for d in pd})
    ranks = np.asarray(proc._decode_reading_order(rel_pd[np.ix_(kq, kq)], succ_pd[np.ix_(kq, kq)])) if len(kq) > 1 else np.zeros(len(kq))
    rank_of_q = dict(zip(kq, ranks.tolist()))
    a = [rank_of_q[pd[i]["qi"]] for i, _ in pairs]; b = [hf[j]["order"] for _, j in pairs]
    same = np.argsort(a, kind="stable").tolist() == np.argsort(b, kind="stable").tolist()
    agg["pages"] += 1; agg["pd"] += len(pd); agg["hf"] += len(hf); agg["m"] += len(pairs); agg["same_order"] += bool(same)
    if len(pairs) != len(pd) or len(pairs) != len(hf) or not same:
        bad.append(f"{z['src']}: paddle={len(pd)} port={len(hf)} matched={len(pairs)} same_order={bool(same)}")

print(f"pages={agg['pages']} threshold={thr}")
print(f"max |diff| (rows aligned by query): relative logits {agg['rel']:.4g}, successor logits {agg['succ']:.4g}, warp {agg['warp']:.4g}")
print(f"detections: Paddle={agg['pd']} port={agg['hf']} matched={agg['m']}  max |score diff| {agg['dscore']:.3g}, max |corner diff| {agg['dcorner']:.3g} px")
print(f"reading order identical on matched blocks: {agg['same_order']}/{agg['pages']}")
for b in bad: print("  differs:", b)
