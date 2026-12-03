"""Pack the lab + coverage + camera plans into one compact payload for WebGL.

Geometry is identical across configurations, so it is emitted once; each
configuration only carries its camera list, coverage texture and statistics.
"""
import base64
import io
import json
import os
import sys

import numpy as np
from PIL import Image

from coverage import LENSES, DORI

# ordered ramp: uncovered is an alert hue, the four DORI tiers run dark -> bright
TIER_RGB = {
    0: (170, 62, 58),      # not covered
    1: (41, 68, 120),      # Detect
    2: (38, 122, 138),     # Observe
    3: (78, 166, 95),      # Recognise
    4: (201, 217, 74),     # Identify
}


def tier_map(pxm, standable):
    tier = np.zeros(pxm.shape, np.int8)
    for i, (_, thr) in enumerate(reversed(DORI)):
        tier[(pxm >= thr) & standable] = i + 1
    return tier


def merge_boxes(height, cell, x0, z0, hq=0.25, min_h=0.25):
    """Greedy rectangle decomposition of a quantised height map."""
    q = np.round(height / hq).astype(np.int32)
    q[height < min_h] = 0
    nz, nx = q.shape
    done = np.zeros_like(q, bool)
    boxes = []
    for iz in range(nz):
        ix = 0
        while ix < nx:
            v = q[iz, ix]
            if v == 0 or done[iz, ix]:
                ix += 1
                continue
            w = 1
            while ix + w < nx and q[iz, ix + w] == v and not done[iz, ix + w]:
                w += 1
            d = 1
            while iz + d < nz and np.all(q[iz + d, ix:ix + w] == v) \
                    and not np.any(done[iz + d, ix:ix + w]):
                d += 1
            done[iz:iz + d, ix:ix + w] = True
            boxes.append([round(x0 + ix * cell, 2), round(z0 + iz * cell, 2),
                          round(w * cell, 2), round(d * cell, 2), round(v * hq, 2)])
            ix += w
    return boxes


def tier_png(tier, standable):
    h, w = tier.shape
    img = np.zeros((h, w, 4), np.uint8)
    for t, rgb in TIER_RGB.items():
        m = (tier == t) & standable
        img[m, 0:3] = rgb
        img[m, 3] = 255
    buf = io.BytesIO()
    Image.fromarray(img[::-1]).save(buf, "PNG", optimize=True)
    return base64.b64encode(buf.getvalue()).decode()


def geometry(g):
    datum = float(g["datum"])
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    nx, nz = int(g["nx"]), int(g["nz"])
    hrel = np.maximum(g["obst"] - datum, 0.0)
    hrel[g["obst"] <= 0] = 0.0
    k = 2                                  # coarsen to 0.2 m before merging
    hh, ww = (nz // k) * k, (nx // k) * k
    coarse = hrel[:hh, :ww].reshape(hh // k, k, ww // k, k).max(axis=(1, 3))
    boxes = merge_boxes(coarse, cell * k, x0, z0)
    walls = [b for b in boxes if b[4] >= 4.0]
    stuff = [b for b in boxes if b[4] < 4.0]
    return dict(origin=[round(x0, 2), round(z0, 2)],
                size=[round(nx * cell, 2), round(nz * cell, 2)],
                datum=datum, walls=walls, boxes=stuff,
                floorArea=round(float(g["standable"].sum() * cell ** 2), 1))


def config(g, tag, label=""):
    cov = dict(np.load(f"cov_{tag}.npz"))
    plan = json.load(open(f"plan_{tag}.json"))
    lens = LENSES[plan["lens"]]
    st = g["standable"]
    a = float(g["cell"]) ** 2
    total = float(st.sum() * a)
    tier = tier_map(cov["pxm"], st)

    stats = dict(geom=round(float(((cov["pxm"] > 0) & st).sum() * a), 1))
    for name, thr in DORI:
        stats[name] = round(float(((cov["pxm"] >= thr) & st).sum() * a), 1)
    for kk in (2, 3):
        stats[f"multi{kk}"] = round(float(((cov["nviews"] >= kk) & st).sum() * a), 1)
    stats["blind"] = round(total - stats["geom"], 1)

    return dict(
        tag=tag, lensKey=plan["lens"], lens=lens.name, note=lens.note,
        nCams=len(plan["cams"]), label=label,
        hfov=lens.hfov, vfov=lens.vfov, hpix=lens.hpix,
        ranges={n: round(lens.dist_for_pxm(t), 1) for n, t in DORI},
        hCam=plan["h_cam"], hTarget=plan["h_target"],
        layout=plan.get("layout", "positions optimised freely along the walls"),
        cams=[dict(x=round(c["x"], 2), z=round(c["z"], 2), yaw=c["yaw"],
                   tilt=c["tilt"], name=c.get("name", "")) for c in plan["cams"]],
        tex=tier_png(tier, st), stats=stats)


def curve(path):
    """Coverage vs camera count, if the howmany study has been run."""
    if not os.path.exists(path):
        return None
    rows = json.load(open(path))
    return [dict(n=r["n"], geom=round(r["geom"], 1),
                 Observe=round(r["Observe"], 1),
                 Recognise=round(r["Recognise"], 1)) for r in rows]


if __name__ == "__main__":
    # each arg is "tag" or "tag=Label shown on the tab"
    tags = [a.split("=", 1) if "=" in a else [a, ""] for a in sys.argv[1:]]
    g = dict(np.load("grid.npz"))
    payload = dict(geom=geometry(g), tiers=TIER_RGB,
                   dori={n: t for n, t in DORI},
                   curve=curve("howmany_stock_uxga_h2.6.json"),
                   configs=[config(g, t, lbl) for t, lbl in tags])
    json.dump(payload, open("web_payload.json", "w"), separators=(",", ":"))
    kb = os.path.getsize("web_payload.json") / 1024
    print(f"{len(payload['geom']['boxes'])} boxes + {len(payload['geom']['walls'])} walls, "
          f"{len(tags)} configs -> web_payload.json {kb:.0f} KB")
