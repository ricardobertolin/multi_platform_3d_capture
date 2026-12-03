"""
HoloVision: identify the real object the user is looking at, answer questions about it and
learn from the user's corrections.

POST /vision  (JSON)
  {
    "mode": "identify" | "assistant" | "ask" | "correct" | "confirm" | "forget_photos" | "forget_all",
    "image": base64 JPEG ("" when not sent) - the HoloLens photo; the looked-at object is
             marked with a CYAN RING drawn as a hologram,
    "audio": base64 16-bit WAV ("" when not sent) - what the user said (pt or en),
    "label_id": id of an existing label this request refers to (correct / confirm / context),
    "language": "pt" | "en" - answer language when the user did not speak
  }
  identify  -> new label from the image
  assistant -> user spoke: question about the marked object, or a correction / confirmation
               of label_id (Claude decides the intent)
  ask       -> question (audio, or "question" text) about the existing label label_id (same label)
  correct   -> the user said the label_id result is wrong (audio says what it really is)
  confirm   -> the label_id result is right (no Claude call)

Response
  {"intent": "identify|answer|correction|confirm|other", "label_id": str, "title": str,
   "description": str, "answer": str, "confidence": "high|medium|low",
   "transcript": str, "language": str, "timings_ms": {...}}   or   {"error": str}

Privacy
  - Photos are kept ONLY IN MEMORY (last 50; optional time limit HOLOVISION_PHOTO_TTL_MIN),
    until "forget photos" or a server restart. Never written to disk unless HOLOVISION_SAVE_PHOTOS=1
    (debugging: then they go to vision_images/, last 50).
  - Corrections/confirmations are saved as TEXT notes in vision_memory.json (no images) and shown
    to Claude on every request, so the same mistake is not repeated.
  - mode "forget_photos" drops all photos now; "forget_all" also deletes vision_memory.json
    and vision_images/.
  - Photos and text are sent to the Claude API (Anthropic) to be analysed.
"""

import base64
import json
import os
import time
import uuid
from collections import OrderedDict

HERE = os.path.dirname(os.path.abspath(__file__))
MEMORY_FILE = os.path.join(HERE, "vision_memory.json")
IMAGES_DIR = os.path.join(HERE, "vision_images")
MAX_LABELS = 50
MAX_MEMORY_IN_PROMPT = 40
PHOTO_TTL_MINUTES = int(os.environ.get("HOLOVISION_PHOTO_TTL_MIN", "0"))  # 0 = keep until "forget photos" or restart
SAVE_PHOTOS = os.environ.get("HOLOVISION_SAVE_PHOTOS") == "1"

SYSTEM_PROMPT = """You are the vision assistant of HoloVision, a HoloLens 2 app. The user looks at a real-world object and asks about it. You receive a photo from the HoloLens camera; the object the user is looking at is marked with a thin CYAN RING (a hologram drawn at the user's gaze point). Focus on the object at or right behind the ring center; ignore the ring itself.

The user speaks Portuguese or English through speech recognition, so expect transcription errors and interpret generously. Write every field in the requested answer language.

Fields:
- intent: what the request was:
  "identify"   - identify the marked object (also for "o que é isso?" / "what is this?");
  "answer"     - a question about the marked object (what is it for, brand, price range, how to use, read the label...);
  "correction" - the user says a previous identification was wrong and/or tells what it really is;
  "confirm"    - the user says a previous identification was right;
  "other"      - anything else.
- title: short name of the object (max 5 words), specific when the photo allows it (brand/model if readable). For a correction, the corrected name.
- description: one or two short sentences (max 25 words) describing the object (what it is, notable details, text you can read).
- answer: for "answer", the answer to the question (max 35 words); for "correction", a short acknowledgement; otherwise "".
- confidence: "high", "medium" or "low" for the identification.
- box_x0, box_y0, box_x1, box_y1: tight bounding box of the identified object in the photo, as fractions of the image size (0..1, origin at the TOP-LEFT corner, x to the right, y down). If you cannot see the object clearly, give a box around the ring.
- memory_note: for "correction" and "confirm" only, one short sentence to remember for future photos (e.g. "The black rectangular device on the user's desk is a Logitech MX Keys keyboard, not a laptop."); otherwise "".

If you cannot see the ring (it can fall outside the photo), identify the most prominent object near the CENTER of the photo instead, with confidence "medium" or "low" - do not answer "ring not visible". If the ring is on an empty surface (wall, floor), say what surface it is with confidence "low"."""

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "intent": {"type": "string", "enum": ["identify", "answer", "correction", "confirm", "other"]},
        "title": {"type": "string"},
        "description": {"type": "string"},
        "answer": {"type": "string"},
        "confidence": {"type": "string", "enum": ["high", "medium", "low"]},
        "box_x0": {"type": "number"},
        "box_y0": {"type": "number"},
        "box_x1": {"type": "number"},
        "box_y1": {"type": "number"},
        "memory_note": {"type": "string"},
    },
    "required": ["intent", "title", "description", "answer", "confidence", "box_x0", "box_y0", "box_x1", "box_y1", "memory_note"],
    "additionalProperties": False,
}

