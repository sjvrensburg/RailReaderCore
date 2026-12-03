"""V3 vs V4 on the corpus: paired-interleaved CPU timing, detection agreement,
reading-order agreement, letterbox-vs-stretch input sensitivity for V4, overlays.

V3 runs exactly as LayoutAnalyzer.cs does (800 longest edge, letterbox at origin,
im_shape/image/scale_factor). V4 runs two ways:
  stretch  : HF preprocessing (bicubic 800x800, aspect not preserved)  -- upstream contract
  letterbox: same canvas V3 gets                                       -- our current pipeline
Post-processing mirrors ours: conf>=0.4, per-query max class, NMS 0.5.
"""
import sys, time, json, types
import numpy as np, torch, fitz, onnxruntime as ort
from PIL import Image, ImageDraw
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages

CONF, NMS = 0.4, 0.5
V3_CLASSES = ["abstract", "algorithm", "aside_text", "chart", "content", "display_formula", "doc_title",
              "figure_title", "footer", "footer_image", "footnote", "formula_number", "header", "header_image",
              "image", "inline_formula", "number", "paragraph_title", "reference", "reference_content", "seal",
              "table", "text", "vertical_text", "vision_footnote"]

def session(p):
    so = ort.SessionOptions()
    so.intra_op_num_threads = 4; so.inter_op_num_threads = 1
    so.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    so.enable_cpu_mem_arena = False
    so.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    so.log_severity_level = 3
    return ort.InferenceSession(p, so, providers=["CPUExecutionProvider"])

def render(path, idx, longest):
    d = fitz.open(path); pg = d[idx]
    z = longest / max(pg.rect.width, pg.rect.height)
    pix = pg.get_pixmap(matrix=fitz.Matrix(z, z), alpha=False)
    return Image.frombytes("RGB", (pix.width, pix.height), pix.samples), (pg.rect.width, pg.rect.height)

def letterbox(img, t=800):
    a = np.zeros((3, t, t), np.float32)
    arr = np.asarray(img, np.float32).transpose(2, 0, 1) / 255.0
    a[:, :arr.shape[1], :arr.shape[2]] = arr
    return a[None]

def iou(a, b):
    x1, y1 = max(a[0], b[0]), max(a[1], b[1]); x2, y2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0, x2 - x1) * max(0, y2 - y1)
    u = (a[2]-a[0])*(a[3]-a[1]) + (b[2]-b[0])*(b[3]-b[1]) - inter
    return inter / u if u > 0 else 0

def nms(dets):
    dets = sorted(dets, key=lambda d: -d["score"]); keep = []
    for d in dets:
        if all(iou(d["box"], k["box"]) <= NMS for k in keep):
            keep.append(d)
    return keep

def suppress_nested(dets, margin=2.0):
    keep = [True] * len(dets)
    for i, o in enumerate(dets):
        if not keep[i]: continue
        for j, n in enumerate(dets):
            if i == j or not keep[j]: continue
            ob, ib = o["box"], n["box"]
            if (ib[0] >= ob[0]-margin and ib[1] >= ob[1]-margin and ib[2] <= ob[2]+margin and ib[3] <= ob[3]+margin
                    and (ib[2]-ib[0])*(ib[3]-ib[1]) < (ob[2]-ob[0])*(ob[3]-ob[1])):
                keep[j] = False
    return [d for d, k in zip(dets, keep) if k]

def v3_dets(out, sx, sy):
    det = next(o for o in out if o.ndim == 2 and o.shape[1] >= 6)
    res = []
    for r in det:
        if r[1] < CONF: continue
        res.append(dict(cls=int(r[0]), score=float(r[1]), box=[r[2]*sx, r[3]*sy, r[4]*sx, r[5]*sy], order=int(r[6])))
    res = suppress_nested(nms(res))
    res.sort(key=lambda d: d["order"])
    return res

