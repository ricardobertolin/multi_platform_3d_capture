"""
HoloScan: build a colored 3D model of a room from the HoloLens spatial mesh + photos with camera poses.

POST /scan  (JSON, "mode"):
  start   {"name": "20261111_150000"}                 -> {"session": name}
  photo   {"session", "index", "image": b64 jpg, "has_pose", "camera_to_world": [16], "projection": [16],
           "head_position": [3], "head_rotation": [4 xyzw], "width", "height"}   (matrices row-major, Unity)
  finish  {"session", "vertices": [x,y,z,...], "triangles": [i,j,k,...]}  -> builds the model
  cancel  {"session"}  -> deletes the scan folder

Output: scans/<name>/model.glb (open with Windows 3D Viewer / Blender), model.ply (MeshLab, CloudCompare),
photos/*.jpg, poses.json, mesh_raw.npz.

Coloring: every mesh vertex is projected into every photo; the best photo (close, facing the surface,
near the image center, not hidden behind something closer - coarse depth test) gives its color.
Coordinates are converted from Unity (left-handed, Y up) to glTF/PLY (right-handed, Y up) by flipping Z.
Privacy: room photos are stored on this PC in scans/ (git-ignored). "cancel scan" deletes them.
"""

import base64
import io
import json
import os
import shutil
import struct
import time

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SCANS_DIR = os.path.join(HERE, "scans")
MAX_DIST = 4.5          # m: photos farther than this from a surface don't color it
DEPTH_TOLERANCE = 0.08  # m: occlusion test tolerance
DEPTH_GRID = (96, 54)   # coarse depth buffer per photo (w, h)


def _dir(session: str) -> str:
    safe = "".join(ch for ch in session if ch.isalnum() or ch in "_-")
    if not safe:
        raise ValueError("bad session name")
    return os.path.join(SCANS_DIR, safe)


def handle(req: dict, *, log) -> dict:
    mode = req.get("mode")
    if mode == "start":
        name = req.get("name") or time.strftime("%Y%m%d_%H%M%S")
        d = _dir(name)
        os.makedirs(os.path.join(d, "photos"), exist_ok=True)
        with open(os.path.join(d, "poses.json"), "w") as f:
            json.dump([], f)
        log(f"[scan] started {name}")
        return {"session": name, "path": d}

    d = _dir(req.get("session", ""))
    if not os.path.isdir(d):
        raise ValueError(f"unknown scan session '{req.get('session')}'")

    if mode == "photo":
        idx = int(req.get("index", 0))
        name = f"{idx:04d}.jpg"
        with open(os.path.join(d, "photos", name), "wb") as f:
            f.write(base64.b64decode(req["image"]))
        poses_path = os.path.join(d, "poses.json")
        with open(poses_path) as f:
            poses = json.load(f)
        poses.append({k: req.get(k) for k in ("index", "has_pose", "camera_to_world", "projection",
                                                "head_position", "head_rotation", "width", "height")} | {"file": name})
        with open(poses_path, "w") as f:
            json.dump(poses, f)
        return {"session": req["session"], "message": f"photo {idx}"}

    if mode == "cancel":
        shutil.rmtree(d, ignore_errors=True)
        log(f"[scan] cancelled and deleted {req['session']}")
        return {"session": req["session"], "message": "deleted"}

    if mode == "finish":
        t0 = time.perf_counter()
        V = np.asarray(req.get("vertices") or [], dtype=np.float32).reshape(-1, 3)
        F = np.asarray(req.get("triangles") or [], dtype=np.int64).reshape(-1, 3)
        if len(V) == 0 or len(F) == 0:
            raise ValueError("empty room mesh - walk around a bit longer before finishing")
        np.savez_compressed(os.path.join(d, "mesh_raw.npz"), vertices=V, triangles=F)
        msg = build_model(d, log)
        log(f"[scan] finished {req['session']}: {msg}")
        rel = os.path.relpath(os.path.join(d, "model.glb"), os.path.dirname(HERE))
        return {"session": req["session"], "path": rel, "message": msg}

    raise ValueError(f"unknown scan mode '{mode}'")