LANG_NAMES = {"pt": "Portuguese (Brazil)", "en": "English"}

# label_id -> {"image": b64 jpeg, "result": {...}}
_labels: "OrderedDict[str, dict]" = OrderedDict()
# Answers already given per OBJECT (normalized title), so "tell me more" does not repeat itself even
# when the same object was identified again (new label).
_object_answers: dict = {}


def _object_key(title: str) -> str:
    return " ".join((title or "").lower().split())


class UnknownLabel(Exception):
    """The label belongs to an earlier server session (server restarted / forget everything)."""


def _load_memory() -> list:
    try:
        with open(MEMORY_FILE, encoding="utf-8") as f:
            return json.load(f)
    except (FileNotFoundError, json.JSONDecodeError):
        return []


def _save_memory_note(kind: str, note: str, title: str) -> None:
    if not note:
        return
    memory = _load_memory()
    memory.append({"time": time.strftime("%Y-%m-%d %H:%M"), "kind": kind, "title": title, "note": note})
    with open(MEMORY_FILE, "w", encoding="utf-8") as f:
        json.dump(memory, f, ensure_ascii=False, indent=1)


def _memory_prompt() -> str:
    memory = _load_memory()[-MAX_MEMORY_IN_PROMPT:]
    if not memory:
        return ""
    lines = "\n".join(f"- ({m['kind']}) {m['note']}" for m in memory)
    return ("\n\nThings this user has taught you (corrections and confirmations from earlier photos). "
            "Use them when the same or a similar object appears:\n" + lines)


def _save_image(label_id: str, image_b64: str) -> None:
    if not SAVE_PHOTOS:
        return
    os.makedirs(IMAGES_DIR, exist_ok=True)
    with open(os.path.join(IMAGES_DIR, f"{time.strftime('%Y%m%d_%H%M%S')}_{label_id}.jpg"), "wb") as f:
        f.write(base64.b64decode(image_b64))
    files = sorted(os.listdir(IMAGES_DIR))
    for old in files[:-MAX_LABELS]:
        os.remove(os.path.join(IMAGES_DIR, old))


def _remember_label(label_id: str, image_b64: str, result: dict, answers: list | None = None) -> None:
    old = _labels.get(label_id)
    _labels[label_id] = {"image": image_b64, "result": result, "time": time.time(),
                         "answers": answers if answers is not None else (old["answers"] if old else [])}
    _labels.move_to_end(label_id)
    while len(_labels) > MAX_LABELS:
        _labels.popitem(last=False)


def _expire_photos() -> None:
    """Drop photos older than PHOTO_TTL_MINUTES (the label text is kept for confirmations).
    PHOTO_TTL_MINUTES = 0 keeps them until "forget photos" / server restart (max MAX_LABELS)."""
    if not PHOTO_TTL_MINUTES:
        return
    limit = time.time() - PHOTO_TTL_MINUTES * 60
    for entry in _labels.values():
        if entry["image"] and entry["time"] < limit:
            entry["image"] = ""


