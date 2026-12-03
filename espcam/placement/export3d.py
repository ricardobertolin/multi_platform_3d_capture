"""Build 3D artefacts: a GLB with coverage + camera frusta, and PNG renders."""
import json
import sys

import numpy as np
import trimesh

from coverage import LENSES, DORI
from lab_grid import load_mesh

# one source of truth for the tier ramp, shared with the plan figure and viewer
from prep_web import TIER_RGB, tier_map       # noqa: E402

CAM_RGB = (235, 120, 40)


def coverage_mesh(g, tier, y):
    """One vertex-coloured quad per standable cell, floating just above the slab."""
    st = g["standable"]
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    iz, ix = np.nonzero(st)
    n = len(iz)
    cx = x0 + ix * cell
    cz = z0 + iz * cell
    c = cell * 0.5
    corners = np.array([[0, 0], [cell, 0], [cell, cell], [0, cell]])
    V = np.zeros((n * 4, 3), np.float32)
    for k, (dx, dz) in enumerate(corners):
        V[k::4, 0] = cx + dx
        V[k::4, 1] = y
        V[k::4, 2] = cz + dz
    base = np.arange(n) * 4
    # wound so the normal points up (+Y), otherwise the quads are backface-culled
    F = np.concatenate([
        np.stack([base, base + 2, base + 1], 1),
        np.stack([base, base + 3, base + 2], 1)], 0)
    t = tier[iz, ix]
    col = np.array([TIER_RGB[int(v)] for v in t], np.uint8)
    VC = np.repeat(col, 4, axis=0)
    VC = np.concatenate([VC, np.full((len(VC), 1), 235, np.uint8)], 1)
    m = trimesh.Trimesh(vertices=V, faces=F, vertex_colors=VC, process=False)
    return m


def exit_room(ox, oz, dx, dz, rect):
    """Distance at which a ray leaves the hall rectangle."""
    x0, x1, z0, z1 = rect
    t = np.inf
    if abs(dx) > 1e-6:
        t = min(t, max((x0 - ox) / dx, (x1 - ox) / dx))
    if abs(dz) > 1e-6:
        t = min(t, max((z0 - oz) / dz, (z1 - oz) / dz))
    return t


def frustum_mesh(cam, lens, datum, h_cam, h_target, max_d, color=CAM_RGB, rect=None):
    """Thin triangular 'blades' tracing the four FOV edge rays down to the plane."""
    o = np.array([cam["x"], datum + h_cam, cam["z"]], float)
    yaw = np.radians(cam["yaw"])
    tilt = np.radians(cam["tilt"])
    hh = np.radians(lens.hfov) / 2
    hv = np.radians(lens.vfov) / 2

    pts = []
    for sh in (-1, 1):
        for sv in (-1, 1):
            a = yaw + sh * hh
            dep = tilt + sv * hv              # depression below horizontal
            d = np.array([np.cos(a) * np.cos(dep), -np.sin(dep), np.sin(a) * np.cos(dep)])
            dh = h_cam - h_target
            # ray that never reaches the target plane: just stub it out, otherwise
            # the frustum shoots off through the roof and out of the building
            t = dh / -d[1] if d[1] < -1e-4 else max_d * 0.25
            t = min(t, max_d)
            if rect is not None:
                t = min(t, exit_room(o[0], o[2], d[0], d[2], rect))
            pts.append(o + d * t)
    pts = np.array(pts)                        # 4 corners, order (-h-v, -h+v, +h-v, +h+v)
    quad = pts[[0, 1, 3, 2]]

    V, F = [], []
    def seg(a, b, w=0.025):
        i = len(V)
        up = np.array([0, w, 0])
        V.extend([a - up, a + up, b + up, b - up])
        F.extend([[i, i + 1, i + 2], [i, i + 2, i + 3]])

    for p in quad:
        seg(o, p)
    for i in range(4):
        seg(quad[i], quad[(i + 1) % 4])

    V = np.array(V, np.float32)
    F = np.array(F, np.int32)
    VC = np.tile(np.array(list(color) + [255], np.uint8), (len(V), 1))
    return trimesh.Trimesh(vertices=V, faces=F, vertex_colors=VC, process=False)


def camera_body(cam, datum, h_cam, size=0.22):
    b = trimesh.creation.box(extents=[size, size, size])
    b.apply_translation([cam["x"], datum + h_cam, cam["z"]])
    b.visual.vertex_colors = np.tile(np.array([255, 255, 255, 255], np.uint8),
                                     (len(b.vertices), 1))
    return b


def build(tag, with_lab=True):
    g = dict(np.load("grid.npz"))
    cov = dict(np.load(f"cov_{tag}.npz"))
    plan = json.load(open(f"plan_{tag}.json"))
    lens = LENSES[plan["lens"]]
    datum = float(g["datum"])
    tier = tier_map(cov["pxm"], g["standable"])

    parts = {}
    parts["coverage"] = coverage_mesh(g, tier, datum + 0.03)
    # draw the cone out to Observe range, capped so it stays inside the hall
    max_d = min(lens.dist_for_pxm(63), 16.0)
    cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
    rect = (x0, x0 + int(g["nx"]) * cell, z0, z0 + int(g["nz"]) * cell)
    for i, c in enumerate(plan["cams"], 1):
        parts[f"frustum_{i}"] = frustum_mesh(c, lens, datum, plan["h_cam"],
                                             plan["h_target"], max_d, rect=rect)
        parts[f"cam_{i}"] = camera_body(c, datum, plan["h_cam"])

    scene = trimesh.Scene(parts)
    if with_lab:
        lab = load_mesh()
        scene.add_geometry(lab, geom_name="lab")
    out = f"lab_cameras_{tag}.glb"
    scene.export(out)
    print(f"wrote {out}")
    return scene, g, plan, lens, tier


if __name__ == "__main__":
    build(sys.argv[1] if len(sys.argv) > 1 else "wide120_svga_h4.5")
