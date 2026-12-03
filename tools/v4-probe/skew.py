"""V4 quads + warp_params under synthetic rotation.

For each sampled page, rotate the 800-px raster by theta (PIL: counter-clockwise),
re-fit to 800 longest edge, run V4 with the bilinear-stretch preprocessing, and
measure (a) the median top-edge angle of text-ish quads, (b) the deform head's roll.
Angles are measured in the un-stretched raster space.
"""
import sys, math
import numpy as np, onnxruntime as ort
from PIL import Image
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render, v4_dets

v4_path, src, pdf_dir, n = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
s4 = session(v4_path); proc = AutoImageProcessor.from_pretrained(src)
names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
TEXTY = {22, 17, 0, 10, 19, 18, 1, 5}  # text, paragraph_title, abstract, footnote, reference(_content), algorithm, display_formula
pages = sample_pages(pdf_dir, n, seed=2)

def edge_angle(q):
    (x0, y0), (x1, y1) = q[0], q[1]  # TL -> TR
    return math.degrees(math.atan2(y1 - y0, x1 - x0))

def run(img):
    bl = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    dets, warp = v4_dets(proc, s4.run(names, {"pixel_values": bl}), names, img.width, img.height, 1, 1)
    return dets, [float(x) for x in warp]

print(f"{'theta':>6} {'n':>4} {'quadAngle med':>14} {'|err| med':>9} {'|err| p90':>9} {'roll med':>9} {'roll |err| p90':>14} {'dets/page':>9}")
for theta in [0, 1, 2, 3, 5, 10, 20, 90]:
    errs, rolls, angles, nd = [], [], [], []
    for path, idx in pages:
        img, _ = render(path, idx, 800)
        if theta:
            img = img.rotate(theta, resample=Image.BICUBIC, expand=True, fillcolor="white")
            z = 800 / max(img.size); img = img.resize((round(img.width * z), round(img.height * z)), Image.BILINEAR)
        dets, warp = run(img)
        nd.append(len(dets))
        # PIL rotates CCW on screen; in image coords (y down) a CCW rotation tilts the top edge to angle -theta
        expected = -theta
        for d in dets:
            if d["cls"] in TEXTY and (d["box"][2] - d["box"][0]) > 80:
                a = edge_angle(d["quad"]); angles.append(a)
                e = (a - expected + 180) % 360 - 180
                errs.append(abs(e))
        rolls.append(abs(((warp[0] - theta) + 180) % 360 - 180))  # roll = rectifying angle; sign checked below
        if idx == pages[0][1] and path == pages[0][0]:
            first_warp = warp
    errs = np.array(errs); rolls = np.array(rolls)
    print(f"{theta:>6} {len(errs):>4} {np.median(angles):>14.2f} {np.median(errs):>9.2f} {np.percentile(errs, 90):>9.2f} "
          f"{np.median(rolls):>9.2f} {np.percentile(rolls, 90):>14.2f} {np.mean(nd):>9.1f}   e.g. warp={['%.2f' % x for x in first_warp]}")
