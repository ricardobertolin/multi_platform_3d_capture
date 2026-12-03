"""Assemble the self-contained viewer page from head / body / payload / app."""
import json
import os

OUT = "las8_coverage.html"

head = open("viewer_head.html", encoding="utf-8").read()
body = open("viewer_body.html", encoding="utf-8").read()
app = open("viewer_app.js", encoding="utf-8").read()
payload = open("web_payload.json", encoding="utf-8").read()

html = "\n".join([
    head,
    body,
    "<script>window.__LAS8__ = " + payload + ";</script>",
    "<script>\n" + app + "\n</script>",
])
open(OUT, "w", encoding="utf-8").write(html)
print(f"{OUT}  {os.path.getsize(OUT)/1024:.0f} KB")
