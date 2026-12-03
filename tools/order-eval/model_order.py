"""Score each detector's own reading order without a reference (issue #223's after-below).

    python3 tools/order-eval/model_order.py A_raw.json [B_raw.json ...]

Each input is a detect-mode dump (ORDEREVAL_ARCH selects the detector). For its model
order ("V3Seq", whichever model produced it) and for XY-Cut++ on the same boxes
("OursSeq"), reports blocks ordered after the nearest block directly below them in their
column, split headings / other, and the body-tau between the two orders. Different
detectors find different blocks, so compare rates, not counts.
"""
import sys
from compare import load, after_below, tau, FURNITURE

for path in sys.argv[1:]:
    pages = [r for r in load(path).values() if r['DistinctRawOrder'] > 1]
    acc = {'model': [0, 0, 0, 0], 'xycut': [0, 0, 0, 0]}
    t_sum, exact, blocks = 0.0, 0, 0
    worst = []
    for r in pages:
        m = after_below(r, r['V3Seq'])
        x = after_below(r, r['OursSeq'])
        acc['model'] = [a + b for a, b in zip(acc['model'], m)]
        acc['xycut'] = [a + b for a, b in zip(acc['xycut'], x)]
        keep = {b['Id'] for b in r['Meta'] if b['Role'] not in FURNITURE}
        t = tau(r['V3Seq'], r['OursSeq'], keep)
        t_sum += t; exact += t == 0; blocks += r['NBlocks']
        worst.append((m[0] + m[2], r['Pdf'], r['Page']))
    n = len(pages)
    print(f'{path}: {n} pages, {blocks} blocks; body-tau(model, xycut)={t_sum / n:.4f}, identical {exact}/{n}')
    for name, (hb, hn, ob, on) in acc.items():
        print(f'  {name:6} after-below: headings {hb}/{hn} ({100 * hb / max(hn, 1):.1f}%)  '
              f'others {ob}/{on} ({100 * ob / max(on, 1):.1f}%)')
    worst.sort(reverse=True)
    print('  worst model pages:', ', '.join(f'{p} p{g} ({c})' for c, p, g in worst[:5] if c))