def v4_dets(proc, outs, names, w, h, sx, sy):
    """w,h: the size the model's [0,1] coords span (canvas for letterbox, image for stretch)."""
    ns = types.SimpleNamespace(**{k: torch.from_numpy(v) for k, v in zip(names, outs)})
    post = proc.post_process_object_detection(ns, threshold=CONF, target_sizes=[(h, w)])[0]
    res = []
    seen = set()
    for s, l, b, q, o in zip(post["scores"].tolist(), post["labels"].tolist(), post["boxes"].tolist(),
                             post["polygon_points"].tolist(), post["order_seq"].tolist()):
        res.append(dict(cls=l, score=s, box=[b[0]*sx, b[1]*sy, b[2]*sx, b[3]*sy],
                        quad=[[x*sx, y*sy] for x, y in q], order=o))
    res = suppress_nested(nms(res))
    res.sort(key=lambda d: d["order"])
    return res, post.get("warp_params")

def match(a, b, need_cls):
    used = set(); pairs = []
    for i, d in enumerate(a):
        best, bj = 0.5, -1
        for j, e in enumerate(b):
            if j in used or (need_cls and d["cls"] != e["cls"]): continue
            v = iou(d["box"], e["box"])
            if v >= best: best, bj = v, j
        if bj >= 0: used.add(bj); pairs.append((i, bj, best))
    return pairs

def kendall_dist(pairs, a, b):
    # fraction of discordant pairs among matched blocks (0 = same order)
    ra = [a[i]["order"] for i, _, _ in pairs]; rb = [b[j]["order"] for _, j, _ in pairs]
    n = len(ra); disc = tot = 0
    for i in range(n):
        for j in range(i + 1, n):
            tot += 1
            if (ra[i] - ra[j]) * (rb[i] - rb[j]) < 0: disc += 1
    return disc / tot if tot else 0.0

COL = [(230,25,75),(60,180,75),(0,130,200),(245,130,48),(145,30,180),(70,240,240),(240,50,230),(210,245,60)]
def draw(img, dets, title):
    im = img.copy(); dr = ImageDraw.Draw(im)
    for k, d in enumerate(dets):
        c = COL[d["cls"] % len(COL)]
        if "quad" in d:
            dr.polygon([tuple(p) for p in d["quad"]], outline=c, width=2)
        else:
            dr.rectangle(d["box"], outline=c, width=2)
        dr.text((d["box"][0] + 2, d["box"][1] + 1), f"{k+1}:{V3_CLASSES[d['cls']][:10]}", fill=c)
    dr.text((4, 4), title, fill=(0, 0, 0))
    return im

