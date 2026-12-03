"""Fixed symmetric layout: one camera per corner + one at each wall midpoint.

Positions are pinned by the room geometry and all share one mount height; only
yaw and tilt are optimised. If an ideal position lands inside a cabinet the
nearest mountable cell on the same wall is used instead.
"""
import json
import sys

import numpy as np
from scipy import ndimage

import place
from coverage import LENSES, DORI, Viewshed, camera_coverage

YAWS = np.arange(0, 360, 2.5)
TILTS = np.arange(2.0, 56.1, 2.0)


def hall_rect(g):
    """Interior bounding rectangle of the envelope, in world coordinates."""
    env = g["envelope"]
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    iz, ix = np.nonzero(env)
    return (x0 + ix.min() * cell, x0 + ix.max() * cell,
            z0 + iz.min() * cell, z0 + iz.max() * cell)


def ideal_positions(g, inset=0.35):
    xmin, xmax, zmin, zmax = hall_rect(g)
    xa, xb = xmin + inset, xmax - inset
    za, zb = zmin + inset, zmax - inset
    xm, zm = (xa + xb) / 2, (za + zb) / 2
    return [
        ("SW corner", xa, za), ("S wall", xm, za), ("SE corner", xb, za),
        ("E wall", xb, zm), ("NE corner", xb, zb), ("N wall", xm, zb),
        ("NW corner", xa, zb), ("W wall", xa, zm),
    ]


def mountable_mask(g, h_cam, inset=0.35):
    """Envelope cells near a wall with nothing occupying the bracket height."""
    env = g["envelope"]
    cell = float(g["cell"])
    eroded = ndimage.binary_erosion(env, np.ones((3, 3), bool),
                                    iterations=max(1, int(1.2 / cell)))
    ring = env & ~eroded
    clear = g["obst"] < (float(g["datum"]) + h_cam - 0.30)
    return ring & clear


def snap(g, mask, vs, x, z, max_search=4.0, step=0.5):
    """Best mountable cell near (x, z).

    The nearest free cell is not always usable - a corner can be free at bracket
    height yet still stare straight into a cabinet. So the candidates within
    max_search are ranked by how much standable floor each actually sees, with a
    mild preference for staying close to the ideal position.
    """
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    iz, ix = np.nonzero(mask)
    wx = x0 + (ix + 0.5) * cell
    wz = z0 + (iz + 0.5) * cell
    d = np.hypot(wx - x, wz - z)
    near = np.nonzero(d <= max_search)[0]
    if len(near) == 0:
        return None, float(d.min()), 0

    # thin the candidates so we only pay for a handful of viewsheds
    chosen = []
    for k in near[np.argsort(d[near])]:
        p = np.array([wx[k], wz[k]])
        if not chosen or min(np.hypot(*(np.array([[wx[c], wz[c]] for c in chosen])
                                        - p).T)) >= step:
            chosen.append(k)
        if len(chosen) >= 22:
            break

    best = None
    for k in chosen:
        t = build_table(vs, g, float(wx[k]), float(wz[k]))
        seen = len(t["cell"])
        # 2% of the visible-cell count per metre of drift keeps ties near the ideal
        score = seen * (1.0 - 0.02 * d[k])
        if best is None or score > best[0]:
            best = (score, k, seen, t)
    _, k, seen, t = best
    return (float(wx[k]), float(wz[k])), float(d[k]), seen, t


def build_table(vs, g, x, z):
    """Visible standable cells from one position, with distance and bearing."""
    nz, nx = g["obst"].shape
    flat_st = g["standable"].ravel()
    horizon = vs.horizon_range(x, z)
    s = vs.s
    ok = s[None, :] <= horizon[:, None]
    px = x + vs.ca * s
    pz = z + vs.sa * s
    ix = np.clip(((px - vs.x0) / vs.cell).astype(np.int32), 0, nx - 1)
    iz = np.clip(((pz - vs.z0) / vs.cell).astype(np.int32), 0, nz - 1)
    flat = (iz.astype(np.int64) * nx + ix)[ok]
    dist = np.broadcast_to(s[None, :], ok.shape)[ok]
    ang = np.broadcast_to(vs.angles[:, None], ok.shape)[ok]
    good = flat_st[flat]
    flat, dist, ang = flat[good], dist[good], ang[good]
    order = np.argsort(dist, kind="stable")
    flat, dist, ang = flat[order], dist[order], ang[order]
    uf, first = np.unique(flat, return_index=True)
    return dict(cell=uf, dist=dist[first], ang=ang[first], horizon=horizon,
                x=x, z=z)


