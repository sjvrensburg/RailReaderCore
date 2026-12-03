"""Overlay V4 stretch (upstream contract) vs V4 letterbox (our V3 pipeline) for chosen pages."""
import sys
import numpy as np, onnxruntime as ort
from PIL import Image
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render, letterbox, v4_dets, draw

v4_path, src, pdf_dir, out_dir = sys.argv[1:5]
idxs = [int(x) for x in sys.argv[5:]]
s4 = session(v4_path); proc = AutoImageProcessor.from_pretrained(src)
names = ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits", "warp_params"]
pages = sample_pages(pdf_dir, 60, seed=1)
for i in idxs:
    path, idx = pages[i]
    img, (pw, ph) = render(path, idx, 800)
    bl = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    ds, _ = v4_dets(proc, s4.run(names, {"pixel_values": bl}), names, img.width, img.height, 1, 1)
    dl, _ = v4_dets(proc, s4.run(names, {"pixel_values": letterbox(img)}), names, 800, 800, 1, 1)
    a, b = draw(img, ds, "V4 stretch"), draw(img, dl, "V4 letterbox")
    c = Image.new("RGB", (a.width * 2 + 10, a.height), "white"); c.paste(a, (0, 0)); c.paste(b, (a.width + 10, 0))
    c.save(f"{out_dir}/lb_{i:02d}.png")
    print(i, path.rsplit("/", 1)[1], idx + 1, "stretch", len(ds), "letterbox", len(dl))
