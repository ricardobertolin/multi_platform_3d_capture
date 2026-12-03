"""Greedy + local-refine placement of N ESP32-CAMs in the LAS8 lab."""
import json
import sys
import time

import numpy as np
from scipy import ndimage

from coverage import LENSES, DORI, Viewshed, camera_coverage

N_CAMS = 8
# All heights below are metres ABOVE THE FLOOR SLAB. The grid stores world Y,
# so add grid["datum"] before comparing against the obstacle height map.
H_CAM = 3.20          # mounting height (overridden by CLI)
H_TARGET = 1.20       # target plane: torso height of a standing person
YAWS = np.arange(0, 360, 7.5)
TILTS = np.array([4.0, 8.0, 14.0, 22.0, 32.0])


def set_height(h):
    global H_CAM
    H_CAM = float(h)


def mounting_candidates(g, spacing=0.9, inset=0.35, interior=False):
    """Positions where a camera could physically be bolted.

    Default is the wall ring. With interior=True the whole room is offered,
    which models pendant drops or brackets on top of the machines - the upper
    bound on what any 8 cameras at this height could do.
    """
    env = g["envelope"]
    obst = g["obst"]
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])

    if interior:
        region = env
    else:
        # wall ring = envelope cells close to the envelope boundary
        eroded = ndimage.binary_erosion(env, np.ones((3, 3), bool),
                                        iterations=max(1, int(inset / cell)))
        region = env & ~eroded
    iz, ix = np.nonzero(region)
    x = x0 + (ix + 0.5) * cell
    z = z0 + (iz + 0.5) * cell

    # nothing may occupy the mount point up to just below camera height
    datum = float(g["datum"])
    keep = obst[iz, ix] < (datum + H_CAM - 0.30)
    x, z = x[keep], z[keep]

    # thin out to roughly `spacing` apart
    sel = []
    pts = np.stack([x, z], 1)
    order = np.lexsort((pts[:, 1], pts[:, 0]))
    for i in order:
        p = pts[i]
        if not sel or np.min(np.linalg.norm(np.array(sel) - p, axis=1)) >= spacing:
            sel.append(p)
    return np.array(sel)


def build_tables(vs, cands, g, lens, verbose=True):
    """Per-candidate list of visible cells with distance and bearing."""
    nz, nx = g["obst"].shape
    standable = g["standable"]
    flat_standable = standable.ravel()
    tables = []
    t0 = time.time()
    for n, (cx, cz) in enumerate(cands):
        horizon = vs.horizon_range(cx, cz)
        s = vs.s
        ok = s[None, :] <= horizon[:, None]
        px = cx + vs.ca * s
        pz = cz + vs.sa * s
        ix = np.clip(((px - vs.x0) / vs.cell).astype(np.int32), 0, nx - 1)
        iz = np.clip(((pz - vs.z0) / vs.cell).astype(np.int32), 0, nz - 1)
        flat = (iz.astype(np.int64) * nx + ix)[ok]
        dist = np.broadcast_to(s[None, :], ok.shape)[ok]
        ang = np.broadcast_to(vs.angles[:, None], ok.shape)[ok]

        good = flat_standable[flat]
        flat, dist, ang = flat[good], dist[good], ang[good]

        order = np.argsort(dist, kind="stable")
        flat, dist, ang = flat[order], dist[order], ang[order]
        uf, first = np.unique(flat, return_index=True)
        if uf.size < 20:        # mount point sees essentially nothing, drop it
            continue
        tables.append(dict(cell=uf, dist=dist[first], ang=ang[first],
                           x=float(cx), z=float(cz), horizon=horizon))
        if verbose and (n + 1) % 25 == 0:
            print(f"   viewsheds {n+1}/{len(cands)}  {time.time()-t0:.0f}s", flush=True)
    if verbose:
        print(f"   {len(tables)}/{len(cands)} candidates have usable sight lines")
    return tables


def orientation_windows(lens):
    dh = H_CAM - H_TARGET
    half_v = np.radians(lens.vfov) / 2.0
    out = []
    for tilt in TILTS:
        t = np.radians(tilt)
        lo, hi = t - half_v, t + half_v
        d_far = dh / np.tan(lo) if lo > 1e-3 else 1e9
        d_near = dh / np.tan(hi) if hi > 1e-3 else 0.0
        out.append((tilt, max(d_near, 0.0), min(d_far, 1e9)))
    return out


