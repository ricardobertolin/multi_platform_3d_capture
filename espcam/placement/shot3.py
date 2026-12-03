import sys, pathlib
from playwright.sync_api import sync_playwright
f = pathlib.Path("las8_coverage.html").resolve().as_uri()
with sync_playwright() as p:
    b = p.chromium.launch(args=["--use-gl=angle","--use-angle=swiftshader","--enable-unsafe-swiftshader"])
    pg = b.new_page(viewport={"width":1500,"height":1000}, color_scheme=sys.argv[2])
    errs=[]; pg.on("pageerror", lambda e: errs.append(str(e)))
    pg.goto(f); pg.wait_for_timeout(2200)
    pg.locator("#curve").scroll_into_view_if_needed(); pg.wait_for_timeout(300)
    pg.locator("#curve").screenshot(path=sys.argv[1])
    b.close()
print("\n".join(errs) if errs else "ok")
