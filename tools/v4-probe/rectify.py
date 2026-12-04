"""Can our PP-DocLayoutV4 ONNX export's warp_params rectify a distorted page?

For each sampled page: render the clean 800-px raster, distort it with a known
homography D (rotation, shear, keystone, quarter turns, a combined "photo"), run V4
on the distorted raster exactly as PPDocLayoutV4LayoutAnalyzer feeds it (bilinear
stretch to 800x800, [0,1]), build PaddleX's rectifying homography R from the
predicted warp_params (page_rectify.build_page_homography, ported verbatim), and
measure what is left of the distortion in C = R @ D (clean page -> rectified page):

  tilt  = worst angle (deg) of a mapped page grid line from its clean orientation
  ratio = max/min mapped length of the horizontal grid lines (keystone residual)

"none" = the same metrics for D alone (no correction). "gated" applies PaddleX's
default plan_page_correction gate (conf>=0.9, residual roll/shear/keystone >= 2 deg,
else bare quarter turn, else nothing).

Usage: BG=dark python -I rectify.py <pdf_dir> <n_pages> <model.onnx>[,<model2.onnx>]
"""
import math, random, sys, glob
import numpy as np, onnxruntime as ort, pymupdf
from PIL import Image

NAMES = ["warp_params"]
import os
FILL = (70, 62, 55) if os.environ.get("BG") == "dark" else "white"

# ---------------- PaddleX page_rectify.py (develop), ported verbatim ----------------
_MIN_DENOM = 0.15

def _projective(kx, ky, w, h):
    half = 0.5 * (abs(kx) + abs(ky))
    if 1.0 - half < _MIN_DENOM and half > 1e-12:
        s = (1.0 - _MIN_DENOM) / half; kx, ky = kx * s, ky * s
    m = np.eye(3); m[2, 0], m[2, 1] = kx / w, ky / h
    return m

def build_page_homography(shape, wp, min_roll=0.0, min_shear=0.0, min_tilt=0.0, max_tilt=1.5):
    roll, _c, shear, kx, ky = [float(v) for v in wp]
    h, w = shape[:2]; side = float(max(w, h))
    m = np.eye(3)
    if min_tilt <= max(abs(kx), abs(ky)) <= max_tilt:
        m = _projective(kx, ky, side, side)
    if abs(roll) >= min_roll:
        a = math.radians(roll); c, s = math.cos(a), math.sin(a)
        m = np.array([[c, -s, 0], [s, c, 0], [0, 0, 1.0]]) @ m
    if abs(shear) >= min_shear:
        t = math.tan(math.radians(shear))
        m = np.array([[1.0, t, 0], [0, 1.0, 0], [0, 0, 1.0]]) @ m
    if np.allclose(m, np.eye(3)):
        return None
    odd = int(round(roll / 90.0)) % 2 == 1
    ow, oh = (h, w) if odd else (w, h)
    sq_in = np.diag([side / w, side / h, 1.0]); sq_out = np.diag([side / ow, side / oh, 1.0])
    ctr = np.array([[1.0, 0, -side / 2], [0, 1.0, -side / 2], [0, 0, 1.0]])
    return np.linalg.inv(sq_out) @ np.linalg.inv(ctr) @ m @ ctr @ sq_in

def split_roll(roll):
    n = int(round(roll / 90.0)); return n % 4, roll - 90.0 * n

def keystone_deg(shape, kx, ky):
    h, w = shape[:2]
    return math.degrees(max(math.atan(abs(kx) * h / (2 * w)), math.atan(abs(ky) * w / (2 * h))))

def rot90_h(k, w, h):
    """Page->output map of np.rot90(img, k) (CCW quarter turns) for a w x h image."""
    m = np.eye(3)
    for _ in range(k % 4):
        m = np.array([[0, 1.0, 0], [-1.0, 0, w - 1], [0, 0, 1.0]]) @ m
        w, h = h, w
    return m

