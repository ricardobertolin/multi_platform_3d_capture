"""Cross-check the height-map viewshed against true ray casting on the GLB mesh.

The coverage result rests on a 2.5D approximation: obstacles are a height map,
not real geometry. This samples random camera/target pairs and compares the
grid verdict with an actual segment-vs-mesh intersection test.
"""
import json
import sys

import numpy as np
import trimesh

from coverage import Viewshed
from lab_grid import load_mesh

TAG = sys.argv[1] if len(sys.argv) > 1 else "stock_uxga_h2.6"
N = int(sys.argv[2]) if len(sys.argv) > 2 else 400
rng = np.random.default_rng(0)

g = dict(np.load("grid.npz"))
plan = json.load(open(f"plan_{TAG}.json"))
datum = float(g["datum"])
cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
vs = Viewshed(g, h_cam=datum + plan["h_cam"], h_target=datum + plan["h_target"],
              max_range=35.0)

mesh = load_mesh()
print(f"mesh {len(mesh.faces)} faces; building ray intersector...")
inter = trimesh.ray.ray_triangle.RayMeshIntersector(mesh)

# sample target points on standable floor
iz, ix = np.nonzero(g["standable"])
pick = rng.choice(len(iz), size=N, replace=False)
tx = x0 + (ix[pick] + 0.5) * cell
tz = z0 + (iz[pick] + 0.5) * cell
ty = np.full(N, datum + plan["h_target"])
targets = np.stack([tx, ty, tz], 1)

# one random camera per sample
ci = rng.integers(0, len(plan["cams"]), size=N)
cams = np.array([[plan["cams"][i]["x"], datum + plan["h_cam"], plan["cams"][i]["z"]]
                 for i in ci])

# --- grid verdict -----------------------------------------------------------
horizons = {}
grid_vis = np.zeros(N, bool)
for k, c in enumerate(plan["cams"]):
    horizons[k] = vs.horizon_range(c["x"], c["z"])
for n in range(N):
    c = plan["cams"][ci[n]]
    dx, dz = tx[n] - c["x"], tz[n] - c["z"]
    d = np.hypot(dx, dz)
    ang = np.arctan2(dz, dx) % (2 * np.pi)
    ai = int(round(ang / (2 * np.pi) * len(vs.angles))) % len(vs.angles)
    grid_vis[n] = d <= horizons[ci[n]][ai]

# --- true ray verdict -------------------------------------------------------
d = targets - cams
L = np.linalg.norm(d, axis=1)
dirs = d / L[:, None]
# pull both ends in slightly so the floor/target surface itself is not a hit
eps = 0.06
origins = cams + dirs * eps
print("ray casting (no embree, this is the slow part)...", flush=True)
locs, idx_ray, _ = inter.intersects_location(origins, dirs, multiple_hits=True)
true_vis = np.ones(N, bool)
if len(idx_ray):
    dist = np.linalg.norm(locs - origins[idx_ray], axis=1)
    blocked = dist < (L[idx_ray] - 2 * eps)
    for r in np.unique(idx_ray[blocked]):
        true_vis[r] = False

agree = (grid_vis == true_vis).mean()
tp = (grid_vis & true_vis).sum()
fp = (grid_vis & ~true_vis).sum()
fn = (~grid_vis & true_vis).sum()
tn = (~grid_vis & ~true_vis).sum()
print(f"\nsamples {N}, mean range {L.mean():.1f} m")
print(f"  agreement                {100*agree:5.1f}%")
print(f"  grid visible, truly visible   {tp:4d}")
print(f"  grid blocked, truly blocked   {tn:4d}")
print(f"  grid OPTIMISTIC (false see)   {fp:4d}  ({100*fp/N:.1f}%)")
print(f"  grid PESSIMISTIC (false miss) {fn:4d}  ({100*fn/N:.1f}%)")
