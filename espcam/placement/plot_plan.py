import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

g = np.load("grid.npz")
obst, floor, inside, tall = g["obst"], g["floor"], g["inside"], g["tall"]
x0, z0, cell = float(g["x0"]), float(g["z0"]), float(g["cell"])
nx, nz = int(g["nx"]), int(g["nz"])
ext = [x0, x0 + nx * cell, z0, z0 + nz * cell]

fig, axes = plt.subplots(2, 2, figsize=(16, 12))
for ax, (data, title, cmap) in zip(axes.ravel(), [
    (obst, "obstacle height (m, clipped 4.5)", "viridis"),
    (floor, "floor present", "gray"),
    (inside, "interior free-floor flood fill", "gray"),
    (tall, "structure above 4.5 m (walls/roof)", "gray"),
]):
    im = ax.imshow(data, origin="lower", extent=ext, cmap=cmap, interpolation="nearest")
    ax.set_title(title)
    ax.set_xlabel("X (m)"); ax.set_ylabel("Z (m)")
    ax.set_aspect("equal")
    fig.colorbar(im, ax=ax, shrink=0.7)
plt.tight_layout()
plt.savefig("plan_debug.png", dpi=90)
print("wrote plan_debug.png")