def cell_weight(dist, lens):
    """Value of covering a cell at this distance: full for Observe, partial for Detect."""
    dh = H_CAM - H_TARGET
    slant = np.sqrt(dist ** 2 + dh ** 2)
    pxm = lens.k / np.maximum(slant, 0.1)
    w = np.where(pxm >= 63, 1.0, np.where(pxm >= 25, 0.35, 0.0))
    return w.astype(np.float32)


def greedy(tables, lens, n_cams=N_CAMS, max_range=35.0):
    half_h = np.radians(lens.hfov) / 2.0
    windows = orientation_windows(lens)

    # precompute per-candidate weights
    for t in tables:
        t["w"] = cell_weight(t["dist"], lens)

    chosen = []
    size = max(int(t["cell"].max()) for t in tables) + 1
    cov_w = np.zeros(size, np.float32)      # best weight achieved per cell so far

    for step in range(n_cams):
        best = None
        for ci, t in enumerate(tables):
            gain_base = np.maximum(t["w"] - cov_w[t["cell"]], 0.0)
            if gain_base.size == 0 or gain_base.max() <= 0:
                continue
            for yaw in YAWS:
                da = np.abs(np.angle(np.exp(1j * (t["ang"] - np.radians(yaw)))))
                in_h = da <= half_h
                if not in_h.any():
                    continue
                for tilt, dn, df in windows:
                    sel = in_h & (t["dist"] >= dn) & (t["dist"] <= min(df, max_range))
                    gain = float(gain_base[sel].sum())
                    if best is None or gain > best[0]:
                        best = (gain, ci, yaw, tilt, sel)
        if best is None:
            break
        gain, ci, yaw, tilt, sel = best
        t = tables[ci]
        np.maximum.at(cov_w, t["cell"][sel], t["w"][sel])
        chosen.append(dict(idx=ci, x=t["x"], z=t["z"], yaw=float(yaw), tilt=float(tilt),
                           gain=gain))
        print(f"  cam {step+1}: ({t['x']:6.2f}, {t['z']:6.2f}) yaw {yaw:5.1f} "
              f"tilt {tilt:4.1f}  gain {gain*0.01:6.1f} m2-equiv", flush=True)
    return chosen


def refine(tables, chosen, lens, rounds=3, max_range=35.0):
    """Coordinate descent: re-pick each camera against the others' coverage."""
    half_h = np.radians(lens.hfov) / 2.0
    windows = orientation_windows(lens)
    size = max(int(t["cell"].max()) for t in tables) + 1

    def accumulate(exclude):
        acc = np.zeros(size, np.float32)
        for j, c in enumerate(chosen):
            if j == exclude:
                continue
            t = tables[c["idx"]]
            da = np.abs(np.angle(np.exp(1j * (t["ang"] - np.radians(c["yaw"])))))
            tilt, dn, df = next(w for w in windows if w[0] == c["tilt"])
            sel = (da <= half_h) & (t["dist"] >= dn) & (t["dist"] <= min(df, max_range))
            np.maximum.at(acc, t["cell"][sel], t["w"][sel])
        return acc

    for r in range(rounds):
        moved = 0
        for k in range(len(chosen)):
            acc = accumulate(k)
            best = None
            for ci, t in enumerate(tables):
                gain_base = np.maximum(t["w"] - acc[t["cell"]], 0.0)
                if gain_base.max() <= 0:
                    continue
                for yaw in YAWS:
                    da = np.abs(np.angle(np.exp(1j * (t["ang"] - np.radians(yaw)))))
                    in_h = da <= half_h
                    if not in_h.any():
                        continue
                    for tilt, dn, df in windows:
                        sel = in_h & (t["dist"] >= dn) & (t["dist"] <= min(df, max_range))
                        gain = float(gain_base[sel].sum())
                        if best is None or gain > best[0]:
                            best = (gain, ci, yaw, tilt)
            if best is None:
                continue
            gain, ci, yaw, tilt = best
            t = tables[ci]
            if (ci, yaw, tilt) != (chosen[k]["idx"], chosen[k]["yaw"], chosen[k]["tilt"]):
                moved += 1
            chosen[k] = dict(idx=ci, x=t["x"], z=t["z"], yaw=float(yaw),
                             tilt=float(tilt), gain=gain)
        print(f"  refine round {r+1}: {moved} cameras moved", flush=True)
        if moved == 0:
            break
    return chosen


