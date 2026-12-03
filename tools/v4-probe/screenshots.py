"""Does a layout model keep an embedded raster image (screenshot, raster diagram) whole?

For pages with an embedded raster image covering 4-85 % of the page, run V3, V4 and Heron as
the C# analyzers feed them (800-px raster; V3 letterboxed, V4 stretched, Heron 640x640 uint8)
with the production threshold (0.4) + NMS + nested suppression. For every image rectangle R:

  whole   - a figure-class block matches R (IoU >= 0.6)
  inside  - navigable blocks (rail stops) lying >= 70 % inside R; other figure blocks inside R
            (a multi-panel figure split into panels) cost the reader nothing and are not counted
  chars   - for V4's inside-blocks, how many text-layer characters lie under them (the PDF
            signal: text drawn as pixels has none)
  v4best  - V4's best figure-class score for a box matching R over ALL 300 queries, before
            the threshold (is the whole-image box there but under 0.4?)

Usage: python -I screenshots.py <V3.onnx> <V4.onnx> <heron.onnx> <hf_v4_dir> <out_dir> <per_book> <pdf>...
Overlays (V3 | V4 | Heron, R in blue) go to <out_dir> for every image some model splits.
"""
import sys, json, random, types
import numpy as np, torch, fitz
from PIL import Image, ImageDraw
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from v3v4 import session, render, letterbox, v3_dets, iou, nms, suppress_nested, V3_CLASSES, CONF

NAMES = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
HERON_CLASSES = ["caption", "footnote", "formula", "list_item", "page_footer", "page_header", "picture",
                 "section_header", "table", "text", "title", "document_index", "code", "checkbox_selected",
                 "checkbox_unselected", "form", "key_value_region"]
FIG_V = {"image", "chart", "header_image", "footer_image"}
FIG_H = {"picture"}
# Classes whose role is in DefaultRoleSets.Navigable — the blocks rail mode stops on.
NAV_V = {"abstract", "algorithm", "content", "display_formula", "doc_title", "figure_title", "footnote",
         "paragraph_title", "table", "text", "vertical_text", "vision_footnote"}
NAV_H = {"caption", "footnote", "formula", "list_item", "section_header", "table", "text", "title",
         "document_index", "code"}
OVERLAY_CHARS = 20  # more text-layer chars than this inside R: real text over a picture, not a screenshot


def candidates(path, per_book, rng):
    """(page index, [image rects in points]) for pages holding a mid-sized raster image."""
    d = fitz.open(path)
    pages = []
    for i in range(3 if len(d) > 20 else 0, len(d)):  # skip a book's covers
        pg = d[i]
        area = pg.rect.width * pg.rect.height
        rects = []
        for info in pg.get_image_info():
            x0, y0, x1, y1 = info["bbox"]
            w, h = x1 - x0, y1 - y0
            if w >= 60 and h >= 60 and 0.04 <= w * h / area <= 0.85:
                rects.append([x0, y0, x1, y1])
        if rects:
            pages.append((i, rects))
    rng.shuffle(pages)
    return sorted(pages[:per_book])


def run_v3(s, img):
    o = s.run(None, {"im_shape": np.array([[800, 800]], np.float32), "image": letterbox(img),
                     "scale_factor": np.array([[1, 1]], np.float32)})
    return [dict(d, name=V3_CLASSES[d["cls"]]) for d in v3_dets(o, 1, 1)]


def run_v4(s, proc, img):
    """Production blocks, plus the raw (pre-threshold, pre-NMS) detections at 0.05."""
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    outs = s.run(NAMES, {"pixel_values": x})
    ns = types.SimpleNamespace(**{k: torch.from_numpy(v) for k, v in zip(NAMES, outs)})
    res = {}
    for thr in (CONF, 0.05):
        post = proc.post_process_object_detection(ns, threshold=thr, target_sizes=[(img.height, img.width)])[0]
        res[thr] = [dict(cls=l, name=V3_CLASSES[l], score=sc, box=b)
                    for sc, l, b in zip(post["scores"].tolist(), post["labels"].tolist(), post["boxes"].tolist())]
    return suppress_nested(nms(res[CONF])), res[0.05]


def run_heron(s, img):
    x = np.asarray(img.resize((640, 640), Image.BILINEAR), np.uint8).transpose(2, 0, 1)[None]
    labels, boxes, scores = s.run(["labels", "boxes", "scores"],
                                  {"images": x, "orig_target_sizes": np.array([[img.width, img.height]], np.int64)})
    dets = [dict(cls=int(l), name=HERON_CLASSES[int(l)], score=float(sc), box=[float(v) for v in b])
            for l, b, sc in zip(labels[0], boxes[0], scores[0]) if sc >= CONF]
    return suppress_nested(nms(dets))


def frac_inside(b, r):
    ix = max(0, min(b[2], r[2]) - max(b[0], r[0])); iy = max(0, min(b[3], r[3]) - max(b[1], r[1]))
    a = max(1e-6, (b[2] - b[0]) * (b[3] - b[1]))
    return ix * iy / a


