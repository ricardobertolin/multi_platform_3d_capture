"""
HoloLens voice -> Claude -> actions relay server (shared by the HoloLens apps).

The HoloLens app records your phrase (Portuguese or English) and POSTs the WAV here together
with the current scene. This server transcribes it locally with Whisper (auto-detects pt/en),
asks Claude to translate it into actions (validated JSON) and returns them.

Each app has a profile in profiles/<name>.py (SYSTEM_PROMPT + OUTPUT_SCHEMA), chosen by the
X-App header (default "shapes"):
  shapes -> HoloShapes (cubes, spheres, cylinders, capsules)

Endpoints
  GET  /health   -> {"ok": true, "profiles": [...]}
  GET  /tts?text=...&lang=pt|en  -> audio/wav spoken by the Windows voices (tts.py)
  POST /audio    body: audio/wav 16-bit PCM (any rate)
                 headers: X-App: <profile>, X-Scene: base64(JSON scene state)  (both optional)
  POST /text     body: {"text": "...", "app": "shapes", "scene": {...}}  (testing without audio)
  POST /vision   HoloVision: identify / ask about / correct the object the user looks at (see vision.py)
  POST /scan     HoloScan: room scan photos + mesh -> colored 3D model in scans/ (see scan.py)

Result JSON
  {"transcript": str, "language": "pt"|"en", "actions": [...profile schema...],
   "reply": str, "timings_ms": {...}}   or   {"error": str}

The API key comes from HOLOVOICE_API_KEY, which start_server.ps1 sets ONLY for this process from an
encrypted file (see setup_server.ps1). It is deliberately NOT the global ANTHROPIC_API_KEY variable:
Claude Code reads that one and would bill the API instead of your Claude account.
Run:  .venv\\Scripts\\python.exe server.py      (or start_server.ps1)
"""

import base64
import importlib
import io
import json
import os
import pkgutil
import sys
import time
import wave
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import anthropic
import numpy as np
from faster_whisper import WhisperModel

import profiles
import scan
import tts
import vision
from urllib.parse import parse_qs, urlparse

HOST = "0.0.0.0"
PORT = int(os.environ.get("VOICE_SERVER_PORT", "8765"))
MODEL = "claude-opus-5-5"
WHISPER_SIZE = os.environ.get("WHISPER_MODEL", "base")  # base ~1.2 s on this CPU, small ~3.6 s
LANGS = ("pt", "en")
DEFAULT_PROFILE = "shapes"

PROFILES = {m.name: importlib.import_module(f"profiles.{m.name}")
            for m in pkgutil.iter_modules(profiles.__path__)}


def log(msg: str) -> None:
    print(time.strftime("%H:%M:%S"), msg, flush=True)


API_KEY = os.environ.get("HOLOVOICE_API_KEY") or os.environ.get("ANTHROPIC_API_KEY")
if not API_KEY:
    log("WARNING: no API key - run setup_server.ps1, then start with start_server.ps1. Claude calls will fail.")

# The HoloLens waits 45 s: keep transcription + Claude well under that.
client = anthropic.Anthropic(api_key=API_KEY or "missing", timeout=25.0, max_retries=0)

log(f"Loading Whisper '{WHISPER_SIZE}' (first run downloads it)...")
whisper = WhisperModel(WHISPER_SIZE, device="cpu", compute_type="int8", cpu_threads=6)
log("Whisper ready.")


def wav_to_float32(data: bytes) -> np.ndarray:
    """Decode 16-bit PCM WAV (any rate, mono/stereo) to mono float32 at 16 kHz."""
    with wave.open(io.BytesIO(data), "rb") as w:
        rate, channels, width = w.getframerate(), w.getnchannels(), w.getsampwidth()
        frames = w.readframes(w.getnframes())
    if width != 2:
        raise ValueError(f"expected 16-bit PCM, got {8 * width}-bit")
    audio = np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0
    if channels > 1:
        audio = audio.reshape(-1, channels).mean(axis=1)
    if rate != 16000:  # simple linear resample
        n = int(len(audio) * 16000 / rate)
        audio = np.interp(np.linspace(0, len(audio), n, endpoint=False), np.arange(len(audio)), audio)
    return audio.astype(np.float32)


