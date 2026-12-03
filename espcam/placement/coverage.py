"""ESP32-CAM coverage analysis for the LAS8 lab.

2.5D viewshed: for each candidate mounting point we cast rays over 360 degrees
and run the standard horizon-angle algorithm against the obstacle height map.
A target at distance s on the target plane is visible iff no obstacle between
the camera and it rises above the (descending) sightline, i.e.

    max_{u<s} (obst(u) - h_cam)/u  <  (h_target - h_cam)/s

Yaw / tilt / FOV are applied afterwards, so the expensive part is computed once
per candidate position and reused for every orientation.
"""
import numpy as np

# ---------------------------------------------------------------- camera model

class Lens:
    def __init__(self, name, hfov, vfov, hpix, note=""):
        self.name, self.hfov, self.vfov, self.hpix, self.note = name, hfov, vfov, hpix, note

    @property
    def k(self):
        """pixels-per-metre numerator: px/m at distance d is k/d."""
        return self.hpix / (2.0 * np.tan(np.radians(self.hfov) / 2.0))

    def dist_for_pxm(self, pxm):
        return self.k / pxm


# OV2640 on ESP32-CAM. Stock M12 lens is ~66 deg diagonal; the 120 deg and
# 160 deg wide M12 replacements are the usual cheap upgrade.
# Frame-rate note: the OV2640 only reaches UXGA at roughly 1-5 fps on an
# ESP32-CAM, so treat UXGA rows as periodic stills and SVGA rows as live video.
STILLS = "1600x1200 stills, ~1-5 fps - not live video"
STREAM = "800x600, fast enough for a live MJPEG stream"

LENSES = {
    "stock_svga":  Lens("stock 66d @ SVGA",  54.0, 41.0,  800, STREAM),
    "stock_uxga":  Lens("stock 66d @ UXGA",  54.0, 41.0, 1600, STILLS),
    "wide120_svga": Lens("wide 120d @ SVGA", 100.0, 78.0,  800, STREAM),
    "wide120_uxga": Lens("wide 120d @ UXGA", 100.0, 78.0, 1600, STILLS),
    "wide160_uxga": Lens("wide 160d @ UXGA", 140.0, 105.0, 1600,
                         STILLS + "; heavy fisheye distortion"),
}

# EN 62676-4 DORI pixel densities (px per metre of scene)
DORI = [("Identify", 250), ("Recognise", 125), ("Observe", 63), ("Detect", 25)]


# ------------------------------------------------------------- viewshed engine

class Viewshed:
    def __init__(self, grid, h_cam=3.2, h_target=1.2, max_range=35.0,
                 n_angles=2880, step=0.08):
        self.obst = np.ascontiguousarray(grid["obst"], dtype=np.float32)
        self.x0, self.z0 = float(grid["x0"]), float(grid["z0"])
        self.cell = float(grid["cell"])
        self.nz, self.nx = self.obst.shape
        self.h_cam, self.h_target = h_cam, h_target
        self.max_range = max_range

        self.angles = np.arange(n_angles) * (2 * np.pi / n_angles)
        self.ca = np.cos(self.angles)[:, None]
        self.sa = np.sin(self.angles)[:, None]
        self.s = np.arange(1, int(max_range / step) + 1, dtype=np.float32) * step
        self.step = step

    def horizon_range(self, cx, cz):
        """Per-angle max visible distance from (cx, cz). Returns (n_angles,)."""
        px = cx + self.ca * self.s          # (A, S)
        pz = cz + self.sa * self.s
        ix = np.clip(((px - self.x0) / self.cell).astype(np.int32), 0, self.nx - 1)
        iz = np.clip(((pz - self.z0) / self.cell).astype(np.int32), 0, self.nz - 1)
        h = self.obst[iz, ix]               # obstacle height along each ray

        slope = (h - self.h_cam) / self.s   # elevation slope to each obstacle top
        # horizon seen *before* reaching step i
        prior = np.maximum.accumulate(slope, axis=1)
        prior = np.concatenate([np.full((len(self.angles), 1), -1e9, np.float32),
                                prior[:, :-1]], axis=1)
        need = (self.h_target - self.h_cam) / self.s      # (S,) negative
        vis = prior < need[None, :]

        # first blocked step terminates the ray
        blocked = ~vis
        first = np.where(blocked.any(axis=1), blocked.argmax(axis=1), len(self.s))
        return (first * self.step).astype(np.float32)

    def ray_points(self):
        return self.ca, self.sa, self.s


# --------------------------------------------------------- camera -> cell mask

def camera_coverage(vs, cam, horizon, lens, shape_cells):
    """Return (mask, pxm) arrays over the grid for one placed camera.

    cam: dict with x, z, yaw (deg, 0 = +X, CCW), tilt (deg down from horizontal)
    horizon: per-angle max visible range from vs.horizon_range at this position
    """
    nz, nx = shape_cells
    dh = vs.h_cam - vs.h_target

    # vertical FOV limits on the target plane
    half_v = np.radians(lens.vfov) / 2.0
    tilt = np.radians(cam["tilt"])
    lo, hi = tilt - half_v, tilt + half_v        # depression angles of frame edges
    d_far = dh / np.tan(lo) if lo > 1e-3 else vs.max_range
    d_near = dh / np.tan(hi) if hi > 1e-3 else 0.0
    d_far = min(max(d_far, 0.0), vs.max_range)
    d_near = max(d_near, 0.0)

    # angular window
    yaw = np.radians(cam["yaw"])
    half_h = np.radians(lens.hfov) / 2.0
    da = np.abs(np.angle(np.exp(1j * (vs.angles - yaw))))
    in_fov = da <= half_h

    rng = np.minimum(horizon, d_far)
    mask = np.zeros((nz, nx), bool)
    pxm = np.zeros((nz, nx), np.float32)

    ai = np.nonzero(in_fov)[0]
    if len(ai) == 0:
        return mask, pxm
    s = vs.s
    ok = (s[None, :] <= rng[ai][:, None]) & (s[None, :] >= d_near)
    px = cam["x"] + vs.ca[ai] * s
    pz = cam["z"] + vs.sa[ai] * s
    ix = np.clip(((px - vs.x0) / vs.cell).astype(np.int32), 0, nx - 1)
    iz = np.clip(((pz - vs.z0) / vs.cell).astype(np.int32), 0, nz - 1)

    ix, iz = ix[ok], iz[ok]
    dist = np.broadcast_to(s[None, :], ok.shape)[ok]
    # slant distance (camera is above the target plane)
    slant = np.sqrt(dist ** 2 + dh ** 2)
    q = lens.k / np.maximum(slant, 0.1)

    mask[iz, ix] = True
    np.maximum.at(pxm, (iz, ix), q.astype(np.float32))
    return mask, pxm
