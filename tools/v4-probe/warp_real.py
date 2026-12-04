"""warp_params vs median V4 quad top-edge angle on real pages. Usage: python -I warp_real.py <pdf> <models,> [maxpages]"""
import sys, math, numpy as np, onnxruntime as ort, pymupdf
from PIL import Image
pdf, models = sys.argv[1], sys.argv[2].split(","); mx = int(sys.argv[3]) if len(sys.argv) > 3 else 6
so = ort.SessionOptions(); so.intra_op_num_threads = 4
S = {m.rsplit("/",1)[-1]: ort.InferenceSession(m, so, providers=["CPUExecutionProvider"]) for m in models}
doc = pymupdf.open(pdf)
for i in range(min(mx, doc.page_count)):
    pg = doc[i]; z = 800 / max(pg.rect.width, pg.rect.height)
    pm = pg.get_pixmap(matrix=pymupdf.Matrix(z, z), alpha=False)
    img = Image.frombytes("RGB", (pm.width, pm.height), pm.samples); w, h = img.size
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    for name, s in S.items():
        lg, pb, wp = s.run(["logits", "pred_boxes", "warp_params"], {"pixel_values": x})
        sc = 1 / (1 + np.exp(-lg[0])); keep = sc.max(1) >= 0.4
        angs, wts = [], []
        for b in pb[0][keep]:
            cx, cy = b[0], b[1]
            xs = [(cx + b[2 + 2*k] - .5) * w for k in range(4)]; ys = [(cy + b[3 + 2*k] - .5) * h for k in range(4)]
            L = math.hypot(xs[1]-xs[0], ys[1]-ys[0])
            if L > 80: angs.append(math.degrees(math.atan2(ys[1]-ys[0], xs[1]-xs[0]))); wts.append(L)
        med = float(np.median(angs)) if angs else float("nan")
        r = wp[0]
        print(f"p{i+1} {name:<26} warp roll {r[0]:7.2f} conf {r[1]:.3f} shear {r[2]:6.2f} kx {r[3]:6.3f} ky {r[4]:6.3f} | quad top-edge median {med:6.2f} (n={len(angs)})")
