"""
Live view of the HoloLens on this PC (Mixed Reality Capture stream of the Device Portal), in the browser.

Started by watch_hololens.ps1, which passes the Device Portal credentials ONLY through environment variables of
this process (HOLO_DP_USER / HOLO_DP_PASS). Serves http://127.0.0.1:<port>/ (this PC only, never the LAN):
  /        page with the video (keeps itself close to live: skips ahead when it falls behind)
  /stream  the HoloLens stream, proxied with the portal's authentication
Optional recording (--record FILE): the same bytes are also written to an .mp4 file.
Standard library only.
"""
import argparse
import base64
import os
import ssl
import sys
import threading
import time
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PAGE = """<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>HoloLens - live view</title>
<style>
 html,body{margin:0;height:100%;background:#111;color:#bbb;font:14px system-ui,sans-serif}
 video{width:100%;height:calc(100% - 28px);background:#000;object-fit:contain;display:block}
 #bar{height:28px;line-height:28px;padding:0 10px}
 #st{color:#7c7}
</style></head><body>
<video id="v" src="/stream" autoplay muted playsinline controls></video>
<div id="bar">HoloLens live view - __MODE__ - <span id="st">connecting...</span>
 &nbsp; (audio: unmute in the player) &nbsp; <a href="/" style="color:#8bf">reconnect</a></div>
<script>
const v = document.getElementById('v'), st = document.getElementById('st');
let last = 0, stalls = 0;
setInterval(() => {
  if (v.buffered.length) {
    const end = v.buffered.end(v.buffered.length - 1), lag = end - v.currentTime;
    if (lag > 1.5) v.currentTime = end - 0.3;          // stay close to live
    st.textContent = 'live, delay in browser ' + lag.toFixed(1) + ' s';
  }
  if (v.currentTime === last && !v.paused) {           // stuck: reconnect
    if (++stalls > 8) { st.textContent = 'reconnecting...'; v.src = '/stream?t=' + Date.now(); v.play(); stalls = 0; }
  } else stalls = 0;
  last = v.currentTime;
}, 1000);
v.addEventListener('error', () => st.textContent = 'stream error - is the HoloLens on? (reconnecting)');
</script></body></html>"""


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", required=True, help="Device Portal base URL")
    ap.add_argument("--query", required=True, help="stream path + query")
    ap.add_argument("--mode", default="")
    ap.add_argument("--port", type=int, default=8770)
    ap.add_argument("--record", default="")
    a = ap.parse_args()

    user, pw = os.environ.get("HOLO_DP_USER", ""), os.environ.get("HOLO_DP_PASS", "")
    auth = "Basic " + base64.b64encode(f"{user}:{pw}".encode()).decode()
    ctx = ssl._create_unverified_context()  # the HoloLens uses a self-signed certificate
    url = a.base.rstrip("/") + a.query
    rec_lock = threading.Lock()
    rec_file = open(a.record, "ab") if a.record else None

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):
            pass

        def do_GET(self):
            if self.path == "/" or self.path.startswith("/?"):
                body = PAGE.replace("__MODE__", a.mode).encode()
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
                return
            if not self.path.startswith("/stream"):
                self.send_error(404)
                return
            req = urllib.request.Request(url, headers={"Authorization": auth})
            try:
                up = urllib.request.urlopen(req, context=ctx, timeout=15)
            except Exception as e:
                print(time.strftime("%H:%M:%S"), "HoloLens stream not available:", e, flush=True)
                self.send_error(502, "HoloLens stream not available")
                return
            print(time.strftime("%H:%M:%S"), "viewer connected", flush=True)
            self.send_response(200)
            self.send_header("Content-Type", "video/mp4")
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            recording = False
            if rec_file is not None and rec_lock.acquire(blocking=False):
                recording = True  # only the first viewer writes the file
            try:
                while True:
                    chunk = up.read(16384)
                    if not chunk:
                        break
                    self.wfile.write(chunk)
                    if recording:
                        rec_file.write(chunk)
            except (ConnectionError, OSError):
                pass
            finally:
                up.close()
                if recording:
                    rec_file.flush()
                    rec_lock.release()
                print(time.strftime("%H:%M:%S"), "viewer disconnected", flush=True)

    srv = ThreadingHTTPServer(("127.0.0.1", a.port), Handler)  # this PC only
    print(f"Live view: http://127.0.0.1:{a.port}/   ({a.mode})  - Ctrl+C to stop", flush=True)
    if rec_file:
        print("Recording to", a.record, flush=True)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        if rec_file:
            rec_file.close()


if __name__ == "__main__":
    sys.exit(main())