def transcribe(audio: np.ndarray) -> tuple[str, str]:
    """Transcribe, restricting the detected language to Portuguese or English."""
    segments, info = whisper.transcribe(audio, beam_size=1, vad_filter=True)
    lang = info.language
    if lang not in LANGS:
        probs = dict(info.all_language_probs or [])
        lang = max(LANGS, key=lambda l: probs.get(l, 0.0))
        segments, info = whisper.transcribe(audio, beam_size=1, vad_filter=True, language=lang)
    kept = []
    for s in segments:
        # Whisper invents text on silence/noise: drop segments it marks as probably no speech.
        if s.no_speech_prob > 0.6 and s.avg_logprob < -0.8:
            continue
        kept.append(s.text.strip())
    text = " ".join(kept).strip()
    if is_hallucination(text):
        log(f"(ignored Whisper hallucination: \"{text}\")")
        text = ""
    return text, lang


# Phrases Whisper typically "hears" in silence or background noise (YouTube-style endings).
HALLUCINATIONS = (
    "see you in the next video", "thanks for watching", "thank you for watching", "subscribe",
    "subtitles by", "please like", "obrigado por assistir", "obrigada por assistir", "inscreva-se",
    "legendas pela comunidade", "até o próximo vídeo", "ate o proximo video", "tchau tchau",
)


def is_hallucination(text: str) -> bool:
    t = text.lower().strip(" .!?")
    return any(h in t for h in HALLUCINATIONS) and len(t.split()) <= 12


def get_profile(name: str | None):
    name = (name or DEFAULT_PROFILE).strip().lower()
    if name not in PROFILES:
        raise ValueError(f"unknown app profile '{name}' (available: {', '.join(PROFILES)})")
    return name, PROFILES[name]


def ask_claude(profile, text: str, scene: dict | None) -> dict:
    content = text if scene is None else (
        f"Current scene:\n{json.dumps(scene, ensure_ascii=False)}\n\nUser said: {text}")
    response = client.beta.messages.create(
        model=MODEL,
        max_tokens=2048,
        system=profile.SYSTEM_PROMPT,
        messages=[{"role": "user", "content": content}],
        output_config={"effort": "low", "format": {"type": "json_schema", "schema": profile.OUTPUT_SCHEMA}},
        betas=["server-side-fallback-2026-07-01"],
        fallbacks="default",
    )
    if response.stop_reason == "refusal":
        return {"actions": [], "reply": "Request declined."}
    if response.stop_reason == "max_tokens":
        return {"actions": [], "reply": "Response was cut off, try again."}
    raw = next(b.text for b in response.content if b.type == "text")
    return json.loads(raw)


def handle_text(app: str | None, text: str, lang: str | None, scene: dict | None, timings: dict) -> dict:
    name, profile = get_profile(app)
    t0 = time.perf_counter()
    quick = getattr(profile, "quick_match", None)
    if not text:
        result = {"actions": [], "reply": "I didn't hear anything." if lang != "pt" else "Não ouvi nada."}
    elif quick and (result := quick(text, lang)) is not None:
        timings["quick"] = True  # simple command matched locally, no Claude call
    else:
        result = ask_claude(profile, text, scene)
        timings["claude"] = round((time.perf_counter() - t0) * 1000)
    result.update({"transcript": text, "language": lang or "?", "timings_ms": timings})
    n_objects = len(scene.get("objects") or scene.get("furniture") or []) if isinstance(scene, dict) else 0
    log(f"[{name}/{result['language']}] ({n_objects} obj) \"{text}\" -> {result['actions']} | {result['reply']} | {timings}")
    return result


def decode_scene_header(value: str | None) -> dict | None:
    if not value:
        return None
    return json.loads(base64.b64decode(value).decode("utf-8"))