def _forget(everything: bool, log) -> dict:
    n = sum(1 for e in _labels.values() if e["image"])
    if everything:
        _labels.clear()
        _object_answers.clear()
    else:
        # Drop only the photos: labels keep their text, so "tell me more" still works (without image).
        for e in _labels.values():
            e["image"] = ""
    removed = []
    if os.path.isdir(IMAGES_DIR):
        for name in os.listdir(IMAGES_DIR):
            os.remove(os.path.join(IMAGES_DIR, name))
        removed.append("vision_images")
    if everything and os.path.exists(MEMORY_FILE):
        os.remove(MEMORY_FILE)
        removed.append("vision_memory.json")
    log(f"[vision/forget] dropped {n} photos from memory; deleted: {', '.join(removed) or 'nothing on disk'}")
    return {"intent": "other", "title": "forgotten", "description": "", "answer": "", "confidence": "high",
            "label_id": "", "transcript": "", "language": "", "timings_ms": {}}


def _ask(client, model: str, image_b64: str, text: str) -> dict:
    content = []
    if image_b64:
        media = "image/png" if image_b64.startswith("iVBOR") else "image/jpeg"
        content.append({"type": "image", "source": {"type": "base64", "media_type": media, "data": image_b64}})
    content.append({"type": "text", "text": text})
    response = client.with_options(timeout=35.0).beta.messages.create(
        model=model,
        max_tokens=2048,
        system=SYSTEM_PROMPT + _memory_prompt(),
        messages=[{"role": "user", "content": content}],
        output_config={"effort": "low", "format": {"type": "json_schema", "schema": OUTPUT_SCHEMA}},
        betas=["server-side-fallback-2026-07-01"],
        fallbacks="default",
    )
    if response.stop_reason == "refusal":
        return {"intent": "other", "title": "", "description": "Request declined.", "answer": "",
                "box_x0": 0.4, "box_y0": 0.4, "box_x1": 0.6, "box_y1": 0.6,
                "confidence": "low", "memory_note": ""}
    if response.stop_reason == "max_tokens":
        raise RuntimeError("Claude response was cut off")
    return json.loads(next(b.text for b in response.content if b.type == "text"))


def handle(req: dict, **kw) -> dict:
    try:
        return _handle(req, **kw)
    except UnknownLabel as e:
        pt = (req.get("language") or "pt") == "pt"
        kw["log"](f"[vision] unknown label {e} (earlier server session)")
        return {"error": "Rótulo de uma sessão antiga do servidor - diga \"what is this\" de novo." if pt
                else "This label is from an earlier server session - say \"what is this\" again."}