# ---------------------------------------------------------------------------------------------- pipeline

CROP_MARGIN = 1.6        # m around the walked path (horizontal) kept in the model
CROP_BELOW = 2.3         # m below the lowest head position (floor)
CROP_ABOVE = 1.4         # m above the highest head position (ceiling)
TARGET_EDGE = 0.025      # m: subdivide until edges are about this long (sharper colors)
MAX_VERTICES = 1_500_000


def build_model(d: str, log) -> str:
    """mesh_raw.npz + photos + poses.json -> model.glb / model.ply. Re-runnable on old scans."""
    t0 = time.perf_counter()
    z = np.load(os.path.join(d, "mesh_raw.npz"))
    V, F = z["vertices"].astype(np.float64), z["triangles"].astype(np.int64)
    with open(os.path.join(d, "poses.json")) as f:
        poses = json.load(f)
    n_raw = len(V)

    V, F = crop_to_path(V, F, poses)                 # 3. only the room you walked through
    V, F = subdivide(V, F, TARGET_EDGE, MAX_VERTICES)  # 1. small triangles -> sharp colors
    colors, from_photo = color_vertices(V, F, poses, os.path.join(d, "photos"), log)
    colored = int(from_photo.sum())
    filled = fill_holes(F, colors, from_photo)  # 2. no gray holes

    # Unity (left-handed) -> right-handed: flip Z and the triangle winding.
    Vr = V.astype(np.float32).copy()
    Vr[:, 2] *= -1
    Fr = F[:, [0, 2, 1]]
    write_ply(os.path.join(d, "model.ply"), Vr, Fr, colors)
    write_glb(os.path.join(d, "model.glb"), Vr, Fr, colors)
    secs = time.perf_counter() - t0
    size = V.max(axis=0) - V.min(axis=0)
    return (f"{len(V)} vertices ({n_raw} raw), {len(F)} triangles, {len(poses)} photos, "
            f"{100 * colored / max(1, len(V)):.0f}% from photos + {100 * filled / max(1, len(V)):.0f}% filled, "
            f"size {size[0]:.1f} x {size[1]:.1f} x {size[2]:.1f} m, {secs:.0f} s")


def crop_to_path(V, F, poses):
    """Keep only geometry near where the user walked (camera positions) - drops other rooms seen through doors."""
    cams = []
    for p in poses:
        if p.get("has_pose") and p.get("camera_to_world"):
            cams.append(np.array(p["camera_to_world"], dtype=np.float64).reshape(4, 4)[:3, 3])
        elif p.get("head_position"):
            cams.append(np.array(p["head_position"], dtype=np.float64))
    if not cams:
        return V, F
    C = np.array(cams)
    keep = np.zeros(len(V), dtype=bool)
    xz = V[:, [0, 2]]
    for c in C[:, [0, 2]]:
        keep |= np.sum((xz - c) ** 2, axis=1) <= CROP_MARGIN ** 2
    keep &= (V[:, 1] >= C[:, 1].min() - CROP_BELOW) & (V[:, 1] <= C[:, 1].max() + CROP_ABOVE)
    Fk = F[keep[F].all(axis=1)]
    used = np.unique(Fk)
    remap = np.full(len(V), -1, dtype=np.int64)
    remap[used] = np.arange(len(used))
    return V[used], remap[Fk]


def subdivide(V, F, target_edge, max_vertices):
    """Midpoint subdivision (each triangle -> 4) until edges ~target_edge or the vertex budget is reached."""
    while True:
        e = np.concatenate([F[:, [0, 1]], F[:, [1, 2]], F[:, [2, 0]]])
        mean_edge = np.linalg.norm(V[e[:, 0]] - V[e[:, 1]], axis=1).mean()
        if mean_edge <= target_edge * 1.5 or len(V) + len(e) // 2 > max_vertices:
            return V, F
        es = np.sort(e, axis=1)
        uniq, inv = np.unique(es, axis=0, return_inverse=True)
        inv = inv.ravel()
        mids = (V[uniq[:, 0]] + V[uniq[:, 1]]) / 2
        base = len(V)
        n = len(F)
        m01, m12, m20 = base + inv[:n], base + inv[n:2 * n], base + inv[2 * n:]
        a, b, c = F[:, 0], F[:, 1], F[:, 2]
        F = np.concatenate([np.c_[a, m01, m20], np.c_[m01, b, m12], np.c_[m20, m12, c], np.c_[m01, m12, m20]])
        V = np.concatenate([V, mids])