def windows(lens, h_cam, h_target):
    dh = h_cam - h_target
    half_v = np.radians(lens.vfov) / 2.0
    out = []
    for tilt in TILTS:
        t = np.radians(tilt)
        lo, hi = t - half_v, t + half_v
        d_far = dh / np.tan(lo) if lo > 1e-3 else 1e9
        d_near = dh / np.tan(hi) if hi > 1e-3 else 0.0
        out.append((float(tilt), max(d_near, 0.0), min(d_far, 1e9)))
    return out


def optimise(tables, lens, h_cam, h_target, g, rounds=6, restarts=8,
             max_range=35.0, seed=0):
    """Coordinate descent on yaw/tilt with the positions held fixed.

    Coordinate descent on a non-convex objective is initialisation-sensitive -
    different starting aims converge to visibly different layouts - so several
    restarts are run and the best total coverage wins.
    """
    half_h = np.radians(lens.hfov) / 2.0
    wins = windows(lens, h_cam, h_target)
    for t in tables:
        t["w"] = place.cell_weight(t["dist"], lens)
    seen_any = [t for t in tables if t["cell"].size]
    if not seen_any:
        raise RuntimeError("no camera position sees any floor")
    size = max(int(t["cell"].max()) for t in seen_any) + 1

    def sel_of(t, yaw, w):
        da = np.abs(np.angle(np.exp(1j * (t["ang"] - np.radians(yaw)))))
        return (da <= half_h) & (t["dist"] >= w[1]) & (t["dist"] <= min(w[2], max_range))

    def accumulate(aim, exclude=-1):
        acc = np.zeros(size, np.float32)
        for j, (t, a) in enumerate(zip(tables, aim)):
            if j == exclude or t["cell"].size == 0:
                continue
            w = next(x for x in wins if x[0] == a["tilt"])
            s = sel_of(t, a["yaw"], w)
            np.maximum.at(acc, t["cell"][s], t["w"][s])
        return acc

    def score(aim):
        return float(accumulate(aim).sum())

    # bearing from each camera to the centroid of the standable floor
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    iz, ix = np.nonzero(g["standable"])
    cxw = x0 + ix.mean() * cell
    czw = z0 + iz.mean() * cell

    rng = np.random.default_rng(seed)
    inits = []
    for tilt0 in (8.0, 20.0, 34.0):
        inits.append([dict(yaw=float(np.degrees(np.arctan2(czw - t["z"],
                                                           cxw - t["x"])) % 360),
                           tilt=float(TILTS[np.argmin(abs(TILTS - tilt0))]))
                      for t in tables])
    while len(inits) < restarts:
        inits.append([dict(yaw=float(rng.choice(YAWS)), tilt=float(rng.choice(TILTS)))
                      for _ in tables])

    best_aim, best_score = None, -1.0
    for n, aim in enumerate(inits):
        for r in range(rounds):
            moved = 0
            for k, t in enumerate(tables):
                if t["cell"].size == 0:
                    continue
                acc = accumulate(aim, exclude=k)
                gain_base = np.maximum(t["w"] - acc[t["cell"]], 0.0)
                pick = None
                for yaw in YAWS:
                    da = np.abs(np.angle(np.exp(1j * (t["ang"] - np.radians(yaw)))))
                    in_h = da <= half_h
                    if not in_h.any():
                        continue
                    for w in wins:
                        s = in_h & (t["dist"] >= w[1]) & \
                            (t["dist"] <= min(w[2], max_range))
                        gval = float(gain_base[s].sum())
                        if pick is None or gval > pick[0]:
                            pick = (gval, float(yaw), w[0])
                if pick and (pick[1], pick[2]) != (aim[k]["yaw"], aim[k]["tilt"]):
                    aim[k] = dict(yaw=pick[1], tilt=pick[2])
                    moved += 1
            if moved == 0:
                break
        sc = score(aim)
        print(f"  restart {n+1}/{len(inits)}: score {sc*0.01:7.1f} m2-equiv"
              + ("  <- best" if sc > best_score else ""), flush=True)
        if sc > best_score:
            best_aim, best_score = [dict(a) for a in aim], sc
    return best_aim


