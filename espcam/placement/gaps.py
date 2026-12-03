"""Where are the blind spots, and how much of the gap is just narrow slivers?"""
import sys

import numpy as np
from scipy import ndimage

TAG = sys.argv[1] if len(sys.argv) > 1 else "stock_uxga_h2.6"

g = dict(np.load("grid.npz"))
cov = dict(np.load(f"cov_{TAG}.npz"))
cell, x0, z0 = float(g["cell"]), float(g["x0"]), float(g["z0"])
a = cell ** 2
st = g["standable"]
seen = (cov["pxm"] > 0) & st
blind = st & ~seen

# "working floor": floor a person can actually stand in, slivers removed.
# opening with a ~0.35 m disk drops gaps narrower than a body.
r = 3
yy, xx = np.mgrid[-r:r + 1, -r:r + 1]
disk = (xx ** 2 + yy ** 2) <= r ** 2
work = ndimage.binary_opening(st, disk)
work_blind = work & ~seen

print(f"config: {TAG}")
print(f"  standable floor     {st.sum()*a:7.1f} m2   blind {blind.sum()*a:6.1f} m2"
      f"  ({100*blind.sum()/st.sum():5.1f}%)")
print(f"  working floor (>0.7 m wide)  {work.sum()*a:7.1f} m2   "
      f"blind {work_blind.sum()*a:6.1f} m2  ({100*work_blind.sum()/work.sum():5.1f}%)")

lab, n = ndimage.label(blind)
sizes = ndimage.sum(blind, lab, range(1, n + 1)) * a
order = np.argsort(sizes)[::-1]
print(f"\n  {n} separate blind pockets; largest:")
print(f"  {'area m2':>8}  {'centre X':>8} {'centre Z':>8}  share of all blind")
cum = 0.0
for k in order[:10]:
    cz_, cx_ = ndimage.center_of_mass(blind, lab, k + 1)
    cum += sizes[k]
    print(f"  {sizes[k]:8.1f}  {x0 + cx_*cell:8.1f} {z0 + cz_*cell:8.1f}"
          f"   {100*sizes[k]/blind.sum()/a:5.1f}%")
print(f"  top 10 pockets account for {100*cum/(blind.sum()*a):.0f}% of the blind area")
small = sizes[sizes < 1.0].sum()
print(f"  pockets under 1 m2: {small:.1f} m2 "
      f"({100*small/(blind.sum()*a):.0f}% of blind area)")