def fill_holes(F, colors, colored_mask, iterations=60):
    """Give vertices no photo saw the average color of their colored neighbours (spreads inward)."""
    known = colored_mask.copy()
    e = np.concatenate([F[:, [0, 1]], F[:, [1, 2]], F[:, [2, 0]]])
    e = np.concatenate([e, e[:, ::-1]])
    filled = 0
    for _ in range(iterations):
        if known.all():
            break
        src_known = known[e[:, 1]] & ~known[e[:, 0]]
        if not src_known.any():
            break
        sums = np.zeros_like(colors, dtype=np.float64)
        cnt = np.zeros(len(colors))
        np.add.at(sums, e[src_known, 0], colors[e[src_known, 1]])
        np.add.at(cnt, e[src_known, 0], 1)
        new = cnt > 0
        colors[new] = (sums[new] / cnt[new, None]).astype(colors.dtype)
        known |= new
        filled += int(new.sum())
    return filled




# ---------------------------------------------------------------------------------------------- coloring

def _camera(pose: dict):
    """Return (world_to_cam 4x4, projection 4x4, cam_pos) - locatable camera convention (looks down -Z)."""
    w, h = pose.get("width") or 1280, pose.get("height") or 720
    if pose.get("has_pose") and pose.get("camera_to_world") and pose.get("projection"):
        c2w = np.array(pose["camera_to_world"], dtype=np.float64).reshape(4, 4)
        proj = np.array(pose["projection"], dtype=np.float64).reshape(4, 4)
        return np.linalg.inv(c2w), proj, c2w[:3, 3]
    # Fallback: head pose, ~64 deg horizontal field of view.
    x, y, z, qw = pose["head_rotation"]
    R = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * qw), 2 * (x * z + y * qw)],
                  [2 * (x * y + z * qw), 1 - 2 * (x * x + z * z), 2 * (y * z - x * qw)],
                  [2 * (x * z - y * qw), 2 * (y * z + x * qw), 1 - 2 * (x * x + y * y)]])
    pos = np.array(pose["head_position"], dtype=np.float64)
    c2w = np.eye(4)
    c2w[:3, :3] = R @ np.diag([1, 1, -1])  # Unity camera looks +Z; locatable convention -Z
    c2w[:3, 3] = pos
    f = 1 / np.tan(np.radians(32))
    proj = np.zeros((4, 4))
    proj[0, 0], proj[1, 1] = f, f * w / h
    proj[2, 2], proj[2, 3], proj[3, 2] = -1.0, -0.2, -1.0
    return np.linalg.inv(c2w), proj, pos


def _vertex_normals(V, F):
    fn = np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]])
    n = np.zeros_like(V, dtype=np.float64)
    for k in range(3):
        np.add.at(n, F[:, k], fn)
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-9
    return n


