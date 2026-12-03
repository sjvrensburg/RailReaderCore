"""PyTorch vs ORT parity for the V4 ONNX exports, on real corpus pages.

Compares raw tensors and the post-processed result (labels, boxes, reading order)
using the HF image processor's own post_process_object_detection on both.
"""
import sys, glob, random, types, time
import numpy as np, torch, fitz, onnxruntime as ort
from PIL import Image
from transformers import PPDocLayoutV4ForObjectDetection, AutoImageProcessor


def sample_pages(pdf_dir, n, seed=0):
    rnd = random.Random(seed)
    pdfs = sorted(glob.glob(f"{pdf_dir}/*.pdf"))
    out = []
    for p in pdfs:
        try:
            d = fitz.open(p)
        except Exception:
            continue
        k = min(2, d.page_count)
        for i in sorted(rnd.sample(range(d.page_count), k)):
            out.append((p, i))
    rnd.shuffle(out)
    return out[:n]

def render(path, idx, longest=1600):
    d = fitz.open(path); pg = d[idx]
    z = longest / max(pg.rect.width, pg.rect.height)
    pix = pg.get_pixmap(matrix=fitz.Matrix(z, z), alpha=False)
    return Image.frombytes("RGB", (pix.width, pix.height), pix.samples)

def box_iou(a, b):
    x1, y1 = max(a[0], b[0]), max(a[1], b[1]); x2, y2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0, x2 - x1) * max(0, y2 - y1)
    ua = (a[2]-a[0])*(a[3]-a[1]) + (b[2]-b[0])*(b[3]-b[1]) - inter
    return inter / ua if ua > 0 else 0

if __name__ == "__main__":
    src, pdf_dir, n_pages = sys.argv[1], sys.argv[2], int(sys.argv[3])
    onnx_paths = sys.argv[4:]
    model = PPDocLayoutV4ForObjectDetection.from_pretrained(src).eval()
    proc = AutoImageProcessor.from_pretrained(src)
    so = ort.SessionOptions(); so.intra_op_num_threads = 4
    sessions = {p: ort.InferenceSession(p, so, providers=["CPUExecutionProvider"]) for p in onnx_paths}
    names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
    pages = sample_pages(pdf_dir, n_pages)
    stats = {p: dict(maxdiff={k: 0.0 for k in names}, det_mismatch=0, order_mismatch=0, min_iou=1.0, ndet=0) for p in onnx_paths}
    for path, idx in pages:
        img = render(path, idx)
        inputs = proc(images=img, return_tensors="pt")
        with torch.no_grad():
            ref = model(**inputs)
        ref_post = proc.post_process_object_detection(ref, target_sizes=[img.size[::-1]])[0]
        for p, s in sessions.items():
            outs = s.run(names, {"pixel_values": inputs["pixel_values"].numpy()})
            for k, v in zip(names, outs):
                r = getattr(ref, k).numpy()
                # ignore the -1e4 masked diagonal when measuring the order matrices
                d = np.abs(r - v)
                stats[p]["maxdiff"][k] = max(stats[p]["maxdiff"][k], float(d.max()))
            ns = types.SimpleNamespace(**{k: torch.from_numpy(v) for k, v in zip(names, outs)})
            post = proc.post_process_object_detection(ns, target_sizes=[img.size[::-1]])[0]
            st = stats[p]; st["ndet"] += len(ref_post["labels"])
            if len(post["labels"]) != len(ref_post["labels"]) or not torch.equal(post["labels"], ref_post["labels"]):
                st["det_mismatch"] += 1
            else:
                for a, b in zip(ref_post["boxes"].tolist(), post["boxes"].tolist()):
                    st["min_iou"] = min(st["min_iou"], box_iou(a, b))
                if not torch.equal(post["order_seq"], ref_post["order_seq"]):
                    st["order_mismatch"] += 1
    print(f"pages={len(pages)}")
    for p, st in stats.items():
        print(p)
        for k, v in st.items():
            print(f"  {k}: {v}")
