"""Robustness to scan/photo degradation, without ground truth: each model against itself.

For each sampled page, every model's detections on the clean 800-px raster are its own
reference. The raster is then degraded (rotation, keystone, scan noise/blur/JPEG, low
resolution, a combined "photo"), the reference boxes are pushed through the same geometric
transform, and we measure how much of its own clean result each model recovers
(same class, IoU >= 0.5), how many extra blocks appear, and whether the reading order of
the recovered blocks is unchanged (Kendall distance). V3 is fed as LayoutAnalyzer feeds it
(letterbox at origin); V4 as PPDocLayoutV4LayoutAnalyzer does (bilinear stretch to 800x800).

Usage: python -I degrade.py <V3.onnx> <V4.onnx>[,<V4-int8.onnx>] <hf_model_dir> <pdf_dir> <n_pages> [overlay_dir]
"""
import io, sys, math, json
import numpy as np
from PIL import Image, ImageFilter
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render, letterbox, v3_dets, v4_dets, match, kendall_dist, draw

NAMES = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]


def homography_apply(H, pts):
    p = np.c_[np.asarray(pts, float), np.ones(len(pts))] @ H.T
    return p[:, :2] / p[:, 2:3]


def warp(img, H, size):
    """Apply src->dst homography H, output `size`, white fill."""
    Hi = np.linalg.inv(H); Hi = Hi / Hi[2, 2]
    return img.transform(size, Image.PERSPECTIVE, tuple(Hi.flatten()[:8]), Image.BILINEAR, fillcolor="white")


def fit800(H, w, h):
    """Compose H with translate+scale so the warped page fits 800 px on its longest edge."""
    c = homography_apply(H, [(0, 0), (w, 0), (w, h), (0, h)])
    x0, y0 = c.min(0); x1, y1 = c.max(0)
    s = 800 / max(x1 - x0, y1 - y0)
    T = np.array([[s, 0, -x0 * s], [0, s, -y0 * s], [0, 0, 1]])
    return T @ H, (int(round((x1 - x0) * s)), int(round((y1 - y0) * s)))


def rot(deg, w, h):
    t = math.radians(deg); c, s = math.cos(t), math.sin(t)
    C = np.array([[1, 0, w / 2], [0, 1, h / 2], [0, 0, 1]]); Ci = np.linalg.inv(C)
    return C @ np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]]) @ Ci


def keystone(frac, w, h):
    """Top edge narrower by `frac` of the width (camera tilted back)."""
    import numpy.linalg as la
    src = [(0, 0), (w, 0), (w, h), (0, h)]
    d = frac * w / 2
    dst = [(d, 0), (w - d, 0), (w, h), (0, h)]
    A = []
    for (x, y), (u, v) in zip(src, dst):
        A.append([x, y, 1, 0, 0, 0, -u * x, -u * y]); A.append([0, 0, 0, x, y, 1, -v * x, -v * y])
    hvec = la.solve(np.array(A, float), np.array([c for p in dst for c in p], float))
    return np.append(hvec, 1).reshape(3, 3)


def jpeg(img, q):
    b = io.BytesIO(); img.save(b, "JPEG", quality=q); b.seek(0); return Image.open(b).convert("RGB")


def noise(img, sigma, rng):
    a = np.asarray(img, np.float32) + rng.normal(0, sigma, (img.height, img.width, 1))
    return Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))


def shade(img):
    """Uneven lighting: darker towards one corner, slight warm cast."""
    yy, xx = np.mgrid[0:img.height, 0:img.width]
    g = 1.0 - 0.35 * (xx / img.width * 0.6 + yy / img.height * 0.4)
    a = np.asarray(img, np.float32) * g[..., None] * np.array([1.0, 0.96, 0.88])
    return Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))


