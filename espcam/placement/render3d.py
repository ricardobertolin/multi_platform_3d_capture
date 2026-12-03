"""Offscreen 3D renders of the lab with the camera plan overlaid."""
import json
import sys

import numpy as np
import trimesh

import export3d
from coverage import LENSES


def look_at(eye, target, up=(0, 1, 0)):
    eye = np.asarray(eye, float)
    target = np.asarray(target, float)
    f = target - eye
    f /= np.linalg.norm(f)
    up = np.asarray(up, float)
    r = np.cross(f, up)
    r /= np.linalg.norm(r)
    u = np.cross(r, f)
    M = np.eye(4)
    M[:3, 0] = r
    M[:3, 1] = u
    M[:3, 2] = -f
    M[:3, 3] = eye
    return M


def render(tag, resolution=(1800, 1150)):
    scene, g, plan, lens, tier = export3d.build(tag, with_lab=True)
    lab = scene.geometry["lab"]

    # the roof and the upper walls hide everything from outside: cut them away
    V = lab.vertices
    keep_face = (V[lab.faces][:, :, 1].max(axis=1) < 4.6)
    cut = lab.submesh([np.nonzero(keep_face)[0]], append=True)
    cut.visual.vertex_colors = np.tile(np.array([205, 205, 210, 255], np.uint8),
                                       (len(cut.vertices), 1))
    scene.delete_geometry("lab")
    scene.add_geometry(cut, geom_name="lab_cut")

    c = np.array([(float(g["x0"]) + float(g["x0"]) + int(g["nx"]) * float(g["cell"])) / 2,
                  float(g["datum"]) + 1.0,
                  (float(g["z0"]) + float(g["z0"]) + int(g["nz"]) * float(g["cell"])) / 2])
    views = {
        "iso":  (c + np.array([-30.0, 30.0, -28.0]), c),
        "iso2": (c + np.array([32.0, 26.0, 26.0]), c),
        "top":  (c + np.array([0.1, 46.0, 2.0]), c),
    }
    out = []
    for name, (eye, tgt) in views.items():
        scene.camera_transform = look_at(eye, tgt)
        scene.camera.fov = (42, 30)
        png = scene.save_image(resolution=resolution, visible=True)
        fn = f"view3d_{name}_{tag}.png"
        open(fn, "wb").write(png)
        print("wrote", fn)
        out.append(fn)
    return out


if __name__ == "__main__":
    render(sys.argv[1] if len(sys.argv) > 1 else "wide120_svga_h4.5")
