"""
Text-to-speech for the HoloLens apps, generated on the PC with the Windows (SAPI) voices:
Portuguese (Brazil) "Microsoft Maria" and English "Microsoft Zira" come with Windows.
(The HoloLens itself has no Portuguese voice.)

GET /tts?text=...&lang=pt|en  ->  audio/wav (22 kHz mono 16-bit)
"""

import io
import os
import wave
import tempfile
import threading

import comtypes
import numpy as np
import comtypes.client

LANG_IDS = {"pt": "416", "en": "409"}   # SAPI language attribute (LCID hex)
SPEECH_FORMAT = 22                      # SAFT22kHz16BitMono (clearer than 16 kHz)
MAX_CHARS = 600

_lock = threading.Lock()

# Loudness boost so people around the HoloLens can hear too (the HoloLens speakers are small).
DRIVE = 1.3  # gentle soft-clipping (2.5 sounded distorted on the HoloLens speakers)


def _louder(wav_bytes: bytes) -> bytes:
    """Normalize the peak and apply soft clipping (tanh) - much louder, without harsh distortion."""
    with wave.open(io.BytesIO(wav_bytes), "rb") as w:
        params = w.getparams()
        frames = w.readframes(w.getnframes())
    if params.sampwidth != 2:
        return wav_bytes
    x = np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0
    peak = float(np.max(np.abs(x))) if x.size else 0.0
    if peak > 1e-4:
        x = x / peak
        x = np.tanh(DRIVE * x) / np.tanh(DRIVE) * 0.97
    out = io.BytesIO()
    with wave.open(out, "wb") as w:
        w.setparams(params)
        w.writeframes((x * 32767.0).astype(np.int16).tobytes())
    return out.getvalue()


def synthesize(text: str, lang: str = "pt", rate: int = 1) -> bytes:
    """Return a WAV file with `text` spoken in Portuguese ("pt") or English ("en")."""
    text = (text or "").strip()[:MAX_CHARS]
    if not text:
        raise ValueError("empty text")
    with _lock:  # SAPI is not thread-safe; requests come from server threads
        comtypes.CoInitialize()
        try:
            voice = comtypes.client.CreateObject("SAPI.SpVoice")
            wanted = LANG_IDS.get(lang, LANG_IDS["pt"])
            for token in voice.GetVoices():
                if token.GetAttribute("Language").split(";")[0].lower() == wanted:
                    voice.Voice = token
                    break
            voice.Rate = rate  # -10..10, 1 = slightly faster than default

            fmt = comtypes.client.CreateObject("SAPI.SpAudioFormat")
            fmt.Type = SPEECH_FORMAT
            stream = comtypes.client.CreateObject("SAPI.SpFileStream")
            stream.Format = fmt
            fd, path = tempfile.mkstemp(suffix=".wav")
            os.close(fd)
            try:
                stream.Open(path, 3)  # SSFMCreateForWrite
                voice.AudioOutputStream = stream
                voice.Speak(text)
                stream.Close()
                with open(path, "rb") as f:
                    return _louder(f.read())
            finally:
                os.remove(path)
        finally:
            comtypes.CoUninitialize()