def plan(shape, wp, conf_thresh=0.9, mn=2.0):
    roll, conf, shear, kx, ky = [float(v) for v in wp]
    if conf < conf_thresh: return None, "lowconf"
    q, res = split_roll(roll)
    if abs(res) >= mn or abs(shear) >= mn or keystone_deg(shape, kx, ky) >= mn:
        H = build_page_homography(shape, wp)
        if H is not None: return H, "full"
    if q: return rot90_h((-q) % 4, shape[1], shape[0]), "rot90"
    return None, "none"
# -------------------------------------------------------------------------------------

def happly(H, pts):
    p = np.c_[np.asarray(pts, float), np.ones(len(pts))] @ H.T
    return p[:, :2] / p[:, 2:3]

def solve_h(src, dst):
    A, b = [], []
    for (x, y), (u, v) in zip(src, dst):
        A.append([x, y, 1, 0, 0, 0, -u * x, -u * y]); b.append(u)
        A.append([0, 0, 0, x, y, 1, -v * x, -v * y]); b.append(v)
    return np.append(np.linalg.solve(np.array(A, float), np.array(b, float)), 1).reshape(3, 3)

def rot(deg, w, h):
    t = math.radians(deg); c, s = math.cos(t), math.sin(t)
    C = np.array([[1, 0, w / 2], [0, 1, h / 2], [0, 0, 1.0]])
    return C @ np.array([[c, -s, 0], [s, c, 0], [0, 0, 1.0]]) @ np.linalg.inv(C)

def shear(deg, w, h):
    return np.array([[1, math.tan(math.radians(deg)), -math.tan(math.radians(deg)) * h / 2], [0, 1, 0], [0, 0, 1.0]])

def key_top(f, w, h):   # top edge narrower by f*w (camera tilted back)
    d = f * w / 2; return solve_h([(0, 0), (w, 0), (w, h), (0, h)], [(d, 0), (w - d, 0), (w, h), (0, h)])

def key_left(f, w, h):  # left edge shorter by f*h (camera turned)
    d = f * h / 2; return solve_h([(0, 0), (w, 0), (w, h), (0, h)], [(0, d), (w, 0), (w, h), (0, h - d)])

def distortions(w, h):
    return {
        "upright": np.eye(3),
        "rot+2": rot(2, w, h), "rot-3": rot(-3, w, h), "rot+5": rot(5, w, h),
        "rot-8": rot(-8, w, h), "rot+15": rot(15, w, h),
        "shear+4": shear(4, w, h), "shear-8": shear(-8, w, h),
        "keyTop8%": key_top(0.08, w, h), "keyTop15%": key_top(0.15, w, h),
        "keyLeft10%": key_left(0.10, w, h),
        "photo": rot(-3, w, h) @ shear(3, w, h) @ key_top(0.08, w, h),
        "rot90": rot(90, w, h), "rot180": rot(180, w, h), "rot270": rot(270, w, h),
        "rot90+4": rot(94, w, h),
    }

def fit800(H, w, h):
    c = happly(H, [(0, 0), (w, 0), (w, h), (0, h)])
    x0, y0 = c.min(0); x1, y1 = c.max(0); s = 800 / max(x1 - x0, y1 - y0)
    return np.array([[s, 0, -x0 * s], [0, s, -y0 * s], [0, 0, 1.0]]) @ H, (int(round((x1 - x0) * s)), int(round((y1 - y0) * s)))

def warp(img, H, size):
    Hi = np.linalg.inv(H); Hi /= Hi[2, 2]
    return img.transform(size, Image.PERSPECTIVE, tuple(Hi.flatten()[:8]), Image.BILINEAR, fillcolor=FILL)

def metrics(C, w, h):
    """Residual of C (clean -> output) after removing translation, uniform scale and quarter turns."""
    tilts, hl = [], []
    for f in np.linspace(0.05, 0.95, 7):
        a, b = happly(C, [(0, f * h), (w, f * h)])        # clean horizontal line
        ang = math.degrees(math.atan2(b[1] - a[1], b[0] - a[0]))
        tilts.append(abs((ang + 45) % 90 - 45)); hl.append(np.hypot(*(b - a)))
        a, b = happly(C, [(f * w, 0), (f * w, h)])        # clean vertical line
        ang = math.degrees(math.atan2(b[1] - a[1], b[0] - a[0]))
        tilts.append(abs((ang + 45) % 90 - 45))
    # orientation: is the clean x-axis still pointing right?
    a, b = happly(C, [(w / 2 - 1, h / 2), (w / 2 + 1, h / 2)])
    upright = (b[0] - a[0]) > abs(b[1] - a[1])
    return max(tilts), max(hl) / min(hl), upright

