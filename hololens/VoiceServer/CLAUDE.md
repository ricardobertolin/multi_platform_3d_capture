# VoiceServer - PC server for the HoloLens 2 apps

Owner speaks Portuguese (pt-BR). See README.md. Python 3.12 venv (.venv), stdlib HTTP server on port 8765,
faster-whisper (CPU int8, model base) + Anthropic SDK (`claude-opus-5-5`, structured JSON output, effort low).

- Setup: `setup_server.ps1` (once) / `setup_server.ps1 -KeyOnly`; run: `start_server.ps1`.
- API key rule: NEVER a global ANTHROPIC_API_KEY (Claude Code would bill API credits instead of the owner's
  account). Key is DPAPI-encrypted in %LOCALAPPDATA%\HoloVoiceServer\anthropic_key.dat and given only to this
  process as HOLOVOICE_API_KEY. Don't read or print the key.
- `profiles/<app>.py` = prompt + JSON schema (+ optional `quick_match`) per app, chosen by the `X-App` header.
  `vision.py` = HoloVision (/vision): photos in memory only (15 min), text memory in vision_memory.json.
- Every request is logged (`<- POST ...`), which is the first thing to check when the HoloLens "can't reach" the PC.