def evaluate(g, vs, chosen, lens):
    """Final per-cell quality map over the standable floor."""
    shape = g["obst"].shape
    standable = g["standable"]
    pxm_best = np.zeros(shape, np.float32)
    nviews = np.zeros(shape, np.int16)
    per_cam = []
    for c in chosen:
        horizon = vs.horizon_range(c["x"], c["z"])
        mask, pxm = camera_coverage(vs, c, horizon, lens, shape)
        mask &= standable
        pxm = np.where(mask, pxm, 0)
        nviews += mask.astype(np.int16)
        pxm_best = np.maximum(pxm_best, pxm)
        per_cam.append(mask)
    return pxm_best, nviews, per_cam


def report(g, pxm_best, nviews, lens, label=""):
    a = float(g["cell"]) ** 2
    st = g["standable"]
    total = st.sum() * a
    lines = [f"--- {label or lens.name} ---",
             f"standable floor: {total:.1f} m2"]
    seen = ((pxm_best > 0) & st).sum() * a
    lines.append(f"  any view (geometric): {seen:6.1f} m2  {100*seen/total:5.1f}%")
    for name, thr in DORI:
        a_ = ((pxm_best >= thr) & st).sum() * a
        lines.append(f"  {name:<9} >={thr:3d} px/m: {a_:6.1f} m2  {100*a_/total:5.1f}%"
                     f"   (range {lens.dist_for_pxm(thr):4.1f} m)")
    for k in (2, 3):
        a_ = ((nviews >= k) & st).sum() * a
        lines.append(f"  seen by >={k} cameras : {a_:6.1f} m2  {100*a_/total:5.1f}%")
    return "\n".join(lines)


def main():
    lens_key = sys.argv[1] if len(sys.argv) > 1 else "wide120_svga"
    if len(sys.argv) > 2:
        set_height(sys.argv[2])
    tag = f"{lens_key}_h{H_CAM:.1f}"
    lens = LENSES[lens_key]
    g = dict(np.load("grid.npz"))
    datum = float(g["datum"])
    vs = Viewshed(g, h_cam=datum + H_CAM, h_target=datum + H_TARGET, max_range=35.0)
    print(f"mount height {H_CAM:.2f} m above floor (world Y {datum+H_CAM:.2f}), "
          f"target plane {H_TARGET:.2f} m")

    cands = mounting_candidates(g)
    print(f"lens: {lens.name}  (k={lens.k:.0f} px.m, Observe @ {lens.dist_for_pxm(63):.1f} m)")
    print(f"{len(cands)} mounting candidates")

    import os, pickle
    cache = f"viewsheds_h{H_CAM:.1f}.pkl"
    if os.path.exists(cache):
        tables = pickle.load(open(cache, "rb"))
        print(f"loaded {len(tables)} cached viewsheds")
    else:
        t0 = time.time()
        tables = build_tables(vs, cands, g, lens)
        pickle.dump(tables, open(cache, "wb"))
        print(f"viewsheds built in {time.time()-t0:.0f}s")

    print("greedy:")
    chosen = greedy(tables, lens)
    print("refining:")
    chosen = refine(tables, chosen, lens)

    pxm, nviews, per_cam = evaluate(g, vs, chosen, lens)
    print()
    print(report(g, pxm, nviews, lens))

    out = dict(lens=lens_key, h_cam=H_CAM, h_target=H_TARGET,
               cams=[{k: v for k, v in c.items() if k != "idx"} for c in chosen])
    with open(f"plan_{tag}.json", "w") as f:
        json.dump(out, f, indent=2)
    np.savez_compressed(f"cov_{tag}.npz", pxm=pxm, nviews=nviews,
                        per_cam=np.array(per_cam))
    print(f"\nwrote plan_{tag}.json / cov_{tag}.npz")


if __name__ == "__main__":
    main()
