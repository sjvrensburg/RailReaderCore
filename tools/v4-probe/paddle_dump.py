"""Run the Paddle-native PP-DocLayoutV4 (PaddlePaddle/PP-DocLayoutV4: inference.json +
inference.pdiparams) on sampled corpus pages and dump input + outputs per page, for
paddle_compare.py (which runs in the transformers/ORT venv). Needs paddlepaddle >= 3
(its own venv); oneDNN must be off (3.3.1 cannot run this graph with it).

Input follows inference.yml: Resize 800x800 keep_ratio=false interp=2 (cubic), /255, no
mean/std. The same tensor is saved and fed to the ONNX export, so preprocessing cannot
differ between the two.

Usage: python -I paddle_dump.py <paddle_model_dir> <pdf_dir> <n_pages> <out_dir>
"""
import sys, glob, random
import numpy as np, fitz
from PIL import Image
import paddle.inference as pi

mdir, pdf_dir, n, out = sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4]
cfg = pi.Config(f"{mdir}/inference.json", f"{mdir}/inference.pdiparams")
cfg.disable_gpu(); cfg.set_cpu_math_library_num_threads(4); cfg.disable_glog_info(); cfg.disable_mkldnn()
p = pi.create_predictor(cfg)

# same sampler as parity.sample_pages (kept local: this venv has no transformers)
rnd = random.Random(11)
pages = []
for f in sorted(glob.glob(f"{pdf_dir}/*.pdf")):
    try: d = fitz.open(f)
    except Exception: continue
    for i in sorted(rnd.sample(range(d.page_count), min(2, d.page_count))): pages.append((f, i))
rnd.shuffle(pages)
for k, (f, i) in enumerate(pages[:n]):
    pg = fitz.open(f)[i]
    z = 800 / max(pg.rect.width, pg.rect.height)
    pix = pg.get_pixmap(matrix=fitz.Matrix(z, z), alpha=False)
    img = Image.frombytes("RGB", (pix.width, pix.height), pix.samples)
    x = (np.asarray(img.resize((800, 800), Image.BICUBIC), np.float32) / 255).transpose(2, 0, 1)[None]
    feeds = {"image": x, "im_shape": np.array([[800, 800]], np.float32),
             "scale_factor": np.array([[800 / img.height, 800 / img.width]], np.float32)}
    for name in p.get_input_names():
        h = p.get_input_handle(name); h.reshape(feeds[name].shape); h.copy_from_cpu(feeds[name])
    p.run()
    o = {name: p.get_output_handle(name).copy_to_cpu() for name in p.get_output_names()}
    np.savez_compressed(f"{out}/{k:03d}.npz", x=x, w=img.width, h=img.height, src=f"{f.rsplit('/', 1)[1]} p{i + 1}", **o)
    print(k, f.rsplit('/', 1)[1][:50], i + 1, flush=True)