def degradations(img, rng):
    w, h = img.size
    I = np.eye(3)
    out = {}
    for name, H in [("rot+2", rot(2, w, h)), ("rot-5", rot(-5, w, h)), ("keystone8%", keystone(0.08, w, h))]:
        H2, size = fit800(H, w, h)
        out[name] = (warp(img, H2, size), H2)
    out["scan"] = (jpeg(noise(img.filter(ImageFilter.GaussianBlur(0.8)).convert("L").convert("RGB"), 14, rng), 35), I)
    small = img.resize((w // 2, h // 2), Image.BILINEAR)
    out["half-res"] = (small.resize((w, h), Image.BILINEAR), I)
    H = rot(-3, w, h) @ keystone(0.06, w, h)
    H2, size = fit800(H, w, h)
    out["photo"] = (jpeg(noise(shade(warp(img, H2, size)).filter(ImageFilter.GaussianBlur(0.6)), 8, rng), 50), H2)
    return out


def run_v3(s3, img):
    lb = letterbox(img)
    o = s3.run(None, {"im_shape": np.array([[800, 800]], np.float32), "image": lb,
                      "scale_factor": np.array([[1, 1]], np.float32)})
    return v3_dets(o, 1, 1)


def run_v4(s4, proc, img):
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    d, _ = v4_dets(proc, s4.run(NAMES, {"pixel_values": x}), NAMES, img.width, img.height, 1, 1)
    return d


def expected(dets, H):
    out = []
    for d in dets:
        x0, y0, x1, y1 = d["box"]
        c = homography_apply(H, [(x0, y0), (x1, y0), (x1, y1), (x0, y1)])
        out.append(dict(d, box=[*c.min(0), *c.max(0)]))
    return out


if __name__ == "__main__":
    v3p, v4ps, src, pdf_dir, n = sys.argv[1:6]
    ov = sys.argv[6] if len(sys.argv) > 6 else None
    proc = AutoImageProcessor.from_pretrained(src)
    models = {"V3": (lambda im, s=session(v3p): run_v3(s, im))}
    for k, p in enumerate(v4ps.split(",")):
        models["V4" if k == 0 else "V4-INT8"] = (lambda im, s=session(p): run_v4(s, proc, im))
    rng = np.random.default_rng(7)
    pages = sample_pages(pdf_dir, int(n), seed=5)
    stats = {}  # (model, degradation) -> [ref, recovered, extra, taus]
    for pi, (path, idx) in enumerate(pages):
        img, _ = render(path, idx, 800)
        clean = {m: f(img) for m, f in models.items()}
        for dname, (dimg, H) in degradations(img, rng).items():
            for m, f in models.items():
                got = f(dimg)
                exp = expected(clean[m], H)
                pairs = match(exp, got, True)
                st = stats.setdefault((m, dname), [0, 0, 0, []])
                st[0] += len(exp); st[1] += len(pairs); st[2] += len(got) - len(pairs)
                if len(pairs) >= 2:
                    st[3].append(kendall_dist(pairs, exp, got))
                if ov and pi < 6 and m != "V4-INT8":
                    draw(dimg, got, f"{m} {dname}").save(f"{ov}/{pi:02d}_{dname}_{m}.png")
        print(f"[{pi + 1}/{len(pages)}] {path.rsplit('/', 1)[1][:50]} p{idx + 1}", file=sys.stderr)

    print(f"pages={len(pages)}  (recall = own clean blocks recovered, same class IoU>=.5; "
          f"extra = unmatched new blocks / clean blocks; order = Kendall distance on recovered, "
          f"mean and pages identical)")
    dnames = list(dict.fromkeys(d for _, d in stats))
    print(f"{'degradation':<12}" + "".join(f"{m:>30}" for m in models))
    for d in dnames:
        row = f"{d:<12}"
        for m in models:
            ref, rec, extra, taus = stats[(m, d)]
            same = sum(t == 0 for t in taus)
            cell = f" rec {rec / ref:.3f} ext {extra / ref:.3f} ord {np.mean(taus):.3f} {same}/{len(taus)}"
            row += f"{cell:>30}"
        print(row)
    json.dump({f"{m}|{d}": v[:3] + [float(np.mean(v[3]))] for (m, d), v in stats.items()},
              open((ov or ".") + "/degrade.json", "w"), indent=1)
