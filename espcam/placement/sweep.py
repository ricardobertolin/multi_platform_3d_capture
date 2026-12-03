"""Sweep mount height x lens for 8 ESP32-CAMs, reusing viewsheds per height."""
import json
import os
import pickle

import numpy as np

import place
from coverage import LENSES, DORI, Viewshed

HEIGHTS = [2.6, 3.2, 4.5, 6.0]
LENS_KEYS = ["stock_uxga", "stock_svga", "wide120_uxga", "wide120_svga", "wide160_uxga"]

g = dict(np.load("grid.npz"))
datum = float(g["datum"])
rows = []

for h in HEIGHTS:
    place.set_height(h)
    vs = Viewshed(g, h_cam=datum + h, h_target=datum + place.H_TARGET, max_range=35.0)
    cache = f"viewsheds_h{h:.1f}.pkl"
    if os.path.exists(cache):
        tables = pickle.load(open(cache, "rb"))
    else:
        cands = place.mounting_candidates(g)
        tables = place.build_tables(vs, cands, g, None, verbose=False)
        pickle.dump(tables, open(cache, "wb"))
    print(f"\n=== height {h:.1f} m, {len(tables)} candidates ===", flush=True)

    for key in LENS_KEYS:
        lens = LENSES[key]
        chosen = place.greedy(tables, lens)
        chosen = place.refine(tables, chosen, lens, rounds=3)
        pxm, nviews, _ = place.evaluate(g, vs, chosen, lens)
        a = float(g["cell"]) ** 2
        st = g["standable"]
        total = st.sum() * a
        row = dict(h=h, lens=key, lens_name=lens.name, total=total,
                   geom=float(((pxm > 0) & st).sum() * a))
        for name, thr in DORI:
            row[name] = float(((pxm >= thr) & st).sum() * a)
        row["multi2"] = float(((nviews >= 2) & st).sum() * a)
        row["cams"] = [{k: v for k, v in c.items() if k != "idx"} for c in chosen]
        rows.append(row)
        print(f"  {key:<14} geom {100*row['geom']/total:5.1f}%  "
              f"Det {100*row['Detect']/total:5.1f}%  Obs {100*row['Observe']/total:5.1f}%  "
              f"Rec {100*row['Recognise']/total:5.1f}%  2cam {100*row['multi2']/total:5.1f}%",
              flush=True)
        np.savez_compressed(f"cov_{key}_h{h:.1f}.npz", pxm=pxm, nviews=nviews)
        json.dump(dict(lens=key, h_cam=h, h_target=place.H_TARGET, cams=row["cams"]),
                  open(f"plan_{key}_h{h:.1f}.json", "w"), indent=2)

json.dump(rows, open("sweep.json", "w"), indent=2)
print("\nwrote sweep.json")