def run(lens_key, h_cam, verbose=True):
    lens = LENSES[lens_key]
    g = dict(np.load("grid.npz"))
    datum = float(g["datum"])
    h_target = place.H_TARGET
    vs = Viewshed(g, h_cam=datum + h_cam, h_target=datum + h_target, max_range=35.0)

    mask = mountable_mask(g, h_cam)
    names, tables, used = [], [], []
    for name, ix, iz in ideal_positions(g):
        got = snap(g, mask, vs, ix, iz)
        if got[0] is None:
            print(f"  !! {name}: no mountable cell within 2.5 m of "
                  f"({ix:.1f}, {iz:.1f})")
            continue
        pos, d, seen, t = got
        if seen < 20:
            print(f"  !! {name} at ({pos[0]:.2f}, {pos[1]:.2f}) sees almost "
                  f"nothing ({seen} cells) - wall is boxed in here")
        names.append(name)
        used.append((pos[0], pos[1], ix, iz, d, seen))
        tables.append(t)

    if verbose:
        print(f"\n{lens.name}, all 8 at {h_cam:.1f} m above the floor")
        print(f"  {'position':<10} {'ideal':>16}  {'used':>16}  shift  visible m2")
        for n, (x, z, ix, iz, d, seen) in zip(names, used):
            print(f"  {n:<10} ({ix:6.2f},{iz:6.2f})  ({x:6.2f},{z:6.2f})  "
                  f"{d:4.2f} m  {seen*0.01:7.1f}")

    aim = optimise(tables, lens, h_cam, h_target, g)

    cams = [dict(x=t["x"], z=t["z"], yaw=a["yaw"], tilt=a["tilt"], name=n)
            for t, a, n in zip(tables, aim, names)]
    pxm, nviews, _ = place.evaluate(g, vs, cams, lens)
    return g, lens, cams, pxm, nviews


if __name__ == "__main__":
    lens_key = sys.argv[1] if len(sys.argv) > 1 else "stock_uxga"
    heights = [float(a) for a in sys.argv[2:]] or [2.6]
    g0 = dict(np.load("grid.npz"))
    a = float(g0["cell"]) ** 2
    total = g0["standable"].sum() * a
    results = []
    for h in heights:
        g, lens, cams, pxm, nviews = run(lens_key, h)
        st = g["standable"]
        row = dict(h=h, geom=100 * float(((pxm > 0) & st).sum() * a) / total)
        for nm, thr in DORI:
            row[nm] = 100 * float(((pxm >= thr) & st).sum() * a) / total
        row["multi2"] = 100 * float(((nviews >= 2) & st).sum() * a) / total
        results.append((row, cams, pxm, nviews))
        print(f"\n  => {h:.1f} m: geom {row['geom']:.1f}%  "
              + "  ".join(f"{nm[:5]} {row[nm]:.1f}%" for nm, _ in DORI)
              + f"  2cam {row['multi2']:.1f}%\n", flush=True)

    best = max(results, key=lambda r: r[0]["geom"])
    row, cams, pxm, nviews = best
    tag = f"{lens_key}_fixed8_h{row['h']:.1f}"
    json.dump(dict(lens=lens_key, h_cam=row["h"], h_target=place.H_TARGET,
                   layout="4 corners + 4 wall midpoints", cams=cams),
              open(f"plan_{tag}.json", "w"), indent=2)
    np.savez_compressed(f"cov_{tag}.npz", pxm=pxm, nviews=nviews)
    print(f"best height {row['h']:.1f} m -> plan_{tag}.json / cov_{tag}.npz")
    json.dump([r[0] for r in results], open(f"fixed8_{lens_key}.json", "w"), indent=2)