def _handle(req: dict, *, client, model: str, transcribe, wav_to_float32, log) -> dict:
    mode = req.get("mode", "identify")
    image_b64 = req.get("image") or ""
    audio_b64 = req.get("audio") or ""
    label_id = req.get("label_id") or ""
    timings = {}

    if mode in ("forget_photos", "forget_all"):
        return _forget(mode == "forget_all", log)
    _expire_photos()

    transcript, lang = "", req.get("language") or "pt"
    if audio_b64:
        t0 = time.perf_counter()
        transcript, lang = transcribe(wav_to_float32(base64.b64decode(audio_b64)))
        timings["transcribe"] = round((time.perf_counter() - t0) * 1000)

    previous = _labels.get(label_id)
    prev_result = previous["result"] if previous else None

    # Confirm: no Claude call needed.
    if mode == "confirm":
        if prev_result:
            _save_memory_note("confirm", f"Correct identification: {prev_result['title']} - {prev_result['description']}",
                              prev_result["title"])
        result = dict(prev_result or {}, intent="confirm", answer="OK" if lang != "pt" else "Certo, anotado.")
        result.update(label_id=label_id, transcript="", language=lang, timings_ms=timings)
        log(f"[vision/confirm] {label_id} {result.get('title', '')}")
        return result

    answer_lang = f"Answer language: {LANG_NAMES.get(lang, 'Portuguese (Brazil)')}."
    if mode == "correct":
        if not prev_result:
            raise UnknownLabel(label_id)
        text = (f"{answer_lang}\nYour previous identification of the marked object was: "
                f"\"{prev_result['title']}\" - {prev_result['description']}\n"
                f"The user says it is WRONG. The user said: \"{transcript}\"\n"
                "Use intent \"correction\". If the user said what it really is, use that as the title "
                "(trust the user); otherwise give your next best guess and say you are unsure in the answer.")
        use_image = previous["image"]
    elif mode == "ask":
        # Question about an object that already has a label (the user looks at the label).
        if not prev_result:
            raise UnknownLabel(label_id)
        question = transcript or req.get("question") or "Tell me more about this object: what it is used for and interesting details."
        key = _object_key(prev_result["title"])
        already = list(dict.fromkeys((previous.get("answers") or []) + _object_answers.get(key, [])))
        said = ""
        if already:
            said = ("\nYou ALREADY told the user (do not repeat any of it):\n" +
                    "\n".join(f"- {a}" for a in already[-6:]))
        new_info = ("\nThis is a \"tell me more\": give a NEW, different detail (e.g. history, materials, how it is "
                    "made or used, care, curiosities, value) that is not in the description or the earlier answers."
                    if not transcript else "")
        text = (f"{answer_lang}\nYou already identified the marked object as \"{prev_result['title']}\" - "
                f"{prev_result['description']}{said}\nThe user asks about THIS object: \"{question}\"{new_info}\n"
                "Use intent \"answer\": keep the same title, put the answer in \"answer\" (max 35 words), "
                "keep the description short. If the question is a correction or confirmation, use those intents.")
        use_image = previous["image"]  # may be "" after "forget photos": answer from the text
    elif mode == "assistant":
        context = ""
        if prev_result:
            context = (f"\nThe label the user is pointing at / last label (id {label_id}) currently says: "
                       f"\"{prev_result['title']}\" - {prev_result['description']}. If the user is correcting or "
                       "confirming it, use intent \"correction\" / \"confirm\" and describe THAT object.")
        text = f"{answer_lang}{context}\nThe user said: \"{transcript or '(nothing)'}\""
        use_image = image_b64
    else:  # identify
        text = f"{answer_lang}\nIdentify the object marked by the cyan ring."
        use_image = image_b64

    t0 = time.perf_counter()
    result = _ask(client, model, use_image, text)
    timings["claude"] = round((time.perf_counter() - t0) * 1000)

    intent = result["intent"]
    if intent in ("correction", "confirm") and prev_result and mode != "identify":
        # Update the existing label (keep its image) and learn from it.
        _save_memory_note(intent, result.get("memory_note") or
                          f"{prev_result['title']} -> {result['title']}", result["title"])
        _remember_label(label_id, previous["image"], result)
        out_id = label_id
    elif mode == "ask" and prev_result:
        # Same label, new answer (remember it so "tell me more" never repeats itself).
        answers = list(previous.get("answers") or []) + ([result["answer"]] if result.get("answer") else [])
        if result.get("answer"):
            _object_answers.setdefault(_object_key(prev_result["title"]), []).append(result["answer"])
        _remember_label(label_id, previous["image"], result, answers)
        out_id = label_id
    else:
        out_id = uuid.uuid4().hex[:8]
        if use_image:
            _remember_label(out_id, use_image, result)
            _save_image(out_id, use_image)

    result.pop("memory_note", None)
    result.update(label_id=out_id, transcript=transcript, language=lang, timings_ms=timings)
    log(f"[vision/{mode}->{intent}] \"{transcript}\" -> {result['title']} ({result['confidence']}) | "
        f"{result['description']} | {result['answer']} | {timings}")
    return result
