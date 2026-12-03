"""Compare the C# PPDocLayoutV4LayoutAnalyzer against the upstream pipeline on identical rasters.

Input: a LAYOUTPROBE_DUMP directory written by tools/layout-probe run with arch 'v4'
(<n>.rgb rasters + blocks.jsonl). For each page the reference is: PIL bilinear stretch of the
same raster -> ORT -> transformers' post_process_object_detection (threshold 0.4, i.e. its
reading-order decode) -> our NMS + nested suppression. Rasteriser differences are therefore
excluded; what remains is the C# preprocessing, block building and order decode.

Usage: python -I compare_csharp.py <dump_dir> <model.onnx> <hf_model_dir>
"""
import json, sys, types
import numpy as np, torch
from PIL import Image
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from v3v4 import session, nms, suppress_nested, iou, CONF

dump, onnx_path, src = sys.argv[1:4]
proc = AutoImageProcessor.from_pretrained(src)
s4 = session(onnx_path)
names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]

tot = dict(pages=0, cs=0, py=0, matched=0, order_same=0, exact_pages=0)
min_iou, max_conf_d = 1.0, 0.0
bad = []
for line in open(f"{dump}/blocks.jsonl"):
    r = json.loads(line)
    pxW, pxH = r["pxW"], r["pxH"]
    rgb = np.fromfile(f"{dump}/{r['rgb']}", np.uint8).reshape(pxH, pxW, 3)
    x = (np.asarray(Image.fromarray(rgb).resize((800, 800), Image.BILINEAR), np.float32)
         .transpose(2, 0, 1) / 255.0)[None]
    outs = s4.run(names, {"pixel_values": x})
    ns = types.SimpleNamespace(**{k: torch.from_numpy(v) for k, v in zip(names, outs)})
    post = proc.post_process_object_detection(ns, threshold=CONF, target_sizes=[(pxH, pxW)])[0]
    sx, sy = r["pw"] / pxW, r["ph"] / pxH
    ref = [dict(cls=l, score=s, order=o,
                box=[min(max(b[0], 0), pxW) * sx, min(max(b[1], 0), pxH) * sy,
                     min(max(b[2], 0), pxW) * sx, min(max(b[3], 0), pxH) * sy])
           for s, l, b, o in zip(post["scores"].tolist(), post["labels"].tolist(),
                                 post["boxes"].tolist(), post["order_seq"].tolist())]
    ref = [d for d in ref if (d["box"][2] - d["box"][0]) / sx >= 5 and (d["box"][3] - d["box"][1]) / sy >= 5]
    ref = suppress_nested(nms(ref))
    ref.sort(key=lambda d: d["order"])
    cs = [dict(cls=b["cls"], score=b["conf"], box=b["box"], order=b["order"]) for b in r["blocks"]]
    cs.sort(key=lambda d: d["order"])

    used, pairs = set(), []
    for i, a in enumerate(cs):
        best, bj = 0.5, -1
        for j, b in enumerate(ref):
            if j in used or a["cls"] != b["cls"]: continue
            v = iou(a["box"], b["box"])
            if v >= best: best, bj = v, j
        if bj >= 0:
            used.add(bj); pairs.append((i, bj))
            min_iou = min(min_iou, best); max_conf_d = max(max_conf_d, abs(a["score"] - ref[bj]["score"]))
    same_order = [j for _, j in pairs] == sorted(j for _, j in pairs)
    exact = same_order and len(pairs) == len(cs) == len(ref)
    tot["pages"] += 1; tot["cs"] += len(cs); tot["py"] += len(ref); tot["matched"] += len(pairs)
    tot["order_same"] += same_order; tot["exact_pages"] += exact
    if not exact:
        bad.append(f"{r['pdf']} p{r['page']}: C#={len(cs)} ref={len(ref)} matched={len(pairs)} order_same={same_order}")

print(f"pages={tot['pages']}  blocks C#={tot['cs']} reference={tot['py']} matched={tot['matched']}")
print(f"pages with identical block set and order: {tot['exact_pages']}/{tot['pages']}  "
      f"(order identical on matched blocks: {tot['order_same']}/{tot['pages']})")
print(f"matched: min IoU {min_iou:.5f}, max |conf diff| {max_conf_d:.2e}")
for b in bad:
    print("  differs:", b)
