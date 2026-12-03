"""Golden fixtures for the C# port of PP-DocLayoutV4's reading-order decode (D2RoDecoder).

Expected ranks come from the upstream implementation itself:
PPDocLayoutV4ImageProcessor._decode_reading_order (transformers 5.25.1).

Cases:
  * hand-built graphs for each branch of the decoder (chains, cycles, the
    overlapping-cycle case where per-SCC removal would differ, Borda ties,
    stranded nodes, component ordering);
  * random dense matrices with many cycles;
  * the kept-query submatrices of real pages (conf >= 0.4, queries ascending —
    exactly what PPDocLayoutV4LayoutAnalyzer.BuildBlocks feeds the decoder).

Usage: python -I gen_order_fixtures.py <PP-DocLayoutV4.onnx> <hf_model_dir> <pdf_dir> <out.json>
"""
import base64, json, sys
import numpy as np
from PIL import Image
from transformers import AutoImageProcessor
sys.path.insert(0, sys.argv[0].rsplit("/", 1)[0])
from parity import sample_pages
from v3v4 import session, render

onnx_path, src, pdf_dir, out_path = sys.argv[1:5]
proc = AutoImageProcessor.from_pretrained(src)
cases = []

def b64(a):
    return base64.b64encode(np.ascontiguousarray(a, dtype="<f4").tobytes()).decode()

def add(name, relative, successor):
    relative = np.asarray(relative, np.float32); successor = np.asarray(successor, np.float32)
    n = relative.shape[0]
    ranks = proc._decode_reading_order(relative, successor) if n else np.zeros(0, np.int64)
    cases.append(dict(name=name, n=int(n), relative=b64(relative), successor=b64(successor),
                      ranks=[int(r) for r in ranks]))

def antisym_from_order(order, scale=3.0):
    """relative[i, j] > 0 iff i precedes j in `order`."""
    n = len(order); pos = {v: k for k, v in enumerate(order)}
    r = np.zeros((n, n), np.float32)
    for i in range(n):
        for j in range(n):
            if i != j:
                r[i, j] = scale if pos[i] < pos[j] else -scale
    return r

def succ(n, edges, neg=-5.0):
    s = np.full((n, n), neg, np.float32)
    np.fill_diagonal(s, -1e4)
    for (i, j), w in edges.items():
        s[i, j] = w
    return s

# --- hand-built ---------------------------------------------------------
add("empty", np.zeros((0, 0)), np.zeros((0, 0)))
add("single", np.zeros((1, 1)), succ(1, {}))
add("chain", antisym_from_order([0, 1, 2, 3]), succ(4, {(0, 1): 2.0, (1, 2): 2.0, (2, 3): 2.0}))
add("chain_reverse_indices", antisym_from_order([3, 2, 1, 0]), succ(4, {(3, 2): 1.0, (2, 1): 1.0, (1, 0): 1.0}))
add("two_chains_second_first", antisym_from_order([1, 3, 0, 2]), succ(4, {(0, 2): 1.5, (1, 3): 1.5}))
add("isolated_nodes_by_votes", antisym_from_order([2, 0, 3, 1]), succ(4, {}))
add("three_cycle", antisym_from_order([0, 1, 2]), succ(3, {(0, 1): 3.0, (1, 2): 2.0, (2, 0): 0.5}))
add("three_cycle_equal_weights", antisym_from_order([2, 1, 0]), succ(3, {(0, 1): 1.0, (1, 2): 1.0, (2, 0): 1.0}))
# Two cycles sharing node 1: 0->1->2->0 and 1->3->1. Removing the weakest edge of the
# whole SCC (3->1, 0.2) would leave 0->1->2->0 for a second pass; first-DFS-cycle
# removal takes 2->0 (0.4) first.
add("overlapping_cycles", antisym_from_order([0, 1, 3, 2]),
    succ(4, {(0, 1): 2.0, (1, 2): 1.0, (2, 0): 0.4, (1, 3): 1.5, (3, 1): 0.2}))
# A node with two successors: Borda count over the relative scores picks between them.
add("fork_borda", antisym_from_order([0, 2, 1, 3]), succ(4, {(0, 1): 1.0, (0, 2): 1.0, (1, 3): 1.0, (2, 3): 1.0}))
# All-zero relative logits: every Borda count ties, the smaller index wins.
add("fork_borda_tie", np.zeros((4, 4), np.float32), succ(4, {(0, 1): 1.0, (0, 2): 1.0, (0, 3): 1.0}))
# Extreme logits: exercise the stable sigmoid on both sides.
add("extreme_logits", antisym_from_order([1, 0, 2], scale=200.0), succ(3, {(1, 0): 50.0, (0, 2): 80.0}))

# --- random dense graphs (lots of cycles) ------------------------------
rng = np.random.default_rng(20261203)
for n, density in [(6, 0.5), (12, 0.3), (25, 0.15), (40, 0.08), (60, 0.05)]:
    for rep in range(3):
        a = rng.normal(0, 3, (n, n)).astype(np.float32)
        relative = (a - a.T).astype(np.float32)
        s = rng.normal(-3, 1, (n, n)).astype(np.float32)
        mask = rng.random((n, n)) < density
        s[mask] = rng.uniform(0.01, 4, mask.sum()).astype(np.float32)
        np.fill_diagonal(s, -1e4)
        add(f"random_n{n}_{rep}", relative, s)

# --- real pages ---------------------------------------------------------
s4 = session(onnx_path)
names = ["logits", "relative_order_logits", "successor_order_logits"]
for path, idx in sample_pages(pdf_dir, 24, seed=3):
    img, _ = render(path, idx, 800)
    x = (np.asarray(img.resize((800, 800), Image.BILINEAR), np.float32).transpose(2, 0, 1) / 255.0)[None]
    logits, rel, suc = s4.run(names, {"pixel_values": x})
    scores = 1 / (1 + np.exp(-logits[0].max(-1)))
    kept = np.nonzero(scores >= 0.4)[0]            # ascending query index
    if not 2 <= len(kept) <= 45:
        continue
    ix = np.ix_(kept, kept)
    add(f"page:{path.rsplit('/', 1)[1][:40]}#p{idx + 1}", rel[0][ix], suc[0][ix])
    if sum(c["name"].startswith("page:") for c in cases) >= 10:
        break

json.dump(dict(source="transformers 5.25.1 PPDocLayoutV4ImageProcessor._decode_reading_order",
               generator="tools/v4-probe/gen_order_fixtures.py", cases=cases), open(out_path, "w"), indent=1)
print(f"{len(cases)} cases -> {out_path}")
for c in cases:
    print(f"  {c['name']}: n={c['n']}")
