# HoloLens Voice / Vision Server

PC-side server for the HoloLens 2 apps (**HoloShapes**, **HoloVision**, later **HoloRoom**).
The HoloLens records speech / takes photos and sends them here over Wi-Fi; this server
transcribes speech locally (faster-whisper, Portuguese or English) and asks Claude
(`claude-opus-5-5`) what to do. Port **8765**, plain HTTP, local network only.

| Endpoint | Used by | What |
|---|---|---|
| `GET /health` | all apps (every 10 s, "PC: ok" line on the debug panel) | status |
| `POST /audio` | HoloShapes "assistant" | WAV + scene JSON → actions (`profiles/shapes.py`; simple pt/en commands are matched locally without Claude) |
| `POST /vision` | HoloVision | photo (+ WAV) → object name, description, box, answers; corrections (`vision.py`) |
| `POST /text` | testing | same as /audio with typed text |

## Setup on a new PC (once)

Requirements: Windows 10/11, internet, an Anthropic API key (console.anthropic.com → API keys).

```powershell
cd <this folder>
powershell -ExecutionPolicy Bypass -File .\setup_server.ps1
```

The script installs Python 3.12 if needed, creates `.venv`, installs `requirements.txt`, downloads the
Whisper model, stores the API key **encrypted**, opens port 8765 in the firewall (admin prompt) and
prints the address the apps must use, e.g. `http://192.168.1.20:8765`.

Change only the key later: `.\setup_server.ps1 -KeyOnly`

## Run

```powershell
.\start_server.ps1
```

Leave the window open while using the apps. The HoloLens and the PC must be on the **same network**.
The apps contain the PC address; `build_deploy.ps1` in each app writes the current PC address
automatically, so after changing network/PC just run it again (or give the PC a fixed IP in the router).

## API key - why it is NOT a global environment variable

Claude Code (the terminal assistant) also reads `ANTHROPIC_API_KEY`. If that variable is set globally,
Claude Code bills **API credits** instead of your Claude subscription. So the key is stored with Windows
DPAPI in `%LOCALAPPDATA%\HoloVoiceServer\anthropic_key.dat` (only your Windows user on this PC can
decrypt it) and `start_server.ps1` passes it **only to the server process** as `HOLOVOICE_API_KEY`.
`setup_server.ps1` offers to remove a global `ANTHROPIC_API_KEY` if it finds one.

## Privacy (HoloVision photos)

- Photos are kept **only in memory**, for 15 minutes (so a label can still be corrected), never on disk.
  Debug only: set `HOLOVISION_SAVE_PHOTOS=1` to save them in `vision_images/`.
- Corrections/confirmations are saved as **text** in `vision_memory.json` and sent with every request
  so Claude learns your objects.
- Say **"forget photos"** (drops photos) or **"forget everything"** (also deletes `vision_memory.json`)
  in HoloVision.
- Photos and text are sent to the Claude API to be analysed (Anthropic's API data policy applies).
- `vision_memory.json` and `vision_images/` are in `.gitignore`.

## Options

| Variable | Default | |
|---|---|---|
| `WHISPER_MODEL` | `base` | `small` = better Portuguese, ~2.5 s slower per command |
| `VOICE_SERVER_PORT` | `8765` | change also the apps' server URL and the firewall rule |
| `HOLOVISION_SAVE_PHOTOS` | off | `1` saves photos to disk (debugging) |

## Live view of the HoloLens on this PC

`tools\watch_hololens.ps1` opens the browser with what the HoloLens user sees (Device Portal Mixed Reality
Capture stream, proxied on 127.0.0.1:8770 only). Default = lightest for the HoloLens: holograms only, low
quality, no audio. `-Camera` adds the real room, `-High` better quality, `-Audio` sound, `-Record` saves to
`Videos\HoloLens\`, `-Device <IP>` over Wi-Fi. A few seconds of delay is normal. Uses the encrypted Device
Portal credentials of build_deploy.ps1.

## Troubleshooting

- Debug panel shows `PC: UNREACHABLE` → server not running, PC on another network, PC IP changed
  (run the app's `build_deploy.ps1` again) or firewall rule missing (`setup_server.ps1`).
- Server log `ERROR: invalid or missing API key` → `setup_server.ps1 -KeyOnly`.
- The server log prints every request (`<- POST /audio from 192.168...`); if nothing arrives the
  problem is the network between HoloLens and PC.
