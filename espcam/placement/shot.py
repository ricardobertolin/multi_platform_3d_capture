import sys, pathlib
from playwright.sync_api import sync_playwright
f = pathlib.Path(sys.argv[1]).resolve().as_uri()
out = sys.argv[2]
theme = sys.argv[3] if len(sys.argv) > 3 else "light"
with sync_playwright() as p:
    b = p.chromium.launch(args=["--use-gl=angle", "--use-angle=swiftshader",
                                "--enable-unsafe-swiftshader"])
    pg = b.new_page(viewport={"width": 1600, "height": 1050},
                    color_scheme=theme, device_scale_factor=1)
    errs = []
    pg.on("console", lambda m: errs.append(f"{m.type}: {m.text}") if m.type in ("error","warning") else None)
    pg.on("pageerror", lambda e: errs.append("pageerror: " + str(e)))
    pg.goto(f)
    pg.wait_for_timeout(2500)
    pg.screenshot(path=out)
    b.close()
print("\n".join(errs) if errs else "no console errors")
print("wrote", out)
