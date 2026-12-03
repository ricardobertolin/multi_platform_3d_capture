"""Upper bound: 8 cameras placed anywhere in the room, not just on the walls."""
import json
import os
import pickle
import sys

import numpy as np

import place
from coverage import LENSES, DORI, Viewshed

lens_key = sys.argv[1] if len(sys.argv) > 1 else "stock_uxga"
h = float(sys.argv[2]) if len(sys.argv) > 2 else 2.6
n_cams = int(sys.argv[3]) if len(sys.argv) > 3 else 8
lens = LENSES[lens_key]
place.set_height(h)

g = dict(np.load("grid.npz"))
datum = float(g["datum"])
vs = Viewshed(g, h_cam=datum + h, h_target=datum + place.H_TARGET, max_range=35.0)

cache = f"viewsheds_free_h{h:.1f}.pkl"
if os.path.exists(cache):
    tables = pickle.load(open(cache, "rb"))
    print(f"loaded {len(tables)} cached viewsheds")
else:
    cands = place.mounting_candidates(g, spacing=1.3, interior=True)
    print(f"{len(cands)} free mounting candidates")
    tables = place.build_tables(vs, cands, g, None)
    pickle.dump(tables, open(cache, "wb"))

chosen = place.greedy(tables, lens, n_cams=n_cams)
chosen = place.refine(tables, chosen, lens, rounds=3)
pxm, nviews, _ = place.evaluate(g, vs, chosen, lens)
print()
print(place.report(g, pxm, nviews, lens, label=f"{lens.name}, free placement, {n_cams} cams"))

tag = f"{lens_key}_h{h:.1f}_free{n_cams}"
json.dump(dict(lens=lens_key, h_cam=h, h_target=place.H_TARGET,
               cams=[{k: v for k, v in c.items() if k != "idx"} for c in chosen]),
          open(f"plan_{tag}.json", "w"), indent=2)
np.savez_compressed(f"cov_{tag}.npz", pxm=pxm, nviews=nviews)
print(f"\nwrote plan_{tag}.json / cov_{tag}.npz")