def sharpness(img):
    """Variance of the Laplacian on a small grayscale copy: low = blurry (motion blur, out of focus)."""
    g = img.mean(axis=2)
    step = max(1, g.shape[1] // 320)
    g = g[::step, ::step]
    lap = 4 * g[1:-1, 1:-1] - g[:-2, 1:-1] - g[2:, 1:-1] - g[1:-1, :-2] - g[1:-1, 2:]
    return float(lap.var())


BLUR_REJECT = 0.4       # photos sharper than BLUR_REJECT x the median are used
SATURATED = 0.96        # pixels this bright (lamps, windows, reflections) carry almost no color information
BLEND_POWER = 3.0       # how strongly the best photos dominate the blend (higher = less blending)


def color_vertices(V, F, poses, photo_dir, log):
    """Color each vertex from ALL photos that see it, weighted (close, facing, centered, sharp), after
    discarding blurry photos and normalizing each photo's brightness / white balance. Blown-out pixels
    (looking into a light) are ignored. Returns (colors, mask of vertices colored from photos)."""
    N = len(V)
    Vh = np.c_[V.astype(np.float64), np.ones(N)]
    normals = _vertex_normals(V.astype(np.float64), F)

    # Pass 1: load photos, measure sharpness and average color (for blur rejection + normalization).
    shots = []
    for pose in poses:
        path = os.path.join(photo_dir, pose["file"])
        if os.path.exists(path):
            img = np.asarray(Image.open(path).convert("RGB"), dtype=np.float32) / 255.0
            ok = img.max(axis=2) < SATURATED
            mean = img[ok].mean(axis=0) if ok.any() else img.reshape(-1, 3).mean(axis=0)
            shots.append((pose, path, sharpness(img), mean))
            del img
    if not shots:
        return np.full((N, 3), 0.5, dtype=np.float32), np.zeros(N, dtype=bool)
    sharp_med = float(np.median([s[2] for s in shots]))
    target = np.median(np.array([s[3] for s in shots]), axis=0)
    used = [s for s in shots if s[2] >= BLUR_REJECT * sharp_med]
    log(f"[scan] {len(shots) - len(used)} of {len(shots)} photos discarded as blurry")

    acc = np.zeros((N, 3))
    wsum = np.zeros(N)
    for pose, path, sharp, mean in used:
        img = np.asarray(Image.open(path).convert("RGB"), dtype=np.float32) / 255.0
        H, W = img.shape[:2]
        gain = np.clip((target / np.maximum(mean, 1e-3)) ** 0.8, 0.6, 1.7)  # brightness + white balance
        w2c, proj, cam_pos = _camera(pose)
        pc = Vh @ w2c.T
        valid = pc[:, 2] < -0.05
        clip = pc @ proj.T
        wq = np.where(np.abs(clip[:, 3]) < 1e-9, 1e-9, clip[:, 3])
        ndc = clip[:, :2] / wq[:, None]
        valid &= (np.abs(ndc[:, 0]) <= 1) & (np.abs(ndc[:, 1]) <= 1)
        to_cam = cam_pos - V
        dist = np.linalg.norm(to_cam, axis=1)
        valid &= dist < MAX_DIST
        if not valid.any():
            continue
        # coarse depth buffer: keep only the closest surface per screen cell (occlusion)
        gx = np.clip(((ndc[:, 0] * 0.5 + 0.5) * DEPTH_GRID[0]).astype(int), 0, DEPTH_GRID[0] - 1)
        gy = np.clip(((ndc[:, 1] * 0.5 + 0.5) * DEPTH_GRID[1]).astype(int), 0, DEPTH_GRID[1] - 1)
        depth = np.full(DEPTH_GRID[0] * DEPTH_GRID[1], np.inf)
        cell = gy * DEPTH_GRID[0] + gx
        np.minimum.at(depth, cell[valid], dist[valid])
        valid &= dist <= depth[cell] + DEPTH_TOLERANCE
        idx = np.nonzero(valid)[0]
        if len(idx) == 0:
            continue
        facing = np.abs(np.sum(normals[idx] * (to_cam[idx] / (dist[idx, None] + 1e-9)), axis=1))
        center = 1 - 0.5 * (ndc[idx, 0] ** 2 + ndc[idx, 1] ** 2) / 2
        score = facing * center / (0.5 + dist[idx]) * min(1.0, sharp / sharp_med)
        px = np.clip(((ndc[idx, 0] * 0.5 + 0.5) * (W - 1)).round().astype(int), 0, W - 1)
        py = np.clip(((1 - (ndc[idx, 1] * 0.5 + 0.5)) * (H - 1)).round().astype(int), 0, H - 1)
        col = img[py, px]
        score = np.where(col.max(axis=1) >= SATURATED, score * 0.02, score)  # looking into a light
        w = score ** BLEND_POWER
        acc[idx] += np.clip(col * gain, 0, 1) * w[:, None]
        wsum[idx] += w
    colored = wsum > 1e-12
    colors = np.full((N, 3), 0.5, dtype=np.float32)
    colors[colored] = (acc[colored] / wsum[colored, None]).astype(np.float32)
    log(f"[scan] colored {int(colored.sum())}/{N} vertices from {len(used)} photos (blend + normalized)")
    return colors, colored


# ---------------------------------------------------------------------------------------------- writers

def write_ply(path, V, F, colors):
    c8 = (np.clip(colors, 0, 1) * 255).astype(np.uint8)
    header = (f"ply\nformat binary_little_endian 1.0\ncomment HoloScan room model\n"
              f"element vertex {len(V)}\nproperty float x\nproperty float y\nproperty float z\n"
              f"property uchar red\nproperty uchar green\nproperty uchar blue\n"
              f"element face {len(F)}\nproperty list uchar int vertex_indices\nend_header\n")
    vdt = np.dtype([("x", "<f4"), ("y", "<f4"), ("z", "<f4"), ("r", "u1"), ("g", "u1"), ("b", "u1")])
    va = np.empty(len(V), dtype=vdt)
    va["x"], va["y"], va["z"] = V[:, 0], V[:, 1], V[:, 2]
    va["r"], va["g"], va["b"] = c8[:, 0], c8[:, 1], c8[:, 2]
    fdt = np.dtype([("n", "u1"), ("i", "<i4", (3,))])
    fa = np.empty(len(F), dtype=fdt)
    fa["n"] = 3
    fa["i"] = F.astype(np.int32)
    with open(path, "wb") as f:
        f.write(header.encode("ascii"))
        f.write(va.tobytes())
        f.write(fa.tobytes())


def write_glb(path, V, F, colors):
    """Minimal glTF 2.0 binary: one mesh with vertex colors, unlit material (shows the photo colors as-is)."""
    pos = V.astype(np.float32).tobytes()
    col = np.clip(colors, 0, 1).astype(np.float32).tobytes()
    idx = F.astype(np.uint32).ravel().tobytes()
    def pad(b):
        return b + b"\x00" * ((4 - len(b) % 4) % 4)
    bin_data = pad(pos) + pad(col) + pad(idx)
    o_col = len(pad(pos))
    o_idx = o_col + len(pad(col))
    gltf = {
        "asset": {"version": "2.0", "generator": "HoloScan"},
        "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"mesh": 0, "name": "Room"}],
        "extensionsUsed": ["KHR_materials_unlit"],
        "materials": [{"name": "RoomColors", "doubleSided": True,
                       "pbrMetallicRoughness": {"baseColorFactor": [1, 1, 1, 1], "metallicFactor": 0, "roughnessFactor": 1},
                       "extensions": {"KHR_materials_unlit": {}}}],
        "meshes": [{"name": "Room", "primitives": [{"attributes": {"POSITION": 0, "COLOR_0": 1}, "indices": 2, "material": 0}]}],
        "buffers": [{"byteLength": len(bin_data)}],
        "bufferViews": [
            {"buffer": 0, "byteOffset": 0, "byteLength": len(pos), "target": 34962},
            {"buffer": 0, "byteOffset": o_col, "byteLength": len(col), "target": 34962},
            {"buffer": 0, "byteOffset": o_idx, "byteLength": len(idx), "target": 34963},
        ],
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": len(V), "type": "VEC3",
             "min": V.min(axis=0).astype(float).tolist(), "max": V.max(axis=0).astype(float).tolist()},
            {"bufferView": 1, "componentType": 5126, "count": len(V), "type": "VEC3"},
            {"bufferView": 2, "componentType": 5125, "count": F.size, "type": "SCALAR"},
        ],
    }
    js = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    js += b" " * ((4 - len(js) % 4) % 4)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(js) + 8 + len(bin_data)))
        f.write(struct.pack("<II", len(js), 0x4E4F534A))
        f.write(js)
        f.write(struct.pack("<II", len(bin_data), 0x004E4942))
        f.write(bin_data)


