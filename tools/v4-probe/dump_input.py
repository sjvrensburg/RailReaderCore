import sys, numpy as np, onnxruntime as ort
from PIL import Image
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from v3v4 import session, render
img, _ = render(sys.argv[1], int(sys.argv[2]), 800)
x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
x.tofile(sys.argv[3])
for m, out in zip(sys.argv[4::2], sys.argv[5::2]):
    session(m).run(["logits"], {"pixel_values": x})[0].astype(np.float32).tofile(out)
