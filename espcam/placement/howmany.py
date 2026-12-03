"""How many ESP32-CAMs would it actually take? Coverage vs camera count."""
import json
import pickle
import sys

import numpy as np

import place
from coverage import LENSES, DORI, Viewshed

COUNTS = [2, 4, 6, 8, 10, 12, 14, 16, 20, 24]

lens_key = sys.argv[1] if len(sys.argv) > 1 else "stock_uxga"
h = float(sys.argv[2]) if len(sys.argv) > 2 else 2.6
lens = LENSES[lens_key]
place.set_height(h)

g = dict(np.load("grid.npz"))
datum = float(g["datum"])
vs = Viewshed(g, h_cam=datum + h, h_target=datum + place.H_TARGET, max_range=35.0)
tables = pickle.load(open(f"viewsheds_h{h:.1f}.pkl", "rb"))
a = float(g["cell"]) ** 2
st = g["standable"]
total = st.sum() * a

print(f"{lens.name}, {h:.1f} m mount, {len(tables)} candidate mounts, "
      f"{total:.1f} m2 of floor")
print(f"{'N':>3} {'geom%':>7} " + " ".join(f"{n[:5]:>7}" for n, _ in DORI) + f" {'2cam%':>7}")

rows = []
for n in COUNTS:
    chosen = place.greedy(tables, lens, n_cams=n)
    chosen = place.refine(tables, chosen, lens, rounds=2)
    pxm, nviews, _ = place.evaluate(g, vs, chosen, lens)
    r = dict(n=n, geom=100 * float(((pxm > 0) & st).sum() * a) / total)
    for name, thr in DORI:
        r[name] = 100 * float(((pxm >= thr) & st).sum() * a) / total
    r["multi2"] = 100 * float(((nviews >= 2) & st).sum() * a) / total
    r["cams"] = [{k: v for k, v in c.items() if k != "idx"} for c in chosen]
    rows.append(r)
    print(f"{n:>3} {r['geom']:7.1f} " + " ".join(f"{r[nm]:7.1f}" for nm, _ in DORI)
          + f" {r['multi2']:7.1f}", flush=True)
    np.savez_compressed(f"cov_{lens_key}_h{h:.1f}_n{n}.npz", pxm=pxm, nviews=nviews)
    json.dump(dict(lens=lens_key, h_cam=h, h_target=place.H_TARGET, cams=r["cams"]),
              open(f"plan_{lens_key}_h{h:.1f}_n{n}.json", "w"), indent=2)

json.dump(rows, open(f"howmany_{lens_key}_h{h:.1f}.json", "w"), indent=2)
print(f"\nwrote howmany_{lens_key}_h{h:.1f}.json")