class Handler(BaseHTTPRequestHandler):
    def _send(self, code: int, payload: dict) -> None:
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        url = urlparse(self.path)
        if url.path == "/health":
            self._send(200, {"ok": True, "model": MODEL, "whisper": WHISPER_SIZE, "profiles": list(PROFILES)})
        elif url.path == "/viewer":
            # HoloScan model viewer: list of scans, or one model in 3D (?scan=<name>)
            try:
                html = scan.viewer_html(parse_qs(url.query).get("scan", [None])[0]).encode("utf-8")
            except ValueError as e:
                self._send(404, {"error": str(e)})
                return
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(html)))
            self.end_headers()
            self.wfile.write(html)
        elif url.path.startswith("/scans/"):
            # /scans/<name>/model.glb | model.ply
            parts = url.path.strip("/").split("/")
            try:
                path = scan.model_file(parts[1], parts[2]) if len(parts) == 3 else None
            except (ValueError, FileNotFoundError):
                path = None
            if not path:
                self._send(404, {"error": "not found"})
                return
            with open(path, "rb") as f:
                data = f.read()
            self.send_response(200)
            self.send_header("Content-Type", "model/gltf-binary" if path.endswith(".glb") else "application/octet-stream")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        elif url.path == "/tts":
            q = parse_qs(url.query)
            log(f"<- GET /tts from {self.client_address[0]}: [{q.get('lang', ['pt'])[0]}] {q.get('text', [''])[0][:60]}")
            try:
                wav = tts.synthesize(q.get("text", [""])[0], q.get("lang", ["pt"])[0])
            except Exception as e:
                log(f"ERROR: tts: {type(e).__name__}: {e}")
                self._send(400, {"error": f"tts: {e}"})
                return
            self.send_response(200)
            self.send_header("Content-Type", "audio/wav")
            self.send_header("Content-Length", str(len(wav)))
            self.end_headers()
            self.wfile.write(wav)
        else:
            self._send(404, {"error": "not found"})

    def do_POST(self):
        length = int(self.headers.get("Content-Length", "0"))
        log(f"<- {self.command} {self.path} from {self.client_address[0]}: {length // 1024} KB, app={self.headers.get('X-App')}")
        body = self.rfile.read(length)
        try:
            if self.path == "/audio":
                scene = decode_scene_header(self.headers.get("X-Scene"))
                t0 = time.perf_counter()
                text, lang = transcribe(wav_to_float32(body))
                timings = {"transcribe": round((time.perf_counter() - t0) * 1000)}
                self._send(200, handle_text(self.headers.get("X-App"), text, lang, scene, timings))
            elif self.path == "/scan":
                self._send(200, scan.handle(json.loads(body.decode("utf-8")), log=log))
            elif self.path == "/vision":
                req = json.loads(body.decode("utf-8"))
                self._send(200, vision.handle(req, client=client, model=MODEL, transcribe=transcribe,
                                             wav_to_float32=wav_to_float32, log=log))
            elif self.path == "/text":
                try:
                    decoded = (body or b"{}").decode("utf-8")
                except UnicodeDecodeError:  # some Windows clients send cp1252
                    decoded = body.decode("cp1252", errors="replace")
                req = json.loads(decoded)
                self._send(200, handle_text(req.get("app"), req.get("text", "").strip(), None, req.get("scene"), {}))
            else:
                self._send(404, {"error": "not found"})
        except anthropic.AuthenticationError:
            log("ERROR: invalid or missing API key - run setup_server.ps1 again")
            self._send(500, {"error": "API key invalid or missing on the PC"})
        except anthropic.RateLimitError:
            log("ERROR: rate limited by the API")
            self._send(503, {"error": "Rate limited by the API, try again shortly"})
        except anthropic.APIConnectionError as e:
            log(f"ERROR: cannot reach the Claude API ({type(e).__name__})")
            self._send(503, {"error": "PC has no connection to the Claude API"})
        except anthropic.APIStatusError as e:
            log(f"ERROR: API {e.status_code}: {e.message}")
            self._send(502, {"error": f"API error {e.status_code}"})
        except Exception as e:  # bad audio, bad JSON, unknown profile, etc.
            log(f"ERROR: {type(e).__name__}: {e}")
            self._send(400, {"error": f"{type(e).__name__}: {e}"})

    def log_message(self, fmt, *args):  # keep console quiet; we log our own lines
        pass


if __name__ == "__main__":
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    log(f"Voice server listening on http://{HOST}:{PORT}  (model {MODEL}, profiles: {', '.join(PROFILES)})")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        sys.exit(0)
