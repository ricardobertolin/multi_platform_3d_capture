"""Top-down coverage figure: floor plan, camera placement, quality heat map."""
import json
import sys

import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.colors import ListedColormap, BoundaryNorm
from matplotlib.patches import Wedge
import matplotlib.patheffects as pe

from coverage import LENSES, DORI
from prep_web import TIER_RGB

TAG = sys.argv[1] if len(sys.argv) > 1 else "wide120_svga_h4.5"

g = dict(np.load("grid.npz"))
cov = dict(np.load(f"cov_{TAG}.npz"))
plan = json.load(open(f"plan_{TAG}.json"))
lens = LENSES[plan["lens"]]

obst, st, env = g["obst"], g["standable"], g["envelope"]
x0, z0, cell = float(g["x0"]), float(g["z0"]), float(g["cell"])
nx, nz = int(g["nx"]), int(g["nz"])
ext = [x0, x0 + nx * cell, z0, z0 + nz * cell]
pxm, nviews = cov["pxm"], cov["nviews"]
a = cell ** 2
total = st.sum() * a

# quality tiers 0=uncovered 1=detect 2=observe 3=recognise 4=identify
tier = np.zeros_like(pxm, dtype=np.int8)
for i, (_, thr) in enumerate(reversed(DORI)):     # 25, 63, 125, 250
    tier[(pxm >= thr) & st] = i + 1
tier[~st] = -1

TIER_COLORS = ["#%02x%02x%02x" % TIER_RGB[i] for i in range(5)]
TIER_NAMES = ["no view", "Detect  >=25 px/m", "Observe  >=63 px/m",
              "Recognise  >=125 px/m", "Identify  >=250 px/m"]

fig = plt.figure(figsize=(20, 11.5))
gs = fig.add_gridspec(2, 2, width_ratios=[2.15, 1], height_ratios=[1, 1],
                      hspace=0.16, wspace=0.10)
ax = fig.add_subplot(gs[:, 0])


def draw_plan(ax, alpha_obst=1.0):
    bg = np.zeros(obst.shape + (3,))
    bg[:] = (0.09, 0.10, 0.12)
    inside = env & (obst < 0.5)
    bg[inside] = (0.17, 0.18, 0.21)
    low = env & (obst >= 0.5) & (obst < 1.6)
    bg[low] = (0.33, 0.34, 0.38)
    mid = env & (obst >= 1.6) & (obst < 3.0)
    bg[mid] = (0.46, 0.47, 0.52)
    high = obst >= 3.0
    bg[high] = (0.62, 0.63, 0.68)
    ax.imshow(bg, origin="lower", extent=ext, interpolation="nearest")


draw_plan(ax)
cmap = ListedColormap(TIER_COLORS)
ax.imshow(np.ma.masked_where(tier < 0, tier), origin="lower", extent=ext,
          cmap=cmap, norm=BoundaryNorm(np.arange(-0.5, 5.5), 5),
          interpolation="nearest", alpha=0.80)

# camera markers + FOV wedges (drawn to Observe range, capped to the hall)
for i, c in enumerate(plan["cams"], 1):
    r = min(lens.dist_for_pxm(63), 16.0)
    w = Wedge((c["x"], c["z"]), r, c["yaw"] - lens.hfov / 2, c["yaw"] + lens.hfov / 2,
              facecolor="none", edgecolor="w", lw=0.9, ls=(0, (4, 3)), alpha=0.5)
    ax.add_patch(w)
    ax.plot(c["x"], c["z"], marker="o", ms=13, mfc="#ffffff", mec="#111", mew=1.6, zorder=5)
    ax.annotate(str(i), (c["x"], c["z"]), ha="center", va="center",
                fontsize=9, fontweight="bold", color="#111", zorder=6)
    ang = np.radians(c["yaw"])
    ax.arrow(c["x"], c["z"], 1.9 * np.cos(ang), 1.9 * np.sin(ang),
             head_width=0.55, head_length=0.6, fc="w", ec="#111", lw=0.8, zorder=5)

ax.set_xlim(x0 - 0.5, x0 + nx * cell + 0.5)
ax.set_ylim(z0 - 0.5, z0 + nz * cell + 0.5)
ax.set_aspect("equal")
ax.set_xlabel("X (m)")
ax.set_ylabel("Z (m)")
ax.set_title(f"8x ESP32-CAM coverage  -  {lens.name}, mounted {plan['h_cam']:.1f} m, "
             f"target plane {plan['h_target']:.1f} m", fontsize=13, fontweight="bold")
handles = [plt.Line2D([], [], marker="s", ls="", ms=13, mfc=c, mec="none")
           for c in TIER_COLORS]
ax.legend(handles, TIER_NAMES, loc="upper center", bbox_to_anchor=(0.5, -0.07),
          fontsize=9.5, frameon=False, ncol=5,
          title="pixel density delivered on the 1.2 m target plane")

# --- redundancy map
ax2 = fig.add_subplot(gs[0, 1])
draw_plan(ax2)
nv = np.ma.masked_where(~st, nviews)
im = ax2.imshow(nv, origin="lower", extent=ext, cmap="magma", vmin=0, vmax=4,
                interpolation="nearest", alpha=0.9)
ax2.set_aspect("equal"); ax2.set_title("cameras seeing each point (overlap)", fontsize=11)
ax2.set_xticks([]); ax2.set_yticks([])
fig.colorbar(im, ax=ax2, shrink=0.85, ticks=[0, 1, 2, 3, 4])
for i, c in enumerate(plan["cams"], 1):
    ax2.plot(c["x"], c["z"], "wo", ms=5)

# --- numbers
ax3 = fig.add_subplot(gs[1, 1])
ax3.axis("off")
geom = ((pxm > 0) & st).sum() * a
lines = [f"Lab free floor area       {total:7.1f} m²", ""]
lines.append(f"Geometric line-of-sight   {geom:7.1f} m²   {100*geom/total:5.1f} %")
lines.append("")
lines.append("Usable at image quality (DORI, EN 62676-4)")
for name, thr in DORI:
    v = ((pxm >= thr) & st).sum() * a
    lines.append(f"  {name:<10} >={thr:3d} px/m  {v:7.1f} m²   {100*v/total:5.1f} %"
                 f"    (to {lens.dist_for_pxm(thr):4.1f} m)")
lines.append("")
for k in (2, 3):
    v = ((nviews >= k) & st).sum() * a
    lines.append(f"  seen by >= {k} cameras      {v:7.1f} m²   {100*v/total:5.1f} %")
blind = st & (pxm <= 0)
lines.append("")
lines.append(f"Blind floor area          {blind.sum()*a:7.1f} m²   "
             f"{100*blind.sum()*a/total:5.1f} %")
ax3.text(0.0, 0.98, "\n".join(lines), va="top", ha="left", family="monospace",
         fontsize=10.5, transform=ax3.transAxes)

fig.patch.set_facecolor("#fafafa")
plt.savefig(f"coverage_{TAG}.png", dpi=110, bbox_inches="tight", facecolor="#fafafa")
print(f"wrote coverage_{TAG}.png")