if __name__ == "__main__":
    # Re-build the model of an existing scan with the current pipeline:
    #   .venv\Scripts\python.exe scan.py rebuild 20261111_140936
    import sys
    if len(sys.argv) == 3 and sys.argv[1] == "rebuild":
        print(build_model(_dir(sys.argv[2]), print))
    else:
        print("usage: python scan.py rebuild <scan name>   (folders in scans/)")


# ---------------------------------------------------------------------------------------------- viewer

def list_scans():
    """Finished scans (with a model), newest first."""
    out = []
    if os.path.isdir(SCANS_DIR):
        for name in sorted(os.listdir(SCANS_DIR), reverse=True):
            glb = os.path.join(SCANS_DIR, name, "model.glb")
            if os.path.isfile(glb):
                photos = len(os.listdir(os.path.join(SCANS_DIR, name, "photos"))) if os.path.isdir(os.path.join(SCANS_DIR, name, "photos")) else 0
                out.append({"name": name, "mb": os.path.getsize(glb) / 1e6, "photos": photos,
                            "time": time.strftime("%d/%m/%Y %H:%M", time.localtime(os.path.getmtime(glb)))})
    return out


def model_file(name: str, fname: str) -> str:
    if fname not in ("model.glb", "model.ply"):
        raise ValueError("not allowed")
    path = os.path.join(_dir(name), fname)
    if not os.path.isfile(path):
        raise FileNotFoundError(path)
    return path