def stretch(img):
    return (np.asarray(img.convert("RGB").resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]

def sample_pages(pdf_dir, n, seed=3):
    rnd = random.Random(seed); pdfs = sorted(glob.glob(pdf_dir + "/*.pdf")); out = []
    while len(out) < n:
        p = rnd.choice(pdfs)
        try:
            d = pymupdf.open(p); i = rnd.randrange(d.page_count); out.append((p, i))
        except Exception:
            pass
    return out

def render(path, idx):
    pg = pymupdf.open(path)[idx]; z = 800 / max(pg.rect.width, pg.rect.height)
    pm = pg.get_pixmap(matrix=pymupdf.Matrix(z, z), alpha=False)
    return Image.frombytes("RGB", (pm.width, pm.height), pm.samples)

if __name__ == "__main__":
    pdf_dir, n, models = sys.argv[1], int(sys.argv[2]), sys.argv[3].split(",")
    so = ort.SessionOptions(); so.intra_op_num_threads = 4; so.enable_cpu_mem_arena = False
    sess = {m.rsplit("/", 1)[-1]: ort.InferenceSession(m, so, providers=["CPUExecutionProvider"]) for m in models}
    pages = sample_pages(pdf_dir, n)
    rows = {}  # (model, dist) -> lists
    for pi, (path, idx) in enumerate(pages):
        img = render(path, idx); w, h = img.size
        for dname, D in distortions(w, h).items():
            D2, size = fit800(D, w, h); dimg = warp(img, D2, size)
            base = metrics(D2, w, h)
            for mname, s in sess.items():
                wp = s.run(NAMES, {"pixel_values": stretch(dimg)})[0][0]
                shp = (dimg.height, dimg.width)
                R = build_page_homography(shp, wp)
                full = metrics(R @ D2, w, h) if R is not None else base
                G, how = plan(shp, wp)
                gated = metrics(G @ D2, w, h) if G is not None else base
                r = rows.setdefault((mname, dname), dict(none=[], full=[], gated=[], how=[], wp=[]))
                r["none"].append(base); r["full"].append(full); r["gated"].append(gated)
                r["how"].append(how); r["wp"].append([float(x) for x in wp])
        print(f"[{pi + 1}/{len(pages)}] {path.rsplit('/', 1)[1][:48]} p{idx + 1}", file=sys.stderr)

    def cell(lst):
        t = np.array([x[0] for x in lst]); k = np.array([x[1] for x in lst]); up = np.mean([x[2] for x in lst])
        return f"{np.median(t):5.2f} {np.percentile(t, 90):5.2f} {np.median(k):5.3f} {up:4.2f}"
    for mname in sess:
        print(f"\n== {mname}  pages={len(pages)}   cells: tilt med, tilt p90 (deg), len-ratio med, frac upright")
        print(f"{'distortion':<11} | {'none':^23} | {'full (ungated)':^23} | {'gated (PaddleX)':^23} | gate decisions        | conf med  roll med  shear med  kx med  ky med")
        for dname in distortions(10, 10):
            r = rows[(mname, dname)]
            hows = {k: r["how"].count(k) for k in ("full", "rot90", "none", "lowconf") if r["how"].count(k)}
            wp = np.median(np.array(r["wp"]), axis=0)
            print(f"{dname:<11} | {cell(r['none'])} | {cell(r['full'])} | {cell(r['gated'])} | {str(hows):<21} | "
                  f"{wp[1]:.3f} {wp[0]:8.2f} {wp[2]:9.2f} {wp[3]:7.3f} {wp[4]:7.3f}")
