"""Build a 2.5D height map of the lab from the GLB mesh.

GLB convention: Y is up. We work in a floor-plan frame (X east, Z north) and
keep Y as the height channel.
"""
import numpy as np
import trimesh

GLB = r"C:/Users/ricar/Documentos/_FACULDADE/_MESTRADO/Projeto/PPGEPS_digital_twin_ai/inputs/2.mesh/las8_new.glb"

CELL = 0.10          # m, floor-plan grid resolution
FLOOR_DATUM = 0.45   # world Y of the lab floor slab (measured from the mesh)
FLOOR_Y = 0.60       # anything below this is floor/skirting, not an obstacle
CLIP_Y = 8.00        # sightlines never go above this, so clip the height map


def load_mesh(path=GLB):
    scene = trimesh.load(path)
    mesh = scene.to_mesh() if isinstance(scene, trimesh.Scene) else scene
    return mesh


def sample_surface_points(mesh, target_density=4.0, cell=CELL):
    """Dense point sampling of the mesh surface, ~target_density pts per cell area."""
    tris = mesh.triangles                      # (F, 3, 3)
    areas = mesh.area_faces
    per_sample_area = (cell ** 2) / target_density
    counts = np.ceil(areas / per_sample_area).astype(np.int64)
    counts = np.clip(counts, 1, 20000)

    idx = np.repeat(np.arange(len(tris)), counts)
    n = len(idx)
    r1 = np.random.rand(n, 1)
    r2 = np.random.rand(n, 1)
    sq = np.sqrt(r1)
    a = 1.0 - sq
    b = sq * (1.0 - r2)
    c = sq * r2
    t = tris[idx]
    pts = a * t[:, 0] + b * t[:, 1] + c * t[:, 2]
    return pts


def build_heightmap(mesh, cell=CELL, clip_y=CLIP_Y, floor_y=FLOOR_Y):
    pts = sample_surface_points(mesh, target_density=10.0, cell=cell)
    lo = mesh.bounds[0]
    hi = mesh.bounds[1]
    x0, z0 = lo[0], lo[2]
    nx = int(np.ceil((hi[0] - x0) / cell)) + 1
    nz = int(np.ceil((hi[2] - z0) / cell)) + 1

    ix = np.clip(((pts[:, 0] - x0) / cell).astype(np.int32), 0, nx - 1)
    iz = np.clip(((pts[:, 2] - z0) / cell).astype(np.int32), 0, nz - 1)
    y = pts[:, 1]

    flat = iz.astype(np.int64) * nx + ix

    # obstacle height map: max height of geometry between floor and clip plane
    obst = np.zeros(nx * nz, dtype=np.float32)
    sel = (y > floor_y) & (y <= clip_y)
    np.maximum.at(obst, flat[sel], y[sel].astype(np.float32))

    # anything at all (used to find where the building is)
    anyhit = np.zeros(nx * nz, dtype=bool)
    anyhit[flat] = True

    # floor presence: surface near ground level
    floor = np.zeros(nx * nz, dtype=bool)
    floor[flat[y <= floor_y]] = True

    # tall structure (walls / closed envelope) reaching above the clip plane
    tall = np.zeros(nx * nz, dtype=bool)
    tall[flat[y > clip_y]] = True

    shape = (nz, nx)
    return dict(
        obst=obst.reshape(shape),
        anyhit=anyhit.reshape(shape),
        floor=floor.reshape(shape),
        tall=tall.reshape(shape),
        x0=x0, z0=z0, cell=cell, nx=nx, nz=nz, datum=FLOOR_DATUM,
    )


WALL_Y = 5.0         # obstacles this tall are treated as room-bounding wall
STAND_Y = 0.90       # clutter below this (~0.45 m above the slab) is steppable


def interior_mask(grid):
    """Everything inside the building envelope, then the standable subset.

    The hall is bounded by walls that reach the clip plane, so flooding the
    non-wall cells from the centre and taking that component gives the inside.
    A morphological closing seals raster pinholes in the walls first.
    """
    from scipy import ndimage
    obst = grid["obst"]
    wall = obst >= WALL_Y
    wall = ndimage.binary_closing(wall, np.ones((5, 5), bool))

    lab, _ = ndimage.label(~wall)
    nz, nx = obst.shape
    seed = lab[nz // 2, nx // 2]
    if seed == 0:                       # centre landed on a wall cell
        counts = np.bincount(lab.ravel())
        counts[0] = 0
        seed = counts.argmax()
    envelope = lab == seed
    # drop any outside-the-building component that shares the label via a leak
    envelope = ndimage.binary_fill_holes(envelope) & ~wall

    standable = envelope & (obst < STAND_Y)
    standable = ndimage.binary_opening(standable, np.ones((3, 3), bool))
    return envelope, standable


if __name__ == "__main__":
    import time
    t = time.time()
    mesh = load_mesh()
    print("mesh", mesh.faces.shape, "load", round(time.time() - t, 1), "s")
    t = time.time()
    g = build_heightmap(mesh)
    print("grid", g["nz"], "x", g["nx"], "build", round(time.time() - t, 1), "s")
    envelope, standable = interior_mask(g)
    a = CELL ** 2
    print(f"envelope (inside walls): {envelope.sum() * a:7.1f} m2")
    print(f"standable free floor   : {standable.sum() * a:7.1f} m2")
    np.savez_compressed("grid.npz", envelope=envelope, standable=standable, **g)
    print("saved grid.npz")