_STYLE = """<style>
body{margin:0;background:#0b1630;color:#dfe8ff;font-family:Segoe UI,Arial,sans-serif}
a{color:#7fd8ff;text-decoration:none} header{padding:14px 20px;background:#08101f;display:flex;gap:18px;align-items:center}
h1{font-size:20px;margin:0} .list{padding:20px;display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:14px}
.card{background:#13244a;border-radius:10px;padding:14px} .card b{font-size:17px} .muted{color:#9fb0d0;font-size:13px}
model-viewer{width:100vw;height:calc(100vh - 52px);background:radial-gradient(#1b2d57,#070d1c)}
.btn{background:#1e3a74;padding:6px 12px;border-radius:6px}
</style>"""


def viewer_html(name: str | None) -> str:
    if not name:
        cards = "".join(
            f'<div class="card"><b>{s["name"]}</b><div class="muted">{s["time"]} - {s["photos"]} photos - {s["mb"]:.1f} MB</div>'
            f'<p><a class="btn" href="/viewer?scan={s["name"]}">Open 3D</a> '
            f'<a class="btn" href="/scans/{s["name"]}/model.glb" download>.glb</a> '
            f'<a class="btn" href="/scans/{s["name"]}/model.ply" download>.ply</a></p></div>'
            for s in list_scans()) or '<p class="muted">No finished scans yet - say "start scan" in HoloScan.</p>'
        return (f"<!doctype html><html><head><meta charset='utf-8'><title>HoloScan models</title>{_STYLE}</head>"
                f"<body><header><h1>HoloScan - room models</h1><span class='muted'>VoiceServer/scans</span></header>"
                f"<div class='list'>{cards}</div></body></html>")
    _dir(name)  # validates the name
    return (f"<!doctype html><html><head><meta charset='utf-8'><title>{name} - HoloScan</title>{_STYLE}"
            "<script type='module' src='https://unpkg.com/@google/model-viewer/dist/model-viewer.min.js'></script></head>"
            f"<body><header><a href='/viewer'>&larr; all scans</a><h1>{name}</h1>"
            "<span class='muted'>drag = rotate - right drag / two fingers = move - wheel = zoom - double click = focus</span></header>"
            f"<model-viewer src='/scans/{name}/model.glb' camera-controls touch-action='pan-y' "
            "interaction-prompt='none' shadow-intensity='0' exposure='1' camera-orbit='0deg 60deg auto' "
            "min-camera-orbit='auto auto 0.2m' max-field-of-view='100deg'></model-viewer></body></html>")