def judge(dets, r, figs, nav):
    whole = any(d["name"] in figs and iou(d["box"], r) >= 0.6 for d in dets)
    inside = [d for d in dets if d["name"] in nav and frac_inside(d["box"], r) >= 0.7]
    return whole, inside


def chars_under(chars, b):
    return sum(1 for cx, cy in chars if b[0] <= cx <= b[2] and b[1] <= cy <= b[3])


def draw(img, dets, r, title):
    im = img.copy(); dr = ImageDraw.Draw(im)
    dr.rectangle(r, outline=(0, 90, 255), width=3)
    for d in dets:
        dr.rectangle(d["box"], outline=(220, 0, 0), width=2)
        dr.text((d["box"][0] + 2, d["box"][1] + 1), d["name"][:12], fill=(220, 0, 0))
    dr.text((4, 4), title, fill=(0, 0, 0))
    return im


if __name__ == "__main__":
    v3p, v4p, hp, src, out, per_book = sys.argv[1:7]
    pdfs = sys.argv[7:]
    proc = AutoImageProcessor.from_pretrained(src)
    s3, s4, sh = session(v3p), session(v4p), session(hp)
    rng = random.Random(11)
    rows = []
    for path in pdfs:
        book = path.rsplit("/", 1)[1][:28]
        doc = fitz.open(path)
        for idx, rects_pt in candidates(path, int(per_book), rng):
            img, (pw, ph) = render(path, idx, 800)
            z = img.width / pw
            chars = [((c["bbox"][0] + c["bbox"][2]) / 2 * z, (c["bbox"][1] + c["bbox"][3]) / 2 * z)
                     for blk in doc[idx].get_text("rawdict")["blocks"] for ln in blk.get("lines", [])
                     for sp in ln["spans"] for c in sp["chars"] if c["c"].strip()]
            d3 = run_v3(s3, img)
            d4, raw4 = run_v4(s4, proc, img)
            dh = run_heron(sh, img)
            for k, rp in enumerate(rects_pt):
                r = [v * z for v in rp]
                w3, in3 = judge(d3, r, FIG_V, NAV_V)
                w4, in4 = judge(d4, r, FIG_V, NAV_V)
                wh, inh = judge(dh, r, FIG_H, NAV_H)
                best = max((d["score"] for d in raw4 if d["name"] in FIG_V and iou(d["box"], r) >= 0.6), default=0.0)
                row = dict(book=book, page=idx + 1, img=k, area=round((rp[2] - rp[0]) * (rp[3] - rp[1]) / (pw * ph), 3),
                           chars_in_img=chars_under(chars, r),
                           v3=dict(whole=w3, inside=len(in3)), v4=dict(whole=w4, inside=len(in4)),
                           heron=dict(whole=wh, inside=len(inh)), v4best=round(best, 3),
                           v4_inside=[dict(name=d["name"], score=round(d["score"], 2), chars=chars_under(chars, d["box"]))
                                      for d in in4])
                rows.append(row)
                if in3 or in4 or inh:
                    ims = [draw(img, d, r, t) for d, t in ((d3, "V3"), (d4, "V4"), (dh, "Heron"))]
                    c = Image.new("RGB", (sum(i.width for i in ims) + 20, img.height), "white")
                    x = 0
                    for i in ims:
                        c.paste(i, (x, 0)); x += i.width + 10
                    c.save(f"{out}/{book.replace(' ', '_')}_p{idx + 1}_{k}.png")
        print(f"{book}: done", file=sys.stderr)
    json.dump(rows, open(f"{out}/screenshots.json", "w"), indent=1)

    over = [r for r in rows if r["chars_in_img"] > OVERLAY_CHARS]
    rows = [r for r in rows if r["chars_in_img"] <= OVERLAY_CHARS]
    n = len(rows)
    print(f"images={n} (pixels only) on {len({(r['book'], r['page']) for r in rows})} pages; "
          f"{len(over)} more with real text over them, excluded")
    for m in ("v3", "v4", "heron"):
        print(f"{m:>6}: kept whole {sum(r[m]['whole'] for r in rows)}/{n}; with >=1 rail stop inside "
              f"{sum(r[m]['inside'] >= 1 for r in rows)}/{n}; >=2 {sum(r[m]['inside'] >= 2 for r in rows)}/{n}; "
              f"rail stops inside, total {sum(r[m]['inside'] for r in rows)}")
    v4s = [r for r in rows if r["v4"]["inside"] >= 1]
    if v4s:
        b = np.array([r["v4best"] for r in v4s])
        print(f"V4-split images: best whole-image figure score over all queries — median {np.median(b):.3f}, "
              f">=0.3: {np.sum(b >= 0.3)}, >=0.2: {np.sum(b >= 0.2)}, >=0.1: {np.sum(b >= 0.1)}, of {len(b)}")
        ins = [d for r in v4s for d in r["v4_inside"]]
        print(f"V4 blocks inside split images: {len(ins)}; with no text-layer chars: {sum(d['chars'] == 0 for d in ins)}; "
              f"images whose inside-blocks have no chars at all: {sum(all(d['chars'] == 0 for d in r['v4_inside']) for r in v4s)}/{len(v4s)}")