if __name__ == "__main__":
    v3_path, v4_path, src, pdf_dir, n_pages, overlay_dir = sys.argv[1:7]
    n_pages = int(n_pages)
    s3, s4 = session(v3_path), session(v4_path)
    proc = AutoImageProcessor.from_pretrained(src)
    names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
    pages = sample_pages(pdf_dir, n_pages, seed=1)
    t3, t4 = [], []
    agg = dict(v3=0, v4s=0, v4l=0, m34=0, m34_any=0, mLS=0, tau=[], warp=[])
    per_page = []
    # warm-up
    blank = np.zeros((1, 3, 800, 800), np.float32)
    s3.run(None, {"im_shape": np.array([[800, 800]], np.float32), "image": blank, "scale_factor": np.array([[1, 1]], np.float32)})
    s4.run(names, {"pixel_values": blank})
    for pi, (path, idx) in enumerate(pages):
        img800, (pw, ph) = render(path, idx, 800)
        imgbig, _ = render(path, idx, 1600)
        lb = letterbox(img800)
        st = proc(images=imgbig, return_tensors="np")["pixel_values"].astype(np.float32)
        # paired interleaving: alternate which model goes first
        order = [0, 1] if pi % 2 == 0 else [1, 0]
        for which in order:
            if which == 0:
                t = time.perf_counter()
                o3 = s3.run(None, {"im_shape": np.array([[800, 800]], np.float32), "image": lb,
                                   "scale_factor": np.array([[1, 1]], np.float32)})
                t3.append(time.perf_counter() - t)
            else:
                t = time.perf_counter()
                o4s = s4.run(names, {"pixel_values": st})
                t4.append(time.perf_counter() - t)
        o4l = s4.run(names, {"pixel_values": lb})
        bl = (np.asarray(img800.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
        o4b = s4.run(names, {"pixel_values": bl})
        # everything in page points
        sx3 = pw / img800.width; sy3 = ph / img800.height
        d3 = v3_dets(o3, sx3, sy3)
        d4s, warp = v4_dets(proc, o4s, names, imgbig.width, imgbig.height, pw / imgbig.width, ph / imgbig.height)
        d4l, _ = v4_dets(proc, o4l, names, 800, 800, sx3, sy3)
        d4b, _ = v4_dets(proc, o4b, names, img800.width, img800.height, sx3, sy3)
        mb = match(d4s, d4b, True); agg["v4b"] = agg.get("v4b", 0) + len(d4b); agg["mSB"] = agg.get("mSB", 0) + len(mb)
        m = match(d3, d4s, True); many = match(d3, d4s, False); mls = match(d4s, d4l, True)
        agg["v3"] += len(d3); agg["v4s"] += len(d4s); agg["v4l"] += len(d4l)
        agg["m34"] += len(m); agg["m34_any"] += len(many); agg["mLS"] += len(mls)
        tau = kendall_dist(many, d3, d4s); agg["tau"].append(tau)
        if warp is not None: agg["warp"].append([round(float(x), 2) for x in warp])
        name = f"{path.rsplit('/',1)[1][:40]}#p{idx+1}"
        per_page.append(dict(page=name, v3=len(d3), v4=len(d4s), v4l=len(d4l), lb_diff=len(d4s)+len(d4l)-2*len(mls), bl_diff=len(d4s)+len(d4b)-2*len(mb), matched=len(m), tau=round(tau, 3),
                             v3_only=[V3_CLASSES[d3[i]['cls']] for i in range(len(d3)) if i not in {p[0] for p in many}],
                             v4_only=[V3_CLASSES[d4s[j]['cls']] for j in range(len(d4s)) if j not in {p[1] for p in many}]))
        if overlay_dir != "-" and True:
            a = draw(img800, [dict(d, box=[v/sx3 if k % 2 == 0 else v/sy3 for k, v in enumerate(d["box"])]) for d in d3], "V3"); b = draw(img800, [dict(d, box=[v/sx3 if k % 2 == 0 else v/sy3 for k, v in enumerate(d["box"])],
                                                              quad=[[x/sx3, y/sy3] for x, y in d["quad"]]) for d in d4s], "V4")
            c = Image.new("RGB", (a.width * 2 + 10, a.height), "white"); c.paste(a, (0, 0)); c.paste(b, (a.width + 10, 0))
            c.save(f"{overlay_dir}/{pi:02d}.png")
    t3m, t4m = np.median(t3) * 1000, np.median(t4) * 1000
    json.dump(per_page, open(overlay_dir + "/per_page.json", "w"), indent=1)
    print(f"pages={len(pages)}")
    print(f"CPU median ms/page (4 threads, interleaved): V3={t3m:.0f}  V4={t4m:.0f}  ratio V4/V3={t4m/t3m:.2f}")
    print(f"paired ratio median: {np.median(np.array(t4)/np.array(t3)):.2f}")
    print(f"detections: V3={agg['v3']} V4(stretch)={agg['v4s']} V4(letterbox)={agg['v4l']}")
    print(f"V3<->V4 matched IoU>=.5 same class: {agg['m34']}  any class: {agg['m34_any']}"
          f"  -> class-agnostic recall of V3 by V4 {agg['m34_any']/agg['v3']:.3f}, precision {agg['m34_any']/agg['v4s']:.3f}")
    print(f"V4 stretch<->letterbox matched same class: {agg['mLS']}  "
          f"(recall {agg['mLS']/agg['v4s']:.3f}, precision {agg['mLS']/max(agg['v4l'],1):.3f})")
    print(f"V4 stretch(1600 bicubic)<->stretch(800 bilinear) matched same class: {agg['mSB']}  "
          f"(recall {agg['mSB']/agg['v4s']:.3f}, precision {agg['mSB']/max(agg['v4b'],1):.3f})")
    tau = np.array(agg["tau"])
    print(f"reading order Kendall distance V3 vs V4 on matched blocks: mean {tau.mean():.3f}, median {np.median(tau):.3f}, "
          f"pages identical {np.sum(tau == 0)}/{len(tau)}, pages >0.1: {np.sum(tau > 0.1)}")
    w = np.array(agg["warp"])
    if len(w):
        print(f"warp_params roll  range [{w[:,0].min()}, {w[:,0].max()}]  conf min {w[:,1].min()}  "
              f"shear range [{w[:,2].min()}, {w[:,2].max()}]  kx/ky max |{np.abs(w[:,3:]).max()}|")
